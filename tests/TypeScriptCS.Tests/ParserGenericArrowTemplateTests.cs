using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserGenericArrowTemplateTests
{
    [Fact]
    public void ParsesGenericArrowsWithTemplateLiteralReturnTypes()
    {
        const string source = """
            declare type GuardP<A, B> = any;
            const single = <input, const start extends string>(start: start): GuardP<input, `${start}`> => start;
            const composite = <input, start extends string>(start: start): GuardP<input, `${start}${string}`> => start;
            const direct = <T extends string>(value: T): `prefix-${T}` => `prefix-${value}`;
            """;

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(4, file.Statements.Count);
        for (var i = 1; i <= 3; i++)
        {
            var declaration = Assert.IsType<VariableStatementSyntax>(file.Statements[i]).DeclarationList.Declarations[0];
            var arrow = Assert.IsType<ArrowFunctionSyntax>(declaration.Initializer);
            Assert.NotEmpty(arrow.TypeParameters);
            Assert.NotNull(arrow.ReturnType);
            Assert.IsAssignableFrom<ExpressionSyntax>(arrow.Body);
        }
    }

    [Fact]
    public void DoesNotMistakeTemplateTypeAssertionForGenericArrow()
    {
        const string source = """
            declare type GuardP<A, B> = any;
            declare const value: string;
            const assertion = <GuardP<string, `${string}`>>value;
            const typeAssertion = <GuardP<string, `${string}`>>(value);
            """;

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        foreach (var statement in file.Statements.Skip(2))
        {
            var declaration = Assert.IsType<VariableStatementSyntax>(statement).DeclarationList.Declarations[0];
            var assertion = Assert.IsType<TypeAssertionExpressionSyntax>(declaration.Initializer);
            Assert.IsType<TypeReferenceSyntax>(assertion.Type);
        }
    }

    [Fact]
    public void ParsesGenericArrowWithParenthesizedFunctionReturnType()
    {
        const string source = """
            type DestructuredFunction = ({ value }: { value: string }) => number;
            const factory = <A>(value: A): ((input: Array<A>) => Array<A>) => input => input;
            const literal = <A>(value: A): ((input: A) => A) => input => value;
            """;

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(3, file.Statements.Count);
        Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[0]);
        foreach (var statement in file.Statements.Skip(1))
        {
            var declaration = Assert.IsType<VariableStatementSyntax>(statement).DeclarationList.Declarations[0];
            var arrow = Assert.IsType<ArrowFunctionSyntax>(declaration.Initializer);
            var parenthesized = Assert.IsType<ParenthesizedTypeSyntax>(arrow.ReturnType);
            Assert.IsType<FunctionTypeSyntax>(parenthesized.Type);
        }
    }
}
