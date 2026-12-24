using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5ParserRecoveryRegressionTests
{
    [Fact]
    public void ReportsDeclarationOrStatementExpectedForPrivateInNamespaceBlock()
    {
        const string source = """
            namespace M {
                var x=10;  // variable local to this module body
                var y=x;  // property visible only in module
                export var z=y;  // property visible to any code
            }

            namespace M2 {
                var x = 10;  // variable local to this module body
                private y = x;  // can't use private in modules
                export var z = y;  // property visible to any code
            }
            """;

        var (text, diagnostics, file) = Parse(source);

        AssertDiagnostic(text, Assert.Single(diagnostics), 1128, 9, 5, "Declaration or statement expected.", 7);
        var m2 = Assert.IsType<ModuleDeclarationSyntax>(file.Statements[1]);
        var block = Assert.IsType<ModuleBlockSyntax>(m2.ModuleBlock);
        Assert.Collection(
            block.Statements,
            static statement => Assert.IsType<VariableStatementSyntax>(statement),
            static statement => Assert.IsType<ExpressionStatementSyntax>(statement),
            static statement => Assert.IsType<VariableStatementSyntax>(statement));
        var assignment = Assert.IsType<AssignmentExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(block.Statements[1]).Expression);
        Assert.Equal(SyntaxKind.EqualsToken, assignment.OperatorToken);
        Assert.Equal("y", Assert.IsType<IdentifierExpressionSyntax>(assignment.Left).Value);
        Assert.Equal("x", Assert.IsType<IdentifierExpressionSyntax>(assignment.Right).Value);
    }

    [Fact]
    public void ReportsDeclarationOrStatementExpectedForStrayTopLevelCloseParens()
    {
        const string source = """
            function foo() {
            }

            function foo() {
            }

            )
            )
            """;

        var (text, diagnostics, file) = Parse(source);

        Assert.Collection(
            diagnostics,
            diagnostic => AssertDiagnostic(text, diagnostic, 1128, 7, 1, "Declaration or statement expected.", 1),
            diagnostic => AssertDiagnostic(text, diagnostic, 1128, 8, 1, "Declaration or statement expected.", 1));
        Assert.Equal(2, file.Statements.Count);
        Assert.All(file.Statements, static statement => Assert.IsType<FunctionDeclarationSyntax>(statement));
    }

    private static (SourceText Source, IReadOnlyList<Diagnostic> Diagnostics, SourceFileSyntax File) Parse(string text)
    {
        var source = SourceText.FromString(text, "index.ts");
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(source, diagnostics);
        diagnostics.SortAndDeduplicate();
        return (source, diagnostics.Diagnostics, file);
    }

    private static void AssertDiagnostic(
        SourceText source,
        Diagnostic diagnostic,
        int code,
        int line,
        int column,
        string message,
        int length)
    {
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(length, diagnostic.Span.Length);
        var position = source.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal(line, position.Line + 1);
        Assert.Equal(column, position.Character + 1);
    }
}
