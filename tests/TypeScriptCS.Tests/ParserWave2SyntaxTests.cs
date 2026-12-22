using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserWave2SyntaxTests
{
    [Fact]
    public void ParsesSwitchTryCatchFinallyWithLabeledWithAndDebuggerStatements()
    {
        const string text =
            "outer: for (const item of items) {\n" +
            "  switch (item.kind) {\n" +
            "    case \"a\":\n" +
            "      with (scope) { handle(item); }\n" +
            "      break outer;\n" +
            "    case \"b\":\n" +
            "    default:\n" +
            "      continue outer;\n" +
            "  }\n" +
            "}\n" +
            "try { run(); } catch ({ message }) { recover(message); } finally { cleanup(); }\n" +
            "try { risky(); } catch (error: unknown) { log(error); }\n" +
            "debugger;";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(4, file.Statements.Count);

        var labeled = Assert.IsType<LabeledStatementSyntax>(file.Statements[0]);
        Assert.Equal("outer", labeled.Label.Value);
        var loop = Assert.IsType<ForOfStatementSyntax>(labeled.Statement);
        var loopBlock = Assert.IsType<BlockSyntax>(loop.Statement);
        var switchStatement = Assert.IsType<SwitchStatementSyntax>(Assert.Single(loopBlock.Statements));
        Assert.Equal("item.kind", switchStatement.Expression.Text);
        Assert.Equal(3, switchStatement.Clauses.Count);

        var firstClause = Assert.IsType<CaseClauseSyntax>(switchStatement.Clauses[0]);
        Assert.Equal("\"a\"", firstClause.Expression.Text);
        Assert.Equal(2, firstClause.Statements.Count);
        var withStatement = Assert.IsType<WithStatementSyntax>(firstClause.Statements[0]);
        Assert.Equal("scope", withStatement.Expression.Text);
        Assert.IsType<BlockSyntax>(withStatement.Statement);
        var breakStatement = Assert.IsType<BreakStatementSyntax>(firstClause.Statements[1]);
        Assert.Equal("outer", breakStatement.Label!.Value);

        var secondClause = Assert.IsType<CaseClauseSyntax>(switchStatement.Clauses[1]);
        Assert.Empty(secondClause.Statements);
        var defaultClause = Assert.IsType<DefaultClauseSyntax>(switchStatement.Clauses[2]);
        var continueStatement = Assert.IsType<ContinueStatementSyntax>(Assert.Single(defaultClause.Statements));
        Assert.Equal("outer", continueStatement.Label!.Value);

        var firstTry = Assert.IsType<TryStatementSyntax>(file.Statements[1]);
        Assert.NotNull(firstTry.CatchClause);
        Assert.NotNull(firstTry.FinallyBlock);
        var catchBinding = firstTry.CatchClause!.VariableDeclaration!.Name;
        var objectPattern = Assert.IsType<ObjectBindingPatternSyntax>(catchBinding);
        Assert.Equal("message", Assert.Single(objectPattern.Elements).Name.Value);
        Assert.IsType<ExpressionStatementSyntax>(Assert.Single(firstTry.CatchClause.Block.Statements));
        Assert.IsType<ExpressionStatementSyntax>(Assert.Single(firstTry.FinallyBlock!.Statements));

        var secondTry = Assert.IsType<TryStatementSyntax>(file.Statements[2]);
        Assert.Null(secondTry.FinallyBlock);
        Assert.Equal("error", secondTry.CatchClause!.VariableDeclaration!.Name.Value);
        Assert.Equal(SyntaxKind.UnknownType, secondTry.CatchClause.VariableDeclaration.Type!.Kind);

        Assert.IsType<DebuggerStatementSyntax>(file.Statements[3]);
    }

    [Fact]
    public void ParsesUsingAndAwaitUsingDeclarationsWithoutStealingIdentifierUses()
    {
        const string text =
            "using resource = open();\n" +
            "using { handle, dispose } = context;\n" +
            "await using asyncResource = openAsync();\n" +
            "async function f() {\n" +
            "  await using { value } = acquire();\n" +
            "  for (using item of items) consume(item);\n" +
            "  for (await using item of items) consume(item);\n" +
            "  using(resource);\n" +
            "  using[index] = value;\n" +
            "  const usingValue = using;\n" +
            "}\n";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(4, file.Statements.Count);

        var usingResource = Assert.IsType<VariableStatementSyntax>(file.Statements[0]);
        Assert.Equal(SyntaxKind.UsingKeyword, usingResource.DeclarationList.DeclarationKind);
        Assert.True(usingResource.DeclarationList.IsUsing);
        Assert.False(usingResource.DeclarationList.IsAwaitUsing);
        Assert.Equal("resource", Assert.Single(usingResource.DeclarationList.Declarations).Name.Value);

        var usingPattern = Assert.IsType<VariableStatementSyntax>(file.Statements[1]);
        var pattern = Assert.IsType<ObjectBindingPatternSyntax>(Assert.Single(usingPattern.DeclarationList.Declarations).Name);
        Assert.Equal(["handle", "dispose"], pattern.Elements.Select(static element => element.Name.Value));

        var awaitUsing = Assert.IsType<VariableStatementSyntax>(file.Statements[2]);
        Assert.Equal(SyntaxKind.UsingKeyword, awaitUsing.DeclarationList.DeclarationKind);
        Assert.True(awaitUsing.DeclarationList.IsAwaitUsing);
        Assert.Equal("asyncResource", Assert.Single(awaitUsing.DeclarationList.Declarations).Name.Value);

        var function = Assert.IsType<FunctionDeclarationSyntax>(file.Statements[3]);
        var statements = function.Body!.Statements;
        Assert.Equal(6, statements.Count);
        var awaitedLocal = Assert.IsType<VariableStatementSyntax>(statements[0]);
        Assert.True(awaitedLocal.DeclarationList.IsAwaitUsing);
        Assert.IsType<ObjectBindingPatternSyntax>(Assert.Single(awaitedLocal.DeclarationList.Declarations).Name);

        var usingForOf = Assert.IsType<ForOfStatementSyntax>(statements[1]);
        Assert.False(usingForOf.InitializerDeclaration!.IsAwaitUsing);
        Assert.Equal(SyntaxKind.UsingKeyword, usingForOf.InitializerDeclaration.DeclarationKind);
        Assert.Equal("item", Assert.Single(usingForOf.InitializerDeclaration.Declarations).Name.Value);
        var awaitUsingForOf = Assert.IsType<ForOfStatementSyntax>(statements[2]);
        Assert.True(awaitUsingForOf.InitializerDeclaration!.IsAwaitUsing);

        var call = Assert.IsType<CallExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(statements[3]).Expression);
        Assert.Equal("using", Assert.IsType<IdentifierExpressionSyntax>(call.Expression).Value);
        var assignment = Assert.IsType<AssignmentExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(statements[4]).Expression);
        Assert.IsType<ElementAccessExpressionSyntax>(assignment.Left);

        var referencedName = Assert.IsType<VariableStatementSyntax>(statements[5]);
        var reference = Assert.IsType<IdentifierExpressionSyntax>(referencedName.DeclarationList.Declarations[0].Initializer);
        Assert.Equal("using", reference.Value);
    }

    [Fact]
    public void ParsesObjectLiteralMethodsAccessorsComputedMembersAndDestructuringAssignments()
    {
        const string text =
            "const key = \"dynamic\";\n" +
            "const api = {\n" +
            "  value: 1,\n" +
            "  [key]: 2,\n" +
            "  method<T>(value: T): T { return value; },\n" +
            "  async load() { return await fetch(); },\n" +
            "  *items() { yield 1; },\n" +
            "  get current(): number { return this.value; },\n" +
            "  set current(v: number) { this.value = v; },\n" +
            "  get [key]() { return 2; },\n" +
            "  set [key](v) { this.value = v; },\n" +
            "  \"literal-method\"() {},\n" +
            "  \"computed-key\": 3\n" +
            "};\n" +
            "({ a = 1, b: renamed = 2, [key]: target, ...rest } = source);\n" +
            "[a, , b = 2, ...tail] = list;\n";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(4, file.Statements.Count);

        var api = Assert.IsType<ObjectLiteralExpressionSyntax>(
            Assert.IsType<VariableStatementSyntax>(file.Statements[1]).DeclarationList.Declarations[0].Initializer);
        Assert.Equal(11, api.Properties.Count);
        Assert.IsType<PropertyAssignmentSyntax>(api.Properties[0]);
        var computedProperty = Assert.IsType<PropertyAssignmentSyntax>(api.Properties[1]);
        Assert.IsType<ComputedPropertyNameSyntax>(computedProperty.Name);

        var genericMethod = Assert.IsType<MethodDeclarationSyntax>(api.Properties[2]);
        Assert.Equal("method", genericMethod.Name.Value);
        Assert.Equal("T", Assert.Single(genericMethod.TypeParameters).Name.Value);
        Assert.IsType<TypeReferenceSyntax>(genericMethod.ReturnType);

        var asyncMethod = Assert.IsType<MethodDeclarationSyntax>(api.Properties[3]);
        Assert.Equal("load", asyncMethod.Name.Value);
        Assert.Equal(SyntaxModifiers.Async, asyncMethod.Modifiers);
        Assert.NotNull(asyncMethod.Body);

        var generator = Assert.IsType<MethodDeclarationSyntax>(api.Properties[4]);
        Assert.Equal("items", generator.Name.Value);
        Assert.True(generator.IsGenerator);

        var getter = Assert.IsType<GetAccessorDeclarationSyntax>(api.Properties[5]);
        Assert.Equal("current", getter.Name.Value);
        Assert.IsType<KeywordTypeSyntax>(getter.ReturnType);
        var setter = Assert.IsType<SetAccessorDeclarationSyntax>(api.Properties[6]);
        Assert.Equal("current", setter.Name.Value);
        Assert.Equal("v", Assert.Single(setter.Parameters).Name.Value);

        var computedGetter = Assert.IsType<GetAccessorDeclarationSyntax>(api.Properties[7]);
        Assert.IsType<ComputedPropertyNameSyntax>(computedGetter.Name);
        var computedSetter = Assert.IsType<SetAccessorDeclarationSyntax>(api.Properties[8]);
        Assert.IsType<ComputedPropertyNameSyntax>(computedSetter.Name);

        var stringMethod = Assert.IsType<MethodDeclarationSyntax>(api.Properties[9]);
        Assert.Equal(SyntaxKind.StringLiteral, Assert.IsType<LiteralNameSyntax>(stringMethod.Name).Kind);
        Assert.IsType<PropertyAssignmentSyntax>(api.Properties[10]);

        var parenthesized = Assert.IsType<ParenthesizedExpressionSyntax>(
            Assert.IsType<ExpressionStatementSyntax>(file.Statements[2]).Expression);
        var objectAssignment = Assert.IsType<AssignmentExpressionSyntax>(parenthesized.Expression);
        Assert.Equal(SyntaxKind.EqualsToken, objectAssignment.OperatorToken);
        var objectPattern = Assert.IsType<ObjectLiteralExpressionSyntax>(objectAssignment.Left);
        Assert.Equal(4, objectPattern.Properties.Count);

        var defaultedShorthand = Assert.IsType<ShorthandPropertyAssignmentSyntax>(objectPattern.Properties[0]);
        Assert.Equal("a", defaultedShorthand.Name.Value);
        Assert.True(defaultedShorthand.HasEqualsToken);
        Assert.Equal("1", defaultedShorthand.Initializer!.Text);
        Assert.Same(defaultedShorthand.Initializer, defaultedShorthand.ObjectAssignmentInitializer);

        var renamed = Assert.IsType<PropertyAssignmentSyntax>(objectPattern.Properties[1]);
        Assert.Equal("b", renamed.Name.Value);
        var renamedInitializer = Assert.IsType<AssignmentExpressionSyntax>(renamed.Initializer);
        Assert.Equal("renamed", Assert.IsType<IdentifierExpressionSyntax>(renamedInitializer.Left).Value);
        Assert.Equal("2", renamedInitializer.Right.Text);

        var computedTarget = Assert.IsType<PropertyAssignmentSyntax>(objectPattern.Properties[2]);
        Assert.IsType<ComputedPropertyNameSyntax>(computedTarget.Name);
        Assert.Equal("target", Assert.IsType<IdentifierExpressionSyntax>(computedTarget.Initializer).Value);
        var rest = Assert.IsType<SpreadAssignmentSyntax>(objectPattern.Properties[3]);
        Assert.Equal("rest", Assert.IsType<IdentifierExpressionSyntax>(rest.Expression).Value);

        var arrayAssignment = Assert.IsType<AssignmentExpressionSyntax>(
            Assert.IsType<ExpressionStatementSyntax>(file.Statements[3]).Expression);
        var arrayPattern = Assert.IsType<ArrayLiteralExpressionSyntax>(arrayAssignment.Left);
        Assert.Equal(4, arrayPattern.Elements.Count);
        Assert.IsType<IdentifierExpressionSyntax>(arrayPattern.Elements[0]);
        Assert.IsType<OmittedExpressionSyntax>(arrayPattern.Elements[1]);
        var defaultedElement = Assert.IsType<AssignmentExpressionSyntax>(arrayPattern.Elements[2]);
        Assert.Equal("b", Assert.IsType<IdentifierExpressionSyntax>(defaultedElement.Left).Value);
        Assert.Equal("2", defaultedElement.Right.Text);
        var arrayRest = Assert.IsType<SpreadElementSyntax>(arrayPattern.Elements[3]);
        Assert.Equal("tail", Assert.IsType<IdentifierExpressionSyntax>(arrayRest.Expression).Value);

        var blockDiagnostics = new DiagnosticBag();
        Parser.ParseSourceFile(SourceText.FromString("{ a } = source;"), blockDiagnostics);
        Assert.Contains(blockDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 2809);
    }

    [Fact]
    public void ParsesDecoratorsOnDeclarationsClassExpressionsMembersAndParameters()
    {
        const string text =
            "@sealed\n" +
            "export class Service {\n" +
            "  @field readonly value = 1;\n" +
            "  @log()\n" +
            "  @memo\n" +
            "  async load(@inject(\"x\") private readonly source: Source): Promise<void> {}\n" +
            "  @dec get current(): number { return this.value; }\n" +
            "  constructor(@inject(\"a\") @optional private x: number) {}\n" +
            "  @handler() async *stream(): AsyncGenerator<number> { yield 1; }\n" +
            "}\n" +
            "const Expr = @decorated class extends Base {\n" +
            "  @method() run() {}\n" +
            "};\n";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(2, file.Statements.Count);

        var declaration = Assert.IsType<ClassDeclarationSyntax>(file.Statements[0]);
        Assert.Equal(SyntaxModifiers.Export, declaration.Modifiers);
        var classDecorator = Assert.Single(declaration.Decorators);
        Assert.Equal("sealed", Assert.IsType<IdentifierExpressionSyntax>(classDecorator.Expression).Value);
        Assert.Equal(5, declaration.Members.Count);

        var field = Assert.IsType<PropertyDeclarationSyntax>(declaration.Members[0]);
        Assert.Equal("field", Assert.IsType<IdentifierExpressionSyntax>(Assert.Single(field.Decorators).Expression).Value);
        Assert.Equal(SyntaxModifiers.Readonly, field.Modifiers);

        var method = Assert.IsType<MethodDeclarationSyntax>(declaration.Members[1]);
        Assert.Equal(["log()", "memo"], method.Decorators.Select(static decorator => decorator.Expression.Text));
        Assert.IsType<CallExpressionSyntax>(method.Decorators[0].Expression);
        Assert.Equal(SyntaxModifiers.Async, method.Modifiers);
        var parameter = Assert.Single(method.Parameters);
        Assert.Equal(SyntaxModifiers.Private | SyntaxModifiers.Readonly, parameter.Modifiers);
        var parameterDecorator = Assert.IsType<CallExpressionSyntax>(Assert.Single(parameter.Decorators).Expression);
        Assert.Equal("inject", Assert.IsType<IdentifierExpressionSyntax>(parameterDecorator.Expression).Value);

        var getter = Assert.IsType<GetAccessorDeclarationSyntax>(declaration.Members[2]);
        Assert.Equal("dec", Assert.IsType<IdentifierExpressionSyntax>(Assert.Single(getter.Decorators).Expression).Value);

        var constructor = Assert.IsType<ConstructorDeclarationSyntax>(declaration.Members[3]);
        var constructorParameter = Assert.Single(constructor.Parameters);
        Assert.Equal(2, constructorParameter.Decorators.Count);
        Assert.Equal(SyntaxModifiers.Private, constructorParameter.Modifiers);
        Assert.Equal("x", constructorParameter.Name.Value);

        var stream = Assert.IsType<MethodDeclarationSyntax>(declaration.Members[4]);
        Assert.True(stream.IsGenerator);
        Assert.Equal(SyntaxModifiers.Async, stream.Modifiers);
        Assert.IsType<CallExpressionSyntax>(Assert.Single(stream.Decorators).Expression);

        var expressionDeclaration = Assert.IsType<VariableStatementSyntax>(file.Statements[1]);
        var classExpression = Assert.IsType<ClassExpressionSyntax>(expressionDeclaration.DeclarationList.Declarations[0].Initializer);
        Assert.Equal("decorated", Assert.IsType<IdentifierExpressionSyntax>(Assert.Single(classExpression.Decorators).Expression).Value);
        var expressionMethod = Assert.IsType<MethodDeclarationSyntax>(Assert.Single(classExpression.Members));
        var expressionDecorator = Assert.IsType<CallExpressionSyntax>(Assert.Single(expressionMethod.Decorators).Expression);
        Assert.Equal("method", Assert.IsType<IdentifierExpressionSyntax>(expressionDecorator.Expression).Value);
    }

    [Fact]
    public void ParsesTsxElementsFragmentsAttributesExpressionsAndTypeArguments()
    {
        const string text =
            """
            const view = (
              <section id="main" data-test-id="raw\value" {...props} title={title} icon=<Icon size={16} />>
                <UI.Button disabled onClick={() => handle()} />
                {/* a comment */}
                <>text {items.map(item => <li key={item.id}>{item.name}</li>)}</>
                <svg:path xlink:href="#a" />
                <Box<string> value={1} />
              </section>
            );
            """;
        var diagnostics = new DiagnosticBag();
        var source = SourceText.FromString(text, "Component.tsx");

        var file = Parser.ParseSourceFile(source, diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var declaration = Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements));
        var parenthesized = Assert.IsType<ParenthesizedExpressionSyntax>(declaration.DeclarationList.Declarations[0].Initializer);
        var section = Assert.IsType<JsxElementSyntax>(parenthesized.Expression);
        Assert.Equal("section", Assert.IsType<IdentifierNameSyntax>(section.OpeningElement.TagName).Value);

        var attributes = section.OpeningElement.Attributes.Properties;
        Assert.Equal(5, attributes.Count);
        var idAttribute = Assert.IsType<JsxAttributeSyntax>(attributes[0]);
        Assert.Equal("id", Assert.IsType<IdentifierNameSyntax>(idAttribute.Name).Value);
        Assert.Equal("\"main\"", Assert.IsType<LiteralExpressionSyntax>(idAttribute.Initializer).Text);
        var dashedAttribute = Assert.IsType<JsxAttributeSyntax>(attributes[1]);
        Assert.Equal("data-test-id", Assert.IsType<IdentifierNameSyntax>(dashedAttribute.Name).Value);
        Assert.Equal("\"raw\\value\"", Assert.IsType<LiteralExpressionSyntax>(dashedAttribute.Initializer).Text);
        var spread = Assert.IsType<JsxSpreadAttributeSyntax>(attributes[2]);
        Assert.Equal("props", Assert.IsType<IdentifierExpressionSyntax>(spread.Expression).Value);
        var titleAttribute = Assert.IsType<JsxAttributeSyntax>(attributes[3]);
        var titleExpression = Assert.IsType<JsxExpressionSyntax>(titleAttribute.Initializer);
        Assert.Equal("title", Assert.IsType<IdentifierExpressionSyntax>(titleExpression.Expression).Value);
        var iconAttribute = Assert.IsType<JsxAttributeSyntax>(attributes[4]);
        var icon = Assert.IsType<JsxSelfClosingElementSyntax>(iconAttribute.Initializer);
        Assert.Equal("Icon", Assert.IsType<IdentifierNameSyntax>(icon.TagName).Value);
        var sizeAttribute = Assert.IsType<JsxAttributeSyntax>(Assert.Single(icon.Attributes.Properties));
        Assert.Equal("16", Assert.IsType<JsxExpressionSyntax>(sizeAttribute.Initializer).Expression!.Text);

        var selfClosing = section.Children.OfType<JsxSelfClosingElementSyntax>().ToArray();
        Assert.Equal(3, selfClosing.Length);
        var button = selfClosing[0];
        var buttonTag = Assert.IsType<PropertyAccessExpressionSyntax>(button.TagName);
        Assert.Equal("UI", Assert.IsType<IdentifierNameSyntax>(buttonTag.Expression).Value);
        Assert.Equal("Button", buttonTag.Name.Value);
        Assert.Equal(2, button.Attributes.Properties.Count);
        Assert.Null(Assert.IsType<JsxAttributeSyntax>(button.Attributes.Properties[0]).Initializer);
        var onClick = Assert.IsType<JsxAttributeSyntax>(button.Attributes.Properties[1]);
        var arrow = Assert.IsType<ArrowFunctionSyntax>(Assert.IsType<JsxExpressionSyntax>(onClick.Initializer).Expression);
        Assert.IsType<CallExpressionSyntax>(arrow.Body);

        var comment = Assert.Single(section.Children.OfType<JsxExpressionSyntax>(), expression => expression.Expression is null);
        Assert.Null(comment.Expression);

        var fragment = Assert.Single(section.Children.OfType<JsxFragmentSyntax>());
        Assert.Equal("text ", Assert.IsType<JsxTextSyntax>(fragment.Children[0]).Value);
        var mapped = Assert.IsType<JsxExpressionSyntax>(fragment.Children[1]);
        var mapCall = Assert.IsType<CallExpressionSyntax>(mapped.Expression);
        var mapArrow = Assert.IsType<ArrowFunctionSyntax>(Assert.Single(mapCall.Arguments));
        var listItem = Assert.IsType<JsxElementSyntax>(mapArrow.Body);
        Assert.Equal("li", Assert.IsType<IdentifierNameSyntax>(listItem.OpeningElement.TagName).Value);

        var namespacedTag = Assert.IsType<JsxNamespacedNameSyntax>(selfClosing[1].TagName);
        Assert.Equal("svg", namespacedTag.Namespace.Value);
        Assert.Equal("path", namespacedTag.Name.Value);
        var namespacedAttribute = Assert.IsType<JsxAttributeSyntax>(Assert.Single(selfClosing[1].Attributes.Properties));
        var namespacedAttributeName = Assert.IsType<JsxNamespacedNameSyntax>(namespacedAttribute.Name);
        Assert.Equal("xlink", namespacedAttributeName.Namespace.Value);
        Assert.Equal("href", namespacedAttributeName.Name.Value);

        var genericBox = selfClosing[2];
        Assert.Equal("Box", Assert.IsType<IdentifierNameSyntax>(genericBox.TagName).Value);
        Assert.Equal(SyntaxKind.StringType, Assert.Single(genericBox.TypeArguments).Kind);

        var explicitDiagnostics = new DiagnosticBag();
        var explicitFile = Parser.ParseSourceFile(SourceText.FromString("const el = <div />;"), explicitDiagnostics, isJsx: true);
        Assert.Empty(explicitDiagnostics.Diagnostics);
        var explicitDeclaration = Assert.IsType<VariableStatementSyntax>(Assert.Single(explicitFile.Statements));
        Assert.IsType<JsxSelfClosingElementSyntax>(explicitDeclaration.DeclarationList.Declarations[0].Initializer);
    }

    [Fact]
    public void RecoversFromMismatchedUnclosedAndMultipleRootJsxElements()
    {
        const string text =
            "const a = <div><span /></span>;\n" +
            "const b = <section><p>text</section>;\n" +
            "const c = <a /><b />;\n" +
            "const d = <unclosed>;\n";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text, "Broken.tsx"), diagnostics);

        Assert.Equal(4, file.Statements.Count);
        Assert.Contains(diagnostics.Diagnostics, static diagnostic => diagnostic.Code == 17002);
        Assert.Contains(diagnostics.Diagnostics, static diagnostic => diagnostic.Code == 17008);
        Assert.Contains(diagnostics.Diagnostics, static diagnostic => diagnostic.Code == 2657);
        Assert.Contains(diagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1005);

        var first = Assert.IsType<JsxElementSyntax>(
            Assert.IsType<VariableStatementSyntax>(file.Statements[0]).DeclarationList.Declarations[0].Initializer);
        Assert.Equal("div", Assert.IsType<IdentifierNameSyntax>(first.OpeningElement.TagName).Value);
        Assert.Equal("span", Assert.IsType<IdentifierNameSyntax>(first.ClosingElement.TagName).Value);

        var second = Assert.IsType<JsxElementSyntax>(
            Assert.IsType<VariableStatementSyntax>(file.Statements[1]).DeclarationList.Declarations[0].Initializer);
        var repairedChild = Assert.IsType<JsxElementSyntax>(Assert.Single(second.Children));
        Assert.Equal("p", Assert.IsType<IdentifierNameSyntax>(repairedChild.OpeningElement.TagName).Value);
        Assert.Equal(0, repairedChild.ClosingElement.TagName.Span.Length);

        var multiple = Assert.IsType<BinaryExpressionSyntax>(
            Assert.IsType<VariableStatementSyntax>(file.Statements[2]).DeclarationList.Declarations[0].Initializer);
        Assert.Equal(SyntaxKind.CommaToken, multiple.OperatorToken);
        Assert.IsType<JsxSelfClosingElementSyntax>(multiple.Left);
        Assert.IsType<JsxSelfClosingElementSyntax>(multiple.Right);

        var unclosed = Assert.IsType<JsxElementSyntax>(
            Assert.IsType<VariableStatementSyntax>(file.Statements[3]).DeclarationList.Declarations[0].Initializer);
        Assert.Equal("unclosed", Assert.IsType<IdentifierNameSyntax>(unclosed.OpeningElement.TagName).Value);
    }

    [Fact]
    public void ValidatesCookedEscapesInStringsAndTaggedVersusUntaggedTemplates()
    {
        var validDiagnostics = new DiagnosticBag();
        Parser.ParseSourceFile(
            SourceText.FromString("""const ok = "\x41\u0042\u{1F600}\u{10FFFF}\0\n\\";"""),
            validDiagnostics);
        Assert.Empty(validDiagnostics.Diagnostics);

        var invalidStringDiagnostics = new DiagnosticBag();
        var invalidStringFile = Parser.ParseSourceFile(
            SourceText.FromString("""const bad = "\xG1 \u12 \u{110000} \u{123z} \123 \8 \u{}";"""),
            invalidStringDiagnostics);
        Assert.Single(invalidStringFile.Statements);
        Assert.Contains(invalidStringDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1125);
        Assert.Contains(invalidStringDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1198);
        Assert.Contains(invalidStringDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1199);
        Assert.Contains(invalidStringDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1487);
        Assert.Contains(invalidStringDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1488);
        Assert.Contains(invalidStringDiagnostics.Diagnostics, static diagnostic => diagnostic.Message.Contains("\\x53", StringComparison.Ordinal));

        var taggedDiagnostics = new DiagnosticBag();
        Parser.ParseSourceFile(
            SourceText.FromString("""
                const plainTag = tag`\xZZ \8 \u{110000}`;
                const nestedTag = tag`\8 ${value} \xZZ`;
                """),
            taggedDiagnostics);
        Assert.Empty(taggedDiagnostics.Diagnostics);

        var untaggedDiagnostics = new DiagnosticBag();
        Parser.ParseSourceFile(SourceText.FromString("""const plain = `\8 ${value} \xZZ`;"""), untaggedDiagnostics);
        Assert.Contains(untaggedDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1488);
        Assert.Contains(untaggedDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1125);

        var eofDiagnostics = new DiagnosticBag();
        Parser.ParseSourceFile(SourceText.FromString("const broken = \"\\u{123"), eofDiagnostics);
        Assert.Contains(eofDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1126);

        var continuationDiagnostics = new DiagnosticBag();
        Parser.ParseSourceFile(SourceText.FromString("const continued = \"a\\\r\nb\";"), continuationDiagnostics);
        Assert.Empty(continuationDiagnostics.Diagnostics);
    }
}
