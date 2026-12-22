using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserAdvancedAndRecoveryTests
{
    [Fact]
    public void ParsesSpreadElementsElisionsDynamicImportAndImportMeta()
    {
        const string text =
            "const array = [, ...items, 2,];\n" +
            "call(...items);\n" +
            "const loaded = import(\"./mod\", { with: { type: \"json\" } });\n" +
            "const url = import.meta.url;";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var array = Assert.IsType<ArrayLiteralExpressionSyntax>(Assert.IsType<VariableStatementSyntax>(file.Statements[0]).DeclarationList.Declarations[0].Initializer);
        Assert.Equal(3, array.Elements.Count);
        Assert.IsType<OmittedExpressionSyntax>(array.Elements[0]);
        var spread = Assert.IsType<SpreadElementSyntax>(array.Elements[1]);
        Assert.Equal("items", spread.Expression.Text);
        Assert.Equal("2", array.Elements[2].Text);

        var call = Assert.IsType<CallExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(file.Statements[1]).Expression);
        var spreadArgument = Assert.IsType<SpreadElementSyntax>(Assert.Single(call.Arguments));
        Assert.Equal("items", spreadArgument.Expression.Text);

        var dynamicImport = Assert.IsType<CallExpressionSyntax>(Assert.IsType<VariableStatementSyntax>(file.Statements[2]).DeclarationList.Declarations[0].Initializer);
        Assert.Equal("import", Assert.IsType<IdentifierExpressionSyntax>(dynamicImport.Expression).Value);
        Assert.Equal(2, dynamicImport.Arguments.Count);
        var options = Assert.IsType<ObjectLiteralExpressionSyntax>(dynamicImport.Arguments[1]);
        var withProperty = Assert.IsType<PropertyAssignmentSyntax>(Assert.Single(options.Properties));
        Assert.Equal("with", withProperty.Name.Value);
        Assert.IsType<ObjectLiteralExpressionSyntax>(withProperty.Initializer);

        var url = Assert.IsType<PropertyAccessExpressionSyntax>(Assert.IsType<VariableStatementSyntax>(file.Statements[3]).DeclarationList.Declarations[0].Initializer);
        Assert.Equal("url", url.Name.Value);
        var importMeta = Assert.IsType<PropertyAccessExpressionSyntax>(url.Expression);
        Assert.Equal("meta", importMeta.Name.Value);
        Assert.Equal("import", Assert.IsType<IdentifierExpressionSyntax>(importMeta.Expression).Value);
    }

    [Fact]
    public void ParsesForInForOfAwaitGeneratorsYieldAngleAssertionsAndGenericArrows()
    {
        const string text =
            "for (const key in object) { break; }\n" +
            "for (const [name, value] of entries) { continue; }\n" +
            "async function run(items: AsyncIterable<number>) { for await (const item of items) { await consume(item); } }\n" +
            "function* sequence() { yield; yield 1; yield* other(); }\n" +
            "class Box { *values() { yield 1; } async *stream() { yield await load(); } }\n" +
            "const asserted = <NS.Thing<string>>value;\n" +
            "const identity = <T extends object>(value: T): T => value;\n" +
            "const asyncIdentity = async <T>(value: T): Promise<T> => value;";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(8, file.Statements.Count);

        var forIn = Assert.IsType<ForInStatementSyntax>(file.Statements[0]);
        Assert.Equal(SyntaxKind.ConstKeyword, forIn.InitializerDeclaration!.DeclarationKind);
        Assert.Equal("key", forIn.InitializerDeclaration.Declarations[0].Name.Value);
        Assert.Equal("object", forIn.Expression.Text);
        Assert.IsType<BreakStatementSyntax>(Assert.Single(Assert.IsType<BlockSyntax>(forIn.Statement).Statements));

        var forOf = Assert.IsType<ForOfStatementSyntax>(file.Statements[1]);
        var binding = Assert.IsType<ArrayBindingPatternSyntax>(forOf.InitializerDeclaration!.Declarations[0].Name);
        Assert.Equal(["name", "value"], binding.Elements.Select(static element => element.Name.Value));
        Assert.Equal("entries", forOf.Expression.Text);
        Assert.IsType<ContinueStatementSyntax>(Assert.Single(Assert.IsType<BlockSyntax>(forOf.Statement).Statements));

        var run = Assert.IsType<FunctionDeclarationSyntax>(file.Statements[2]);
        Assert.Equal(SyntaxModifiers.Async, run.Modifiers);
        var awaitedForOf = Assert.IsType<ForOfStatementSyntax>(Assert.Single(run.Body!.Statements));
        Assert.True(awaitedForOf.IsAwait);
        var awaitedStatement = Assert.IsType<ExpressionStatementSyntax>(Assert.Single(Assert.IsType<BlockSyntax>(awaitedForOf.Statement).Statements));
        var awaitExpression = Assert.IsType<PrefixUnaryExpressionSyntax>(awaitedStatement.Expression);
        Assert.Equal(SyntaxKind.AwaitKeyword, awaitExpression.OperatorToken);
        Assert.IsType<CallExpressionSyntax>(awaitExpression.Operand);

        var sequence = Assert.IsType<FunctionDeclarationSyntax>(file.Statements[3]);
        Assert.True(sequence.IsGenerator);
        Assert.Equal(3, sequence.Body!.Statements.Count);
        var bareYield = Assert.IsType<YieldExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(sequence.Body.Statements[0]).Expression);
        Assert.False(bareYield.IsStar);
        Assert.Null(bareYield.Expression);
        var valueYield = Assert.IsType<YieldExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(sequence.Body.Statements[1]).Expression);
        Assert.Equal("1", valueYield.Expression!.Text);
        var delegatedYield = Assert.IsType<YieldExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(sequence.Body.Statements[2]).Expression);
        Assert.True(delegatedYield.IsStar);
        Assert.IsType<CallExpressionSyntax>(delegatedYield.Expression);

        var box = Assert.IsType<ClassDeclarationSyntax>(file.Statements[4]);
        var valuesMethod = Assert.IsType<MethodDeclarationSyntax>(box.Members[0]);
        Assert.True(valuesMethod.IsGenerator);
        Assert.IsType<YieldExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(Assert.Single(valuesMethod.Body!.Statements)).Expression);
        var streamMethod = Assert.IsType<MethodDeclarationSyntax>(box.Members[1]);
        Assert.True(streamMethod.IsGenerator);
        Assert.Equal(SyntaxModifiers.Async, streamMethod.Modifiers);
        var streamedYield = Assert.IsType<YieldExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(Assert.Single(streamMethod.Body!.Statements)).Expression);
        var awaitedOperand = Assert.IsType<PrefixUnaryExpressionSyntax>(streamedYield.Expression);
        Assert.Equal(SyntaxKind.AwaitKeyword, awaitedOperand.OperatorToken);

        var assertion = Assert.IsType<TypeAssertionExpressionSyntax>(Assert.IsType<VariableStatementSyntax>(file.Statements[5]).DeclarationList.Declarations[0].Initializer);
        var assertedType = Assert.IsType<TypeReferenceSyntax>(assertion.Type);
        Assert.Equal("NS.Thing", assertedType.TypeName.Value);
        Assert.Single(assertedType.TypeArguments);
        Assert.IsType<IdentifierExpressionSyntax>(assertion.Expression);

        var identity = Assert.IsType<ArrowFunctionSyntax>(Assert.IsType<VariableStatementSyntax>(file.Statements[6]).DeclarationList.Declarations[0].Initializer);
        var identityParameter = Assert.Single(identity.TypeParameters);
        Assert.Equal("T", identityParameter.Name.Value);
        Assert.Equal(SyntaxKind.ObjectKeywordType, identityParameter.Constraint!.Kind);
        Assert.IsType<TypeReferenceSyntax>(identity.ReturnType);

        var asyncIdentity = Assert.IsType<ArrowFunctionSyntax>(Assert.IsType<VariableStatementSyntax>(file.Statements[7]).DeclarationList.Declarations[0].Initializer);
        Assert.Equal(SyntaxModifiers.Async, asyncIdentity.Modifiers);
        Assert.Equal("T", Assert.Single(asyncIdentity.TypeParameters).Name.Value);
        Assert.Equal("Promise", Assert.IsType<TypeReferenceSyntax>(asyncIdentity.ReturnType).TypeName.Value);
    }

    [Fact]
    public void ParsesObjectAndArrayBindingPatternsInParametersAndVariables()
    {
        const string text =
            "function update(...[value]: [] | [TNext]): void {}\n" +
            "function destructure({ a, b: renamed = 1, nested: { c }, ...rest }: Shape, [first, , third = 3, ...tail]: number[]): void {}\n" +
            "const { x, y: z, deep: { w = 2 } } = input;\n" +
            "const [one, , three = 3, ...others] = list;";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var update = Assert.IsType<FunctionDeclarationSyntax>(file.Statements[0]);
        var restArray = Assert.IsType<ArrayBindingPatternSyntax>(Assert.Single(update.Parameters).Name);
        var valueElement = Assert.Single(restArray.Elements);
        Assert.Equal("value", valueElement.Name.Value);
        var parameterType = Assert.IsType<UnionTypeSyntax>(update.Parameters[0].Type);
        Assert.IsType<TupleTypeSyntax>(parameterType.Types[0]);
        Assert.IsType<TupleTypeSyntax>(parameterType.Types[1]);

        var destructure = Assert.IsType<FunctionDeclarationSyntax>(file.Statements[1]);
        Assert.Equal(2, destructure.Parameters.Count);
        var objectPattern = Assert.IsType<ObjectBindingPatternSyntax>(destructure.Parameters[0].Name);
        Assert.Equal(4, objectPattern.Elements.Count);
        Assert.Equal("a", objectPattern.Elements[0].Name.Value);
        Assert.Equal("b", objectPattern.Elements[1].PropertyName!.Value);
        Assert.Equal("renamed", objectPattern.Elements[1].Name.Value);
        Assert.NotNull(objectPattern.Elements[1].Initializer);
        var nestedPattern = Assert.IsType<ObjectBindingPatternSyntax>(objectPattern.Elements[2].Name);
        Assert.Equal("c", Assert.Single(nestedPattern.Elements).Name.Value);
        Assert.True(objectPattern.Elements[3].IsRest);
        Assert.Equal("rest", objectPattern.Elements[3].Name.Value);

        var arrayPattern = Assert.IsType<ArrayBindingPatternSyntax>(destructure.Parameters[1].Name);
        Assert.Equal(4, arrayPattern.Elements.Count);
        Assert.Equal("first", arrayPattern.Elements[0].Name.Value);
        Assert.Equal(SyntaxKind.Identifier, arrayPattern.Elements[1].Name.Kind);
        Assert.Equal("third", arrayPattern.Elements[2].Name.Value);
        Assert.NotNull(arrayPattern.Elements[2].Initializer);
        Assert.True(arrayPattern.Elements[3].IsRest);
        Assert.Equal("tail", arrayPattern.Elements[3].Name.Value);

        var objectVariable = Assert.IsType<ObjectBindingPatternSyntax>(Assert.IsType<VariableStatementSyntax>(file.Statements[2]).DeclarationList.Declarations[0].Name);
        Assert.Equal(3, objectVariable.Elements.Count);
        Assert.IsType<ObjectBindingPatternSyntax>(objectVariable.Elements[2].Name);
        var arrayVariable = Assert.IsType<ArrayBindingPatternSyntax>(Assert.IsType<VariableStatementSyntax>(file.Statements[3]).DeclarationList.Declarations[0].Name);
        Assert.Equal(4, arrayVariable.Elements.Count);
    }

    [Fact]
    public void ParsesFunctionAndConstructorTypesPredicatesImportTypesNamedTuplesAndQualifiedTypes()
    {
        const string text =
            "type Callable = {\n" +
            "  <T>(value: T): T;\n" +
            "  new (input: string): Box<string>;\n" +
            "  (label?: string, ...args: number[]): asserts label is string;\n" +
            "  readonly [key: string]: unknown;\n" +
            "  get current(): number;\n" +
            "  set current(value: number);\n" +
            "  readonly computed: keyof Model;\n" +
            "  [Symbol.iterator](): Iterator<number>;\n" +
            "};\n" +
            "type Fn = <T extends object>(value: T) => value is T;\n" +
            "type Ctor = abstract new (...args: any[]) => object;\n" +
            "type Imported = import(\"./types\", { with: { type: \"json\" } }).Thing<string>;\n" +
            "type Named = [first: string, second?: number, ...rest: boolean[]];\n" +
            "type Combined = `a${string}` | keyof Model | typeof NS.value | A.B.C;\n" +
            "type ImportedTypeof = typeof import(\"./types\", { with: { type: \"json\" } }).Thing;\n" +
            "type Query = typeof NS.value<string>;";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var callable = Assert.IsType<ObjectTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[0]).Type);
        Assert.Equal(8, callable.Members.Count);
        var call = Assert.IsType<CallSignatureSyntax>(callable.Members[0]);
        Assert.Equal("T", Assert.Single(call.TypeParameters).Name.Value);
        Assert.Single(call.Parameters);
        var construct = Assert.IsType<ConstructSignatureSyntax>(callable.Members[1]);
        Assert.Equal("input", Assert.Single(construct.Parameters).Name.Value);
        var predicateCall = Assert.IsType<CallSignatureSyntax>(callable.Members[2]);
        Assert.Equal(2, predicateCall.Parameters.Count);
        Assert.True(predicateCall.Parameters[0].IsOptional);
        Assert.True(predicateCall.Parameters[1].IsRest);
        var predicate = Assert.IsType<TypePredicateSyntax>(predicateCall.ReturnType);
        Assert.True(predicate.IsAsserts);
        Assert.Equal("label", predicate.ParameterName.Value);
        Assert.Equal(SyntaxKind.StringType, predicate.Type!.Kind);
        var index = Assert.IsType<IndexSignatureSyntax>(callable.Members[3]);
        Assert.Equal(SyntaxModifiers.Readonly, index.Modifiers);
        var getter = Assert.IsType<MethodSignatureSyntax>(callable.Members[4]);
        Assert.Equal(AccessorKind.Get, getter.AccessorKind);
        var setter = Assert.IsType<MethodSignatureSyntax>(callable.Members[5]);
        Assert.Equal(AccessorKind.Set, setter.AccessorKind);
        var computedProperty = Assert.IsType<PropertySignatureSyntax>(callable.Members[6]);
        Assert.Equal(SyntaxModifiers.Readonly, computedProperty.Modifiers);
        var iterator = Assert.IsType<MethodSignatureSyntax>(callable.Members[7]);
        Assert.IsType<ComputedPropertyNameSyntax>(iterator.Name);

        var fn = Assert.IsType<FunctionTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[1]).Type);
        Assert.False(fn.IsConstructor);
        var fnPredicate = Assert.IsType<TypePredicateSyntax>(fn.ReturnType);
        Assert.False(fnPredicate.IsAsserts);
        Assert.Equal("value", fnPredicate.ParameterName.Value);

        var ctor = Assert.IsType<FunctionTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[2]).Type);
        Assert.True(ctor.IsConstructor);
        Assert.Equal(SyntaxKind.ConstructorType, ctor.Kind);
        Assert.True(Assert.Single(ctor.Parameters).IsRest);

        var imported = Assert.IsType<ImportTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[3]).Type);
        Assert.IsType<LiteralTypeSyntax>(imported.Argument);
        Assert.IsType<ObjectTypeSyntax>(imported.Attributes);
        Assert.Equal("Thing", imported.Qualifier!.Value);
        Assert.Single(imported.TypeArguments);

        var named = Assert.IsType<TupleTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[4]).Type);
        Assert.Equal(3, named.Elements.Count);
        var first = Assert.IsType<NamedTupleMemberSyntax>(named.Elements[0]);
        Assert.Equal("first", first.Name.Value);
        Assert.False(first.IsOptional);
        var second = Assert.IsType<NamedTupleMemberSyntax>(named.Elements[1]);
        Assert.True(second.IsOptional);
        var rest = Assert.IsType<NamedTupleMemberSyntax>(named.Elements[2]);
        Assert.True(rest.IsRest);
        Assert.IsType<ArrayTypeSyntax>(rest.Type);

        var combined = Assert.IsType<UnionTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[5]).Type);
        Assert.Equal(4, combined.Types.Count);
        Assert.IsType<TemplateLiteralTypeSyntax>(combined.Types[0]);
        Assert.IsType<KeyOfTypeSyntax>(combined.Types[1]);
        Assert.Equal("NS.value", Assert.IsType<TypeQuerySyntax>(combined.Types[2]).ExpressionName.Value);
        Assert.Equal("A.B.C", Assert.IsType<TypeReferenceSyntax>(combined.Types[3]).TypeName.Value);

        var importedTypeof = Assert.IsType<ImportTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[6]).Type);
        Assert.True(importedTypeof.IsTypeOf);
        Assert.Equal("Thing", importedTypeof.Qualifier!.Value);
        var query = Assert.IsType<TypeQuerySyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[7]).Type);
        Assert.Equal("NS.value", query.ExpressionName.Value);
        Assert.Single(query.TypeArguments);
    }

    [Fact]
    public void RecoversFromMalformedMembersListsAndMissingDelimiters()
    {
        const string text =
            "import { first second as secondAlias } from \"mod\";\n" +
            "interface Broken {\n" +
            "  a: number;\n" +
            "  b: ;\n" +
            "  c: string;\n" +
            "}\n" +
            "class BrokenClass {\n" +
            "  broken: ;\n" +
            "  recovered: number next(): void {}\n" +
            "}\n" +
            "enum BrokenEnum { A B, C = }\n" +
            "const values = [1 2, 3];\n" +
            "const object = { a: 1 b: 2 };\n" +
            "const after = 1;";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.NotEmpty(diagnostics.Diagnostics);
        Assert.Contains(diagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1005);
        Assert.Contains(diagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1003);

        var import = Assert.IsType<ImportDeclarationSyntax>(file.Statements[0]);
        Assert.Equal(2, import.NamedImports.Count);
        Assert.Equal("first", import.NamedImports[0].ImportedName.Value);
        Assert.Equal("second", import.NamedImports[1].ImportedName.Value);
        Assert.Equal("secondAlias", import.NamedImports[1].LocalName.Value);

        var iface = Assert.IsType<InterfaceDeclarationSyntax>(file.Statements[1]);
        Assert.Equal(3, iface.Members.Count);
        Assert.Equal(["a", "b", "c"], iface.Members.Select(static member => Assert.IsType<PropertySignatureSyntax>(member).Name.Value));

        var cls = Assert.IsType<ClassDeclarationSyntax>(file.Statements[2]);
        Assert.Equal(3, cls.Members.Count);
        Assert.Equal("broken", Assert.IsType<PropertyDeclarationSyntax>(cls.Members[0]).Name.Value);
        Assert.Equal("recovered", Assert.IsType<PropertyDeclarationSyntax>(cls.Members[1]).Name.Value);
        Assert.Equal("next", Assert.IsType<MethodDeclarationSyntax>(cls.Members[2]).Name.Value);

        var enumDeclaration = Assert.IsType<EnumDeclarationSyntax>(file.Statements[3]);
        Assert.Equal(3, enumDeclaration.Members.Count);
        Assert.Equal(["A", "B", "C"], enumDeclaration.Members.Select(static member => member.Name.Value));

        var arrayDeclaration = Assert.IsType<VariableStatementSyntax>(file.Statements[4]);
        var array = Assert.IsType<ArrayLiteralExpressionSyntax>(arrayDeclaration.DeclarationList.Declarations[0].Initializer);
        Assert.Equal(3, array.Elements.Count);
        var objectDeclaration = Assert.IsType<VariableStatementSyntax>(file.Statements[5]);
        var obj = Assert.IsType<ObjectLiteralExpressionSyntax>(objectDeclaration.DeclarationList.Declarations[0].Initializer);
        Assert.Equal(2, obj.Properties.Count);
        var after = Assert.IsType<VariableStatementSyntax>(file.Statements[6]);
        Assert.Equal("after", after.DeclarationList.Declarations[0].Name.Value);

        var missingBraceDiagnostics = new DiagnosticBag();
        var missingBrace = Parser.ParseSourceFile(SourceText.FromString("class Missing { method() { return 1; }"), missingBraceDiagnostics);
        Assert.Contains(missingBraceDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1005);
        var missingClass = Assert.IsType<ClassDeclarationSyntax>(Assert.Single(missingBrace.Statements));
        var missingMethod = Assert.IsType<MethodDeclarationSyntax>(Assert.Single(missingClass.Members));
        Assert.Equal("method", missingMethod.Name.Value);
    }

    [Fact]
    public void ParsesEveryCharacterPrefixOfRepresentativeSyntaxWithoutThrowing()
    {
        const string text =
            "import type { Foo } from \"m\" with { type: \"json\" };\n" +
            "const r = /a[\\/]b/gi;\n" +
            "export default class Box<T> extends Base<T> implements A, B {\n" +
            "  [key: string]: unknown;\n" +
            "  constructor(private value: T) {}\n" +
            "  get current(): T { return this.value; }\n" +
            "  async *stream(): AsyncGenerator<`x-${string}`> {\n" +
            "    for await (const x of items) { yield `v=${x}`; }\n" +
            "  }\n" +
            "}\n" +
            "declare namespace NS.Inner { export enum E { A = 1, B } }\n";

        for (var length = 0; length <= text.Length; length++)
        {
            var diagnostics = new DiagnosticBag();
            var file = Parser.ParseSourceFile(SourceText.FromString(text[..length]), diagnostics);
            Assert.NotNull(file);
            Assert.NotNull(diagnostics.Diagnostics);
        }
    }
}
