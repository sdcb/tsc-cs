using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class JsxThisNamespaceRegressionTests
{
    [Fact]
    public void ThisKeywordIsValidAsJsxNamespacePrefix()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("const a = <this:foo />;", "file.tsx"),
            diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var statement = Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements));
        var initializer = Assert.IsType<JsxSelfClosingElementSyntax>(
            Assert.Single(statement.DeclarationList.Declarations).Initializer);
        var name = Assert.IsType<JsxNamespacedNameSyntax>(initializer.TagName);
        Assert.Equal("this", name.Namespace.Value);
        Assert.Equal("foo", name.Name.Value);
    }

    [Fact]
    public void PlainThisJsxTagStillParsesAsThisExpression()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("const a = <this />;", "file.tsx"),
            diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var statement = Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements));
        var initializer = Assert.IsType<JsxSelfClosingElementSyntax>(
            Assert.Single(statement.DeclarationList.Declarations).Initializer);
        Assert.IsType<ThisExpressionSyntax>(initializer.TagName);
    }
}
