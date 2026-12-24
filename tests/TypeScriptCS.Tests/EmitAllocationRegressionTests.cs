using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class EmitAllocationRegressionTests
{
    [Fact]
    public void ObjectLiteralPropertyAssignmentPreservesColonComments()
    {
        var output = EmitJavaScript("export const value = { a: /* after colon */ 1, b: 2 };\n");

        Assert.Equal("export const value = { a: /* after colon */ 1, b: 2 };\n", output);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    [InlineData("\u2028")]
    public void ObjectLiteralLineBreakDetectionMatchesSourceLineBreaks(string lineBreak)
    {
        var source = $"export const value = {{{lineBreak}    a: 1, b: 2{lineBreak}}};\n";

        var output = EmitJavaScript(source);

        Assert.Equal("export const value = {\n    a: 1,\n    b: 2\n};\n", output);
    }

    [Fact]
    public void EmitOptionsDerivedPropertiesFollowRecordCopies()
    {
        var options = new JavaScriptEmitOptions("esnext", "es2022");
        Assert.True(options.IsTargetAtLeast(2022));
        Assert.True(options.EffectiveUseDefineForClassFields);
        Assert.False(options.IsCommonJs);
        Assert.False(options.IsTargetEsNext);

        var equivalent = new JavaScriptEmitOptions("esnext", "es2022");
        Assert.Equal(equivalent, options);
        Assert.Equal(equivalent.GetHashCode(), options.GetHashCode());

        var older = options with { Target = "es2017", UseDefineForClassFields = false };
        Assert.Equal(2017, older.TargetVersion);
        Assert.False(older.IsTargetAtLeast(2018));
        Assert.False(older.EffectiveUseDefineForClassFields);
        Assert.NotEqual(options, older);

        var latest = older with { Target = "esnext" };
        Assert.True(latest.IsTargetEsNext);
        Assert.Equal(int.MaxValue, latest.TargetVersion);

        var commonJs = latest with { ModuleKind = "commonjs" };
        Assert.True(commonJs.IsCommonJs);
        Assert.False(latest.IsCommonJs);
    }

    [Fact]
    public void DeclarationEmitterSelectsNonExportedMergedDependencies()
    {
        var source =
            "interface Hidden { item: Item }\n" +
            "interface Hidden { extra: string }\n" +
            "export interface Item { value: number }\n" +
            "export const value: Hidden = { item: { value: 1 }, extra: \"x\" };\n";

        var output = EmitDeclaration(source);

        Assert.Equal(
            "interface Hidden {\n" +
            "    item: Item;\n" +
            "}\n" +
            "interface Hidden {\n" +
            "    extra: string;\n" +
            "}\n" +
            "export interface Item {\n" +
            "    value: number;\n" +
            "}\n" +
            "export declare const value: Hidden;\n" +
            "export {};\n",
            output);
    }

    private static string EmitJavaScript(string source)
    {
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2022")).Emit(Parse(source, "input.ts"));
    }

    private static string EmitDeclaration(string source)
    {
        return new DeclarationEmitter().Emit(Parse(source, "input.ts"));
    }

    private static SourceFileSyntax Parse(string source, string fileName)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, fileName), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return file;
    }
}
