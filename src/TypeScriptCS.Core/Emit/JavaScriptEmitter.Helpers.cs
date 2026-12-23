using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

internal enum EmitHelperKind
{
    CreateBinding,
    SetModuleDefault,
    ImportStar,
    ExportStar,
    ImportDefault,
    RunInitializers,
    EsDecorate,
    SetFunctionName,
    Decorate,
    Metadata,
    Param,
    ClassPrivateFieldGet,
    ClassPrivateFieldSet,
    ClassPrivateFieldIn,
    AddDisposableResource,
    DisposeResources,
}

public sealed partial class JavaScriptEmitter
{
    private readonly List<EmitHelperKind> _requestedHelpers = [];
    private readonly HashSet<EmitHelperKind> _requestedHelperSet = [];

    private void RequestHelper(EmitHelperKind helper)
    {
        if (_requestedHelperSet.Add(helper))
        {
            _requestedHelpers.Add(helper);
        }
    }

    private void PreAnalyzeSourceFile(SourceFileSyntax sourceFile)
    {
        _requestedHelpers.Clear();
        _requestedHelperSet.Clear();
        _emittedLeadingComments.Clear();
        _emittedNamespaceDeclarations.Clear();
        _sourceFile = sourceFile;
        PrepareNamespaceFeatures(sourceFile);
        PrepareClassFeatures(sourceFile);
        PrepareDecoratorFeatures(sourceFile);
        PrepareJsxFeatures(sourceFile);
        PrepareUsingFeatures(sourceFile);
        PrepareCommonJsModule(sourceFile);
        PrepareLegacyTransforms(sourceFile);
        PrepareLogicalAssignments(sourceFile);
    }

    private void EmitRequestedHelpers()
    {
        if (_options.NoEmitHelpers || _requestedHelpers.Count == 0)
        {
            return;
        }

        EmitDetachedLeadingFileComments();

        var ordered = _requestedHelpers
            .Select((helper, index) => (helper, index, priority: GetHelperPriority(helper)))
            .OrderBy(static item => item.priority)
            .ThenBy(static item => item.index);
        foreach (var (helper, _, _) in ordered)
        {
            _writer.WriteLine(EmitHelperTexts.Get(helper));
        }
    }

    // TypeScript prints a detached comment group at the top of a file before
    // the synthesized helper prologue. Comments directly adjacent to the first
    // statement belong to that statement (and are emitted with it, or dropped
    // with an erased declaration), so only groups separated by a blank line are
    // printed here.
    private void EmitDetachedLeadingFileComments()
    {
        if (_sourceFile is null || _sourceFile.Statements.Count == 0)
        {
            return;
        }

        var source = _sourceFile.Source;
        var bytes = source.Bytes;
        var statementStart = Math.Clamp(_sourceFile.Statements[0].Span.Start, 0, bytes.Length);
        var comments = new List<(int Start, int End)>();
        var position = 0;
        while (position < statementStart)
        {
            while (position < statementStart && bytes[position] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
            {
                position++;
            }

            if (position + 1 >= statementStart || bytes[position] != (byte)'/' || bytes[position + 1] is not ((byte)'/' or (byte)'*'))
            {
                return;
            }

            var commentStart = position;
            if (bytes[position + 1] == (byte)'/')
            {
                position += 2;
                while (position < statementStart && bytes[position] is not (byte)'\r' and not (byte)'\n')
                {
                    position++;
                }
            }
            else
            {
                position += 2;
                while (position + 1 < statementStart && !(bytes[position] == (byte)'*' && bytes[position + 1] == (byte)'/'))
                {
                    position++;
                }

                position = Math.Min(statementStart, position + 2);
            }

            var commentEnd = position;
            comments.Add((commentStart, commentEnd));

            // Count line breaks between this comment and the next content.
            var probe = position;
            var lineBreaks = 0;
            while (probe < statementStart && bytes[probe] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
            {
                if (bytes[probe] == (byte)'\n')
                {
                    lineBreaks++;
                }
                else if (bytes[probe] == (byte)'\r' && (probe + 1 >= statementStart || bytes[probe + 1] != (byte)'\n'))
                {
                    lineBreaks++;
                }

                probe++;
            }

            if (lineBreaks >= 2)
            {
                foreach (var (start, end) in comments)
                {
                    if (_emittedLeadingComments.Add(start))
                    {
                        MapSourcePosition(start);
                        _writer.Write(source.ToString(start, end - start)
                            .Replace("\r\n", "\n", StringComparison.Ordinal)
                            .Replace('\r', '\n'));
                        MapSourcePosition(end);
                        _writer.WriteLine();
                    }
                }

                return;
            }

            if (probe == position)
            {
                return;
            }
        }
    }

    private static int GetHelperPriority(EmitHelperKind helper) => helper switch
    {
        EmitHelperKind.CreateBinding => 1,
        EmitHelperKind.SetModuleDefault => 1,
        EmitHelperKind.ImportStar => 2,
        EmitHelperKind.ExportStar => 2,
        EmitHelperKind.EsDecorate => 2,
        EmitHelperKind.RunInitializers => 2,
        EmitHelperKind.Decorate => 2,
        EmitHelperKind.Metadata => 3,
        EmitHelperKind.Param => 4,
        _ => 100,
    };
}

// Helper bodies mirror the pinned typescript-go printer helper table at
// 89d5d5b2849a0db0957065889ca58536fa6d2e4a (internal/printer/helpers.go).
internal static class EmitHelperTexts
{
    public static string Get(EmitHelperKind helper) => helper switch
    {
        EmitHelperKind.Decorate => Decorate,
        EmitHelperKind.Metadata => Metadata,
        EmitHelperKind.Param => Param,
        EmitHelperKind.AddDisposableResource => AddDisposableResource,
        EmitHelperKind.DisposeResources => DisposeResources,
        EmitHelperKind.ClassPrivateFieldGet => ClassPrivateFieldGet,
        EmitHelperKind.ClassPrivateFieldSet => ClassPrivateFieldSet,
        EmitHelperKind.ClassPrivateFieldIn => ClassPrivateFieldIn,
        EmitHelperKind.EsDecorate => EsDecorate,
        EmitHelperKind.RunInitializers => RunInitializers,
        EmitHelperKind.SetFunctionName => SetFunctionName,
        EmitHelperKind.CreateBinding => CreateBinding,
        EmitHelperKind.SetModuleDefault => SetModuleDefault,
        EmitHelperKind.ImportStar => ImportStar,
        EmitHelperKind.ImportDefault => ImportDefault,
        EmitHelperKind.ExportStar => ExportStar,
        _ => string.Empty,
    };

    private const string Decorate = "var __decorate = (this && this.__decorate) || function (decorators, target, key, desc) {\n" +
        "    var c = arguments.length, r = c < 3 ? target : desc === null ? desc = Object.getOwnPropertyDescriptor(target, key) : desc, d;\n" +
        "    if (typeof Reflect === \"object\" && typeof Reflect.decorate === \"function\") r = Reflect.decorate(decorators, target, key, desc);\n" +
        "    else for (var i = decorators.length - 1; i >= 0; i--) if (d = decorators[i]) r = (c < 3 ? d(r) : c > 3 ? d(target, key, r) : d(target, key)) || r;\n" +
        "    return c > 3 && r && Object.defineProperty(target, key, r), r;\n" +
        "};";

    private const string Metadata = "var __metadata = (this && this.__metadata) || function (k, v) {\n" +
        "    if (typeof Reflect === \"object\" && typeof Reflect.metadata === \"function\") return Reflect.metadata(k, v);\n" +
        "};";

    private const string Param = "var __param = (this && this.__param) || function (paramIndex, decorator) {\n" +
        "    return function (target, key) { decorator(target, key, paramIndex); }\n" +
        "};";

    private const string AddDisposableResource = "var __addDisposableResource = (this && this.__addDisposableResource) || function (env, value, async) {\n" +
        "    if (value !== null && value !== void 0) {\n" +
        "        if (typeof value !== \"object\" && typeof value !== \"function\") throw new TypeError(\"Object expected.\");\n" +
        "        var dispose, inner;\n" +
        "        if (async) {\n" +
        "            if (!Symbol.asyncDispose) throw new TypeError(\"Symbol.asyncDispose is not defined.\");\n" +
        "            dispose = value[Symbol.asyncDispose];\n" +
        "        }\n" +
        "        if (dispose === void 0) {\n" +
        "            if (!Symbol.dispose) throw new TypeError(\"Symbol.dispose is not defined.\");\n" +
        "            dispose = value[Symbol.dispose];\n" +
        "            if (async) inner = dispose;\n" +
        "        }\n" +
        "        if (typeof dispose !== \"function\") throw new TypeError(\"Object not disposable.\");\n" +
        "        if (inner) dispose = function() { try { inner.call(this); } catch (e) { return Promise.reject(e); } };\n" +
        "        env.stack.push({ value: value, dispose: dispose, async: async });\n" +
        "    }\n" +
        "    else if (async) {\n" +
        "        env.stack.push({ async: true });\n" +
        "    }\n" +
        "    return value;\n" +
        "};";

    private const string DisposeResources = "var __disposeResources = (this && this.__disposeResources) || (function (SuppressedError) {\n" +
        "    return function (env) {\n" +
        "        function fail(e) {\n" +
        "            env.error = env.hasError ? new SuppressedError(e, env.error, \"An error was suppressed during disposal.\") : e;\n" +
        "            env.hasError = true;\n" +
        "        }\n" +
        "        var r, s = 0;\n" +
        "        function next() {\n" +
        "            while (r = env.stack.pop()) {\n" +
        "                try {\n" +
        "                    if (!r.async && s === 1) return s = 0, env.stack.push(r), Promise.resolve().then(next);\n" +
        "                    if (r.dispose) {\n" +
        "                        var result = r.dispose.call(r.value);\n" +
        "                        if (r.async) return s |= 2, Promise.resolve(result).then(next, function(e) { fail(e); return next(); });\n" +
        "                    }\n" +
        "                    else s |= 1;\n" +
        "                }\n" +
        "                catch (e) {\n" +
        "                    fail(e);\n" +
        "                }\n" +
        "            }\n" +
        "            if (s === 1) return env.hasError ? Promise.reject(env.error) : Promise.resolve();\n" +
        "            if (env.hasError) throw env.error;\n" +
        "        }\n" +
        "        return next();\n" +
        "    };\n" +
        "})(typeof SuppressedError === \"function\" ? SuppressedError : function (error, suppressed, message) {\n" +
        "    var e = new Error(message);\n" +
        "    return e.name = \"SuppressedError\", e.error = error, e.suppressed = suppressed, e;\n" +
        "});";

    private const string ClassPrivateFieldGet = "var __classPrivateFieldGet = (this && this.__classPrivateFieldGet) || function (receiver, state, kind, f) {\n" +
        "    if (kind === \"a\" && !f) throw new TypeError(\"Private accessor was defined without a getter\");\n" +
        "    if (typeof state === \"function\" ? receiver !== state || !f : !state.has(receiver)) throw new TypeError(\"Cannot read private member from an object whose class did not declare it\");\n" +
        "    return kind === \"m\" ? f : kind === \"a\" ? f.call(receiver) : f ? f.value : state.get(receiver);\n" +
        "};";

    private const string ClassPrivateFieldSet = "var __classPrivateFieldSet = (this && this.__classPrivateFieldSet) || function (receiver, state, value, kind, f) {\n" +
        "    if (kind === \"m\") throw new TypeError(\"Private method is not writable\");\n" +
        "    if (kind === \"a\" && !f) throw new TypeError(\"Private accessor was defined without a setter\");\n" +
        "    if (typeof state === \"function\" ? receiver !== state || !f : !state.has(receiver)) throw new TypeError(\"Cannot write private member to an object whose class did not declare it\");\n" +
        "    return (kind === \"a\" ? f.call(receiver, value) : f ? f.value = value : state.set(receiver, value)), value;\n" +
        "};";

    private const string ClassPrivateFieldIn = "var __classPrivateFieldIn = (this && this.__classPrivateFieldIn) || function(state, receiver) {\n" +
        "    if (receiver === null || (typeof receiver !== \"object\" && typeof receiver !== \"function\")) throw new TypeError(\"Cannot use 'in' operator on non-object\");\n" +
        "    return typeof state === \"function\" ? receiver === state : state.has(receiver);\n" +
        "};";

    private const string EsDecorate = "var __esDecorate = (this && this.__esDecorate) || function (ctor, descriptorIn, decorators, contextIn, initializers, extraInitializers) {\n" +
        "    function accept(f) { if (f !== void 0 && typeof f !== \"function\") throw new TypeError(\"Function expected\"); return f; }\n" +
        "    var kind = contextIn.kind, key = kind === \"getter\" ? \"get\" : kind === \"setter\" ? \"set\" : \"value\";\n" +
        "    var target = !descriptorIn && ctor ? contextIn[\"static\"] ? ctor : ctor.prototype : null;\n" +
        "    var descriptor = descriptorIn || (target ? Object.getOwnPropertyDescriptor(target, contextIn.name) : {});\n" +
        "    var _, done = false;\n" +
        "    for (var i = decorators.length - 1; i >= 0; i--) {\n" +
        "        var context = {};\n" +
        "        for (var p in contextIn) context[p] = p === \"access\" ? {} : contextIn[p];\n" +
        "        for (var p in contextIn.access) context.access[p] = contextIn.access[p];\n" +
        "        context.addInitializer = function (f) { if (done) throw new TypeError(\"Cannot add initializers after decoration has completed\"); extraInitializers.push(accept(f || null)); };\n" +
        "        var result = (0, decorators[i])(kind === \"accessor\" ? { get: descriptor.get, set: descriptor.set } : descriptor[key], context);\n" +
        "        if (kind === \"accessor\") {\n" +
        "            if (result === void 0) continue;\n" +
        "            if (result === null || typeof result !== \"object\") throw new TypeError(\"Object expected\");\n" +
        "            if (_ = accept(result.get)) descriptor.get = _;\n" +
        "            if (_ = accept(result.set)) descriptor.set = _;\n" +
        "            if (_ = accept(result.init)) initializers.unshift(_);\n" +
        "        }\n" +
        "        else if (_ = accept(result)) {\n" +
        "            if (kind === \"field\") initializers.unshift(_);\n" +
        "            else descriptor[key] = _;\n" +
        "        }\n" +
        "    }\n" +
        "    if (target) Object.defineProperty(target, contextIn.name, descriptor);\n" +
        "    done = true;\n" +
        "};";

    private const string RunInitializers = "var __runInitializers = (this && this.__runInitializers) || function (thisArg, initializers, value) {\n" +
        "    var useValue = arguments.length > 2;\n" +
        "    for (var i = 0; i < initializers.length; i++) {\n" +
        "        value = useValue ? initializers[i].call(thisArg, value) : initializers[i].call(thisArg);\n" +
        "    }\n" +
        "    return useValue ? value : void 0;\n" +
        "};";

    private const string SetFunctionName = "var __setFunctionName = (this && this.__setFunctionName) || function (f, name, prefix) {\n" +
        "    if (typeof name === \"symbol\") name = name.description ? \"[\".concat(name.description, \"]\") : \"\";\n" +
        "    return Object.defineProperty(f, \"name\", { configurable: true, value: prefix ? \"\".concat(prefix, \" \", name) : name });\n" +
        "};";

    private const string CreateBinding = "var __createBinding = (this && this.__createBinding) || (Object.create ? (function(o, m, k, k2) {\n" +
        "    if (k2 === undefined) k2 = k;\n" +
        "    var desc = Object.getOwnPropertyDescriptor(m, k);\n" +
        "    if (!desc || (\"get\" in desc ? !m.__esModule : desc.writable || desc.configurable)) {\n" +
        "      desc = { enumerable: true, get: function() { return m[k]; } };\n" +
        "    }\n" +
        "    Object.defineProperty(o, k2, desc);\n" +
        "}) : (function(o, m, k, k2) {\n" +
        "    if (k2 === undefined) k2 = k;\n" +
        "    o[k2] = m[k];\n" +
        "}));";

    private const string SetModuleDefault = "var __setModuleDefault = (this && this.__setModuleDefault) || (Object.create ? (function(o, v) {\n" +
        "    Object.defineProperty(o, \"default\", { enumerable: true, value: v });\n" +
        "}) : function(o, v) {\n" +
        "    o[\"default\"] = v;\n" +
        "});";

    private const string ImportStar = "var __importStar = (this && this.__importStar) || (function () {\n" +
        "    var ownKeys = function(o) {\n" +
        "        ownKeys = Object.getOwnPropertyNames || function (o) {\n" +
        "            var ar = [];\n" +
        "            for (var k in o) if (Object.prototype.hasOwnProperty.call(o, k)) ar[ar.length] = k;\n" +
        "            return ar;\n" +
        "        };\n" +
        "        return ownKeys(o);\n" +
        "    };\n" +
        "    return function (mod) {\n" +
        "        if (mod && mod.__esModule) return mod;\n" +
        "        var result = {};\n" +
        "        if (mod != null) for (var k = ownKeys(mod), i = 0; i < k.length; i++) if (k[i] !== \"default\") __createBinding(result, mod, k[i]);\n" +
        "        __setModuleDefault(result, mod);\n" +
        "        return result;\n" +
        "    };\n" +
        "})();";

    private const string ImportDefault = "var __importDefault = (this && this.__importDefault) || function (mod) {\n" +
        "    return (mod && mod.__esModule) ? mod : { \"default\": mod };\n" +
        "};";

    private const string ExportStar = "var __exportStar = (this && this.__exportStar) || function(m, exports) {\n" +
        "    for (var p in m) if (p !== \"default\" && !Object.prototype.hasOwnProperty.call(exports, p)) __createBinding(exports, m, p);\n" +
        "};";
}
