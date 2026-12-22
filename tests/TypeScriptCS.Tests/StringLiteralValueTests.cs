using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class StringLiteralValueTests
{
    [Fact]
    public void ExposesCookedValueWithoutChangingRawText()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("const value = \"a\\n\\u4e16\\uD83D\\uDE00\";\n"),
            diagnostics);
        var statement = Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements));
        var literal = Assert.IsType<LiteralExpressionSyntax>(statement.DeclarationList.Declarations[0].Initializer);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal("\"a\\n\\u4e16\\uD83D\\uDE00\"", literal.Text);
        Assert.Equal("a\n世😀", literal.CookedValue);
        Assert.Same(literal.CookedValue, literal.CookedValue);
    }

    [Fact]
    public void CooksLoneSurrogateEscapesWithoutReplacement()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString("const value = \"\\uD800\";\n"), diagnostics);
        var statement = Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements));
        var literal = Assert.IsType<LiteralExpressionSyntax>(statement.DeclarationList.Declarations[0].Initializer);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(1, literal.CookedValue.Length);
        Assert.Equal('\uD800', literal.CookedValue[0]);
    }

    [Fact]
    public void CooksTemplateLineEndingsAndEscapes()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString("const value = `a\r\nb\\n`;\n"), diagnostics);
        var statement = Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements));
        var literal = Assert.IsType<LiteralExpressionSyntax>(statement.DeclarationList.Declarations[0].Initializer);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal("a\nb\n", literal.CookedValue);
        Assert.Contains("\r\n", literal.Text, StringComparison.Ordinal);
    }
}
