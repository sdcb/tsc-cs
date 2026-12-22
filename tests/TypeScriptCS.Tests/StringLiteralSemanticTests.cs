using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class StringLiteralSemanticTests
{
    [Fact]
    public void EquivalentEscapedLiteralsHaveTheSameCanonicalType()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("const first: \"a\\n\" = \"a\\u000A\";\n"),
            diagnostics);

        var model = new Checker(file, diagnostics).Check();

        Assert.Empty(model.Diagnostics.Diagnostics);
        var declaration = Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements));
        var type = declaration.DeclarationList.Declarations[0].Type;
        Assert.Equal("\"a\\n\"", ((LiteralType)new TypeResolver(
            file.Source,
            model.Diagnostics,
            model.Types,
            model.Values).ResolveType(type!)).DisplayName);
    }

    [Fact]
    public void EscapedAndDifferentStringValuesRemainDistinct()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("const value: \"a\\n\" = \"b\\n\";\n"),
            diagnostics);

        new Checker(file, diagnostics).Check();

        var diagnostic = Assert.Single(diagnostics.Diagnostics);
        Assert.Contains("Type '\"b\\n\"'", diagnostic.Message);
    }
}
