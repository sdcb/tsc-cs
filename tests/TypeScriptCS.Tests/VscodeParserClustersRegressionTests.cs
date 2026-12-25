using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class VscodeParserClustersRegressionTests
{
    [Fact]
    public void ComputedPropertyNamesAfterNewlineStaySeparateMembers()
    {
        const string source = """
            declare class FormData {
              entries: () => IterableIterator<[string, string]>
              [Symbol.iterator]: () => IterableIterator<[string, string]>
              readonly [Symbol.toStringTag]: string
            }

            interface Target {
              [ReactiveFlags.SKIP]?: boolean
              [ReactiveFlags.IS_REACTIVE]?: boolean
            }
            """;

        var (file, diagnostics) = Parse(source);

        Assert.Empty(diagnostics);
        var formData = Assert.IsType<ClassDeclarationSyntax>(file.Statements[0]);
        Assert.Equal(3, formData.Members.Count);

        var entries = Assert.IsType<PropertyDeclarationSyntax>(formData.Members[0]);
        var entriesType = Assert.IsType<FunctionTypeSyntax>(entries.Type);
        Assert.IsType<TypeReferenceSyntax>(entriesType.ReturnType);

        var iterator = Assert.IsType<PropertyDeclarationSyntax>(formData.Members[1]);
        var iteratorName = Assert.IsType<ComputedPropertyNameSyntax>(iterator.Name);
        Assert.Equal("Symbol.iterator", iteratorName.Expression.Text);
        var iteratorType = Assert.IsType<FunctionTypeSyntax>(iterator.Type);
        var iteratorReturn = Assert.IsType<TypeReferenceSyntax>(iteratorType.ReturnType);
        Assert.IsType<TupleTypeSyntax>(Assert.Single(iteratorReturn.TypeArguments));

        var toStringTag = Assert.IsType<PropertyDeclarationSyntax>(formData.Members[2]);
        Assert.NotEqual(0, (int)(toStringTag.Modifiers & SyntaxModifiers.Readonly));
        Assert.IsType<ComputedPropertyNameSyntax>(toStringTag.Name);
        Assert.IsType<KeywordTypeSyntax>(toStringTag.Type);

        var target = Assert.IsType<InterfaceDeclarationSyntax>(file.Statements[1]);
        Assert.Equal(2, target.Members.Count);
        foreach (var member in target.Members)
        {
            var property = Assert.IsType<PropertySignatureSyntax>(member);
            Assert.True(property.IsOptional);
            Assert.IsType<ComputedPropertyNameSyntax>(property.Name);
            Assert.IsType<KeywordTypeSyntax>(property.Type);
        }
    }

    [Fact]
    public void ParsesInstantiationExpressionsInValuePositionsAndKeepsComparisonAmbiguity()
    {
        const string source = """
            declare const createInstance: <T>(ctor: new (...args: any[]) => T, ...args: any[]) => T;
            declare class PostEditWidget<T> {
              constructor(value: T);
            }

            const widget = createInstance(PostEditWidget<string>, "value");
            const ctor = PostEditWidget<string>;
            const tuple = [First<A>, Second<B>];
            const chosen = condition ? First<A> : Second<B>;
            const direct = foo<Bar>(1);
            const comparison = a < b > c;
            const additive = a < b > +c;
            """;

        var (file, diagnostics) = Parse(source);

        Assert.Empty(diagnostics);
        var widget = InitializerOf(file, 2);
        var widgetCall = Assert.IsType<CallExpressionSyntax>(widget);
        Assert.Equal(2, widgetCall.Arguments.Count);
        var ctorArgument = Assert.IsType<InstantiationExpressionSyntax>(widgetCall.Arguments[0]);
        Assert.Equal("PostEditWidget", Assert.IsType<IdentifierExpressionSyntax>(ctorArgument.Expression).Value);
        var typeArgument = Assert.IsType<KeywordTypeSyntax>(Assert.Single(ctorArgument.TypeArguments));
        Assert.Equal(SyntaxKind.StringKeyword, typeArgument.Keyword);
        Assert.IsType<LiteralExpressionSyntax>(widgetCall.Arguments[1]);

        var ctor = Assert.IsType<InstantiationExpressionSyntax>(InitializerOf(file, 3));
        Assert.Single(ctor.TypeArguments);

        var tuple = Assert.IsType<ArrayLiteralExpressionSyntax>(InitializerOf(file, 4));
        Assert.Collection(
            tuple.Elements,
            element => Assert.IsType<InstantiationExpressionSyntax>(element),
            element => Assert.IsType<InstantiationExpressionSyntax>(element));

        var conditional = Assert.IsType<ConditionalExpressionSyntax>(InitializerOf(file, 5));
        Assert.IsType<InstantiationExpressionSyntax>(conditional.WhenTrue);
        Assert.IsType<InstantiationExpressionSyntax>(conditional.WhenFalse);

        var directCall = Assert.IsType<CallExpressionSyntax>(InitializerOf(file, 6));
        Assert.Single(directCall.TypeArguments);
        Assert.Single(directCall.Arguments);

        var comparison = Assert.IsType<BinaryExpressionSyntax>(InitializerOf(file, 7));
        Assert.Equal(SyntaxKind.GreaterThanToken, comparison.OperatorToken);
        var additive = Assert.IsType<BinaryExpressionSyntax>(InitializerOf(file, 8));
        Assert.Equal(SyntaxKind.GreaterThanToken, additive.OperatorToken);
        Assert.IsType<PrefixUnaryExpressionSyntax>(additive.Right);
    }

    [Fact]
    public void ParsesParenthesizedTypePredicatesInFunctionAndArrowReturnTypes()
    {
        const string source = """
            interface A { a: string }
            interface B { b: number }
            declare function check(x: unknown): x is (A & B);
            const fn = (value: unknown): value is (A | B) => true;
            """;

        var (file, diagnostics) = Parse(source);

        Assert.Empty(diagnostics);
        var check = Assert.IsType<FunctionDeclarationSyntax>(file.Statements[2]);
        var checkPredicate = Assert.IsType<TypePredicateSyntax>(check.ReturnType);
        var checkType = Assert.IsType<ParenthesizedTypeSyntax>(checkPredicate.Type);
        Assert.IsType<IntersectionTypeSyntax>(checkType.Type);

        var arrow = Assert.IsType<ArrowFunctionSyntax>(InitializerOf(file, 3));
        var arrowPredicate = Assert.IsType<TypePredicateSyntax>(arrow.ReturnType);
        var arrowType = Assert.IsType<ParenthesizedTypeSyntax>(arrowPredicate.Type);
        Assert.IsType<UnionTypeSyntax>(arrowType.Type);
    }

    [Fact]
    public void ParsesOptionalCallsWithExplicitTypeArguments()
    {
        const string source = """
            declare const target: {
              closest?: <T extends Element>(selector: string) => T | null;
            };
            const typed = target.closest?.<HTMLElement>("div");
            const untyped = target.closest?.("div");
            """;

        var (file, diagnostics) = Parse(source);

        Assert.Empty(diagnostics);
        var typed = Assert.IsType<CallExpressionSyntax>(InitializerOf(file, 1));
        Assert.True(typed.IsOptional);
        var typeArgument = Assert.IsType<TypeReferenceSyntax>(Assert.Single(typed.TypeArguments));
        Assert.Equal("HTMLElement", typeArgument.TypeName.Text);
        Assert.IsType<PropertyAccessExpressionSyntax>(typed.Expression);
        Assert.Single(typed.Arguments);

        var untyped = Assert.IsType<CallExpressionSyntax>(InitializerOf(file, 2));
        Assert.True(untyped.IsOptional);
        Assert.Empty(untyped.TypeArguments);
        Assert.Single(untyped.Arguments);
    }

    [Fact]
    public void ParsesInferConstraintsUsingConstructorAndFunctionTypes()
    {
        const string source = """
            type ExtractCtor<T> = T extends infer F extends new (...args: any[]) => any ? F : never;
            type ExtractFn<T> = T extends infer F extends (...args: any[]) => any ? F : never;
            """;

        var (file, diagnostics) = Parse(source);

        Assert.Empty(diagnostics);
        var constructorAlias = Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[0]);
        var constructorConditional = Assert.IsType<ConditionalTypeSyntax>(constructorAlias.Type);
        var constructorInfer = Assert.IsType<InferTypeSyntax>(constructorConditional.ExtendsType);
        var constructorConstraint = Assert.IsType<FunctionTypeSyntax>(constructorInfer.Constraint);
        Assert.True(constructorConstraint.IsConstructor);

        var functionAlias = Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[1]);
        var functionConditional = Assert.IsType<ConditionalTypeSyntax>(functionAlias.Type);
        var functionInfer = Assert.IsType<InferTypeSyntax>(functionConditional.ExtendsType);
        var functionConstraint = Assert.IsType<FunctionTypeSyntax>(functionInfer.Constraint);
        Assert.False(functionConstraint.IsConstructor);
    }

    [Fact]
    public void ParsesRepeatedlyParenthesizedLogicalCallExpressions()
    {
        const string source = """
            declare const xs: string[];
            declare const args: string[];
            const result =
              (
                (((xs.includes(args[0].toLowerCase())) || xs.includes(args[1].toLowerCase())))
                && ((xs.includes(args[0].toLowerCase())) || xs.includes(args[1].toLowerCase())));
            """;

        var (file, diagnostics) = Parse(source);

        Assert.Empty(diagnostics);
        var statement = Assert.IsType<VariableStatementSyntax>(file.Statements[2]);
        var initializer = Assert.IsType<ParenthesizedExpressionSyntax>(Assert.Single(statement.DeclarationList.Declarations).Initializer);
        var binary = Assert.IsType<BinaryExpressionSyntax>(initializer.Expression);
        Assert.Equal(SyntaxKind.AmpersandAmpersandToken, binary.OperatorToken);
        Assert.IsType<ParenthesizedExpressionSyntax>(binary.Left);
        Assert.IsType<ParenthesizedExpressionSyntax>(binary.Right);
    }

    [Fact]
    public void DistinguishesFunctionTypesFromParenthesizedTypeGroups()
    {
        const string source = """
            interface A { a: string }
            interface B { b: number }
            type Standard = (a: A, b?: B) => A;
            type Destructured = ({ a }: A) => B;
            type Variadic = (...args: any[]) => void;
            type Construct = new (value: string) => A;
            """;

        var (file, diagnostics) = Parse(source);

        Assert.Empty(diagnostics);
        var standard = Assert.IsType<FunctionTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[2]).Type);
        Assert.Equal(2, standard.Parameters.Count);
        var destructured = Assert.IsType<FunctionTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[3]).Type);
        Assert.IsType<ObjectBindingPatternSyntax>(Assert.Single(destructured.Parameters).Name);
        Assert.IsType<FunctionTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[4]).Type);
        var constructor = Assert.IsType<FunctionTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[5]).Type);
        Assert.True(constructor.IsConstructor);
    }

    [Fact]
    public void SeparatesHeritageTypeArgumentsFromGenericCallExpressions()
    {
        const string source = """
            declare class Base<T> {}
            declare function mixin<T>(): Base<T>;
            class CallHeritage extends mixin<string>() {}
            class TypeHeritage extends Base<string> {}
            """;

        var (file, diagnostics) = Parse(source);

        Assert.Empty(diagnostics);
        var callHeritage = Assert.IsType<ClassDeclarationSyntax>(file.Statements[2]);
        var callType = Assert.Single(Assert.Single(callHeritage.HeritageClauses).Types);
        var callExpression = Assert.IsType<CallExpressionSyntax>(callType.Expression);
        Assert.Single(callExpression.TypeArguments);
        Assert.Empty(callType.TypeArguments);

        var typeHeritage = Assert.IsType<ClassDeclarationSyntax>(file.Statements[3]);
        var heritageType = Assert.Single(Assert.Single(typeHeritage.HeritageClauses).Types);
        Assert.IsType<IdentifierExpressionSyntax>(heritageType.Expression);
        Assert.IsType<KeywordTypeSyntax>(Assert.Single(heritageType.TypeArguments));
    }

    private static ExpressionSyntax InitializerOf(SourceFileSyntax file, int statementIndex)
    {
        var statement = Assert.IsType<VariableStatementSyntax>(file.Statements[statementIndex]);
        return Assert.Single(statement.DeclarationList.Declarations).Initializer!;
    }

    private static (SourceFileSyntax File, IReadOnlyList<Diagnostic> Diagnostics) Parse(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        return (file, diagnostics.Diagnostics);
    }
}

