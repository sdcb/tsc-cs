using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ModernJavaScriptEmitterTests
{
    [Fact]
    public void AddsUseStrictToScriptsAndNotToEsmFiles()
    {
        Assert.Equal("\"use strict\";\nvar v = [];\n", Emit("var v: number[] = [];\n"));
        Assert.Equal("export const value = 1;\n", Emit("export const value: number = 1;\n"));
    }

    [Fact]
    public void EmitsClassesFieldsMethodsAndErasesTypes()
    {
        const string source =
            "export class Counter {\n" +
            "    value: number = 0;\n" +
            "    step: number;\n" +
            "    constructor(start: number) { this.step = 1; }\n" +
            "    increment(by: number = 1): void { this.value += by; }\n" +
            "}\n";

        Assert.Equal(
            "export class Counter {\n" +
            "    value = 0;\n" +
            "    step;\n" +
            "    constructor(start) {\n" +
            "        this.step = 1;\n" +
            "    }\n" +
            "    increment(by = 1) {\n" +
            "        this.value += by;\n" +
            "    }\n" +
            "}\n",
            Emit(source));
    }

    [Fact]
    public void EmitsTemplatesSpreadsRegexAndForOf()
    {
        const string source =
            "export function collect(items: string[]): unknown[] {\n" +
            "    const result: unknown[] = [`a${\"b\"}`, ...items, /x+/gi];\n" +
            "    for (const item of items) { console.log(item); }\n" +
            "    return result;\n" +
            "}\n";

        var output = Emit(source);

        Assert.Contains("const result = [`a${\"b\"}`, ...items, /x+/gi];", output);
        Assert.Contains("for (const item of items) {\n        console.log(item);\n    }", output);
    }

    [Fact]
    public void EmitsNumericEnumsWithReverseMappings()
    {
        const string source = "export enum Direction { Up, Down = 2, Left = -1 }\n";

        var output = Emit(source);

        Assert.Contains("export var Direction;", output);
        Assert.Contains("Direction[Direction[\"Up\"] = 0] = \"Up\";", output);
        Assert.Contains("Direction[Direction[\"Down\"] = 2] = \"Down\";", output);
        Assert.Contains("Direction[Direction[\"Left\"] = -1] = \"Left\";", output);
    }

    [Fact]
    public void EmitsCommonJsModulePrologueWithoutEsmExportMarker()
    {
        var output = Emit("export interface I { value: number }\n", new JavaScriptEmitOptions("commonjs", "es2015"));

        Assert.Equal(
            "\"use strict\";\nObject.defineProperty(exports, \"__esModule\", { value: true });\n",
            output);
    }

    [Fact]
    public void SkipsAmbientModuleDeclarationsInJavaScript()
    {
        Assert.Equal("\"use strict\";\n", Emit("declare module \"foo\";\n"));
    }

    [Fact]
    public void FormatsSingleReturnFunctionExpressionsOnOneLine()
    {
        var output = Emit("export const ok = items.every(function (val) { return val.ok; });\n");

        Assert.Equal("export const ok = items.every(function (val) { return val.ok; });\n", output);
    }

    [Fact]
    public void PreservesTrailingLineCommentsOnStatements()
    {
        Assert.Equal(
            "\"use strict\";\nvar b = { foo: \"bar\" }; // expect error\n",
            Emit("var b = { foo: \"bar\" }; // expect error\n"));
    }

    [Fact]
    public void EmitsRuntimeNamespacesWithExportedMembers()
    {
        const string source =
            "namespace N {\n" +
            "    export const x: number = 1;\n" +
            "    export function f(): number { return x; }\n" +
            "    const y: number = 2;\n" +
            "}\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "var N;\n" +
            "(function (N) {\n" +
            "    N.x = 1;\n" +
            "    function f() {\n" +
            "        return N.x;\n" +
            "    }\n" +
            "    N.f = f;\n" +
            "    const y = 2;\n" +
            "})(N || (N = {}));\n",
            Emit(source));
    }

    [Fact]
    public void EmitsSpaceBetweenTagAndTemplateLiteral()
    {
        Assert.Equal(
            "\"use strict\";\nconst x = tag ``;\n",
            Emit("const x = tag``;\n"));
    }

    private static string Emit(string text, JavaScriptEmitOptions? options = null)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return options is null ? new JavaScriptEmitter().Emit(file) : new JavaScriptEmitter(options).Emit(file);
    }
}
