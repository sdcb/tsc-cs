using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class JavaScriptEmitterPreAnalyzeWaveTests
{
    [Fact]
    public void PlainFileWithoutFeatureSyntaxEmitsExactOutput()
    {
        const string source =
            "const greeting: string = \"hello\";\n" +
            "function add(left: number, right: number): number { return left + right; }\n";

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "const greeting = \"hello\";",
                "function add(left, right) { return left + right; }"),
            Emit(source, new JavaScriptEmitOptions("esnext", "es2020")));
    }

    [Fact]
    public void FeatureWordsInCommentsAndStringsDoNotChangeOutput()
    {
        const string source =
            "// class @using async import <div/> x ?.y\n" +
            "const message = \"class @using async import <div/> x ?.y\";\n" +
            "console.log(message);\n";
        var options = new JavaScriptEmitOptions("commonjs", "es2015") { Jsx = "react-jsx" };

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "// class @using async import <div/> x ?.y",
                "const message = \"class @using async import <div/> x ?.y\";",
                "console.log(message);"),
            Emit(source, options));
    }

    [Fact]
    public void AutomaticJsxModeWithoutJsxSyntaxKeepsImportEmission()
    {
        const string source =
            "import { value } from \"./dep\";\n" +
            "console.log(1);\n";
        var options = new JavaScriptEmitOptions("esnext", "es2022") { Jsx = "react-jsx" };

        Assert.Equal(
            Lines(
                "import { value } from \"./dep\";",
                "console.log(1);"),
            Emit(source, options, "index.tsx"));
    }

    [Fact]
    public void ClassPrivateAndStaticFieldsEmitWithCollisionSafeTemps()
    {
        const string source =
            "const _a = 0;\n" +
            "const _C_x = 0;\n" +
            "class C {\n" +
            "    #x = 1;\n" +
            "    static y = 2;\n" +
            "    static { this.y = this.#x; }\n" +
            "    read() { return this.#x; }\n" +
            "}\n";

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2015"));

        Assert.Contains("var __classPrivateFieldGet = (this && this.__classPrivateFieldGet)", output);
        Assert.EndsWith(
            Lines(
                "var _b, _C_x_1;",
                "const _a = 0;",
                "const _C_x = 0;",
                "class C {",
                "    constructor() {",
                "        _C_x_1.set(this, 1);",
                "    }",
                "    read() { return __classPrivateFieldGet(this, _C_x_1, \"f\"); }",
                "}",
                "_b = C;",
                "_C_x_1 = new WeakMap();",
                "C.y = 2;",
                "(() => {",
                "    _b.y = __classPrivateFieldGet(_b, _C_x_1, \"f\");",
                "})();"),
            output);
    }

    [Fact]
    public void DecoratorsEmitHelpersAndCollisionSafeDefaultName()
    {
        const string source =
            "const default_1 = 1;\n" +
            "@sealed\n" +
            "export default class {}\n";
        var options = new JavaScriptEmitOptions("esnext", "es2015") { ExperimentalDecorators = true };

        Assert.Equal(
            Lines(
                "var __decorate = (this && this.__decorate) || function (decorators, target, key, desc) {",
                "    var c = arguments.length, r = c < 3 ? target : desc === null ? desc = Object.getOwnPropertyDescriptor(target, key) : desc, d;",
                "    if (typeof Reflect === \"object\" && typeof Reflect.decorate === \"function\") r = Reflect.decorate(decorators, target, key, desc);",
                "    else for (var i = decorators.length - 1; i >= 0; i--) if (d = decorators[i]) r = (c < 3 ? d(r) : c > 3 ? d(target, key, r) : d(target, key)) || r;",
                "    return c > 3 && r && Object.defineProperty(target, key, r), r;",
                "};",
                "const default_1 = 1;",
                "let default_2 = class {",
                "};",
                "default_2 = __decorate([",
                "    sealed",
                "], default_2);",
                "export default default_2;"),
            Emit(source, options));
    }

    [Fact]
    public void AutomaticJsxStillEmitsRuntimeHelperImports()
    {
        const string source = "const el = <div><span /></div>;\n";
        var options = new JavaScriptEmitOptions("esnext", "es2022") { Jsx = "react-jsx" };

        Assert.Equal(
            Lines(
                "import { jsx as _jsx } from \"react/jsx-runtime\";",
                "const el = _jsx(\"div\", { children: _jsx(\"span\", {}) });"),
            Emit(source, options, "index.tsx"));
    }

    [Fact]
    public void UsingEmitsHelpersAndCollisionSafeNames()
    {
        const string source =
            "const env_1 = 0;\n" +
            "const e_1 = 0;\n" +
            "using r = open();\n" +
            "console.log(r);\n";

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2015"));

        Assert.Contains("var __addDisposableResource = (this && this.__addDisposableResource)", output);
        Assert.Contains("var __disposeResources = (this && this.__disposeResources)", output);
        Assert.EndsWith(
            Lines(
                "const env_1 = 0;",
                "const e_1 = 0;",
                "var r;",
                "const env_2 = { stack: [], error: void 0, hasError: false };",
                "try {",
                "    r = __addDisposableResource(env_2, open(), false);",
                "    console.log(r);",
                "}",
                "catch (e_2) {",
                "    env_2.error = e_2;",
                "    env_2.hasError = true;",
                "}",
                "finally {",
                "    __disposeResources(env_2);",
                "}"),
            output);
    }

    [Fact]
    public void CommonJsTransformsReserveModuleTempNames()
    {
        const string source =
            "const foo_1 = 1;\n" +
            "import foo from \"foo\";\n" +
            "export { foo };\n";

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "var __importDefault = (this && this.__importDefault) || function (mod) {",
                "    return (mod && mod.__esModule) ? mod : { \"default\": mod };",
                "};",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.foo = void 0;",
                "const foo_1 = 1;",
                "const foo_2 = __importDefault(require(\"foo\"));",
                "exports.foo = foo_2.default;"),
            Emit(source, new JavaScriptEmitOptions("commonjs", "es2020")));
    }

    [Fact]
    public void LogicalAssignmentsLowerAndReserveCaptureTempNames()
    {
        const string source =
            "const _a = 0;\n" +
            "getObj().x &&= 1;\n";

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "var _b;",
                "const _a = 0;",
                "(_b = getObj()).x && (_b.x = 1);"),
            Emit(source, new JavaScriptEmitOptions("esnext", "es2020")));
    }

    [Fact]
    public void LegacyAsyncScanRunsWithoutImportSyntax()
    {
        const string source = "async function d(x: number) { return await Promise.resolve(x); }\n";

        var output = Emit(source, new JavaScriptEmitOptions("esnext", "es2015"));

        Assert.Contains("var __awaiter = (this && this.__awaiter)", output);
        Assert.Contains(
            "function d(x) {\n" +
            "    return __awaiter(this, void 0, void 0, function* () { return yield Promise.resolve(x); });\n" +
            "}",
            output);
        Assert.DoesNotContain("async function", output);
    }

    [Fact]
    public void LegacyDynamicImportScanRunsWithoutAsyncSyntax()
    {
        const string source = "const load = () => import(\"inner\");\n";

        var output = Emit(source, new JavaScriptEmitOptions("commonjs", "es2020"));

        Assert.Contains("var __importStar = (this && this.__importStar)", output);
        Assert.Contains(
            "const load = () => Promise.resolve().then(() => __importStar(require(\"inner\")));",
            output);
    }

    [Fact]
    public void OptionalChainsReserveReceiverNames()
    {
        const string source =
            "const _optionalReceiver = 0;\n" +
            "getObj()?.x;\n";

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "const _optionalReceiver = 0;",
                "((_optionalReceiver_1) => _optionalReceiver_1 === null || _optionalReceiver_1 === void 0 ? void 0 : _optionalReceiver_1.x)(getObj());"),
            Emit(source, new JavaScriptEmitOptions("esnext", "es2019")));
    }

    [Fact]
    public void NamespacesStillDetectContainerNameCollisions()
    {
        const string source =
            "const N_1 = 0;\n" +
            "namespace N {\n" +
            "    const N = 1;\n" +
            "    export const value = N;\n" +
            "}\n";

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "const N_1 = 0;",
                "var N;",
                "(function (N_2) {",
                "    const N = 1;",
                "    N_2.value = N;",
                "})(N || (N = {}));"),
            Emit(source, new JavaScriptEmitOptions("esnext", "es2015")));
    }

    private static string Emit(string text, JavaScriptEmitOptions options, string fileName = "index.ts")
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, fileName), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(options).Emit(file);
    }

    private static string Lines(params string[] lines) => string.Join('\n', lines) + "\n";
}
