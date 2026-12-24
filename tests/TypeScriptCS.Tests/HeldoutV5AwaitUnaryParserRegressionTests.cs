using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5AwaitUnaryParserRegressionTests
{
    [Fact]
    public void ReportsExpressionExpectedForAwaitAfterPrefixUpdateOperators()
    {
        const string source = """
            async function bar1() {
                ++await 42; // Error
            }

            async function bar2() {
                --await 42; // Error
            }

            async function bar3() {
                var x = 42;
                await x++; // OK
            }

            async function bar4() {
                var x = 42;
                await x--; // OK
            }
            """;

        var (text, diagnostics, file) = Parse(source);

        Assert.Collection(
            diagnostics,
            diagnostic => AssertDiagnostic(text, diagnostic, 1109, 2, 7, "Expression expected.", 5),
            diagnostic => AssertDiagnostic(text, diagnostic, 1109, 6, 7, "Expression expected.", 5));
        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code == 2357);
        Assert.Equal(4, file.Statements.Count);
    }

    [Fact]
    public void ParsesAwaitOfPostfixUpdateExpressionsWithoutDiagnostics()
    {
        const string source = """
            async function bar3() {
                var x = 42;
                await x++;
            }

            async function bar4() {
                var x = 42;
                await x--;
            }
            """;

        var (_, diagnostics, file) = Parse(source);

        Assert.Empty(diagnostics);
        Assert.Collection(
            file.Statements,
            statement => AssertAwaitOfPostfixUpdate(statement, SyntaxKind.PlusPlusToken),
            statement => AssertAwaitOfPostfixUpdate(statement, SyntaxKind.MinusMinusToken));
    }

    [Fact]
    public void KeepsParenthesizedAwaitOperandForCheckerReferenceDiagnostic()
    {
        const string source = """
            async function run() {
                ++(await 42);
            }
            """;

        var diagnostics = CompileCheck(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2357, diagnostic.Code);
        Assert.Equal("The operand of an increment or decrement operator must be a variable or a property access.", diagnostic.Message);
    }

    private static void AssertAwaitOfPostfixUpdate(StatementSyntax statement, SyntaxKind operatorToken)
    {
        var body = Assert.IsType<FunctionDeclarationSyntax>(statement).Body!;
        Assert.Equal(2, body.Statements.Count);
        Assert.IsType<VariableStatementSyntax>(body.Statements[0]);
        var expressionStatement = Assert.IsType<ExpressionStatementSyntax>(body.Statements[1]);
        var awaitExpression = Assert.IsType<PrefixUnaryExpressionSyntax>(expressionStatement.Expression);
        Assert.Equal(SyntaxKind.AwaitKeyword, awaitExpression.OperatorToken);
        var postfix = Assert.IsType<PostfixUnaryExpressionSyntax>(awaitExpression.Operand);
        Assert.Equal(operatorToken, postfix.OperatorToken);
        Assert.Equal("x", Assert.IsType<IdentifierExpressionSyntax>(postfix.Operand).Value);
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

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["module"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-await-unary", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false).Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

