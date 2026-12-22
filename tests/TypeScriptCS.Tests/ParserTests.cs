using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserTests
{
    [Fact]
    public void ParsesInterfaceConstAndFunctionWithoutDiagnostics()
    {
        var source = SourceText.FromString(
            """
            export interface Item {
                name: string;
                count: number;
                values: readonly number[];
            }
            export const value: Item = { name: "hello", count: 1, values: [1, 2, 3] };
            export function add(a: number, b: number): number {
                return a + b;
            }
            """);
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(source, diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.True(file.IsExternalModule);
        Assert.True(file.HasAnyExport);
        Assert.Collection(
            file.Statements,
            static statement => Assert.IsType<InterfaceDeclarationSyntax>(statement),
            static statement => Assert.IsType<VariableStatementSyntax>(statement),
            static statement => Assert.IsType<FunctionDeclarationSyntax>(statement));
    }

    [Fact]
    public void ParsesRecursiveConditionalAndMappedTypes()
    {
        const string text =
            "export type Flatten<T> = T extends readonly (infer U)[] ? Flatten<U> : T;\n" +
            "export type Values<T> = { [K in keyof T]: { key: K; value: Flatten<T[K]> } }[keyof T];\n" +
            "export type Model = Values<{ a: number[]; b: string[][]; c: { x: boolean } }>;";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(3, file.Statements.Count);
        var first = Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[0]);
        Assert.IsType<ConditionalTypeSyntax>(first.Type);
        var second = Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[1]);
        Assert.IsType<IndexedAccessTypeSyntax>(second.Type);
    }

    [Fact]
    public void HonorsArithmeticAndAssignmentPrecedence()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString("let x: number = 1 + 2 * 3; x += 4;\n"), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var declaration = Assert.IsType<VariableStatementSyntax>(file.Statements[0]);
        var initializer = Assert.IsType<BinaryExpressionSyntax>(declaration.DeclarationList.Declarations[0].Initializer);
        Assert.Equal(SyntaxKind.PlusToken, initializer.OperatorToken);
        Assert.IsType<BinaryExpressionSyntax>(initializer.Right);
        var assignment = Assert.IsType<ExpressionStatementSyntax>(file.Statements[1]);
        Assert.IsType<AssignmentExpressionSyntax>(assignment.Expression);
    }

    [Fact]
    public void DistinguishesParenthesizedExpressionsFromArrowFunctionsWithoutSpeculativeDiagnostics()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("const value = (1 + 2) * 3;\nconst map = (x: number): number => x + 1;\n"),
            diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var first = Assert.IsType<VariableStatementSyntax>(file.Statements[0]);
        Assert.IsType<BinaryExpressionSyntax>(first.DeclarationList.Declarations[0].Initializer);
        var second = Assert.IsType<VariableStatementSyntax>(file.Statements[1]);
        Assert.IsType<ArrowFunctionSyntax>(second.DeclarationList.Declarations[0].Initializer);
    }
}
