using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class FpTsEmitPrecisionWaveTests
{
    [Fact]
    public void PreservesHashAndAtPureAnnotationsInValuePositions()
    {
        const string source =
            "declare function factory(): any;\n" +
            "export const marker = 1;\n" +
            "const direct = /*#__PURE__*/ factory();\n" +
            "const alternate = /*@__PURE__*/ factory();\n" +
            "const compact = { value: /*#__PURE__*/ factory() };\n" +
            "const expanded = {\n" +
            "  value: /*#__PURE__*/ factory()\n" +
            "};\n" +
            "function run() {\n" +
            "  return /*#__PURE__*/ factory();\n" +
            "}\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.marker = void 0;\n" +
            "exports.marker = 1;\n" +
            "const direct = /*#__PURE__*/ factory();\n" +
            "const alternate = /*@__PURE__*/ factory();\n" +
            "const compact = { value: /*#__PURE__*/ factory() };\n" +
            "const expanded = {\n" +
            "    value: /*#__PURE__*/ factory()\n" +
            "};\n" +
            "function run() {\n" +
            "    return /*#__PURE__*/ factory();\n" +
            "}\n",
            EmitCommonJs(source));
    }

    [Fact]
    public void DropsSameLinePureForTransformedExportsAndKeepsLeadingComments()
    {
        const string source =
            "declare function factory(): any;\n" +
            "export const sameLine = /*#__PURE__*/ factory();\n" +
            "export const atSameLine = /*@__PURE__*/ factory();\n" +
            "export const nextLine: any =\n" +
            "  /*#__PURE__*/ factory();\n" +
            "export const commented: any =\n" +
            "  // keep leading\n" +
            "  factory();\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.commented = exports.nextLine = exports.atSameLine = exports.sameLine = void 0;\n" +
            "exports.sameLine = factory();\n" +
            "exports.atSameLine = factory();\n" +
            "exports.nextLine = \n" +
            "/*#__PURE__*/ factory();\n" +
            "exports.commented = \n" +
            "// keep leading\n" +
            "factory();\n",
            EmitCommonJs(source));
    }

    [Fact]
    public void ElidesTypeOnlyQualifiedImportAliasAndRetainsNamespaceForValueAlias()
    {
        const string source =
            "import * as NS from \"./ns\";\n" +
            "import TypeOnly = NS.TypeOnly;\n" +
            "import ValueAlias = NS.ValueAlias;\n" +
            "export interface Result { value: TypeOnly; }\n" +
            "export const result: Result = { value: ValueAlias };\n";

        var output = EmitCommonJs(source);

        Assert.Contains("const NS = __importStar(require(\"./ns\"));\n", output);
        Assert.Contains("var ValueAlias = NS.ValueAlias;\n", output);
        Assert.Contains("exports.result = { value: ValueAlias };\n", output);
        Assert.DoesNotContain("TypeOnly", output);
    }

    [Fact]
    public void CjsShadowingPreservesBlockAndFunctionLocalShorthandAndReferences()
    {
        const string source =
            "import { map } from \"./map\";\n" +
            "export const init = 1;\n" +
            "export const values = 2;\n" +
            "map(1);\n" +
            "export function run() {\n" +
            "  const map = () => 1;\n" +
            "  const [init] = [4];\n" +
            "  {\n" +
            "    const values = { next: () => 0 };\n" +
            "    return {\n" +
            "      map,\n" +
            "      values,\n" +
            "      init,\n" +
            "      item: values.next()\n" +
            "    };\n" +
            "  }\n" +
            "}\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.values = exports.init = void 0;\n" +
            "exports.run = run;\n" +
            "const map_1 = require(\"./map\");\n" +
            "exports.init = 1;\n" +
            "exports.values = 2;\n" +
            "(0, map_1.map)(1);\n" +
            "function run() {\n" +
            "    const map = () => 1;\n" +
            "    const [init] = [4];\n" +
            "    {\n" +
            "        const values = { next: () => 0 };\n" +
            "        return {\n" +
            "            map,\n" +
            "            values,\n" +
            "            init,\n" +
            "            item: values.next()\n" +
            "        };\n" +
            "    }\n" +
            "}\n",
            EmitCommonJs(source));
    }

    private static string EmitCommonJs(string text)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", "es2015")).Emit(file);
    }
}
