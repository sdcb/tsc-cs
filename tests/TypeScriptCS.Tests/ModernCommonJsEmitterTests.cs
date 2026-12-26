using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ModernCommonJsEmitterTests
{
    [Fact]
    public void EmitsDefaultImportWithImportDefaultHelperAndExportedVariable()
    {
        const string source = "import Namespace from \"./b\";\nexport var x = new Namespace.Foo();\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "var __importDefault = (this && this.__importDefault) || function (mod) {\n" +
            "    return (mod && mod.__esModule) ? mod : { \"default\": mod };\n" +
            "};\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.x = void 0;\n" +
            "const b_1 = __importDefault(require(\"./b\"));\n" +
            "exports.x = new b_1.default.Foo();\n",
            Emit(source));
    }

    [Fact]
    public void EmitsNamedImportsAndLiveExportGetters()
    {
        const string source = "import { a, b as c } from \"./m\";\nexport { a, c as renamed };\n";

        var output = Emit(source);

        Assert.Contains("exports.renamed = exports.a = void 0;\n", output);
        Assert.Contains("const m_1 = require(\"./m\");\n", output);
        Assert.Contains("Object.defineProperty(exports, \"a\", { enumerable: true, get: function () { return m_1.a; } });\n", output);
        Assert.Contains("Object.defineProperty(exports, \"renamed\", { enumerable: true, get: function () { return m_1.b; } });\n", output);
    }

    [Fact]
    public void EmitsNamespaceImportsWithImportStarHelpers()
    {
        const string source = "import * as NS from \"./ns\";\nexport { NS };\n";

        var output = Emit(source);

        Assert.Contains("var __createBinding =", output);
        Assert.Contains("var __setModuleDefault =", output);
        Assert.Contains("var __importStar =", output);
        Assert.Contains("exports.NS = void 0;\n", output);
        Assert.Contains("const NS = __importStar(require(\"./ns\"));\n", output);
        Assert.Contains("exports.NS = NS;\n", output);
    }

    [Fact]
    public void EmitsReexportsStarAndNamespaceExports()
    {
        const string source =
            "export { x as y } from \"./reexport\";\n" +
            "export * from \"./star\";\n" +
            "export * as starNS from \"./star\";\n";

        var output = Emit(source);

        Assert.Contains("exports.starNS = exports.y = void 0;\n", output);
        Assert.Contains("var reexport_1 = require(\"./reexport\");\n", output);
        Assert.Contains("Object.defineProperty(exports, \"y\", { enumerable: true, get: function () { return reexport_1.x; } });\n", output);
        Assert.Contains("__exportStar(require(\"./star\"), exports);\n", output);
        Assert.Contains("exports.starNS = __importStar(require(\"./star\"));\n", output);
    }

    [Fact]
    public void EmitsExportEqualsWithoutEsModuleMarker()
    {
        const string source = "const a = 1;\nexport = a;\n";

        Assert.Equal(
            "\"use strict\";\nconst a = 1;\nmodule.exports = a;\n",
            Emit(source));
    }

    [Fact]
    public void EmitsLiveExportsAndRewritesExportedReferences()
    {
        const string source =
            "export let x = 1;\n" +
            "export const y = 2;\n" +
            "export function f() { return x + y; }\n" +
            "export { x as z };\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.z = exports.y = exports.x = void 0;\n" +
            "exports.f = f;\n" +
            "exports.x = 1;\n" +
            "exports.z = exports.x;\n" +
            "exports.y = 2;\n" +
            "function f() { return exports.x + exports.y; }\n",
            Emit(source));
    }

    [Fact]
    public void RewritesImportedIdentifiersAndRespectsParameterShadowing()
    {
        const string source =
            "import { x } from \"./m\";\n" +
            "export function f(x) { return x; }\n" +
            "export const y = x;\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.y = void 0;\n" +
            "exports.f = f;\n" +
            "const m_1 = require(\"./m\");\n" +
            "function f(x) { return x; }\n" +
            "exports.y = m_1.x;\n",
            Emit(source));
    }

    [Fact]
    public void EmitsImportEqualsAndExportedClass()
    {
        const string source =
            "import moduleA = require(\"./aliasAssignments_moduleA\");\n" +
            "export class someClass {}\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.someClass = void 0;\n" +
            "const moduleA = require(\"./aliasAssignments_moduleA\");\n" +
            "class someClass {\n" +
            "}\n" +
            "exports.someClass = someClass;\n",
            Emit(source));
    }

    [Fact]
    public void ExpandsImportedObjectShorthandAndAvoidsTempNameCollisions()
    {
        const string source =
            "const m_1 = 5;\n" +
            "import { value } from \"./m\";\n" +
            "console.log(m_1, { value });\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "const m_1 = 5;\n" +
            "const m_2 = require(\"./m\");\n" +
            "console.log(m_1, { value: m_2.value });\n",
            Emit(source));
    }

    [Fact]
    public void WrapsImportedCalleesForTaggedTemplatesAndOptionalCalls()
    {
        const string taggedSource =
            "import { tag } from \"./dep\";\n" +
            "export const result = tag`x`;\n";
        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.result = void 0;\n" +
            "const dep_1 = require(\"./dep\");\n" +
            "exports.result = (0, dep_1.tag) `x`;\n",
            Emit(taggedSource));

        const string optionalSource =
            "import { maybe } from \"./dep\";\n" +
            "export const result = maybe?.();\n";
        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.result = void 0;\n" +
            "const dep_1 = require(\"./dep\");\n" +
            "exports.result = (0, dep_1.maybe)?.();\n",
            Emit(optionalSource, "esnext"));
    }

    [Fact]
    public void EmitsDefaultExportClassPostStatementsBeforeTheExportAssignment()
    {
        const string source =
            "export default class D {\n" +
            "  #x = 5;\n" +
            "  set(value: number): void { this.#x = value; }\n" +
            "  inc(): number { return this.#x++; }\n" +
            "}\n";

        var output = Emit(source);

        Assert.Contains(
            "var _D_x;\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n",
            output);
        Assert.True(
            output.IndexOf("_D_x = new WeakMap();", StringComparison.Ordinal) <
            output.IndexOf("exports.default = D;", StringComparison.Ordinal));
    }

    private static string Emit(string text, string target = "es2015")
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", target)).Emit(file);
    }
}
