using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class TextLineStartHotPathTests
{
    [Fact]
    public void LineStartsHandlesAllEcmaScriptLineTerminatorsAndInterruptedE2Bytes()
    {
        byte[] bytes =
        [
            (byte)'a', (byte)'\r', (byte)'\n',
            (byte)'b', (byte)'\r',
            (byte)'c', (byte)'\n',
            (byte)'d', 0xE2, 0x80, 0xA8,
            (byte)'e', 0xE2, 0x80, 0xA9,
            (byte)'f', 0xE2, 0x80,
            (byte)'g', 0xE2, 0x80, (byte)'\n',
            (byte)'h', 0xE2, (byte)'X', 0xE2, 0x80, 0xA8,
            (byte)'i',
        ];
        var source = SourceText.FromUtf8(bytes);

        Assert.Equal(8, source.LineCount);
        Assert.Equal(new[] { 0, 3, 5, 7, 11, 15, 22, 28 }, Enumerable.Range(0, source.LineCount).Select(source.GetLineStart));
        Assert.Equal(new LinePosition(6, 2), source.GetLinePosition(24));
        Assert.Equal(new LinePosition(7, 1), source.GetLinePosition(bytes.Length));
    }

    [Fact]
    public void TruncatedE2SuffixDoesNotAddALine()
    {
        Assert.Equal(1, SourceText.FromUtf8([(byte)'a', 0xE2]).LineCount);
        Assert.Equal(1, SourceText.FromUtf8([(byte)'a', 0xE2, 0x80]).LineCount);
        Assert.Equal(1, SourceText.FromUtf8([(byte)'a', 0xE2, 0x80, 0xA7]).LineCount);
    }

    [Fact]
    public void TypeMembersWithImmediateDelimitersRemainMembers()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("interface Shape { a: string; b(): void; c, d}", "index.ts"),
            diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var declaration = Assert.IsType<InterfaceDeclarationSyntax>(Assert.Single(file.Statements));
        Assert.Equal(4, declaration.Members.Count);
    }

    [Fact]
    public void ExportKeywordFastPathFallsBackForCommentsAndIdentifierSuffixes()
    {
        var commentedDiagnostics = new DiagnosticBag();
        var commented = Parser.ParseSourceFile(
            SourceText.FromString("export /* comment */ const value = 1;", "index.ts"),
            commentedDiagnostics);

        Assert.Empty(commentedDiagnostics.Diagnostics);
        var declaration = Assert.IsType<VariableStatementSyntax>(Assert.Single(commented.Statements));
        Assert.Equal(SyntaxModifiers.Export, declaration.Modifiers);

        var invalidDiagnostics = new DiagnosticBag();
        var invalid = Parser.ParseSourceFile(
            SourceText.FromString("export constance = 1;", "index.ts"),
            invalidDiagnostics);

        Assert.NotEmpty(invalidDiagnostics.Diagnostics);
        Assert.IsNotType<VariableStatementSyntax>(Assert.Single(invalid.Statements));
    }
}
