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

    [Fact]
    public void ParsesGenericArrowDefaultInitializersWithTemplateSubstitutions()
    {
        const string source = """
            const instanceOfType = <T extends typeof Date>(
              cls: T,
              params: { message?: string } = {
                message: `Input not instance of ${cls.name}`,
              }
            ) => cls;
            """;

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var declaration = Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements)).DeclarationList.Declarations[0];
        var arrow = Assert.IsType<ArrowFunctionSyntax>(declaration.Initializer);
        Assert.Single(arrow.TypeParameters);
        Assert.Equal(2, arrow.Parameters.Count);
        var defaultObject = Assert.IsType<ObjectLiteralExpressionSyntax>(arrow.Parameters[1].Initializer);
        var property = Assert.IsType<PropertyAssignmentSyntax>(Assert.Single(defaultObject.Properties));
        var template = Assert.IsType<TemplateExpressionSyntax>(property.Initializer);
        Assert.Single(template.Spans);
    }

    [Fact]
    public void ParsesAsyncFunctionExpressionsAndNewTargetMetaProperty()
    {
        const string source = """
            declare function ok<T>(value: T): T;
            export function inspect(this: any) {
              return new.target;
            }
            const fn = ok(async function (this: any, ...args: any[]) { return args; });
            """;

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(3, file.Statements.Count);
        var inspect = Assert.IsType<FunctionDeclarationSyntax>(file.Statements[1]);
        var returned = Assert.IsType<ReturnStatementSyntax>(Assert.Single(inspect.Body!.Statements));
        Assert.Equal("new.target", Assert.IsType<MetaPropertySyntax>(returned.Expression).Text);

        var declaration = Assert.IsType<VariableStatementSyntax>(file.Statements[2]).DeclarationList.Declarations[0];
        var call = Assert.IsType<CallExpressionSyntax>(declaration.Initializer);
        var expression = Assert.IsType<FunctionExpressionSyntax>(Assert.Single(call.Arguments));
        Assert.Equal(SyntaxModifiers.Async, expression.Declaration.Modifiers);
        Assert.Equal(2, expression.Declaration.Parameters.Count);
        Assert.Equal("this", expression.Declaration.Parameters[0].Name.Value);
        Assert.True(expression.Declaration.Parameters[1].IsRest);
    }
}
