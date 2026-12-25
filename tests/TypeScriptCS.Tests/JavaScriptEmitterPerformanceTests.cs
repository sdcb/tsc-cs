using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class JavaScriptEmitterPerformanceTests
{
    [Fact]
    public void PlainEsmIdentifierAndLiteralFastPathPreservesUtf8Output()
    {
        const string source =
            "export const value: Item = { name: '\u65E5\u672C\u8A9E\uD83D\uDE00', count: 12, values: [1, 2, 3] };\n";

        Assert.Equal(
            "export const value = { name: '\u65E5\u672C\u8A9E\uD83D\uDE00', count: 12, values: [1, 2, 3] };\n",
            EmitJavaScript(source));
    }

    [Fact]
    public void PlainEmitFastPathMatchesMappedEmitPrefix()
    {
        const string source =
            "export const value: Item = { name: 'caf\u00E9', count: 1, values: [1, 2, 3] };\n";
        var file = Parse(source, "input.ts");
        var options = new JavaScriptEmitOptions("esnext", "es2022");
        var plain = new JavaScriptEmitter(options).Emit(file);
        var mapped = new JavaScriptEmitter(options).EmitWithSourceMap(file, "input.js", "input.ts");

        Assert.StartsWith(plain, mapped.JavaScript, StringComparison.Ordinal);
        Assert.Contains("//# sourceMappingURL=input.js.map", mapped.JavaScript, StringComparison.Ordinal);
        Assert.NotEmpty(mapped.SourceMap);
    }

    [Fact]
    public void CommentsBypassPlainExpressionFastPathWithoutChangingLayout()
    {
        const string source =
            "export const value: number /* before */ = /* after */ 1;\n" +
            "export const pure = /*#__PURE__*/ makeValue();\n";

        Assert.Equal(
            "export const value /* before */ = /* after */ 1;\n" +
            "export const pure = /*#__PURE__*/ makeValue();\n",
            EmitJavaScript(source));
    }

    [Fact]
    public void CodeWriterDirectUtf8DecodePreservesContentAndTracksGrowth()
    {
        var writer = new CodeWriter();
        writer.EnsureCapacity(8);
        writer.Indent();
        var unicode = Encoding.UTF8.GetBytes(new string('\u00E9', 300) + "\nnext");

        writer.WriteUtf8(unicode);
        writer.WriteUtf8(new string('a', 80).Select(static _ => (byte)' ').ToArray());
        writer.WriteUtf8("tail"u8);

        Assert.Equal(
            "    " + new string('\u00E9', 300) + "\nnext" + new string(' ', 80) + "tail",
            writer.ToString());
        Assert.Equal(1, writer.CurrentLine);
        Assert.Equal(88, writer.NextWriteColumn);
    }

    [Fact]
    public void SourceMapEmitFastPathPreservesUnicodeColumnsAndMappings()
    {
        var file = Parse("export const text: string = '\u65E5\u672C\u8A9E\uD83D\uDE00';\nexport const next = 1;\n", "unicode.ts");
        var result = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2022"))
            .EmitWithSourceMap(file, "unicode.js", "unicode.ts");

        Assert.Equal(
            "export const text = '\u65E5\u672C\u8A9E\uD83D\uDE00';\nexport const next = 1;\n//# sourceMappingURL=unicode.js.map",
            result.JavaScript);
        Assert.Contains("\"version\":3", result.SourceMap, StringComparison.Ordinal);
    }

    private static string EmitJavaScript(string source)
    {
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2022"))
            .Emit(Parse(source, "input.ts"));
    }

    private static SourceFileSyntax Parse(string source, string fileName)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, fileName), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return file;
    }
}
