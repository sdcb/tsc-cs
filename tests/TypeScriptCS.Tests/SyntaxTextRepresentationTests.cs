using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SyntaxTextRepresentationTests
{
    [Fact]
    public void KeepsUtf8ByteSpansAndReportsUtf16LineColumns()
    {
        const string text = "const café = \"😀\";\nconst x = 1;";
        var source = SourceText.FromString(text);
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(source, diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var first = Assert.IsType<VariableStatementSyntax>(file.Statements[0]).DeclarationList.Declarations[0];
        Assert.Equal(5, first.Name.Span.Length);
        Assert.Equal("café", first.Name.Value);
        Assert.Equal(4, first.Name.Value.Length);

        var literal = Assert.IsType<LiteralExpressionSyntax>(first.Initializer);
        Assert.Equal(6, literal.Span.Length);
        Assert.Equal("\"😀\"", literal.Value);
        Assert.Equal(4, literal.Value.Length);

        var literalStart = source.GetLinePosition(literal.Span.Start);
        Assert.Equal(new LinePosition(0, 13), literalStart);
        var literalEnd = source.GetLinePosition(literal.Span.End);
        Assert.Equal(new LinePosition(0, 17), literalEnd);

        var second = Assert.IsType<VariableStatementSyntax>(file.Statements[1]).DeclarationList.Declarations[0];
        Assert.Equal(new LinePosition(1, 6), source.GetLinePosition(second.Name.Span.Start));
    }

    [Fact]
    public void HandlesUnicodeWhitespaceAstralIdentifiersAndDecodedRegexValues()
    {
        var whitespaceDiagnostics = new DiagnosticBag();
        var whitespaceFile = Parser.ParseSourceFile(SourceText.FromString("const\u00A0x\u2003=\u30001;"), whitespaceDiagnostics);
        Assert.Empty(whitespaceDiagnostics.Diagnostics);
        var declaration = Assert.IsType<VariableStatementSyntax>(Assert.Single(whitespaceFile.Statements)).DeclarationList.Declarations[0];
        Assert.Equal("x", declaration.Name.Value);
        Assert.Equal("1", declaration.Initializer!.Text);

        var lineSeparatorDiagnostics = new DiagnosticBag();
        var lineSeparatorFile = Parser.ParseSourceFile(
            SourceText.FromString("const a = 1; // comment\u2028const b = 2;"),
            lineSeparatorDiagnostics);
        Assert.Empty(lineSeparatorDiagnostics.Diagnostics);
        Assert.Equal(2, lineSeparatorFile.Statements.Count);
        Assert.Equal("b", Assert.IsType<VariableStatementSyntax>(lineSeparatorFile.Statements[1]).DeclarationList.Declarations[0].Name.Value);

        var astralDiagnostics = new DiagnosticBag();
        var astralFile = Parser.ParseSourceFile(SourceText.FromString("const 𝒜 = /😀+/u;"), astralDiagnostics);
        Assert.Empty(astralDiagnostics.Diagnostics);
        var astralDeclaration = Assert.IsType<VariableStatementSyntax>(Assert.Single(astralFile.Statements)).DeclarationList.Declarations[0];
        Assert.Equal("𝒜", astralDeclaration.Name.Value);
        Assert.Equal(2, astralDeclaration.Name.Value.Length);
        Assert.Equal(4, astralDeclaration.Name.Span.Length);
        var regex = Assert.IsType<RegularExpressionLiteralSyntax>(astralDeclaration.Initializer);
        Assert.Equal("😀+", regex.Pattern);
        Assert.Equal(3, regex.Pattern.Length);
        Assert.Equal("u", regex.Flags);
    }

    [Fact]
    public void ConsumesInvalidUnicodeAsOneTokenWithoutStallingRecovery()
    {
        var diagnostics = new DiagnosticBag();
        var scanner = new Scanner(SourceText.FromString("😀"), diagnostics);

        scanner.NextToken();

        Assert.Equal(SyntaxKind.Unknown, scanner.Token.Kind);
        Assert.Equal(4, scanner.Token.Span.Length);
        Assert.Equal(4, scanner.Position);
        Assert.Single(diagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1127);

        var recoveryDiagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString("const a = 1;\n😀\nconst b = 2;"), recoveryDiagnostics);
        Assert.Contains(recoveryDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1127);
        Assert.Equal(3, file.Statements.Count);
        var recovered = Assert.IsType<VariableStatementSyntax>(file.Statements[2]).DeclarationList.Declarations[0];
        Assert.Equal("b", recovered.Name.Value);
        Assert.Equal("2", recovered.Initializer!.Text);
    }
}
