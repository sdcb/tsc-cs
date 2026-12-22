using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ScannerTests
{
    [Fact]
    public void ScansUnicodeIdentifiersLiteralsAndOperators()
    {
        var source = SourceText.FromString("const café: number = 42; // 世界 😀\nvalue ??= -1");
        var tokens = Scan(source);

        Assert.Equal(
            [
                SyntaxKind.ConstKeyword,
                SyntaxKind.Identifier,
                SyntaxKind.ColonToken,
                SyntaxKind.NumberKeyword,
                SyntaxKind.EqualsToken,
                SyntaxKind.NumericLiteral,
                SyntaxKind.SemicolonToken,
                SyntaxKind.Identifier,
                SyntaxKind.QuestionQuestionEqualsToken,
                SyntaxKind.MinusToken,
                SyntaxKind.NumericLiteral,
                SyntaxKind.EndOfFileToken,
            ],
            tokens.Select(static token => token.Kind));
        Assert.Equal("café", source.ToString(tokens[1].Span));
    }

    [Fact]
    public void ReportsUnterminatedStringWithoutConsumingFollowingLine()
    {
        var source = SourceText.FromString("const x = \"bad\nconst y = 1;");
        var diagnostics = new DiagnosticBag();
        var parser = Parser.ParseSourceFile(source, diagnostics);

        Assert.Contains(diagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1002);
        Assert.Equal(2, parser.Statements.Count);
    }

    private static List<Token> Scan(SourceText source)
    {
        var diagnostics = new DiagnosticBag();
        var scanner = new Scanner(source, diagnostics);
        var tokens = new List<Token>();
        do
        {
            scanner.NextToken();
            tokens.Add(scanner.Token);
        }
        while (scanner.Token.Kind != SyntaxKind.EndOfFileToken);

        return tokens;
    }
}
