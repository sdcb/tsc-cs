using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6ParserGrammarRegressionTests
{
    [Fact]
    public void ReportsModifierOnExportAssignment()
    {
        var diagnostics = CompileCheck("""
            var x;
            export declare export = x;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 1, 1120), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("An export assignment cannot have modifiers.", diagnostic.Message);
    }

    [Fact]
    public void ReportsDuplicateExtendsClauseAndAcceptsSingleClause()
    {
        var diagnostics = CompileCheck("""
            class C {}
            class D extends C extends C {}
            class E extends C implements C {}
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 19, 1172), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("'extends' clause already seen.", diagnostic.Message);
    }

    [Fact]
    public void ReportsExpressionExpectedForIncompleteTaggedTemplateSubstitution()
    {
        var diagnostics = CompileCheck("""
            function f(x: TemplateStringsArray, y: string, z: string) {
            }

            // Incomplete call, not enough parameters.
            f `123qdawdrqw${ 1 }${
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((5, 23, 1109), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Expression expected.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2020", strict: null, noErrorTruncation: true, sortByFile: false);
}
