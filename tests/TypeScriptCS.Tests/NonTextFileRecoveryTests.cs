using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class NonTextFileRecoveryTests
{
    public static TheoryData<byte[]> NonTextBytes => new()
    {
        new byte[] { 0xFF },
        new byte[] { 0xE2, 0x80 },
        new byte[] { 0xC0, 0xAF },
        new byte[] { 0x80 },
        new byte[] { 0xED, 0xA0, 0x80 },
        new byte[] { 0xEF, 0xBF, 0xBD },
    };

    [Theory]
    [MemberData(nameof(NonTextBytes))]
    public void ReportsFileAppearsBinaryAndRecoversAtMarker(byte[] marker)
    {
        var source = SourceText.FromUtf8(Bytes("const x = ", marker, ";\n"), "index.ts");
        var diagnostics = new DiagnosticBag();

        _ = Parser.ParseSourceFile(source, diagnostics);

        Assert.Collection(
            diagnostics.Diagnostics,
            diagnostic =>
            {
                Assert.Equal(1490, diagnostic.Code);
                Assert.Equal("File appears to be binary.", diagnostic.Message);
                Assert.Equal(new TextSpan(0, 0), diagnostic.Span);
            },
            diagnostic =>
            {
                Assert.Equal(1109, diagnostic.Code);
                Assert.Equal("Expression expected.", diagnostic.Message);
                Assert.Equal(10, diagnostic.Span.Start);
            });
    }

    [Fact]
    public void ReportsExpectedCommaAfterIdentifierBeforeNonTextMarker()
    {
        var source = SourceText.FromUtf8(
            Bytes("const ab", [0xFF], "cd = 1;\n"),
            "index.ts");
        var diagnostics = new DiagnosticBag();

        _ = Parser.ParseSourceFile(source, diagnostics);

        Assert.Collection(
            diagnostics.Diagnostics,
            diagnostic =>
            {
                Assert.Equal(1490, diagnostic.Code);
                Assert.Equal(new TextSpan(0, 0), diagnostic.Span);
            },
            diagnostic =>
            {
                Assert.Equal(1005, diagnostic.Code);
                Assert.Equal("',' expected.", diagnostic.Message);
                Assert.Equal(8, diagnostic.Span.Start);
            });
    }

    [Fact]
    public void NulByteStillReportsInvalidCharacter()
    {
        var source = SourceText.FromUtf8(
            Bytes("const x = ", [0x00], ";\n"),
            "index.ts");
        var diagnostics = new DiagnosticBag();

        _ = Parser.ParseSourceFile(source, diagnostics);

        var diagnostic = Assert.Single(diagnostics.Diagnostics);
        Assert.Equal(1127, diagnostic.Code);
        Assert.Equal("Invalid character.", diagnostic.Message);
        Assert.Equal(10, diagnostic.Span.Start);
    }

    [Theory]
    [InlineData("// a", "b\nconst x = 1;\n")]
    [InlineData("/* a", "b */ const x = 1;\n")]
    [InlineData("const s = `a", "b`;\n")]
    [InlineData("const r = /a", "b/;\n")]
    public void InvalidUtf8InsideCommentsTemplatesAndRegexesIsNotBinary(string prefix, string suffix)
    {
        var source = SourceText.FromUtf8(
            [.. Encoding.UTF8.GetBytes(prefix), 0xFF, .. Encoding.UTF8.GetBytes(suffix)],
            "index.ts");
        var diagnostics = new DiagnosticBag();

        _ = Parser.ParseSourceFile(source, diagnostics);

        Assert.DoesNotContain(diagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1490);
    }

    private static byte[] Bytes(string prefix, byte[] middle, string suffix) =>
        [.. Encoding.UTF8.GetBytes(prefix), .. middle, .. Encoding.UTF8.GetBytes(suffix)];
}
