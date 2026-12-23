using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ZodEmitPrecisionWaveTests
{
    [Fact]
    public void PreservesCommentsInListsBlocksSwitchAndFileTail()
    {
        const string source =
            "const object = {\n" +
            "  first: 1, // first comment\n" +
            "  // leading comment\n" +
            "  second: 2,\n" +
            "  // trailing comment\n" +
            "};\n" +
            "const array = [\n" +
            "  first, // element comment\n" +
            "  second,\n" +
            "];\n" +
            "const picked = flag // condition comment\n" +
            "  ? 1 // true comment\n" +
            "  : 2;\n" +
            "function f(value) {\n" +
            "  switch (value) {\n" +
            "    case 1:\n" +
            "      return 1;\n" +
            "      // switch comment\n" +
            "  }\n" +
            "  if (value) {\n" +
            "    value++;\n" +
            "    // block comment\n" +
            "  }\n" +
            "}\n" +
            "// file tail comment\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "const object = {\n" +
            "    first: 1, // first comment\n" +
            "    // leading comment\n" +
            "    second: 2,\n" +
            "    // trailing comment\n" +
            "};\n" +
            "const array = [\n" +
            "    first, // element comment\n" +
            "    second,\n" +
            "];\n" +
            "const picked = flag // condition comment\n" +
            "    ? 1 // true comment\n" +
            "    : 2;\n" +
            "function f(value) {\n" +
            "    switch (value) {\n" +
            "        case 1:\n" +
            "            return 1;\n" +
            "        // switch comment\n" +
            "    }\n" +
            "    if (value) {\n" +
            "        value++;\n" +
            "        // block comment\n" +
            "    }\n" +
            "}\n" +
            "// file tail comment\n",
            Emit(source));
    }

    [Fact]
    public void MovesClassFieldCommentsWithInitializersAndDropsErasedFieldComments()
    {
        const string source =
            "class C {\n" +
            "  /** kept on initializer */\n" +
            "  value = 1;\n" +
            "  /** dropped with erased field */\n" +
            "  erased!: number;\n" +
            "  method() {}\n" +
            "}\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "class C {\n" +
            "    constructor() {\n" +
            "        /** kept on initializer */\n" +
            "        this.value = 1;\n" +
            "    }\n" +
            "    method() { }\n" +
            "}\n",
            Emit(source, "es2020"));
    }

    [Fact]
    public void ResetsLogicalAssignmentTempNamesPerFunctionScope()
    {
        const string source =
            "const first = () => {\n" +
            "  getObj().x ??= 1;\n" +
            "};\n" +
            "const second = () => {\n" +
            "  getObj().y ??= 2;\n" +
            "  getObj().z ??= 3;\n" +
            "};\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "const first = () => {\n" +
            "    var _a;\n" +
            "    (_a = getObj()).x ?? (_a.x = 1);\n" +
            "};\n" +
            "const second = () => {\n" +
            "    var _a, _b;\n" +
            "    (_a = getObj()).y ?? (_a.y = 2);\n" +
            "    (_b = getObj()).z ?? (_b.z = 3);\n" +
            "};\n",
            Emit(source, "es2020"));
    }

    [Fact]
    public void PreservesPureAnnotationsAndMultilineChains()
    {
        const string source =
            "export const value: any =\n" +
            "  /*@__PURE__*/ factory();\n" +
            "export const split: any =\n" +
            "  /*@__PURE__*/\n" +
            "  factory();\n" +
            "export /*@__NO_SIDE_EFFECTS__*/ function helper() {}\n" +
            "const items = getItems()\n" +
            "  .filter((x) => x)\n" +
            "  .map((x) => x);\n" +
            "target.minimum =\n" +
            "  Math.max(a, b) ?? null;\n" +
            "const kind = value === null ? \"null\" : (typeof value as any);\n";

        Assert.Equal(
            "export const value = \n" +
            "/*@__PURE__*/ factory();\n" +
            "export const split = \n" +
            "/*@__PURE__*/\n" +
            "factory();\n" +
            "export /*@__NO_SIDE_EFFECTS__*/ function helper() { }\n" +
            "const items = getItems()\n" +
            "    .filter((x) => x)\n" +
            "    .map((x) => x);\n" +
            "target.minimum =\n" +
            "    Math.max(a, b) ?? null;\n" +
            "const kind = value === null ? \"null\" : typeof value;\n",
            Emit(source));
    }

    [Fact]
    public void PreservesExportSpecifierParameterAndCallGapComments()
    {
        const string source =
            "export {\n" +
            "  // keep export comment\n" +
            "  value as renamed,\n" +
            "};\n" +
            "const result = call(\n" +
            "  function (\n" +
            "    // keep parameter comment\n" +
            "    arg,\n" +
            "    /** keep parameter block */\n" +
            "    other\n" +
            "  ) {\n" +
            "    return arg;\n" +
            "  },\n" +
            "  {\n" +
            "    value: 1,\n" +
            "  }\n" +
            "  // keep call comment\n" +
            ");\n";

        Assert.Equal(
            "export { \n" +
            "// keep export comment\n" +
            "value as renamed, };\n" +
            "const result = call(function (\n" +
            "// keep parameter comment\n" +
            "arg, \n" +
            "/** keep parameter block */\n" +
            "other) {\n" +
            "    return arg;\n" +
            "}, {\n" +
            "    value: 1,\n" +
            "}\n" +
            "// keep call comment\n" +
            ");\n",
            Emit(source));
    }

    private static string Emit(string text, string target = "esnext")
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions("esnext", target);
        return new JavaScriptEmitter(options).Emit(file);
    }
}
