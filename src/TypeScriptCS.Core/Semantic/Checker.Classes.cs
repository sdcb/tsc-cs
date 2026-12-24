using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly Dictionary<ClassDeclarationSyntax, IReadOnlyList<string>> _classDeclarationNamespacePaths =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _resolvingClassStaticThisProperties =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _checkedInstanceFieldInitializerDiagnostics =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _checkedStaticFieldInitializerDiagnostics =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassExpressionSyntax> _checkedClassExpressionSuperCalls =
        new(SyntaxIdentityComparer<ClassExpressionSyntax>.Instance);
    private readonly HashSet<ClassExpressionSyntax> _checkedClassExpressionMethodBodies =
        new(SyntaxIdentityComparer<ClassExpressionSyntax>.Instance);
    private readonly List<SyntaxNode> _enclosingClassBodies = [];
    private readonly Dictionary<SyntaxNode, SyntaxNode> _classBodiesByMember =
        new(ReferenceEqualityComparer.Instance);
    private int _activeClassBodyDepth;

    private void CheckClassDeclarations()
    {
        SyncTypeRelationStrictness();
        CheckInterfaceImplicitAnyDeclarations(_sourceFile.Statements);
        CheckForInOfTypeAnnotationGrammar(_sourceFile.Statements);
        CheckDeclarationGrammar(_sourceFile.Statements);

        if (_module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CheckPrivateIdentifierAssignmentsOutsideClassBodies();
        PrepareClassHeritageDeclarations();

        foreach (var statement in _sourceFile.Statements)
        {
            CheckClassDeclarationStatement(statement, [], inAmbientContext: false);
        }

        if (_classHeritageDeclarationOrder is not null)
        {
            foreach (var declaration in _classHeritageDeclarationOrder)
            {
                CheckClassHeritageDeclarationDiagnostics(declaration);
            }
        }
    }

    private void CheckForInOfTypeAnnotationGrammar(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case ForOfStatementSyntax forOf:
                    CheckForInOfDeclarationTypeAnnotation(forOf.InitializerDeclaration, isForOf: true);
                    CheckForInOfTypeAnnotationGrammar([forOf.Statement]);
                    break;
                case ForInStatementSyntax forIn:
                    CheckForInOfDeclarationTypeAnnotation(forIn.InitializerDeclaration, isForOf: false);
                    CheckForInOfTypeAnnotationGrammar([forIn.Statement]);
                    break;
                case BlockSyntax block:
                    CheckForInOfTypeAnnotationGrammar(block.Statements);
                    break;
                case FunctionDeclarationSyntax { Body: { } functionBody }:
                    CheckForInOfTypeAnnotationGrammar(functionBody.Statements);
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    foreach (var member in classDeclaration.Members)
                    {
                        switch (member)
                        {
                            case MethodDeclarationSyntax { Body: { } methodBody }:
                                CheckForInOfTypeAnnotationGrammar(methodBody.Statements);
                                break;
                            case ConstructorDeclarationSyntax { Body: { } constructorBody }:
                                CheckForInOfTypeAnnotationGrammar(constructorBody.Statements);
                                break;
                            case GetAccessorDeclarationSyntax { Body: { } getterBody }:
                                CheckForInOfTypeAnnotationGrammar(getterBody.Statements);
                                break;
                            case SetAccessorDeclarationSyntax { Body: { } setterBody }:
                                CheckForInOfTypeAnnotationGrammar(setterBody.Statements);
                                break;
                            case ClassStaticBlockDeclarationSyntax staticBlock:
                                CheckForInOfTypeAnnotationGrammar(staticBlock.Body.Statements);
                                break;
                        }
                    }

                    break;
                case IfStatementSyntax ifStatement:
                    CheckForInOfTypeAnnotationGrammar([ifStatement.ThenStatement]);
                    if (ifStatement.ElseStatement is not null)
                    {
                        CheckForInOfTypeAnnotationGrammar([ifStatement.ElseStatement]);
                    }

                    break;
                case WhileStatementSyntax whileStatement:
                    CheckForInOfTypeAnnotationGrammar([whileStatement.Statement]);
                    break;
                case DoStatementSyntax doStatement:
                    CheckForInOfTypeAnnotationGrammar([doStatement.Statement]);
                    break;
                case ForStatementSyntax forStatement:
                    CheckForInOfTypeAnnotationGrammar([forStatement.Statement]);
                    break;
                case SwitchStatementSyntax switchStatement:
                    foreach (var clause in switchStatement.Clauses)
                    {
                        CheckForInOfTypeAnnotationGrammar(clause.Statements);
                    }

                    break;
                case TryStatementSyntax tryStatement:
                    CheckForInOfTypeAnnotationGrammar(tryStatement.TryBlock.Statements);
                    if (tryStatement.CatchClause is not null)
                    {
                        CheckForInOfTypeAnnotationGrammar(tryStatement.CatchClause.Block.Statements);
                    }

                    if (tryStatement.FinallyBlock is not null)
                    {
                        CheckForInOfTypeAnnotationGrammar(tryStatement.FinallyBlock.Statements);
                    }

                    break;
                case ModuleDeclarationSyntax { ModuleBlock: { } moduleBlock }:
                    CheckForInOfTypeAnnotationGrammar(moduleBlock.Statements);
                    break;
            }
        }
    }

    private void CheckForInOfDeclarationTypeAnnotation(
        VariableDeclarationListSyntax? declarationList,
        bool isForOf)
    {
        if (declarationList is null ||
            declarationList.Declarations.Count != 1 ||
            declarationList.Declarations[0] is not { Initializer: null, Type: not null } declaration)
        {
            return;
        }

        var code = isForOf ? 2483 : 2404;
        Report(declaration.Span, code, DiagnosticMessages.Format(code));
    }

    private void CheckInterfaceImplicitAnyDeclarations(IReadOnlyList<StatementSyntax> statements)
    {
        if (!Strict)
        {
            return;
        }

        foreach (var statement in statements)
        {
            switch (statement)
            {
                case InterfaceDeclarationSyntax interfaceDeclaration:
                    foreach (var member in interfaceDeclaration.Members)
                    {
                        if (member is PropertySignatureSyntax property && property.Type is null)
                        {
                            Report(
                                property.Name.Span,
                                7008,
                                DiagnosticMessages.Format(7008, property.Name.Value, "any"));
                            continue;
                        }

                        if (member is MethodSignatureSyntax method &&
                            method.ReturnType is null &&
                            method.AccessorKind != AccessorKind.Set)
                        {
                            Report(
                                method.Name.Span,
                                7010,
                                DiagnosticMessages.Format(7010, method.Name.Value, "any"));
                        }
                    }

                    break;
                case ModuleDeclarationSyntax { ModuleBlock: { } moduleBlock }:
                    CheckInterfaceImplicitAnyDeclarations(moduleBlock.Statements);
                    break;
            }
        }
    }

    private void CheckClassStaticBlocks(ClassDeclarationSyntax classDeclaration)
    {
        RewriteClassScopeMissingMemberDiagnostics(classDeclaration);
        CheckClassDecoratorUseBeforeDeclaration(classDeclaration, inAmbientContext: false);
        CheckInstanceFieldInitializerPropertyAccesses(classDeclaration);
        var staticBlocks = classDeclaration.Members.OfType<ClassStaticBlockDeclarationSyntax>().ToArray();
        if (staticBlocks.Length == 0)
        {
            return;
        }

        var staticType = ResolveClassStaticThisType(
            classDeclaration,
            _resolver.CreateTypeArgumentMap(classDeclaration.TypeParameters));

        var previousActiveClassBodyDepth = _activeClassBodyDepth;
        var previousClassBodyCount = _enclosingClassBodies.Count;
        _activeClassBodyDepth++;
        _enclosingClassBodies.Add(classDeclaration);
        try
        {
            foreach (var staticBlock in staticBlocks)
            {
                // Each block uses the class static `this` type but has its own control-flow state.
                _flow = _flow.Clone();
                var previousThis = _currentThisType;
                var previousStaticBlockClass = _currentStaticBlockClass;
                var previousStaticBlockControlContext = _inStaticBlockControlContext;
                var previousEnumMemberInitializerContext = _inEnumMemberInitializerContext;
                _currentThisType = staticType;
                _currentStaticBlockClass = classDeclaration;
                _inStaticBlockControlContext = true;
                _inEnumMemberInitializerContext = false;
                _jumpContexts.Push(new JumpContext(JumpContextKind.FunctionBoundary));
                try
                {
                    var staticBlockResult = CheckStatement(staticBlock.Body);
                    _flow = MergeStates(staticBlockResult.Normals) ?? _flow;
                }
                finally
                {
                    _jumpContexts.Pop();
                    _currentThisType = previousThis;
                    _currentStaticBlockClass = previousStaticBlockClass;
                    _inStaticBlockControlContext = previousStaticBlockControlContext;
                    _inEnumMemberInitializerContext = previousEnumMemberInitializerContext;
                }
            }
        }
        finally
        {
            _enclosingClassBodies.RemoveRange(
                previousClassBodyCount,
                _enclosingClassBodies.Count - previousClassBodyCount);
            _activeClassBodyDepth = previousActiveClassBodyDepth;
        }
    }

    private void CheckStaticBlockPropertyAccess(PropertyAccessExpressionSyntax access)
    {
        // Mirrors checkPropertyNotUsedBeforeDeclaration in the pinned typescript-go checker:
        // direct `this.member` and `ClassName.member` reads in static blocks are checked in
        // source order against static field declarations.
        if (_currentStaticBlockClass is not { Name: { } className } classDeclaration)
        {
            return;
        }

        var targetsCurrentClass = access.Expression switch
        {
            ThisExpressionSyntax => true,
            IdentifierExpressionSyntax identifier when identifier.Value == className.Value =>
                IsCurrentClassValueReference(classDeclaration, className.Value),
            _ => false,
        };
        if (!targetsCurrentClass)
        {
            return;
        }

        var propertyName = Unquote(access.Name.Value);
        var property = classDeclaration.Members
            .OfType<PropertyDeclarationSyntax>()
            .FirstOrDefault(candidate =>
                (candidate.Modifiers & SyntaxModifiers.Static) != 0 &&
                Unquote(candidate.Name.Value) == propertyName);
        if (property is null ||
            property.IsOptional ||
            property.Name.Span.Start <= access.Name.Span.Start)
        {
            return;
        }

        Report(access.Name.Span, 2729, DiagnosticMessages.Format(2729, propertyName));
    }

    private bool IsCurrentClassValueReference(ClassDeclarationSyntax declaration, string name)
    {
        if (TryLookupLocalValue(name, out _))
        {
            return false;
        }

        return _values.TryGetValue(name, out var symbol) &&
               symbol.DeclarationTypeSymbol is ClassSymbol classSymbol &&
               ReferenceEquals(classSymbol.Declaration, declaration);
    }

    private void CheckPrivateIdentifierAccess(PropertyAccessExpressionSyntax access, TsType expressionType)
    {
        if (!access.Name.Value.StartsWith('#'))
        {
            return;
        }

        // Mirrors the private-identifier branch of checkPropertyAccessExpressionOrQualifiedName
        // in the pinned typescript-go checker: any-like receivers outside class bodies report
        // TS18016 before ordinary property lookup, while declared class types continue to TS2339.
        var type = TypeRelations.Materialize(expressionType);
        if (_enclosingClassBodies.Count == 0 && IsAnyLikePrivateIdentifierReceiver(type))
        {
            Report(
                access.Name.Span,
                18016,
                DiagnosticMessages.Format(18016));
            return;
        }

        if (type is not ObjectType objectType)
        {
            return;
        }

        var declaredProperty = objectType.Properties.FirstOrDefault(
            property => property.Name == access.Name.Value);
        if (declaredProperty is null)
        {
            return;
        }

        var declaringClassBody = declaredProperty.Declaration is { } declaration
            ? FindPrivateIdentifierDeclaringClassBody(declaration)
            : null;
        if (declaringClassBody is not null &&
            _enclosingClassBodies.Any(body => ReferenceEquals(body, declaringClassBody)))
        {
            return;
        }

        var declaringClassName = GetClassBodyName(declaringClassBody) ?? objectType.Name;
        if (declaringClassName is null)
        {
            return;
        }

        Report(
            access.Name.Span,
            18013,
            DiagnosticMessages.Format(18013, access.Name.Value, declaringClassName));
    }

    private SyntaxNode? FindPrivateIdentifierDeclaringClassBody(SyntaxNode memberDeclaration)
    {
        if (_classBodiesByMember.TryGetValue(memberDeclaration, out var classBody))
        {
            return classBody;
        }

        if (_classHeritageDeclarationOrder is { } declarations)
        {
            foreach (var declaration in declarations)
            {
                if (declaration.Members.Any(member => ReferenceEquals(member, memberDeclaration)))
                {
                    return declaration;
                }
            }
        }

        return null;
    }

    private static string? GetClassBodyName(SyntaxNode? classBody) => classBody switch
    {
        ClassDeclarationSyntax declaration => declaration.Name?.Value,
        ClassExpressionSyntax expression => expression.Name?.Value,
        _ => null,
    };

    private bool IsAnyLikePrivateIdentifierReceiver(TsType type) =>
        type.IsAny || type is ErrorType || ContainsAnyType(type);

    private void CheckPrivateIdentifierAssignmentsOutsideClassBodies()
    {
        // Assignment targets bypass CheckPropertyAccessWithBase, so mirror the same pinned
        // checker branch during a prepass for private identifiers outside class bodies.
        if (!_sourceFile.Source.Bytes.Contains((byte)'#'))
        {
            return;
        }

        foreach (var statement in _sourceFile.Statements)
        {
            ScanPrivateIdentifierAssignmentsInStatement(statement, [], localNames: null);
        }
    }

    private void ScanPrivateIdentifierAssignmentsInStatement(
        StatementSyntax statement,
        IReadOnlyList<string> namespacePath,
        IReadOnlySet<string>? localNames)
    {
        switch (statement)
        {
            case ClassDeclarationSyntax:
                // Private identifiers in a class body are lexically scoped to that class.
                return;
            case FunctionDeclarationSyntax function:
                if (function.Body is null)
                {
                    return;
                }

                var functionLocals = CreatePrivateAccessLocalNames(localNames, function.Parameters, function.Body);
                foreach (var child in function.Body.Statements)
                {
                    ScanPrivateIdentifierAssignmentsInStatement(child, namespacePath, functionLocals);
                }

                return;
            case ModuleDeclarationSyntax { ModuleBlock: { } moduleBlock } module:
                var nestedPath = module.Name is IdentifierNameSyntax moduleName
                    ? (namespacePath.Count == 0 ? [moduleName.Value] : [.. namespacePath, moduleName.Value])
                    : namespacePath;
                var pushedScopes = nestedPath.Count == 0 ? 0 : _resolver.PushNamespaceScopes(nestedPath);
                try
                {
                    foreach (var nested in moduleBlock.Statements)
                    {
                        ScanPrivateIdentifierAssignmentsInStatement(nested, nestedPath, localNames);
                    }
                }
                finally
                {
                    if (pushedScopes > 0)
                    {
                        _resolver.PopNamespaceScopes(pushedScopes);
                    }
                }

                return;
            case BlockSyntax block:
                foreach (var child in block.Statements)
                {
                    ScanPrivateIdentifierAssignmentsInStatement(child, namespacePath, localNames);
                }

                return;
            case VariableStatementSyntax variableStatement:
                foreach (var declaration in variableStatement.DeclarationList.Declarations)
                {
                    ScanPrivateIdentifierAssignmentsInExpression(declaration.Initializer, localNames);
                }

                return;
            case ExpressionStatementSyntax expressionStatement:
                ScanPrivateIdentifierAssignmentsInExpression(expressionStatement.Expression, localNames);
                return;
            case ReturnStatementSyntax returnStatement:
                ScanPrivateIdentifierAssignmentsInExpression(returnStatement.Expression, localNames);
                return;
            case IfStatementSyntax ifStatement:
                ScanPrivateIdentifierAssignmentsInExpression(ifStatement.Condition, localNames);
                ScanPrivateIdentifierAssignmentsInStatement(ifStatement.ThenStatement, namespacePath, localNames);
                if (ifStatement.ElseStatement is not null)
                {
                    ScanPrivateIdentifierAssignmentsInStatement(ifStatement.ElseStatement, namespacePath, localNames);
                }

                return;
            case WhileStatementSyntax whileStatement:
                ScanPrivateIdentifierAssignmentsInExpression(whileStatement.Condition, localNames);
                ScanPrivateIdentifierAssignmentsInStatement(whileStatement.Statement, namespacePath, localNames);
                return;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerDeclaration is { } initializerDeclaration)
                {
                    foreach (var declaration in initializerDeclaration.Declarations)
                    {
                        ScanPrivateIdentifierAssignmentsInExpression(declaration.Initializer, localNames);
                    }
                }

                ScanPrivateIdentifierAssignmentsInExpression(forStatement.InitializerExpression, localNames);
                ScanPrivateIdentifierAssignmentsInExpression(forStatement.Condition, localNames);
                ScanPrivateIdentifierAssignmentsInExpression(forStatement.Incrementor, localNames);
                ScanPrivateIdentifierAssignmentsInStatement(forStatement.Statement, namespacePath, localNames);
                return;
            case ForInStatementSyntax forInStatement:
                ScanPrivateIdentifierAssignmentsInExpression(forInStatement.InitializerExpression, localNames);
                ScanPrivateIdentifierAssignmentsInExpression(forInStatement.Expression, localNames);
                ScanPrivateIdentifierAssignmentsInStatement(forInStatement.Statement, namespacePath, localNames);
                return;
            case ForOfStatementSyntax forOfStatement:
                ScanPrivateIdentifierAssignmentsInExpression(forOfStatement.InitializerExpression, localNames);
                ScanPrivateIdentifierAssignmentsInExpression(forOfStatement.Expression, localNames);
                ScanPrivateIdentifierAssignmentsInStatement(forOfStatement.Statement, namespacePath, localNames);
                return;
            case DoStatementSyntax doStatement:
                ScanPrivateIdentifierAssignmentsInStatement(doStatement.Statement, namespacePath, localNames);
                ScanPrivateIdentifierAssignmentsInExpression(doStatement.Condition, localNames);
                return;
            case ThrowStatementSyntax throwStatement:
                ScanPrivateIdentifierAssignmentsInExpression(throwStatement.Expression, localNames);
                return;
            case LabeledStatementSyntax labeledStatement:
                ScanPrivateIdentifierAssignmentsInStatement(labeledStatement.Statement, namespacePath, localNames);
                return;
            case WithStatementSyntax withStatement:
                ScanPrivateIdentifierAssignmentsInExpression(withStatement.Expression, localNames);
                ScanPrivateIdentifierAssignmentsInStatement(withStatement.Statement, namespacePath, localNames);
                return;
            case SwitchStatementSyntax switchStatement:
                ScanPrivateIdentifierAssignmentsInExpression(switchStatement.Expression, localNames);
                foreach (var clause in switchStatement.Clauses)
                {
                    if (clause is CaseClauseSyntax caseClause)
                    {
                        ScanPrivateIdentifierAssignmentsInExpression(caseClause.Expression, localNames);
                    }

                    foreach (var child in clause.Statements)
                    {
                        ScanPrivateIdentifierAssignmentsInStatement(child, namespacePath, localNames);
                    }
                }

                return;
            case TryStatementSyntax tryStatement:
                ScanPrivateIdentifierAssignmentsInStatement(tryStatement.TryBlock, namespacePath, localNames);
                if (tryStatement.CatchClause is { } catchClause)
                {
                    var catchLocals = localNames is null
                        ? new HashSet<string>(StringComparer.Ordinal)
                        : new HashSet<string>(localNames, StringComparer.Ordinal);
                    if (catchClause.VariableDeclaration is { } catchDeclaration)
                    {
                        CollectBindingNames(catchDeclaration.Name, catchLocals);
                    }

                    ScanPrivateIdentifierAssignmentsInStatement(catchClause.Block, namespacePath, catchLocals);
                }

                if (tryStatement.FinallyBlock is not null)
                {
                    ScanPrivateIdentifierAssignmentsInStatement(tryStatement.FinallyBlock, namespacePath, localNames);
                }

                return;
            case EnumDeclarationSyntax enumDeclaration:
                foreach (var member in enumDeclaration.Members)
                {
                    ScanPrivateIdentifierAssignmentsInExpression(member.Initializer, localNames);
                }

                return;
            case ExportAssignmentSyntax exportAssignment:
                ScanPrivateIdentifierAssignmentsInExpression(exportAssignment.Expression, localNames);
                return;
        }
    }

    private void ScanPrivateIdentifierAssignmentsInExpression(
        ExpressionSyntax? expression,
        IReadOnlySet<string>? localNames)
    {
        var stack = new Stack<(ExpressionSyntax? Expression, IReadOnlySet<string>? LocalNames)>();
        stack.Push((expression, localNames));
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            var currentExpression = current.Expression;
            while (currentExpression is ParenthesizedExpressionSyntax parenthesized)
            {
                currentExpression = parenthesized.Expression;
            }

            var currentLocalNames = current.LocalNames;
            switch (currentExpression)
            {
                case null:
                    break;
                case AssignmentExpressionSyntax assignment:
                    ScanPrivateIdentifierAssignmentTarget(assignment.Left, currentLocalNames);
                    stack.Push((assignment.Right, currentLocalNames));
                    stack.Push((assignment.Left, currentLocalNames));
                    break;
                case BinaryExpressionSyntax binary:
                    stack.Push((binary.Right, currentLocalNames));
                    stack.Push((binary.Left, currentLocalNames));
                    break;
                case ConditionalExpressionSyntax conditional:
                    stack.Push((conditional.WhenFalse, currentLocalNames));
                    stack.Push((conditional.WhenTrue, currentLocalNames));
                    stack.Push((conditional.Condition, currentLocalNames));
                    break;
                case PrefixUnaryExpressionSyntax prefix:
                    stack.Push((prefix.Operand, currentLocalNames));
                    break;
                case PostfixUnaryExpressionSyntax postfix:
                    stack.Push((postfix.Operand, currentLocalNames));
                    break;
                case PropertyAccessExpressionSyntax propertyAccess:
                    stack.Push((propertyAccess.Expression, currentLocalNames));
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    stack.Push((elementAccess.ArgumentExpression, currentLocalNames));
                    stack.Push((elementAccess.Expression, currentLocalNames));
                    break;
                case CallExpressionSyntax call:
                    for (var i = call.Arguments.Count - 1; i >= 0; i--)
                    {
                        stack.Push((call.Arguments[i], currentLocalNames));
                    }

                    stack.Push((call.Expression, currentLocalNames));
                    break;
                case NewExpressionSyntax newExpression:
                    for (var i = newExpression.Arguments.Count - 1; i >= 0; i--)
                    {
                        stack.Push((newExpression.Arguments[i], currentLocalNames));
                    }

                    stack.Push((newExpression.Expression, currentLocalNames));
                    break;
                case ArrayLiteralExpressionSyntax arrayLiteral:
                    for (var i = arrayLiteral.Elements.Count - 1; i >= 0; i--)
                    {
                        stack.Push((arrayLiteral.Elements[i], currentLocalNames));
                    }

                    break;
                case SpreadElementSyntax spread:
                    stack.Push((spread.Expression, currentLocalNames));
                    break;
                case ObjectLiteralExpressionSyntax objectLiteral:
                    for (var i = objectLiteral.Properties.Count - 1; i >= 0; i--)
                    {
                        var element = objectLiteral.Properties[i];
                        if (element is PropertyAssignmentSyntax { Name: ComputedPropertyNameSyntax computed })
                        {
                            stack.Push((computed.Expression, currentLocalNames));
                        }

                        switch (element)
                        {
                            case PropertyAssignmentSyntax propertyAssignment:
                                stack.Push((propertyAssignment.Initializer, currentLocalNames));
                                break;
                            case ShorthandPropertyAssignmentSyntax { Initializer: { } shorthandInitializer }:
                                stack.Push((shorthandInitializer, currentLocalNames));
                                break;
                            case SpreadAssignmentSyntax spreadAssignment:
                                stack.Push((spreadAssignment.Expression, currentLocalNames));
                                break;
                        }
                    }

                    break;
                case AsExpressionSyntax assertion:
                    stack.Push((assertion.Expression, currentLocalNames));
                    break;
                case TypeAssertionExpressionSyntax typeAssertion:
                    stack.Push((typeAssertion.Expression, currentLocalNames));
                    break;
                case NonNullExpressionSyntax nonNull:
                    stack.Push((nonNull.Expression, currentLocalNames));
                    break;
                case InstantiationExpressionSyntax instantiation:
                    stack.Push((instantiation.Expression, currentLocalNames));
                    break;
                case TemplateExpressionSyntax template:
                    for (var i = template.Spans.Count - 1; i >= 0; i--)
                    {
                        stack.Push((template.Spans[i].Expression, currentLocalNames));
                    }

                    break;
                case TaggedTemplateExpressionSyntax tagged:
                    stack.Push((tagged.Template, currentLocalNames));
                    stack.Push((tagged.Tag, currentLocalNames));
                    break;
                case YieldExpressionSyntax yieldExpression:
                    stack.Push((yieldExpression.Expression, currentLocalNames));
                    break;
                case ArrowFunctionSyntax arrow:
                    var arrowLocals = CreatePrivateAccessLocalNames(currentLocalNames, arrow.Parameters, arrow.Body);
                    if (arrow.Body is BlockSyntax arrowBlock)
                    {
                        foreach (var child in arrowBlock.Statements)
                        {
                            ScanPrivateIdentifierAssignmentsInStatement(child, [], arrowLocals);
                        }
                    }
                    else if (arrow.Body is ExpressionSyntax arrowExpression)
                    {
                        stack.Push((arrowExpression, arrowLocals));
                    }

                    break;
                case FunctionExpressionSyntax functionExpression:
                    var function = functionExpression.Declaration;
                    if (function.Body is { } functionBody)
                    {
                        var functionLocals = CreatePrivateAccessLocalNames(currentLocalNames, function.Parameters, functionBody);
                        foreach (var child in functionBody.Statements)
                        {
                            ScanPrivateIdentifierAssignmentsInStatement(child, [], functionLocals);
                        }
                    }

                    break;
                case JsxExpressionSyntax jsxExpression:
                    stack.Push((jsxExpression.Expression, currentLocalNames));
                    break;
                case JsxElementSyntax jsxElement:
                    for (var i = jsxElement.Children.Count - 1; i >= 0; i--)
                    {
                        stack.Push((jsxElement.Children[i], currentLocalNames));
                    }

                    stack.Push((jsxElement.OpeningElement.Attributes, currentLocalNames));
                    break;
                case JsxSelfClosingElementSyntax jsxSelfClosing:
                    stack.Push((jsxSelfClosing.Attributes, currentLocalNames));
                    break;
                case JsxFragmentSyntax jsxFragment:
                    for (var i = jsxFragment.Children.Count - 1; i >= 0; i--)
                    {
                        stack.Push((jsxFragment.Children[i], currentLocalNames));
                    }

                    break;
                case JsxAttributesSyntax jsxAttributes:
                    for (var i = jsxAttributes.Attributes.Count - 1; i >= 0; i--)
                    {
                        switch (jsxAttributes.Attributes[i])
                        {
                            case JsxAttributeSyntax { Initializer: { } initializer }:
                                stack.Push((initializer, currentLocalNames));
                                break;
                            case JsxSpreadAttributeSyntax jsxSpread:
                                stack.Push((jsxSpread.Expression, currentLocalNames));
                                break;
                        }
                    }

                    break;
            }
        }
    }

    private void ScanPrivateIdentifierAssignmentTarget(
        ExpressionSyntax expression,
        IReadOnlySet<string>? localNames)
    {
        var stack = new Stack<ExpressionSyntax>();
        stack.Push(expression);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            while (current is ParenthesizedExpressionSyntax parenthesized)
            {
                current = parenthesized.Expression;
            }

            switch (current)
            {
                case PropertyAccessExpressionSyntax propertyAccess:
                    if (propertyAccess.Name.Value.StartsWith('#') &&
                        IsAnyLikePrivateIdentifierAssignmentReceiver(propertyAccess.Expression, localNames))
                    {
                        Report(
                            propertyAccess.Name.Span,
                            18016,
                            DiagnosticMessages.Format(18016));
                    }

                    stack.Push(propertyAccess.Expression);
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    stack.Push(elementAccess.Expression);
                    break;
                case ObjectLiteralExpressionSyntax objectLiteral:
                    for (var i = objectLiteral.Properties.Count - 1; i >= 0; i--)
                    {
                        switch (objectLiteral.Properties[i])
                        {
                            case PropertyAssignmentSyntax propertyAssignment:
                                stack.Push(propertyAssignment.Initializer);
                                break;
                            case SpreadAssignmentSyntax spreadAssignment:
                                stack.Push(spreadAssignment.Expression);
                                break;
                        }
                    }

                    break;
                case ArrayLiteralExpressionSyntax arrayLiteral:
                    for (var i = arrayLiteral.Elements.Count - 1; i >= 0; i--)
                    {
                        stack.Push(arrayLiteral.Elements[i]);
                    }

                    break;
                case SpreadElementSyntax spread:
                    stack.Push(spread.Expression);
                    break;
            }
        }
    }

    private bool IsAnyLikePrivateIdentifierAssignmentReceiver(
        ExpressionSyntax expression,
        IReadOnlySet<string>? localNames)
    {
        if (localNames is not null &&
            localNames.Count > 0 &&
            PrivateIdentifierReceiverUsesBlockedLocal(expression, localNames))
        {
            return false;
        }

        var previousFlow = _flow;
        var previousThis = _currentThisType;
        _flow = previousFlow.Clone();
        _currentThisType = null;
        _diagnosticSuppressionDepth++;
        try
        {
            var receiverType = TypeRelations.Materialize(CheckExpression(expression));
            return IsAnyLikePrivateIdentifierReceiver(receiverType);
        }
        finally
        {
            _diagnosticSuppressionDepth--;
            _currentThisType = previousThis;
            _flow = previousFlow;
        }
    }

    private static bool PrivateIdentifierReceiverUsesBlockedLocal(
        ExpressionSyntax expression,
        IReadOnlySet<string> localNames)
    {
        var stack = new Stack<ExpressionSyntax>();
        stack.Push(expression);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            while (current is ParenthesizedExpressionSyntax parenthesized)
            {
                current = parenthesized.Expression;
            }

            switch (current)
            {
                case IdentifierExpressionSyntax identifier:
                    if (localNames.Contains(identifier.Value))
                    {
                        return true;
                    }

                    break;
                case PropertyAccessExpressionSyntax propertyAccess:
                    stack.Push(propertyAccess.Expression);
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    stack.Push(elementAccess.ArgumentExpression);
                    stack.Push(elementAccess.Expression);
                    break;
                case CallExpressionSyntax call:
                    for (var i = call.Arguments.Count - 1; i >= 0; i--)
                    {
                        stack.Push(call.Arguments[i]);
                    }

                    stack.Push(call.Expression);
                    break;
                case NewExpressionSyntax newExpression:
                    for (var i = newExpression.Arguments.Count - 1; i >= 0; i--)
                    {
                        stack.Push(newExpression.Arguments[i]);
                    }

                    stack.Push(newExpression.Expression);
                    break;
                case BinaryExpressionSyntax binary:
                    stack.Push(binary.Right);
                    stack.Push(binary.Left);
                    break;
                case AssignmentExpressionSyntax assignment:
                    stack.Push(assignment.Right);
                    stack.Push(assignment.Left);
                    break;
                case ConditionalExpressionSyntax conditional:
                    stack.Push(conditional.WhenFalse);
                    stack.Push(conditional.WhenTrue);
                    stack.Push(conditional.Condition);
                    break;
                case PrefixUnaryExpressionSyntax prefix:
                    stack.Push(prefix.Operand);
                    break;
                case PostfixUnaryExpressionSyntax postfix:
                    stack.Push(postfix.Operand);
                    break;
                case AsExpressionSyntax assertion:
                    stack.Push(assertion.Expression);
                    break;
                case TypeAssertionExpressionSyntax typeAssertion:
                    stack.Push(typeAssertion.Expression);
                    break;
                case NonNullExpressionSyntax nonNull:
                    stack.Push(nonNull.Expression);
                    break;
                case InstantiationExpressionSyntax instantiation:
                    stack.Push(instantiation.Expression);
                    break;
                case ArrayLiteralExpressionSyntax array:
                    for (var i = array.Elements.Count - 1; i >= 0; i--)
                    {
                        stack.Push(array.Elements[i]);
                    }

                    break;
                case SpreadElementSyntax spread:
                    stack.Push(spread.Expression);
                    break;
                case ObjectLiteralExpressionSyntax literal:
                    for (var i = literal.Properties.Count - 1; i >= 0; i--)
                    {
                        switch (literal.Properties[i])
                        {
                            case PropertyAssignmentSyntax { Name: ComputedPropertyNameSyntax computed } propertyAssignment:
                                stack.Push(propertyAssignment.Initializer);
                                stack.Push(computed.Expression);
                                break;
                            case PropertyAssignmentSyntax propertyAssignment:
                                stack.Push(propertyAssignment.Initializer);
                                break;
                            case ShorthandPropertyAssignmentSyntax { Initializer: { } shorthandInitializer }:
                                stack.Push(shorthandInitializer);
                                break;
                            case SpreadAssignmentSyntax spreadAssignment:
                                stack.Push(spreadAssignment.Expression);
                                break;
                        }
                    }

                    break;
                case TemplateExpressionSyntax template:
                    for (var i = template.Spans.Count - 1; i >= 0; i--)
                    {
                        stack.Push(template.Spans[i].Expression);
                    }

                    break;
                case TaggedTemplateExpressionSyntax tagged:
                    stack.Push(tagged.Template);
                    stack.Push(tagged.Tag);
                    break;
                case YieldExpressionSyntax { Expression: { } yieldExpression }:
                    stack.Push(yieldExpression);
                    break;
                case ArrowFunctionSyntax or FunctionExpressionSyntax or ClassExpressionSyntax:
                    return true;
            }
        }

        return false;
    }

    private static HashSet<string> CreatePrivateAccessLocalNames(
        IReadOnlySet<string>? parent,
        IReadOnlyList<ParameterSyntax> parameters,
        SyntaxNode? body)
    {
        var names = parent is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(parent, StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            CollectBindingNames(parameter.Name, names);
        }

        if (body is BlockSyntax block)
        {
            CollectPrivateAccessStatementLocalNames(block, names);
        }

        return names;
    }

    private static void CollectPrivateAccessStatementLocalNames(StatementSyntax statement, HashSet<string> names)
    {
        switch (statement)
        {
            case BlockSyntax block:
                foreach (var child in block.Statements)
                {
                    CollectPrivateAccessStatementLocalNames(child, names);
                }

                break;
            case VariableStatementSyntax variableStatement:
                foreach (var declaration in variableStatement.DeclarationList.Declarations)
                {
                    CollectBindingNames(declaration.Name, names);
                }

                break;
            case FunctionDeclarationSyntax function:
                names.Add(function.Name.Value);
                break;
            case ClassDeclarationSyntax { Name: { } className }:
                names.Add(className.Value);
                break;
            case IfStatementSyntax ifStatement:
                CollectPrivateAccessStatementLocalNames(ifStatement.ThenStatement, names);
                if (ifStatement.ElseStatement is not null)
                {
                    CollectPrivateAccessStatementLocalNames(ifStatement.ElseStatement, names);
                }

                break;
            case WhileStatementSyntax whileStatement:
                CollectPrivateAccessStatementLocalNames(whileStatement.Statement, names);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerDeclaration is { } initializerDeclaration)
                {
                    foreach (var declaration in initializerDeclaration.Declarations)
                    {
                        CollectBindingNames(declaration.Name, names);
                    }
                }

                CollectPrivateAccessStatementLocalNames(forStatement.Statement, names);
                break;
            case ForInStatementSyntax forInStatement:
                if (forInStatement.InitializerDeclaration is { } forInDeclaration)
                {
                    foreach (var declaration in forInDeclaration.Declarations)
                    {
                        CollectBindingNames(declaration.Name, names);
                    }
                }

                CollectPrivateAccessStatementLocalNames(forInStatement.Statement, names);
                break;
            case ForOfStatementSyntax forOfStatement:
                if (forOfStatement.InitializerDeclaration is { } forOfDeclaration)
                {
                    foreach (var declaration in forOfDeclaration.Declarations)
                    {
                        CollectBindingNames(declaration.Name, names);
                    }
                }

                CollectPrivateAccessStatementLocalNames(forOfStatement.Statement, names);
                break;
            case DoStatementSyntax doStatement:
                CollectPrivateAccessStatementLocalNames(doStatement.Statement, names);
                break;
            case LabeledStatementSyntax labeledStatement:
                CollectPrivateAccessStatementLocalNames(labeledStatement.Statement, names);
                break;
            case WithStatementSyntax withStatement:
                CollectPrivateAccessStatementLocalNames(withStatement.Statement, names);
                break;
            case SwitchStatementSyntax switchStatement:
                foreach (var clause in switchStatement.Clauses)
                {
                    foreach (var child in clause.Statements)
                    {
                        CollectPrivateAccessStatementLocalNames(child, names);
                    }
                }

                break;
            case TryStatementSyntax tryStatement:
                CollectPrivateAccessStatementLocalNames(tryStatement.TryBlock, names);
                if (tryStatement.CatchClause is { } catchClause)
                {
                    if (catchClause.VariableDeclaration is { } catchDeclaration)
                    {
                        CollectBindingNames(catchDeclaration.Name, names);
                    }

                    CollectPrivateAccessStatementLocalNames(catchClause.Block, names);
                }

                if (tryStatement.FinallyBlock is not null)
                {
                    CollectPrivateAccessStatementLocalNames(tryStatement.FinallyBlock, names);
                }

                break;
        }
    }

    private void CheckClassDeclarationStatement(
        StatementSyntax statement,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext)
    {
        switch (statement)
        {
            case ClassDeclarationSyntax classDeclaration:
                _classDeclarationNamespacePaths[classDeclaration] = namespacePath;
                CheckLegacyAccessorDecoratorConflicts(classDeclaration);
                CheckClassFunctionDeclarationMerge(classDeclaration, namespacePath, inAmbientContext);
                var classSymbol = ResolveClassSymbol(namespacePath, classDeclaration);
                var pushedScopes = namespacePath.Count == 0 ? 0 : _resolver.PushNamespaceScopes(namespacePath);
                try
                {
                    CheckClassDeclaration(classDeclaration, classSymbol, inAmbientContext);
                }
                finally
                {
                    if (pushedScopes > 0)
                    {
                        _resolver.PopNamespaceScopes(pushedScopes);
                    }
                }

                break;
            case InterfaceDeclarationSyntax interfaceDeclaration:
                CheckInterfaceMemberDuplicates(interfaceDeclaration);
                CheckInterfaceDeclarationHeritage(interfaceDeclaration, namespacePath);
                break;
            case ModuleDeclarationSyntax module
                when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(module) is { } moduleBlock:
                var ambient = inAmbientContext || (module.Modifiers & SyntaxModifiers.Declare) != 0;
                var nestedPath = module.Name is IdentifierNameSyntax moduleName
                    ? (namespacePath.Count == 0 ? [moduleName.Value] : [.. namespacePath, moduleName.Value])
                    : namespacePath;
                foreach (var nested in moduleBlock.Statements)
                {
                    if (ambient)
                    {
                        if (nested is ClassDeclarationSyntax)
                        {
                            continue;
                        }

                        if (nested is ModuleDeclarationSyntax)
                        {
                            CheckAmbientClassDeclarationStatement(nested);
                            continue;
                        }
                    }

                    CheckClassDeclarationStatement(nested, nestedPath, ambient);
                }

                break;
        }
    }

    private void CheckInterfaceDeclarationHeritage(
        InterfaceDeclarationSyntax declaration,
        IReadOnlyList<string> namespacePath)
    {
        if (declaration.Extends.Count == 0 || declaration.Name.Value.Length == 0)
        {
            return;
        }

        InterfaceSymbol? interfaceSymbol;
        if (namespacePath.Count == 0)
        {
            interfaceSymbol = _types.TryGetValue(declaration.Name.Value, out var typeSymbol)
                ? typeSymbol as InterfaceSymbol
                : null;
        }
        else
        {
            var scope = _resolver.FindNamespaceScope(namespacePath);
            interfaceSymbol = scope is not null && scope.Types.TryGetValue(declaration.Name.Value, out var scopedType)
                ? scopedType as InterfaceSymbol
                : null;
        }

        if (interfaceSymbol is null)
        {
            return;
        }

        var pushedScopes = namespacePath.Count == 0 ? 0 : _resolver.PushNamespaceScopes(namespacePath);
        try
        {
            if (interfaceSymbol.Type is not ObjectType interfaceType)
            {
                return;
            }

            var environment = interfaceType.TypeArguments ?? _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
            var derivedDisplay = FormatInterfaceDisplayName(declaration);
            var properties = interfaceType.Properties;
            var indexSignatures = interfaceType.IndexSignatures;
            var callSignatures = interfaceType.CallSignatures;
            var constructSignatures = interfaceType.ConstructSignatures;
            var derivedType = new ObjectType(
                derivedDisplay,
                () => properties,
                environment,
                arrayElementType: interfaceType.ArrayElementType,
                isArrayDerived: interfaceType.IsArrayDerived,
                indexSignatures: indexSignatures,
                callSignatures: callSignatures,
                constructSignatures: constructSignatures);

            foreach (var extended in declaration.Extends)
            {
                var baseType = TypeRelations.Materialize(_resolver.ResolveType(extended, environment));
                if (baseType is ErrorType or PrimitiveType { DisplayName: "any" or "unknown" } or TypeParameterType or UnionType)
                {
                    continue;
                }

                if (TypeRelations.TryCheckAssignable(derivedType, baseType, out var failure))
                {
                    continue;
                }

                if (TryGetIncompatiblePropertyName(failure, out var incompatibleProperty) &&
                    !IsInterfaceMemberDeclared(interfaceSymbol, incompatibleProperty))
                {
                    // Pinned typescript-go runs base assignability checks only after
                    // checkInheritedPropertiesAreIdentical succeeds. A clash between two
                    // inherited members is reported as TS2320 and suppresses TS2430 for the
                    // declaration; inherited-only mismatches cannot otherwise occur here.
                    continue;
                }

                if (TryGetIncompatiblePropertyName(failure, out var failureProperty) &&
                    baseType is ObjectType heritageBase)
                {
                    var derivedProperty = FindProperty(interfaceType, failureProperty);
                    var baseProperty = FindProperty(heritageBase, failureProperty);
                    if (derivedProperty is not null &&
                        baseProperty is not null &&
                        !IsSignatureProperty(derivedProperty.Type) &&
                        !IsSignatureProperty(baseProperty.Type) &&
                        (HasOpaqueGenericRelation(derivedProperty.Type) || HasOpaqueGenericRelation(baseProperty.Type)))
                    {
                        // Generic conditional/mapped relation cases are being grown incrementally.
                        // Avoid emitting a speculative TS2430 until the underlying relation can
                        // prove the mismatch on the declaration's canonical type parameters.
                        continue;
                    }

                    if (TryCollapseSignatureReturnFailure(
                            failure,
                            failureProperty,
                            derivedProperty?.Type,
                            baseProperty?.Type,
                            out var collapsed))
                    {
                        failure = collapsed;
                    }
                }

                if (failure.Chain.Count > 0 &&
                    failure.Chain[0].StartsWith("  The types of '", StringComparison.Ordinal) &&
                    failure.Chain.Any(static line =>
                        line.Contains(" extends ", StringComparison.Ordinal) ||
                        line.Contains("[\"", StringComparison.Ordinal)))
                {
                    continue;
                }

                var message = DiagnosticMessages.Format(2430, derivedDisplay, baseType.DisplayName);
                if (failure.Chain.Count > 0)
                {
                    message += "\n" + string.Join("\n", failure.Chain);
                }

                Report(declaration.Name.Span, 2430, message);
            }
        }
        finally
        {
            if (pushedScopes > 0)
            {
                _resolver.PopNamespaceScopes(pushedScopes);
            }
        }
    }

    private static bool TryGetIncompatiblePropertyName(RelationFailure failure, out string propertyName)
    {
        const string prefix = "  Types of property '";
        if (failure.Chain.Count > 0 && failure.Chain[0].StartsWith(prefix, StringComparison.Ordinal))
        {
            var line = failure.Chain[0];
            var end = line.IndexOf('\'', prefix.Length);
            if (end > prefix.Length)
            {
                propertyName = line[prefix.Length..end];
                return true;
            }
        }

        propertyName = string.Empty;
        return false;
    }

    private static bool IsInterfaceMemberDeclared(InterfaceSymbol symbol, string propertyName)
    {
        foreach (var (declaration, _) in symbol.AllDeclarations)
        {
            foreach (var member in declaration.Members)
            {
                var name = member switch
                {
                    PropertySignatureSyntax property => Unquote(property.Name.Value),
                    MethodSignatureSyntax method => Unquote(method.Name.Value),
                    _ => null,
                };
                if (name == propertyName)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static TsProperty? FindProperty(ObjectType type, string name) =>
        type.Properties.FirstOrDefault(property => property.Name == name);

    private static bool IsSignatureProperty(TsType type) => type is FunctionType or ConstructorType;

    private static bool HasOpaqueGenericRelation(TsType type, int depth = 0)
    {
        if (depth > 8)
        {
            return true;
        }

        type = TypeRelations.Materialize(type);
        if (type is TypeParameterType or DeferredType or ConditionalType or MappedType)
        {
            return true;
        }

        if (type is ObjectType obj)
        {
            if (obj.TypeArguments is { Count: > 0 } typeArguments &&
                typeArguments.Values.Any(argument => HasOpaqueGenericRelation(argument, depth + 1)))
            {
                return true;
            }

            if (obj.GenericArguments is { Count: > 0 } genericArguments &&
                genericArguments.Any(argument => HasOpaqueGenericRelation(argument, depth + 1)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryCollapseSignatureReturnFailure(
        RelationFailure failure,
        string propertyName,
        TsType? derivedPropertyType,
        TsType? basePropertyType,
        out RelationFailure collapsed)
    {
        collapsed = failure;
        if (failure.Chain.Count < 3 ||
            failure.Chain[1].StartsWith("    Type '", StringComparison.Ordinal) is false ||
            failure.Chain[2].StartsWith("      Type '", StringComparison.Ordinal) is false)
        {
            return false;
        }

        var isConstruct = derivedPropertyType is ConstructorType && basePropertyType is ConstructorType;
        var isCall = derivedPropertyType is FunctionType && basePropertyType is FunctionType;
        if (!isConstruct && !isCall)
        {
            return false;
        }

        var lines = new List<string>(failure.Chain.Count - 1)
        {
            $"  The types returned by '{(isConstruct ? "new " : string.Empty)}{propertyName}(...)' are incompatible between these types.",
        };
        for (var i = 2; i < failure.Chain.Count; i++)
        {
            var line = failure.Chain[i];
            lines.Add(line.Length >= 2 ? line[2..] : line);
        }

        collapsed = new RelationFailure(failure.Message, lines, failure.PreferredCode);
        return true;
    }

    private static string FormatInterfaceDisplayName(InterfaceDeclarationSyntax declaration)
    {
        var name = declaration.Name.Value;
        return declaration.TypeParameters.Count == 0
            ? name
            : $"{name}<{string.Join(", ", declaration.TypeParameters.Select(static parameter => parameter.Name.Value))}>";
    }

    private void CheckClassFunctionDeclarationMerge(
        ClassDeclarationSyntax declaration,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext)
    {
        // Provenance: internal/checker/checker.go checkFunctionOrConstructorSymbolWorker.
        // A non-ambient class merged with a function is a grammar error, while an ambient
        // class and function share a value symbol with both construct and call signatures.
        if (declaration.Name is not { } name ||
            !TryResolveClassValueSymbol(namespacePath, name.Value, out var value) ||
            !ReferenceEquals(value.ClassDeclaration, declaration) ||
            value.FunctionDeclarations.Count == 0)
        {
            return;
        }

        if (inAmbientContext || (declaration.Modifiers & SyntaxModifiers.Declare) != 0)
        {
            return;
        }

        Report(
            name.Span,
            2813,
            DiagnosticMessages.Format(2813, name.Value));
        foreach (var function in value.FunctionDeclarations.OrderBy(static item => item.Span.Start))
        {
            Report(
                function.Name.Span,
                2814,
                DiagnosticMessages.Format(2814));
        }
    }

    private bool TryResolveClassValueSymbol(
        IReadOnlyList<string> namespacePath,
        string name,
        out ValueSymbol value)
    {
        if (namespacePath.Count == 0)
        {
            return _values.TryGetValue(name, out value!);
        }

        var scope = _resolver.FindNamespaceScope(namespacePath);
        if (scope is not null && scope.Values.TryGetValue(name, out var scopedValue))
        {
            value = scopedValue;
            return true;
        }

        value = null!;
        return false;
    }

    private ClassSymbol? ResolveClassSymbol(IReadOnlyList<string> namespacePath, ClassDeclarationSyntax declaration)
    {
        if (declaration.Name is not { } name)
        {
            return null;
        }

        if (namespacePath.Count == 0)
        {
            return _types.TryGetValue(name.Value, out var typeSymbol) ? typeSymbol as ClassSymbol : null;
        }

        var scope = _resolver.FindNamespaceScope(namespacePath);
        return scope is not null && scope.Types.TryGetValue(name.Value, out var scopedType)
            ? scopedType as ClassSymbol
            : null;
    }

    // Static methods and static blocks bind `this` to the constructor-side value type,
    // while instance methods and constructors keep using the instance object type.
    private TsType ResolveClassStaticThisType(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment)
    {
        var namespacePath = _classDeclarationNamespacePaths.TryGetValue(declaration, out var recordedPath)
            ? recordedPath
            : [];
        ValueSymbol? classValue = null;
        if (declaration.Name is { } className)
        {
            if (TryLookupValueIncludingGlobals(className.Value, out var candidate) &&
                IsClassValueForDeclaration(candidate, declaration))
            {
                classValue = candidate;
            }
            else if (TryResolveClassValueSymbol(namespacePath, className.Value, out candidate) &&
                     IsClassValueForDeclaration(candidate, declaration))
            {
                classValue = candidate;
            }
        }

        var classSymbol = classValue?.DeclarationTypeSymbol as ClassSymbol ??
            ResolveClassSymbol(namespacePath, declaration);
        if (classSymbol is not null && !ReferenceEquals(classSymbol.Declaration, declaration))
        {
            classSymbol = null;
        }

        if (classValue is not null && !classValue.IsTypeResolved)
        {
            ResolveValueSymbolType(classValue, topLevel: false);
        }

        var effectiveEnvironment = classSymbol?.Type is ObjectType { TypeArguments: { } instanceEnvironment }
            ? instanceEnvironment
            : environment;
        var valueType = classValue is not null
            ? TypeRelations.Materialize(classValue.Type) as ObjectType
            : null;
        var constructSignatures = valueType?.ConstructSignatures ?? [];
        if (constructSignatures.Count == 0 && classSymbol is not null)
        {
            var staticConstructor = new ConstructorType(
                ResolveClassConstructorParameters(declaration, effectiveEnvironment, null),
                classSymbol.Type,
                classSymbol.Name,
                TypeResolver.GetTypeParameters(effectiveEnvironment, declaration.TypeParameters));
            if ((declaration.Modifiers & SyntaxModifiers.Abstract) != 0)
            {
                ClassConstructSignatureMetadataStore.MarkAbstract(staticConstructor);
            }

            constructSignatures = [staticConstructor];
        }

        var displayName = classSymbol?.Name ?? declaration.Name?.Value ?? "anonymous";
        return new ObjectType(
            $"typeof {displayName}",
            () => ResolveClassStaticThisProperties(
                declaration,
                effectiveEnvironment,
                namespacePath,
                valueType),
            effectiveEnvironment,
            constructSignatures: constructSignatures,
            callSignatures: valueType?.CallSignatures,
            indexSignatures: valueType?.IndexSignatures ?? ResolveClassStaticIndexSignatures(declaration, effectiveEnvironment));
    }

    private static bool IsClassValueForDeclaration(ValueSymbol value, ClassDeclarationSyntax declaration) =>
        ReferenceEquals(value.ClassDeclaration, declaration) ||
        value.DeclarationTypeSymbol is ClassSymbol classSymbol &&
        ReferenceEquals(classSymbol.Declaration, declaration);

    private IReadOnlyList<TsProperty> ResolveClassStaticThisProperties(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        ObjectType? valueType)
    {
        if (!_resolvingClassStaticThisProperties.Add(declaration))
        {
            return [];
        }

        // Static member inference can re-enter this lazy resolver through `this`; suspend
        // the caller's `this` while the member set is being materialized.
        var previousThis = _currentThisType;
        _currentThisType = null;
        try
        {
            var properties = new List<TsProperty>();
            AppendClassStaticMembers(
                declaration,
                environment,
                namespacePath,
                valueType,
                properties,
                new HashSet<ClassDeclarationSyntax>(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance));
            return properties;
        }
        finally
        {
            _currentThisType = previousThis;
            _resolvingClassStaticThisProperties.Remove(declaration);
        }
    }

    private void AppendClassStaticMembers(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        ObjectType? valueType,
        List<TsProperty> properties,
        HashSet<ClassDeclarationSyntax> visited)
    {
        if (!visited.Add(declaration))
        {
            return;
        }

        try
        {
            foreach (var heritage in declaration.HeritageClauses
                .Where(static clause => clause.Token == SyntaxKind.ExtendsKeyword)
                .SelectMany(static clause => clause.Types))
            {
                var baseInfo = ResolveClassStaticBase(heritage, namespacePath);
                if (baseInfo is null)
                {
                    continue;
                }

                if (baseInfo.Declaration is not null)
                {
                    var baseArguments = heritage.TypeArguments
                        .Select(argument => _resolver.ResolveType(argument, environment))
                        .ToArray();
                    var baseEnvironment = baseInfo.Checker._resolver.CreateEnvironment(
                        baseInfo.Declaration.TypeParameters,
                        baseArguments);
                    baseInfo.Checker.AppendClassStaticMembers(
                        baseInfo.Declaration,
                        baseEnvironment,
                        baseInfo.NamespacePath,
                        baseInfo.ValueType,
                        properties,
                        visited);
                }
                else if (baseInfo.ValueType is { } baseValueType)
                {
                    foreach (var baseProperty in baseValueType.Properties)
                    {
                        SetClassStaticProperty(properties, baseProperty);
                    }
                }
            }

            var ownProperties = valueType is not null
                ? valueType.Properties
                : ResolveClassStaticProperties(declaration, environment);
            foreach (var property in ownProperties)
            {
                SetClassStaticProperty(properties, property);
            }

            AppendClassStaticAccessors(declaration, environment, properties);
        }
        finally
        {
            visited.Remove(declaration);
        }
    }

    private ResolvedClassStaticBase? ResolveClassStaticBase(
        ExpressionWithTypeArgumentsSyntax heritage,
        IReadOnlyList<string> namespacePath)
    {
        if (heritage.Expression is not IdentifierExpressionSyntax identifier)
        {
            return null;
        }

        var name = identifier.Value;
        for (var length = namespacePath.Count; length > 0; length--)
        {
            var scopedPath = namespacePath.Take(length).ToArray();
            var scope = _resolver.FindNamespaceScope(scopedPath);
            if (scope is not null && scope.Values.TryGetValue(name, out var namespaceValue))
            {
                return ResolveClassStaticBaseValue(namespaceValue, currentChecker: true, scopedPath);
            }
        }

        if (_values.TryGetValue(name, out var topLevelValue))
        {
            return ResolveClassStaticBaseValue(topLevelValue, currentChecker: true, []);
        }

        if (_libraries is not null && _libraries.TryGetValue(name, out var libraryValue))
        {
            return ResolveClassStaticBaseValue(libraryValue, currentChecker: false, []);
        }

        if (TryLookupProgramGlobalValue(name, out var globalValue))
        {
            return ResolveClassStaticBaseValue(globalValue, currentChecker: false, []);
        }

        return null;
    }

    private ResolvedClassStaticBase? ResolveClassStaticBaseValue(
        ValueSymbol value,
        bool currentChecker,
        IReadOnlyList<string> namespacePath)
    {
        if (currentChecker && value is ImportedValueSymbol imported && _linkContext is not null)
        {
            var resolution = _linkContext.ResolveImportedValue(imported);
            if (resolution.Owner is { } owner && resolution.Symbol is { } resolvedValue)
            {
                var ownerChecker = owner.Module.Checker;
                ownerChecker.ResolveValueSymbolType(resolvedValue, topLevel: false);
                var importedClass = resolvedValue.DeclarationTypeSymbol as ClassSymbol;
                var importedDeclaration = importedClass is not null
                    ? resolvedValue.ClassDeclaration ?? importedClass.Declaration
                    : null;
                var importedType = TypeRelations.Materialize(resolvedValue.Type) as ObjectType;
                return new ResolvedClassStaticBase(
                    ownerChecker,
                    importedDeclaration,
                    [],
                    importedType);
            }

            var importedFallbackType = TypeRelations.Materialize(imported.Type) as ObjectType;
            return importedFallbackType is null
                ? null
                : new ResolvedClassStaticBase(this, null, [], importedFallbackType);
        }

        if (!currentChecker)
        {
            var externalType = TypeRelations.Materialize(value.Type) as ObjectType;
            return externalType is null
                ? null
                : new ResolvedClassStaticBase(this, null, [], externalType);
        }

        var classSymbol = value.DeclarationTypeSymbol as ClassSymbol;
        var declaration = value.ClassDeclaration ?? classSymbol?.Declaration;
        var valueType = TypeRelations.Materialize(value.Type) as ObjectType;
        return new ResolvedClassStaticBase(
            this,
            declaration,
            namespacePath,
            valueType);
    }

    private static void SetClassStaticProperty(List<TsProperty> properties, TsProperty property)
    {
        var index = properties.FindIndex(existing => existing.Name == property.Name);
        if (index < 0)
        {
            properties.Add(property);
        }
        else
        {
            properties[index] = property;
        }
    }

    private void AppendClassStaticAccessors(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment,
        List<TsProperty> properties)
    {
        foreach (var getter in declaration.Members
            .OfType<GetAccessorDeclarationSyntax>()
            .Where(static getter => (getter.Modifiers & SyntaxModifiers.Static) != 0))
        {
            var getterType = getter.ReturnType is not null
                ? _resolver.ResolveType(getter.ReturnType, environment)
                : getter.Body is { Statements.Count: 1 } body &&
                  body.Statements[0] is ReturnStatementSyntax { Expression: { } expression }
                    ? _resolver.InferSimpleExpressionReturnType(expression, environment)
                    : PrimitiveType.Any;
            SetClassStaticProperty(properties, new TsProperty(
                Unquote(getter.Name.Value),
                getterType,
                IsOptional: false,
                IsReadonly: true,
                Declaration: getter));
        }

        foreach (var setter in declaration.Members
            .OfType<SetAccessorDeclarationSyntax>()
            .Where(static setter => (setter.Modifiers & SyntaxModifiers.Static) != 0))
        {
            var setterName = Unquote(setter.Name.Value);
            var existingIndex = properties.FindIndex(property => property.Name == setterName);
            if (existingIndex >= 0)
            {
                properties[existingIndex] = properties[existingIndex] with { IsReadonly = false };
                continue;
            }

            var setterType = setter.Parameters.Count > 0 && setter.Parameters[0].Type is { } parameterType
                ? _resolver.ResolveType(parameterType, environment)
                : PrimitiveType.Any;
            properties.Add(new TsProperty(
                setterName,
                setterType,
                IsOptional: false,
                IsReadonly: false,
                Declaration: setter));
        }
    }

    private sealed record ResolvedClassStaticBase(
        Checker Checker,
        ClassDeclarationSyntax? Declaration,
        IReadOnlyList<string> NamespacePath,
        ObjectType? ValueType);

    private static void CheckAmbientClassDeclarationStatement(StatementSyntax statement)
    {
        // Ambient namespaces inherit the declare modifier for all nested declarations.
        if (statement is ModuleDeclarationSyntax { ModuleBlock: { } block })
        {
            foreach (var nested in block.Statements)
            {
                if (nested is ModuleDeclarationSyntax)
                {
                    CheckAmbientClassDeclarationStatement(nested);
                }
            }
        }
    }

    private void CheckClassDeclaration(ClassDeclarationSyntax declaration, ClassSymbol? classSymbol, bool inAmbientContext)
    {
        foreach (var member in declaration.Members)
        {
            _classBodiesByMember[member] = declaration;
        }

        CheckClassHeritageDeclarationDiagnostics(declaration);
        CheckClassHeritageExpressions(declaration.HeritageClauses);
        CheckClassExtendsConstructorTypes(declaration);
        CheckClassExtendsPrivateMemberCompatibility(declaration);
        CheckClassMemberComputedPropertyNames(declaration.Members);
        CheckClassMemberImplicitAny(declaration, inAmbientContext);
        CheckClassDecorators(declaration.Decorators);
        CheckLegacyConstructorParameterDecorators(declaration);
        CheckClassMemberDuplicates(declaration);
        CheckClassMemberImplementations(declaration, inAmbientContext);
        CheckDerivedClassConstructorSuperCalls(declaration.HeritageClauses, declaration.Members);
        CheckDerivedClassConstructorThisBeforeSuper(declaration.HeritageClauses, declaration.Members);
        if (declaration.HeritageClauses.Any(static clause => clause.Token == SyntaxKind.ImplementsKeyword))
        {
            var implementingInstanceType = classSymbol?.Type ??
                (declaration.Name is not null && _types.TryGetValue(declaration.Name.Value, out var implementingTypeSymbol)
                    ? implementingTypeSymbol.Type
                    : null);
            var implementingEnvironment = implementingInstanceType is ObjectType { TypeArguments: { } implementationEnvironment }
                ? implementationEnvironment
                : _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
            CheckClassImplementsInterfaces(declaration, classSymbol, implementingInstanceType, implementingEnvironment);
        }

        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
        // internal/checker/checker.go checkPropertyInitialization: only ambient class
        // declarations bypass checking. Abstract classes still require definite-assignment
        // diagnostics for their non-abstract instance properties; abstract properties are
        // filtered out individually below (isPropertyWithoutInitializer).
        if ((declaration.Modifiers & SyntaxModifiers.Declare) != 0)
        {
            return;
        }

        CheckStaticFieldInitializerJsx(declaration);
        CheckStaticFieldInitializerPropertyAccesses(declaration);
        var typeEnvironment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
        if ((declaration.Modifiers & SyntaxModifiers.Abstract) != 0)
        {
            CheckInstancePropertyInitialization(declaration, typeEnvironment);
            return;
        }

        CheckInstanceFieldInitializerScoping(declaration);
        CheckInstanceFieldInitializerPropertyAccesses(declaration);

        var instanceType = classSymbol?.Type ??
            (declaration.Name is not null && _types.TryGetValue(declaration.Name.Value, out var typeSymbol)
                ? typeSymbol.Type
                : null);

        TsType? staticThisType = null;
        CheckInstancePropertyInitialization(declaration, typeEnvironment);

        CheckAbstractMemberImplementations(declaration);

        var previousActiveClassBodyDepth = _activeClassBodyDepth;
        var previousClassBodyCount = _enclosingClassBodies.Count;
        _activeClassBodyDepth++;
        _enclosingClassBodies.Add(declaration);
        try
        {
            foreach (var method in declaration.Members.OfType<MethodDeclarationSyntax>())
            {
                if (method.Body is null ||
                    (method.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
                {
                    continue;
                }

                var methodName = method.Name is IdentifierNameSyntax identifierName
                    ? identifierName
                    : new IdentifierNameSyntax(method.Source, method.Name.Span);
                var function = new FunctionDeclarationSyntax(
                    method.Source,
                    method.Span,
                    method.Modifiers,
                    method.IsGenerator,
                    methodName,
                    method.TypeParameters,
                    TypeResolver.GetRuntimeParameters(method.Parameters),
                    method.ReturnType,
                    method.Body);
                var isStatic = (method.Modifiers & SyntaxModifiers.Static) != 0;
                CheckFunctionDeclaration(
                    function,
                    typeEnvironment,
                    thisType: isStatic
                        ? staticThisType ??= ResolveClassStaticThisType(declaration, typeEnvironment)
                        : instanceType);
            }

            foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
            {
                if (constructor.Body is null ||
                    (constructor.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
                {
                    continue;
                }

                var constructorName = declaration.Name ?? new IdentifierNameSyntax(constructor.Source, constructor.Span);
                var function = new FunctionDeclarationSyntax(
                    constructor.Source,
                    constructor.Span,
                    constructor.Modifiers,
                    isGenerator: false,
                    constructorName,
                    constructor.TypeParameters,
                    constructor.Parameters,
                    constructor.ReturnType,
                    constructor.Body);
                CheckFunctionDeclaration(function, typeEnvironment, thisType: instanceType, isConstructor: true);
            }

            foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
            {
                if ((property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
                    property.Initializer is null ||
                    FindFirstJsxTagSpan(property.Initializer) is null)
                {
                    continue;
                }

                var previousFlow = _flow;
                var previousThis = _currentThisType;
                _typeEnvironments.Push(typeEnvironment);
                _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
                _flow = new FlowState();
                _currentThisType = instanceType;
                try
                {
                    _ = CheckExpression(property.Initializer);
                }
                finally
                {
                    _currentThisType = previousThis;
                    _flow = previousFlow;
                    _localScopes.Pop();
                    _typeEnvironments.Pop();
                }
            }
        }
        finally
        {
            _enclosingClassBodies.RemoveRange(
                previousClassBodyCount,
                _enclosingClassBodies.Count - previousClassBodyCount);
            _activeClassBodyDepth = previousActiveClassBodyDepth;
        }
    }

    private void CheckClassHeritageExpressions(IReadOnlyList<HeritageClauseSyntax> heritageClauses)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // checkClassLikeDeclaration calls checkSourceElement(baseTypeNode.Expression()).
        // Mixin/factory calls in an extends clause are runtime expressions and class
        // expressions nested in their arguments must participate in checking. Entity-name
        // bases (`Base`, `ns.Base`) are resolved by the type resolver in namespace context;
        // checking them as standalone value expressions here would lose that context.
        foreach (var clause in heritageClauses)
        {
            if (clause.Token != SyntaxKind.ExtendsKeyword)
            {
                continue;
            }

            foreach (var heritage in clause.Types)
            {
                CheckNestedClassExpressions(heritage.Expression);
            }
        }
    }

    private void CheckClassExtendsConstructorTypes(ClassDeclarationSyntax declaration)
    {
        var namespacePath = _classDeclarationNamespacePaths.TryGetValue(declaration, out var recordedPath)
            ? recordedPath
            : [];
        foreach (var heritage in declaration.HeritageClauses
            .Where(static clause => clause.Token == SyntaxKind.ExtendsKeyword)
            .SelectMany(static clause => clause.Types))
        {
            if (IsNullHeritageExpression(heritage.Expression) ||
                !TryResolveHeritageValueType(heritage.Expression, namespacePath, out var valueType) ||
                IsValidClassExtendsType(valueType))
            {
                continue;
            }

            Report(heritage.Expression.Span, 2507, DiagnosticMessages.Format(2507, valueType.DisplayName));
        }
    }

    private bool TryResolveHeritageValueType(
        ExpressionSyntax expression,
        IReadOnlyList<string> namespacePath,
        out TsType valueType)
    {
        valueType = null!;
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is not IdentifierExpressionSyntax identifier)
        {
            return false;
        }

        var name = identifier.Value;
        for (var length = namespacePath.Count; length > 0; length--)
        {
            var scopedPath = namespacePath.Take(length).ToArray();
            var scope = _resolver.FindNamespaceScope(scopedPath);
            if (scope is not null && scope.Values.TryGetValue(name, out var namespaceValue))
            {
                return TryGetHeritageValueType(namespaceValue, currentChecker: true, out valueType);
            }
        }

        if (_values.TryGetValue(name, out var topLevelValue))
        {
            return TryGetHeritageValueType(topLevelValue, currentChecker: true, out valueType);
        }

        if (_libraries is not null && _libraries.TryGetValue(name, out var libraryValue))
        {
            return TryGetHeritageValueType(libraryValue, currentChecker: false, out valueType);
        }

        if (TryLookupProgramGlobalValue(name, out var globalValue))
        {
            return TryGetHeritageValueType(globalValue, currentChecker: false, out valueType);
        }

        return false;
    }

    private bool TryGetHeritageValueType(ValueSymbol value, bool currentChecker, out TsType valueType)
    {
        if (currentChecker && value is ImportedValueSymbol imported && _linkContext is not null)
        {
            var resolution = _linkContext.ResolveImportedValue(imported);
            if (resolution.Owner is { } owner && resolution.Symbol is { } resolvedValue)
            {
                owner.Module.Checker.ResolveValueSymbolType(resolvedValue, topLevel: false);
                valueType = TypeRelations.Materialize(resolvedValue.Type);
                return true;
            }

            valueType = TypeRelations.Materialize(imported.Type);
            return true;
        }

        if (currentChecker &&
            value.DeclarationTypeSymbol is null &&
            (value.VariableDeclaration is not null || value.FunctionDeclaration is not null) &&
            value.Type.IsAny)
        {
            // Namespace registration seeds local variable/function values with an unresolved
            // any placeholder. Materialize their declaration type before validating an
            // extends-clause reference.
            value.IsTypeResolved = false;
            ResolveValueSymbolType(value, topLevel: false);
        }
        else if (currentChecker && !value.IsTypeResolved)
        {
            ResolveValueSymbolType(value, topLevel: false);
        }

        valueType = TypeRelations.Materialize(value.Type);
        return true;
    }

    private static bool IsValidClassExtendsType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ErrorType or PrimitiveType { DisplayName: "any" or "never" } => true,
            ConstructorType => true,
            ObjectType objectType => objectType.ConstructSignatures.Count > 0,
            UnionType union => union.Types.All(IsValidClassExtendsType),
            IntersectionType intersection => intersection.Types.Any(IsValidClassExtendsType),
            TypeParameterType parameter => parameter.Constraint is null || IsValidClassExtendsType(parameter.Constraint),
            _ => false,
        };
    }

    private void CheckClassMemberComputedPropertyNames(IReadOnlyList<ClassElementSyntax> members)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go checkPropertyName /
        // checkExpression on computed class member names. A bare unresolved name such as
        // `[e]` participates in normal value-context checking even without a type annotation.
        foreach (var member in members)
        {
            var name = member switch
            {
                PropertyDeclarationSyntax property => property.Name,
                MethodDeclarationSyntax method => method.Name,
                GetAccessorDeclarationSyntax getter => getter.Name,
                SetAccessorDeclarationSyntax setter => setter.Name,
                _ => null,
            };
            if (name is ComputedPropertyNameSyntax computed)
            {
                if (computed.Expression is IdentifierExpressionSyntax identifier &&
                    !TryLookupValueIncludingGlobals(identifier.Value, out _))
                {
                    _ = CheckExpression(identifier);
                }
            }
        }
    }

    private void CheckClassMemberImplicitAny(ClassDeclarationSyntax declaration, bool inAmbientContext)
    {
        if (!Strict ||
            inAmbientContext ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            (declaration.Modifiers & SyntaxModifiers.Declare) != 0)
        {
            return;
        }

        // Provenance: pinned typescript-go internal/checker/checker.go checkPropertyDeclaration
        // reports TS7008 for a non-ambient class field with neither a type annotation nor an
        // initializer under noImplicitAny.
        foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
        {
            if (property.Type is not null ||
                property.Initializer is not null)
            {
                continue;
            }

            var propertyName = Unquote(property.Name.Value);
            if ((property.Modifiers & SyntaxModifiers.Declare) != 0 &&
                (property.Modifiers & SyntaxModifiers.Static) == 0 &&
                HasInheritedInstanceProperty(declaration, propertyName, new HashSet<ClassDeclarationSyntax>(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance)))
            {
                continue;
            }

            Report(
                property.Name.Span,
                7008,
                DiagnosticMessages.Format(7008, propertyName, "any"));
        }
    }

    private bool HasInheritedInstanceProperty(
        ClassDeclarationSyntax declaration,
        string propertyName,
        HashSet<ClassDeclarationSyntax> visited)
    {
        if (!visited.Add(declaration))
        {
            return false;
        }

        foreach (var clause in declaration.HeritageClauses)
        {
            if (clause.Token != SyntaxKind.ExtendsKeyword)
            {
                continue;
            }

            foreach (var heritage in clause.Types)
            {
                var expression = heritage.Expression;
                while (expression is ParenthesizedExpressionSyntax parenthesized)
                {
                    expression = parenthesized.Expression;
                }

                if (expression is not IdentifierExpressionSyntax identifier)
                {
                    continue;
                }

                TypeSymbol? baseType = null;
                if (_types.TryGetValue(identifier.Value, out var declaredType))
                {
                    baseType = declaredType;
                }
                else if (TryLookupValueIncludingGlobals(identifier.Value, out var value) &&
                         value.DeclarationTypeSymbol is { } valueType)
                {
                    baseType = valueType;
                }

                if (baseType is not ClassSymbol baseClass)
                {
                    continue;
                }

                if (baseClass.Declaration.Members.OfType<PropertyDeclarationSyntax>().Any(candidate =>
                        (candidate.Modifiers & SyntaxModifiers.Static) == 0 &&
                        Unquote(candidate.Name.Value) == propertyName) ||
                    HasInheritedInstanceProperty(baseClass.Declaration, propertyName, visited))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void CheckNestedClassExpressions(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case ClassExpressionSyntax classExpression:
                _ = CheckClassExpression(classExpression);
                return;
            case ArrowFunctionSyntax arrow:
                if (arrow.Body is ExpressionSyntax arrowExpression)
                {
                    CheckNestedClassExpressions(arrowExpression);
                }
                else if (arrow.Body is BlockSyntax arrowBlock)
                {
                    CheckNestedClassExpressionsInStatements(arrowBlock.Statements);
                }

                return;
            case FunctionExpressionSyntax functionExpression:
                if (functionExpression.Declaration.Body is { } functionBody)
                {
                    CheckNestedClassExpressionsInStatements(functionBody.Statements);
                }

                return;
            case ConditionalExpressionSyntax conditional:
                CheckNestedClassExpressions(conditional.Condition);
                CheckNestedClassExpressions(conditional.WhenTrue);
                CheckNestedClassExpressions(conditional.WhenFalse);
                return;
            case BinaryExpressionSyntax binary:
                CheckNestedClassExpressions(binary.Left);
                CheckNestedClassExpressions(binary.Right);
                return;
            case AssignmentExpressionSyntax assignment:
                CheckNestedClassExpressions(assignment.Left);
                CheckNestedClassExpressions(assignment.Right);
                return;
            case CallExpressionSyntax call:
                CheckNestedClassExpressions(call.Expression);
                foreach (var argument in call.Arguments)
                {
                    CheckNestedClassExpressions(argument);
                }

                return;
            case NewExpressionSyntax creation:
                CheckNestedClassExpressions(creation.Expression);
                foreach (var argument in creation.Arguments)
                {
                    CheckNestedClassExpressions(argument);
                }

                return;
            case SpreadElementSyntax spread:
                CheckNestedClassExpressions(spread.Expression);
                return;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                foreach (var element in arrayLiteral.Elements)
                {
                    CheckNestedClassExpressions(element);
                }

                return;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax propertyAssignment:
                            CheckNestedClassExpressions(propertyAssignment.Initializer);
                            break;
                        case ShorthandPropertyAssignmentSyntax { Initializer: { } shorthandInitializer }:
                            CheckNestedClassExpressions(shorthandInitializer);
                            break;
                        case SpreadAssignmentSyntax spreadAssignment:
                            CheckNestedClassExpressions(spreadAssignment.Expression);
                            break;
                    }
                }

                return;
            case AsExpressionSyntax assertion:
                CheckNestedClassExpressions(assertion.Expression);
                return;
            case TypeAssertionExpressionSyntax typeAssertion:
                CheckNestedClassExpressions(typeAssertion.Expression);
                return;
            case NonNullExpressionSyntax nonNull:
                CheckNestedClassExpressions(nonNull.Expression);
                return;
            case InstantiationExpressionSyntax instantiation:
                CheckNestedClassExpressions(instantiation.Expression);
                return;
            case PrefixUnaryExpressionSyntax prefix:
                CheckNestedClassExpressions(prefix.Operand);
                return;
            case PostfixUnaryExpressionSyntax postfix:
                CheckNestedClassExpressions(postfix.Operand);
                return;
            case PropertyAccessExpressionSyntax propertyAccess:
                CheckNestedClassExpressions(propertyAccess.Expression);
                return;
            case ElementAccessExpressionSyntax elementAccess:
                CheckNestedClassExpressions(elementAccess.Expression);
                CheckNestedClassExpressions(elementAccess.ArgumentExpression);
                return;
        }
    }

    private void CheckNestedClassExpressionsInStatements(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case BlockSyntax block:
                    CheckNestedClassExpressionsInStatements(block.Statements);
                    break;
                case ExpressionStatementSyntax expressionStatement:
                    CheckNestedClassExpressions(expressionStatement.Expression);
                    break;
                case VariableStatementSyntax variableStatement:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        if (declaration.Initializer is { } initializer)
                        {
                            CheckNestedClassExpressions(initializer);
                        }
                    }

                    break;
                case ReturnStatementSyntax { Expression: { } returnExpression }:
                    CheckNestedClassExpressions(returnExpression);
                    break;
            }
        }
    }

    private static bool ContainsUndefinedType(TsType type) =>
        type is PrimitiveType { DisplayName: "undefined" } ||
        type is UnionType union && union.Types.Any(ContainsUndefinedType);

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkConstructorDeclaration / findFirstSuperCall.
    // Every derived class constructor with a body must contain a `super()` call somewhere
    // in its own constructor body. A class that extends `null` is exempt. The search uses the
    // same traversal boundary as upstream: it descends through statements, expressions, and
    // nested class members, but stops at function-like nodes, so a `super()` inside a nested
    // function or nested class-expression constructor does not satisfy the outer constructor.
    private void CheckDerivedClassConstructorSuperCalls(
        IReadOnlyList<HeritageClauseSyntax> heritageClauses,
        IReadOnlyList<ClassElementSyntax> members)
    {
        var extendsHeritage = heritageClauses
            .Where(static clause => clause.Token == SyntaxKind.ExtendsKeyword)
            .SelectMany(static clause => clause.Types)
            .FirstOrDefault();
        if (extendsHeritage is null || IsNullHeritageExpression(extendsHeritage.Expression))
        {
            return;
        }

        foreach (var constructor in members.OfType<ConstructorDeclarationSyntax>())
        {
            if (constructor.Body is null)
            {
                continue;
            }

            if (!ContainsSuperCall(constructor.Body))
            {
                Report(constructor.Span, 2377, DiagnosticMessages.Format(2377));
            }
        }
    }

    private static bool IsNullHeritageExpression(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression is LiteralExpressionSyntax { Kind: SyntaxKind.NullLiteralExpression };
    }

    private static bool ContainsSuperCall(SyntaxNode? node)
    {
        if (node is null)
        {
            return false;
        }

        if (node is CallExpressionSyntax { Expression: SuperExpressionSyntax })
        {
            return true;
        }

        // Upstream ast.IsFunctionLike boundary: nested functions, arrows, methods,
        // constructors, and accessors are skipped entirely.
        if (IsFunctionLikeSyntax(node))
        {
            return false;
        }

        switch (node)
        {
            case BlockSyntax block:
                return ContainsSuperCall(block.Statements);
            case VariableStatementSyntax variableStatement:
                return ContainsSuperCall(variableStatement.DeclarationList);
            case VariableDeclarationListSyntax declarationList:
                return ContainsSuperCall(declarationList.Declarations);
            case VariableDeclarationSyntax declaration:
                return ContainsSuperCall(declaration.Name) || ContainsSuperCall(declaration.Initializer);
            case ExpressionStatementSyntax expressionStatement:
                return ContainsSuperCall(expressionStatement.Expression);
            case ReturnStatementSyntax returnStatement:
                return ContainsSuperCall(returnStatement.Expression);
            case IfStatementSyntax ifStatement:
                return ContainsSuperCall(ifStatement.Condition) ||
                    ContainsSuperCall(ifStatement.ThenStatement) ||
                    ContainsSuperCall(ifStatement.ElseStatement);
            case WhileStatementSyntax whileStatement:
                return ContainsSuperCall(whileStatement.Condition) || ContainsSuperCall(whileStatement.Statement);
            case ForStatementSyntax forStatement:
                return ContainsSuperCall(forStatement.InitializerDeclaration) ||
                    ContainsSuperCall(forStatement.InitializerExpression) ||
                    ContainsSuperCall(forStatement.Condition) ||
                    ContainsSuperCall(forStatement.Incrementor) ||
                    ContainsSuperCall(forStatement.Statement);
            case ForInStatementSyntax forInStatement:
                return ContainsSuperCall(forInStatement.InitializerDeclaration) ||
                    ContainsSuperCall(forInStatement.InitializerExpression) ||
                    ContainsSuperCall(forInStatement.Expression) ||
                    ContainsSuperCall(forInStatement.Statement);
            case ForOfStatementSyntax forOfStatement:
                return ContainsSuperCall(forOfStatement.InitializerDeclaration) ||
                    ContainsSuperCall(forOfStatement.InitializerExpression) ||
                    ContainsSuperCall(forOfStatement.Expression) ||
                    ContainsSuperCall(forOfStatement.Statement);
            case DoStatementSyntax doStatement:
                return ContainsSuperCall(doStatement.Statement) || ContainsSuperCall(doStatement.Condition);
            case ThrowStatementSyntax throwStatement:
                return ContainsSuperCall(throwStatement.Expression);
            case LabeledStatementSyntax labeledStatement:
                return ContainsSuperCall(labeledStatement.Statement);
            case WithStatementSyntax withStatement:
                return ContainsSuperCall(withStatement.Expression) || ContainsSuperCall(withStatement.Statement);
            case SwitchStatementSyntax switchStatement:
                return ContainsSuperCall(switchStatement.Expression) || ContainsSuperCall(switchStatement.CaseBlock);
            case CaseBlockSyntax caseBlock:
                return ContainsSuperCall(caseBlock.Clauses);
            case CaseClauseSyntax caseClause:
                return ContainsSuperCall(caseClause.Expression) || ContainsSuperCall(caseClause.Statements);
            case DefaultClauseSyntax defaultClause:
                return ContainsSuperCall(defaultClause.Statements);
            case TryStatementSyntax tryStatement:
                return ContainsSuperCall(tryStatement.TryBlock) ||
                    ContainsSuperCall(tryStatement.CatchClause) ||
                    ContainsSuperCall(tryStatement.FinallyBlock);
            case CatchClauseSyntax catchClause:
                return ContainsSuperCall(catchClause.VariableDeclaration) || ContainsSuperCall(catchClause.Block);
            case ClassDeclarationSyntax classDeclaration:
                return ContainsSuperCall(classDeclaration.HeritageClauses) || ContainsSuperCall(classDeclaration.Members);
            case ClassExpressionSyntax classExpression:
                return ContainsSuperCall(classExpression.HeritageClauses) || ContainsSuperCall(classExpression.Members);
            case HeritageClauseSyntax heritageClause:
                return ContainsSuperCall(heritageClause.Types);
            case ExpressionWithTypeArgumentsSyntax expressionWithTypeArguments:
                return ContainsSuperCall(expressionWithTypeArguments.Expression);
            case PropertyDeclarationSyntax propertyDeclaration:
                return ContainsSuperCall(propertyDeclaration.Name) || ContainsSuperCall(propertyDeclaration.Initializer);
            case ClassStaticBlockDeclarationSyntax staticBlock:
                return ContainsSuperCall(staticBlock.Body);
            case EnumDeclarationSyntax enumDeclaration:
                return ContainsSuperCall(enumDeclaration.Members);
            case EnumMemberSyntax enumMember:
                return ContainsSuperCall(enumMember.Initializer);
            case ModuleDeclarationSyntax moduleDeclaration:
                return ContainsSuperCall(moduleDeclaration.Body);
            case ModuleBlockSyntax moduleBlock:
                return ContainsSuperCall(moduleBlock.Statements);
            case BindingElementSyntax bindingElement:
                return ContainsSuperCall(bindingElement.PropertyName) ||
                    ContainsSuperCall(bindingElement.Name) ||
                    ContainsSuperCall(bindingElement.Initializer);
            case ObjectBindingPatternSyntax objectBindingPattern:
                return ContainsSuperCall(objectBindingPattern.Elements);
            case ArrayBindingPatternSyntax arrayBindingPattern:
                return ContainsSuperCall(arrayBindingPattern.Elements);
            case ComputedPropertyNameSyntax computedPropertyName:
                return ContainsSuperCall(computedPropertyName.Expression);
            case CallExpressionSyntax callExpression:
                return ContainsSuperCall(callExpression.Expression) || ContainsSuperCall(callExpression.Arguments);
            case NewExpressionSyntax newExpression:
                return ContainsSuperCall(newExpression.Expression) || ContainsSuperCall(newExpression.Arguments);
            case PropertyAccessExpressionSyntax propertyAccess:
                return ContainsSuperCall(propertyAccess.Expression);
            case ElementAccessExpressionSyntax elementAccess:
                return ContainsSuperCall(elementAccess.Expression) || ContainsSuperCall(elementAccess.ArgumentExpression);
            case BinaryExpressionSyntax binaryExpression:
                return ContainsSuperCall(binaryExpression.Left) || ContainsSuperCall(binaryExpression.Right);
            case AssignmentExpressionSyntax assignmentExpression:
                return ContainsSuperCall(assignmentExpression.Left) || ContainsSuperCall(assignmentExpression.Right);
            case ConditionalExpressionSyntax conditionalExpression:
                return ContainsSuperCall(conditionalExpression.Condition) ||
                    ContainsSuperCall(conditionalExpression.WhenTrue) ||
                    ContainsSuperCall(conditionalExpression.WhenFalse);
            case ParenthesizedExpressionSyntax parenthesizedExpression:
                return ContainsSuperCall(parenthesizedExpression.Expression);
            case PrefixUnaryExpressionSyntax prefixUnary:
                return ContainsSuperCall(prefixUnary.Operand);
            case PostfixUnaryExpressionSyntax postfixUnary:
                return ContainsSuperCall(postfixUnary.Operand);
            case ArrayLiteralExpressionSyntax arrayLiteral:
                return ContainsSuperCall(arrayLiteral.Elements);
            case ObjectLiteralExpressionSyntax objectLiteral:
                return ContainsSuperCall(objectLiteral.Properties);
            case PropertyAssignmentSyntax propertyAssignment:
                return ContainsSuperCall(propertyAssignment.Name) || ContainsSuperCall(propertyAssignment.Initializer);
            case ShorthandPropertyAssignmentSyntax shorthandProperty:
                return ContainsSuperCall(shorthandProperty.Initializer);
            case SpreadAssignmentSyntax spreadAssignment:
                return ContainsSuperCall(spreadAssignment.Expression);
            case SpreadElementSyntax spreadElement:
                return ContainsSuperCall(spreadElement.Expression);
            case AsExpressionSyntax asExpression:
                return ContainsSuperCall(asExpression.Expression);
            case TypeAssertionExpressionSyntax typeAssertion:
                return ContainsSuperCall(typeAssertion.Expression);
            case NonNullExpressionSyntax nonNullExpression:
                return ContainsSuperCall(nonNullExpression.Expression);
            case InstantiationExpressionSyntax instantiationExpression:
                return ContainsSuperCall(instantiationExpression.Expression);
            case TemplateExpressionSyntax templateExpression:
                return ContainsSuperCall(templateExpression.Spans);
            case TemplateSpanSyntax templateSpan:
                return ContainsSuperCall(templateSpan.Expression);
            case TaggedTemplateExpressionSyntax taggedTemplate:
                return ContainsSuperCall(taggedTemplate.Tag) || ContainsSuperCall(taggedTemplate.Template);
            case YieldExpressionSyntax yieldExpression:
                return ContainsSuperCall(yieldExpression.Expression);
            case JsxElementSyntax jsxElement:
                return ContainsSuperCall(jsxElement.OpeningElement) ||
                    ContainsSuperCall(jsxElement.Children) ||
                    ContainsSuperCall(jsxElement.ClosingElement);
            case JsxFragmentSyntax jsxFragment:
                return ContainsSuperCall(jsxFragment.Children);
            case JsxOpeningElementSyntax jsxOpeningElement:
                return ContainsSuperCall(jsxOpeningElement.TagName) || ContainsSuperCall(jsxOpeningElement.Attributes);
            case JsxSelfClosingElementSyntax jsxSelfClosingElement:
                return ContainsSuperCall(jsxSelfClosingElement.TagName) || ContainsSuperCall(jsxSelfClosingElement.Attributes);
            case JsxClosingElementSyntax jsxClosingElement:
                return ContainsSuperCall(jsxClosingElement.TagName);
            case JsxAttributesSyntax jsxAttributes:
                return ContainsSuperCall(jsxAttributes.Properties);
            case JsxAttributeSyntax jsxAttribute:
                return ContainsSuperCall(jsxAttribute.Initializer);
            case JsxSpreadAttributeSyntax jsxSpreadAttribute:
                return ContainsSuperCall(jsxSpreadAttribute.Expression);
            case JsxExpressionSyntax jsxExpression:
                return ContainsSuperCall(jsxExpression.Expression);
            default:
                return false;
        }
    }

    private static bool ContainsSuperCall(IEnumerable<SyntaxNode>? nodes)
    {
        if (nodes is null)
        {
            return false;
        }

        foreach (var child in nodes)
        {
            if (ContainsSuperCall(child))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsFunctionLikeSyntax(SyntaxNode node) =>
        node is FunctionDeclarationSyntax or
            FunctionExpressionSyntax or
            ArrowFunctionSyntax or
            MethodDeclarationSyntax or
            ConstructorDeclarationSyntax or
            GetAccessorDeclarationSyntax or
            SetAccessorDeclarationSyntax or
            MethodSignatureSyntax or
            CallSignatureSyntax or
            ConstructSignatureSyntax or
            IndexSignatureSyntax or
            FunctionTypeSyntax;

    // Provenance: pinned typescript-go internal/checker/checker.go checkClassExpression ->
    // checkClassLikeDeclaration -> checkSourceElements(node.Members()). Class expressions
    // checked under a diagnostic-suppression probe must not be marked as already checked;
    // the later real pass performs the body checks and records diagnostics.
    private void CheckClassExpressionMethodBodies(
        ClassExpressionSyntax expression,
        ConstructorType constructor)
    {
        if (_diagnosticSuppressionDepth > 0 ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            (expression.Modifiers & SyntaxModifiers.Declare) != 0 ||
            !_checkedClassExpressionMethodBodies.Add(expression))
        {
            return;
        }

        var typeEnvironment = _resolver.CreateTypeArgumentMap(expression.TypeParameters);
        foreach (var member in expression.Members)
        {
            _classBodiesByMember[member] = expression;
        }

        var previousActiveClassBodyDepth = _activeClassBodyDepth;
        var previousClassBodyCount = _enclosingClassBodies.Count;
        _activeClassBodyDepth++;
        _enclosingClassBodies.Add(expression);
        try
        {
            foreach (var method in expression.Members.OfType<MethodDeclarationSyntax>())
            {
                if (method.Body is null ||
                    (method.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
                    (method.Modifiers & SyntaxModifiers.Static) != 0)
                {
                    continue;
                }

                var methodName = method.Name is IdentifierNameSyntax identifierName
                    ? identifierName
                    : new IdentifierNameSyntax(method.Source, method.Name.Span);
                var function = new FunctionDeclarationSyntax(
                    method.Source,
                    method.Span,
                    method.Modifiers,
                    method.IsGenerator,
                    methodName,
                    method.TypeParameters,
                    TypeResolver.GetRuntimeParameters(method.Parameters),
                    method.ReturnType,
                    method.Body);
                CheckFunctionDeclaration(function, typeEnvironment, thisType: constructor.InstanceType);
            }

            foreach (var memberConstructor in expression.Members.OfType<ConstructorDeclarationSyntax>())
            {
                if (memberConstructor.Body is null ||
                    (memberConstructor.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
                {
                    continue;
                }

                var constructorName = expression.Name ?? new IdentifierNameSyntax(memberConstructor.Source, memberConstructor.Span);
                var function = new FunctionDeclarationSyntax(
                    memberConstructor.Source,
                    memberConstructor.Span,
                    memberConstructor.Modifiers,
                    isGenerator: false,
                    constructorName,
                    memberConstructor.TypeParameters,
                    memberConstructor.Parameters,
                    memberConstructor.ReturnType,
                    memberConstructor.Body);
                CheckFunctionDeclaration(function, typeEnvironment, thisType: constructor.InstanceType, isConstructor: true);
            }
        }
        finally
        {
            _enclosingClassBodies.RemoveRange(
                previousClassBodyCount,
                _enclosingClassBodies.Count - previousClassBodyCount);
            _activeClassBodyDepth = previousActiveClassBodyDepth;
        }
    }

    private bool EmitStandardClassFields =>
        (_libraries?.Options.EffectiveUseDefineForClassFields ?? false) &&
        (_libraries?.Options.IsTargetAtLeast(2022) ?? false);

    private void CheckInstanceFieldInitializerScoping(ClassDeclarationSyntax declaration)
    {
        // Mirrors checkAndReportErrorForInvalidInitializer / GetEmitStandardClassFields in the
        // pinned typescript-go checker: in non-standard (constructor-assignment) emit, instance
        // field initializers are evaluated in constructor scope and report TS2301 when an
        // initializer binds to a constructor parameter.
        if (EmitStandardClassFields)
        {
            return;
        }

        var constructorParameters = new HashSet<string>(StringComparer.Ordinal);
        foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            foreach (var parameter in constructor.Parameters)
            {
                CollectBindingNames(parameter.Name, constructorParameters);
            }
        }

        if (constructorParameters.Count == 0)
        {
            return;
        }

        foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
        {
            if ((property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
                property.Initializer is null)
            {
                continue;
            }

            var propertyName = Unquote(property.Name.Value);
            foreach (var identifier in EnumerateInitializerIdentifiers(property.Initializer))
            {
                if (constructorParameters.Contains(identifier.Value))
                {
                    Report(identifier.Span, 2301, DiagnosticMessages.Format(2301, propertyName, identifier.Value));
                }
            }
        }
    }

    private void CheckStaticFieldInitializerJsx(ClassDeclarationSyntax declaration)
    {
        if (_module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            (declaration.Modifiers & SyntaxModifiers.Declare) != 0)
        {
            return;
        }

        // Static field initializers are evaluated during class initialization, so JSX in
        // them (including inside arrows/functions used as their initializers) participates in
        // normal JSX namespace diagnostics. Traverse these initializers directly so checking
        // a static JSX tag does not re-enter ResolveClassStaticProperties while it is still
        // inferring the initializer type of the same class.
        foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
        {
            if ((property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) !=
                    SyntaxModifiers.Static ||
                property.Initializer is null ||
                FindFirstJsxTagSpan(property.Initializer) is null)
            {
                continue;
            }

            var stack = new Stack<SyntaxNode>();
            stack.Push(property.Initializer);
            while (stack.Count > 0)
            {
                switch (stack.Pop())
                {
                    case JsxElementSyntax element:
                        if (IsJsxIntrinsicTagName(element.OpeningElement.TagName))
                        {
                            _ = ResolveJsxIntrinsicAttributesType(
                                element.OpeningElement.TagName,
                                element.OpeningElement.Span,
                                reportDiagnostics: true);
                        }

                        if (IsJsxIntrinsicTagName(element.ClosingElement.TagName))
                        {
                            _ = ResolveJsxIntrinsicAttributesType(
                                element.ClosingElement.TagName,
                                element.ClosingElement.Span,
                                reportDiagnostics: true);
                        }

                        PushNodes(stack, element.Children);
                        stack.Push(element.OpeningElement.Attributes);
                        break;
                    case JsxSelfClosingElementSyntax selfClosing:
                        if (IsJsxIntrinsicTagName(selfClosing.TagName))
                        {
                            _ = ResolveJsxIntrinsicAttributesType(
                                selfClosing.TagName,
                                selfClosing.Span,
                                reportDiagnostics: true);
                        }

                        stack.Push(selfClosing.Attributes);
                        break;
                    case JsxFragmentSyntax fragment:
                        PushNodes(stack, fragment.Children);
                        break;
                    case JsxExpressionSyntax { Expression: { } jsxExpression }:
                        stack.Push(jsxExpression);
                        break;
                    case JsxAttributesSyntax attributes:
                        for (var i = attributes.Attributes.Count - 1; i >= 0; i--)
                        {
                            stack.Push(attributes.Attributes[i]);
                        }

                        break;
                    case JsxAttributeSyntax { Initializer: { } attributeInitializer }:
                        stack.Push(attributeInitializer);
                        break;
                    case JsxSpreadAttributeSyntax spreadAttribute:
                        stack.Push(spreadAttribute.Expression);
                        break;
                    case ParenthesizedExpressionSyntax parenthesized:
                        stack.Push(parenthesized.Expression);
                        break;
                    case PrefixUnaryExpressionSyntax prefix:
                        stack.Push(prefix.Operand);
                        break;
                    case PostfixUnaryExpressionSyntax postfix:
                        stack.Push(postfix.Operand);
                        break;
                    case BinaryExpressionSyntax binary:
                        stack.Push(binary.Right);
                        stack.Push(binary.Left);
                        break;
                    case AssignmentExpressionSyntax assignment:
                        stack.Push(assignment.Right);
                        stack.Push(assignment.Left);
                        break;
                    case ConditionalExpressionSyntax conditional:
                        stack.Push(conditional.WhenFalse);
                        stack.Push(conditional.WhenTrue);
                        stack.Push(conditional.Condition);
                        break;
                    case CallExpressionSyntax call:
                        PushNodes(stack, call.Arguments);
                        stack.Push(call.Expression);
                        break;
                    case NewExpressionSyntax creation:
                        PushNodes(stack, creation.Arguments);
                        stack.Push(creation.Expression);
                        break;
                    case PropertyAccessExpressionSyntax propertyAccess:
                        stack.Push(propertyAccess.Expression);
                        break;
                    case ElementAccessExpressionSyntax elementAccess:
                        stack.Push(elementAccess.ArgumentExpression);
                        stack.Push(elementAccess.Expression);
                        break;
                    case ArrayLiteralExpressionSyntax arrayLiteral:
                        PushNodes(stack, arrayLiteral.Elements);
                        break;
                    case SpreadElementSyntax spreadElement:
                        stack.Push(spreadElement.Expression);
                        break;
                    case ObjectLiteralExpressionSyntax objectLiteral:
                        for (var i = objectLiteral.Properties.Count - 1; i >= 0; i--)
                        {
                            switch (objectLiteral.Properties[i])
                            {
                                case PropertyAssignmentSyntax propertyAssignment:
                                    stack.Push(propertyAssignment.Initializer);
                                    stack.Push(propertyAssignment.Name);
                                    break;
                                case ShorthandPropertyAssignmentSyntax shorthand:
                                    if (shorthand.Initializer is { } shorthandInitializer)
                                    {
                                        stack.Push(shorthandInitializer);
                                    }

                                    break;
                                case SpreadAssignmentSyntax objectSpread:
                                    stack.Push(objectSpread.Expression);
                                    break;
                                case MethodDeclarationSyntax method when method.Body is not null:
                                    stack.Push(method.Body);
                                    break;
                            }
                        }

                        break;
                    case TemplateExpressionSyntax template:
                        for (var i = template.Spans.Count - 1; i >= 0; i--)
                        {
                            stack.Push(template.Spans[i].Expression);
                        }

                        break;
                    case TaggedTemplateExpressionSyntax tagged:
                        stack.Push(tagged.Template);
                        stack.Push(tagged.Tag);
                        break;
                    case AsExpressionSyntax assertion:
                        stack.Push(assertion.Expression);
                        break;
                    case TypeAssertionExpressionSyntax typeAssertion:
                        stack.Push(typeAssertion.Expression);
                        break;
                    case NonNullExpressionSyntax nonNull:
                        stack.Push(nonNull.Expression);
                        break;
                    case InstantiationExpressionSyntax instantiation:
                        stack.Push(instantiation.Expression);
                        break;
                    case YieldExpressionSyntax { Expression: { } yielded }:
                        stack.Push(yielded);
                        break;
                    case ArrowFunctionSyntax arrow:
                        switch (arrow.Body)
                        {
                            case ExpressionSyntax arrowExpression:
                                stack.Push(arrowExpression);
                                break;
                            case SyntaxNode arrowBody:
                                stack.Push(arrowBody);
                                break;
                        }

                        break;
                    case FunctionExpressionSyntax { Declaration.Body: { } functionBody }:
                        stack.Push(functionBody);
                        break;
                    case BlockSyntax block:
                        PushNodes(stack, block.Statements);
                        break;
                    case ExpressionStatementSyntax expressionStatement:
                        stack.Push(expressionStatement.Expression);
                        break;
                    case VariableStatementSyntax variableStatement:
                        stack.Push(variableStatement.DeclarationList);
                        break;
                    case VariableDeclarationListSyntax variableList:
                        PushNodes(stack, variableList.Declarations);
                        break;
                    case VariableDeclarationSyntax variableDeclaration:
                        if (variableDeclaration.Initializer is { } variableInitializer)
                        {
                            stack.Push(variableInitializer);
                        }

                        break;
                    case ReturnStatementSyntax { Expression: { } returnExpression }:
                        stack.Push(returnExpression);
                        break;
                    case IfStatementSyntax ifStatement:
                        if (ifStatement.ElseStatement is { } elseStatement)
                        {
                            stack.Push(elseStatement);
                        }

                        stack.Push(ifStatement.ThenStatement);
                        stack.Push(ifStatement.Condition);
                        break;
                }
            }
        }
    }

    private static void PushNodes<TNode>(Stack<SyntaxNode> stack, IReadOnlyList<TNode>? nodes)
        where TNode : SyntaxNode
    {
        if (nodes is null)
        {
            return;
        }

        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            stack.Push(nodes[i]);
        }
    }

    private void CheckStaticFieldInitializerPropertyAccesses(ClassDeclarationSyntax declaration)
    {
        if (!_checkedStaticFieldInitializerDiagnostics.Add(declaration) ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            (declaration.Modifiers & SyntaxModifiers.Declare) != 0)
        {
            return;
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // checkPropertyNotUsedBeforeDeclaration. Static field initializers run in source
        // order during class initialization, so direct `this.member` and `ClassName.member`
        // reads of static fields declared later (or initialized later) are errors.
        foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
        {
            if ((property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) !=
                    SyntaxModifiers.Static ||
                property.Initializer is null)
            {
                continue;
            }

            foreach (var access in EnumerateImmediatePropertyAccesses(property.Initializer))
            {
                if (access.Expression is PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax)
                {
                    continue;
                }

                var receiverName = access.Expression switch
                {
                    IdentifierExpressionSyntax identifier => identifier.Value,
                    IdentifierNameSyntax identifierName => identifierName.Value,
                    _ => null,
                };
                var targetsCurrentClass = access.Expression is ThisExpressionSyntax ||
                    receiverName is not null &&
                    declaration.Name is { } className &&
                    receiverName == className.Value &&
                    IsCurrentClassValueReference(declaration, className.Value);
                if (!targetsCurrentClass)
                {
                    continue;
                }

                var propertyName = Unquote(access.Name.Value);
                if (propertyName.Length == 0)
                {
                    continue;
                }

                var target = declaration.Members
                    .OfType<PropertyDeclarationSyntax>()
                    .FirstOrDefault(candidate =>
                        (candidate.Modifiers & SyntaxModifiers.Static) != 0 &&
                        Unquote(candidate.Name.Value) == propertyName);
                if (target is null || target.IsOptional)
                {
                    continue;
                }

                var referenceIsWithinDeclaration =
                    access.Span.Start >= target.Span.Start && access.Span.End <= target.Span.End;
                var declaredBeforeReference = target.Span.Start < access.Span.Start;
                if (target.HasExclamation && declaredBeforeReference && !referenceIsWithinDeclaration)
                {
                    continue;
                }

                if (referenceIsWithinDeclaration ||
                    !declaredBeforeReference ||
                    target.Initializer is null)
                {
                    Report(access.Name.Span, 2729, DiagnosticMessages.Format(2729, propertyName));
                }
            }
        }
    }

    private void CheckInstanceFieldInitializerPropertyAccesses(ClassDeclarationSyntax declaration)
    {
        if (!_checkedInstanceFieldInitializerDiagnostics.Add(declaration) ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            (declaration.Modifiers & SyntaxModifiers.Declare) != 0)
        {
            return;
        }

        // Mirrors checkPropertyNotUsedBeforeDeclaration in the pinned typescript-go checker.
        // In standard class-field emit, instance field initializers run before constructor
        // parameter properties and before later instance field declarations.
        foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
        {
            if ((property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
                property.Initializer is null)
            {
                continue;
            }

            foreach (var access in EnumerateImmediatePropertyAccesses(property.Initializer))
            {
                // Upstream skips an access whose receiver is itself an access expression;
                // the inner access (for example `this.bar` in `this.bar.prop`) is checked.
                if (access.Expression is PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax ||
                    access.Expression is not ThisExpressionSyntax)
                {
                    continue;
                }

                var propertyName = Unquote(access.Name.Value);
                if (propertyName.Length == 0)
                {
                    continue;
                }

                if (IsConstructorParameterProperty(declaration, propertyName))
                {
                    if (EmitStandardClassFields)
                    {
                        Report(access.Name.Span, 2729, DiagnosticMessages.Format(2729, propertyName));
                    }

                    continue;
                }

                var target = declaration.Members
                    .OfType<PropertyDeclarationSyntax>()
                    .FirstOrDefault(candidate =>
                        (candidate.Modifiers & SyntaxModifiers.Static) == 0 &&
                        Unquote(candidate.Name.Value) == propertyName);
                if (target is null || target.IsOptional)
                {
                    continue;
                }

                var referenceIsWithinDeclaration =
                    access.Span.Start >= target.Span.Start && access.Span.End <= target.Span.End;
                var declaredBeforeReference = target.Span.Start < access.Span.Start;
                if (target.HasExclamation && declaredBeforeReference && !referenceIsWithinDeclaration)
                {
                    continue;
                }

                if (referenceIsWithinDeclaration ||
                    !declaredBeforeReference ||
                    target.Initializer is null)
                {
                    Report(access.Name.Span, 2729, DiagnosticMessages.Format(2729, propertyName));
                }
            }
        }
    }

    private static bool IsConstructorParameterProperty(ClassDeclarationSyntax declaration, string name)
    {
        foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            foreach (var parameter in constructor.Parameters)
            {
                if (parameter.Name is IdentifierNameSyntax identifier &&
                    identifier.Value == name &&
                    (parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) != 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void CollectBindingNames(NameSyntax name, HashSet<string> names)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                names.Add(identifier.Value);
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    CollectBindingNames(element.Name, names);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    CollectBindingNames(element.Name, names);
                }

                break;
        }
    }

    private static IEnumerable<IdentifierExpressionSyntax> EnumerateInitializerIdentifiers(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                yield return identifier;
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                foreach (var item in EnumerateInitializerIdentifiers(parenthesized.Expression))
                {
                    yield return item;
                }

                break;
            case PrefixUnaryExpressionSyntax prefix:
                foreach (var item in EnumerateInitializerIdentifiers(prefix.Operand))
                {
                    yield return item;
                }

                break;
            case PostfixUnaryExpressionSyntax postfix:
                foreach (var item in EnumerateInitializerIdentifiers(postfix.Operand))
                {
                    yield return item;
                }

                break;
            case BinaryExpressionSyntax binary:
                foreach (var item in EnumerateInitializerIdentifiers(binary.Left).Concat(EnumerateInitializerIdentifiers(binary.Right)))
                {
                    yield return item;
                }

                break;
            case ConditionalExpressionSyntax conditional:
                foreach (var item in EnumerateInitializerIdentifiers(conditional.Condition)
                    .Concat(EnumerateInitializerIdentifiers(conditional.WhenTrue))
                    .Concat(EnumerateInitializerIdentifiers(conditional.WhenFalse)))
                {
                    yield return item;
                }

                break;
            case CallExpressionSyntax call:
                foreach (var item in EnumerateInitializerIdentifiers(call.Expression)
                    .Concat(call.Arguments.SelectMany(EnumerateInitializerIdentifiers)))
                {
                    yield return item;
                }

                break;
            case NewExpressionSyntax newExpression:
                foreach (var item in EnumerateInitializerIdentifiers(newExpression.Expression)
                    .Concat(newExpression.Arguments.SelectMany(EnumerateInitializerIdentifiers)))
                {
                    yield return item;
                }

                break;
            case PropertyAccessExpressionSyntax propertyAccess:
                foreach (var item in EnumerateInitializerIdentifiers(propertyAccess.Expression))
                {
                    yield return item;
                }

                break;
            case ElementAccessExpressionSyntax elementAccess:
                foreach (var item in EnumerateInitializerIdentifiers(elementAccess.Expression)
                    .Concat(EnumerateInitializerIdentifiers(elementAccess.ArgumentExpression)))
                {
                    yield return item;
                }

                break;
            case AssignmentExpressionSyntax assignment:
                foreach (var item in EnumerateInitializerIdentifiers(assignment.Left)
                    .Concat(EnumerateInitializerIdentifiers(assignment.Right)))
                {
                    yield return item;
                }

                break;
            case AsExpressionSyntax assertion:
                foreach (var item in EnumerateInitializerIdentifiers(assertion.Expression))
                {
                    yield return item;
                }

                break;
            case TypeAssertionExpressionSyntax typeAssertion:
                foreach (var item in EnumerateInitializerIdentifiers(typeAssertion.Expression))
                {
                    yield return item;
                }

                break;
            case NonNullExpressionSyntax nonNull:
                foreach (var item in EnumerateInitializerIdentifiers(nonNull.Expression))
                {
                    yield return item;
                }

                break;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                foreach (var item in arrayLiteral.Elements.SelectMany(EnumerateInitializerIdentifiers))
                {
                    yield return item;
                }

                break;
            case SpreadElementSyntax spread:
                foreach (var item in EnumerateInitializerIdentifiers(spread.Expression))
                {
                    yield return item;
                }

                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var element in objectLiteral.Properties)
                {
                    IEnumerable<IdentifierExpressionSyntax> nested = element switch
                    {
                        PropertyAssignmentSyntax propertyAssignment => EnumerateInitializerIdentifiers(propertyAssignment.Initializer),
                        SpreadAssignmentSyntax spreadAssignment => EnumerateInitializerIdentifiers(spreadAssignment.Expression),
                        _ => [],
                    };
                    foreach (var item in nested)
                    {
                        yield return item;
                    }
                }

                break;
            case TemplateExpressionSyntax template:
                foreach (var item in template.Spans.SelectMany(static span => EnumerateInitializerIdentifiers(span.Expression)))
                {
                    yield return item;
                }

                break;
            case TaggedTemplateExpressionSyntax tagged:
                foreach (var item in EnumerateInitializerIdentifiers(tagged.Tag).Concat(EnumerateInitializerIdentifiers(tagged.Template)))
                {
                    yield return item;
                }

                break;
            case YieldExpressionSyntax { Expression: { } yieldExpression }:
                foreach (var item in EnumerateInitializerIdentifiers(yieldExpression))
                {
                    yield return item;
                }

                break;
        }
    }

    private static IReadOnlyList<PropertyAccessExpressionSyntax> EnumerateImmediatePropertyAccesses(ExpressionSyntax expression)
    {
        // Nested arrows, functions, and class expressions defer evaluation and therefore do
        // not participate in the immediate class-field initialization order check.
        var accesses = new List<PropertyAccessExpressionSyntax>();
        var stack = new Stack<ExpressionSyntax>();
        stack.Push(expression);
        while (stack.Count > 0)
        {
            switch (stack.Pop())
            {
                case PropertyAccessExpressionSyntax propertyAccess:
                    accesses.Add(propertyAccess);
                    stack.Push(propertyAccess.Expression);
                    break;
                case ParenthesizedExpressionSyntax parenthesized:
                    stack.Push(parenthesized.Expression);
                    break;
                case PrefixUnaryExpressionSyntax prefix:
                    stack.Push(prefix.Operand);
                    break;
                case PostfixUnaryExpressionSyntax postfix:
                    stack.Push(postfix.Operand);
                    break;
                case BinaryExpressionSyntax binary:
                    stack.Push(binary.Right);
                    stack.Push(binary.Left);
                    break;
                case AssignmentExpressionSyntax assignment:
                    stack.Push(assignment.Right);
                    stack.Push(assignment.Left);
                    break;
                case ConditionalExpressionSyntax conditional:
                    stack.Push(conditional.WhenFalse);
                    stack.Push(conditional.WhenTrue);
                    stack.Push(conditional.Condition);
                    break;
                case CallExpressionSyntax call:
                    for (var i = call.Arguments.Count - 1; i >= 0; i--)
                    {
                        stack.Push(call.Arguments[i]);
                    }

                    stack.Push(call.Expression);
                    break;
                case NewExpressionSyntax newExpression:
                    for (var i = newExpression.Arguments.Count - 1; i >= 0; i--)
                    {
                        stack.Push(newExpression.Arguments[i]);
                    }

                    stack.Push(newExpression.Expression);
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    stack.Push(elementAccess.ArgumentExpression);
                    stack.Push(elementAccess.Expression);
                    break;
                case AsExpressionSyntax assertion:
                    stack.Push(assertion.Expression);
                    break;
                case TypeAssertionExpressionSyntax typeAssertion:
                    stack.Push(typeAssertion.Expression);
                    break;
                case NonNullExpressionSyntax nonNull:
                    stack.Push(nonNull.Expression);
                    break;
                case InstantiationExpressionSyntax instantiation:
                    stack.Push(instantiation.Expression);
                    break;
                case ArrayLiteralExpressionSyntax arrayLiteral:
                    for (var i = arrayLiteral.Elements.Count - 1; i >= 0; i--)
                    {
                        stack.Push(arrayLiteral.Elements[i]);
                    }

                    break;
                case SpreadElementSyntax spread:
                    stack.Push(spread.Expression);
                    break;
                case ObjectLiteralExpressionSyntax objectLiteral:
                    for (var i = objectLiteral.Properties.Count - 1; i >= 0; i--)
                    {
                        switch (objectLiteral.Properties[i])
                        {
                            case PropertyAssignmentSyntax { Name: ComputedPropertyNameSyntax computed } propertyAssignment:
                                stack.Push(propertyAssignment.Initializer);
                                stack.Push(computed.Expression);
                                break;
                            case PropertyAssignmentSyntax propertyAssignment:
                                stack.Push(propertyAssignment.Initializer);
                                break;
                            case ShorthandPropertyAssignmentSyntax { Initializer: { } shorthandInitializer }:
                                stack.Push(shorthandInitializer);
                                break;
                            case SpreadAssignmentSyntax spreadAssignment:
                                stack.Push(spreadAssignment.Expression);
                                break;
                        }
                    }

                    break;
                case TemplateExpressionSyntax template:
                    for (var i = template.Spans.Count - 1; i >= 0; i--)
                    {
                        stack.Push(template.Spans[i].Expression);
                    }

                    break;
                case TaggedTemplateExpressionSyntax tagged:
                    stack.Push(tagged.Template);
                    stack.Push(tagged.Tag);
                    break;
                case YieldExpressionSyntax { Expression: { } yieldExpression }:
                    stack.Push(yieldExpression);
                    break;
                case JsxElementSyntax jsxElement:
                    for (var i = jsxElement.Children.Count - 1; i >= 0; i--)
                    {
                        stack.Push(jsxElement.Children[i]);
                    }

                    stack.Push(jsxElement.OpeningElement.TagName);
                    stack.Push(jsxElement.OpeningElement.Attributes);
                    break;
                case JsxSelfClosingElementSyntax jsxSelfClosing:
                    stack.Push(jsxSelfClosing.Attributes);
                    stack.Push(jsxSelfClosing.TagName);
                    break;
                case JsxAttributesSyntax jsxAttributes:
                    for (var i = jsxAttributes.Attributes.Count - 1; i >= 0; i--)
                    {
                        switch (jsxAttributes.Attributes[i])
                        {
                            case JsxAttributeSyntax { Initializer: { } initializer }:
                                stack.Push(initializer);
                                break;
                            case JsxSpreadAttributeSyntax spreadAttribute:
                                stack.Push(spreadAttribute.Expression);
                                break;
                        }
                    }

                    break;
                case JsxFragmentSyntax jsxFragment:
                    for (var i = jsxFragment.Children.Count - 1; i >= 0; i--)
                    {
                        stack.Push(jsxFragment.Children[i]);
                    }

                    break;
                case JsxExpressionSyntax { Expression: { } jsxExpression }:
                    stack.Push(jsxExpression);
                    break;
            }
        }

        return accesses;
    }

    private void CheckAbstractMemberImplementations(ClassDeclarationSyntax declaration)
    {
        if ((declaration.Modifiers & SyntaxModifiers.Abstract) != 0)
        {
            return;
        }

        var baseHeritage = declaration.HeritageClauses
            .Where(static clause => clause.Token == SyntaxKind.ExtendsKeyword)
            .SelectMany(static clause => clause.Types)
            .FirstOrDefault();
        if (baseHeritage?.Expression is not IdentifierExpressionSyntax baseIdentifier ||
            !_types.TryGetValue(baseIdentifier.Value, out var baseTypeSymbol) ||
            baseTypeSymbol is not ClassSymbol baseClassSymbol ||
            (baseClassSymbol.Declaration.Modifiers & SyntaxModifiers.Abstract) == 0)
        {
            return;
        }

        var abstractMembers = new List<string>();
        CollectAbstractMembers(baseClassSymbol.Declaration, abstractMembers, new HashSet<ClassDeclarationSyntax>(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance));
        if (abstractMembers.Count == 0)
        {
            return;
        }

        var implemented = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case MethodDeclarationSyntax method when (method.Modifiers & SyntaxModifiers.Abstract) == 0:
                    implemented.Add(Unquote(method.Name.Value));
                    break;
                case PropertyDeclarationSyntax property when (property.Modifiers & SyntaxModifiers.Abstract) == 0:
                    implemented.Add(Unquote(property.Name.Value));
                    break;
                case GetAccessorDeclarationSyntax getter:
                    implemented.Add(Unquote(getter.Name.Value));
                    break;
                case SetAccessorDeclarationSyntax setter:
                    implemented.Add(Unquote(setter.Name.Value));
                    break;
            }
        }

        var missing = abstractMembers.Where(member => !implemented.Contains(member)).ToArray();
        if (missing.Length == 0)
        {
            return;
        }

        var classDisplay = FormatClassDisplayName(declaration);
        var baseDisplay = FormatBaseDisplayName(baseClassSymbol, baseHeritage, declaration);
        var reportsSpan = declaration.Name?.Span ?? declaration.Span;
        var hasAnyImplementation = abstractMembers.Any(implemented.Contains);
        if (!hasAnyImplementation && missing.Length == abstractMembers.Count)
        {
            var memberList = string.Join(", ", missing.Select(static member => $"'{member}'"));
            Report(reportsSpan, 2654, DiagnosticMessages.Format(2654, classDisplay, baseDisplay, memberList));
            return;
        }

        foreach (var member in missing)
        {
            Report(reportsSpan, 2515, DiagnosticMessages.Format(2515, classDisplay, member, baseDisplay));
        }
    }

    private void CollectAbstractMembers(
        ClassDeclarationSyntax declaration,
        List<string> abstractMembers,
        HashSet<ClassDeclarationSyntax> visited)
    {
        if (!visited.Add(declaration))
        {
            return;
        }

        var baseHeritage = declaration.HeritageClauses
            .Where(static clause => clause.Token == SyntaxKind.ExtendsKeyword)
            .SelectMany(static clause => clause.Types)
            .FirstOrDefault();
        if (baseHeritage?.Expression is IdentifierExpressionSyntax baseIdentifier &&
            _types.TryGetValue(baseIdentifier.Value, out var baseSymbol) &&
            baseSymbol is ClassSymbol baseClass)
        {
            CollectAbstractMembers(baseClass.Declaration, abstractMembers, visited);
        }

        foreach (var member in declaration.Members)
        {
            var name = member switch
            {
                MethodDeclarationSyntax method => Unquote(method.Name.Value),
                PropertyDeclarationSyntax property => Unquote(property.Name.Value),
                GetAccessorDeclarationSyntax getter => Unquote(getter.Name.Value),
                SetAccessorDeclarationSyntax setter => Unquote(setter.Name.Value),
                _ => null,
            };
            if (name is null)
            {
                continue;
            }

            var isAbstract = (member switch
            {
                MethodDeclarationSyntax method => method.Modifiers,
                PropertyDeclarationSyntax property => property.Modifiers,
                GetAccessorDeclarationSyntax getter => getter.Modifiers,
                SetAccessorDeclarationSyntax setter => setter.Modifiers,
                _ => SyntaxModifiers.None,
            } & SyntaxModifiers.Abstract) != 0;
            if (isAbstract)
            {
                if (!abstractMembers.Contains(name, StringComparer.Ordinal))
                {
                    abstractMembers.Add(name);
                }
            }
            else
            {
                abstractMembers.Remove(name);
            }
        }
    }

    private static string FormatClassDisplayName(ClassDeclarationSyntax declaration)
    {
        var name = declaration.Name?.Value ?? "default";
        return declaration.TypeParameters.Count == 0
            ? name
            : $"{name}<{string.Join(", ", declaration.TypeParameters.Select(static parameter => parameter.Name.Value))}>";
    }

    private string FormatBaseDisplayName(
        ClassSymbol baseClass,
        ExpressionWithTypeArgumentsSyntax heritage,
        ClassDeclarationSyntax derived)
    {
        var environment = _resolver.CreateTypeArgumentMap(derived.TypeParameters);
        var arguments = heritage.TypeArguments
            .Select(argument => _resolver.ResolveType(argument, environment).DisplayName)
            .ToArray();
        return arguments.Length == 0 ? baseClass.Name : $"{baseClass.Name}<{string.Join(", ", arguments)}>";
    }

    private static void CollectThisAssignments(StatementSyntax statement, HashSet<string> assigned)
    {
        switch (statement)
        {
            case BlockSyntax block:
                foreach (var child in block.Statements)
                {
                    CollectThisAssignments(child, assigned);
                }

                break;
            case ExpressionStatementSyntax expressionStatement:
                CollectThisAssignments(expressionStatement.Expression, assigned);
                break;
            case IfStatementSyntax ifStatement:
                CollectThisAssignments(ifStatement.ThenStatement, assigned);
                if (ifStatement.ElseStatement is not null)
                {
                    CollectThisAssignments(ifStatement.ElseStatement, assigned);
                }

                break;
            case WhileStatementSyntax whileStatement:
                CollectThisAssignments(whileStatement.Statement, assigned);
                break;
            case DoStatementSyntax doStatement:
                CollectThisAssignments(doStatement.Statement, assigned);
                break;
            case ForStatementSyntax forStatement:
                CollectThisAssignments(forStatement.Statement, assigned);
                break;
            case ReturnStatementSyntax { Expression: { } expression }:
                CollectThisAssignments(expression, assigned);
                break;
        }
    }

    private static void CollectThisAssignments(ExpressionSyntax expression, HashSet<string> assigned)
    {
        switch (expression)
        {
            case AssignmentExpressionSyntax assignment:
                if (assignment.Left is PropertyAccessExpressionSyntax
                    {
                        Expression: ThisExpressionSyntax,
                        Name.Value: var propertyName,
                    })
                {
                    assigned.Add(propertyName);
                }
                else if (assignment.Left is ElementAccessExpressionSyntax
                         {
                             Expression: ThisExpressionSyntax,
                             ArgumentExpression: LiteralExpressionSyntax
                             {
                                 Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
                             } literal,
                         })
                {
                    assigned.Add(literal.CookedValue);
                }

                CollectThisAssignments(assignment.Left, assigned);
                CollectThisAssignments(assignment.Right, assigned);
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                CollectThisAssignments(parenthesized.Expression, assigned);
                break;
            case BinaryExpressionSyntax binary:
                CollectThisAssignments(binary.Left, assigned);
                CollectThisAssignments(binary.Right, assigned);
                break;
            case ConditionalExpressionSyntax conditional:
                CollectThisAssignments(conditional.Condition, assigned);
                CollectThisAssignments(conditional.WhenTrue, assigned);
                CollectThisAssignments(conditional.WhenFalse, assigned);
                break;
            case CallExpressionSyntax call:
                CollectThisAssignments(call.Expression, assigned);
                foreach (var argument in call.Arguments)
                {
                    CollectThisAssignments(argument, assigned);
                }

                break;
        }
    }

    private void CheckInstancePropertyInitialization(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> typeEnvironment)
    {
        var assignedInConstructor = new HashSet<string>(StringComparer.Ordinal);
        foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            if (constructor.Body is not null)
            {
                CollectThisAssignments(constructor.Body, assignedInConstructor);
            }
        }

        if (!Strict)
        {
            return;
        }

        foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
        {
            if ((property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
                property.IsOptional ||
                property.HasExclamation ||
                property.Initializer is not null ||
                property.Type is null)
            {
                continue;
            }

            var propertyType = TypeRelations.Materialize(_resolver.ResolveType(property.Type, typeEnvironment));
            if (propertyType.IsAny || propertyType is PrimitiveType { DisplayName: "unknown" })
            {
                continue;
            }

            if (ContainsUndefinedType(propertyType))
            {
                continue;
            }

            var propertyName = Unquote(property.Name.Value);
            if (assignedInConstructor.Contains(propertyName))
            {
                continue;
            }

            Report(property.Name.Span, 2564, DiagnosticMessages.Format(2564, propertyName));
        }
    }

    private static readonly ArrayType AnyReadonlyArrayType = new(PrimitiveType.Any, isReadonly: true);

    // Provenance: pinned typescript-go internal/checker/checker.go checkTypeNameIsReserved,
    // checkParameter/checkVariableLikeDeclaration, and internal/checker/grammarchecks.go
    // checkGrammarParameterList. This pass lives here because Checker.cs is in another
    // workstream's write domain; it is still skipped for files with parse diagnostics because
    // Compilation does not run the checker for syntax-error modules.
    private static bool IsReservedTypeName(string name) => name is
        "any" or "unknown" or "never" or "number" or "bigint" or "boolean" or
        "string" or "symbol" or "void" or "object" or "undefined";

    private void CheckReservedTypeName(IdentifierNameSyntax? name, int code)
    {
        if (name is not null && IsReservedTypeName(name.Value))
        {
            Report(name.Span, code, DiagnosticMessages.Format(code, name.Value));
        }
    }

    private void CheckDeclarationGrammar(IReadOnlyList<StatementSyntax> statements)
    {
        CheckStatementsGrammar(statements, EmptyTypeEnvironment, []);
    }

    private void CheckStatementsGrammar(
        IReadOnlyList<StatementSyntax> statements,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        for (var i = 0; i < statements.Count; i++)
        {
            CheckStatementGrammar(statements[i], environment, namespacePath);
        }
    }

    private void CheckStatementGrammar(
        StatementSyntax statement,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        switch (statement)
        {
            case BlockSyntax block:
                CheckStatementsGrammar(block.Statements, environment, namespacePath);
                break;
            case VariableStatementSyntax variableStatement:
                CheckDecoratorsGrammar(variableStatement.Decorators, environment, namespacePath);
                CheckVariableDeclarationListGrammar(variableStatement.DeclarationList, environment, namespacePath);
                break;
            case ExpressionStatementSyntax expressionStatement:
                CheckExpressionGrammar(expressionStatement.Expression, environment, namespacePath);
                break;
            case ReturnStatementSyntax { Expression: { } returnExpression }:
                CheckExpressionGrammar(returnExpression, environment, namespacePath);
                break;
            case IfStatementSyntax ifStatement:
                CheckExpressionGrammar(ifStatement.Condition, environment, namespacePath);
                CheckStatementGrammar(ifStatement.ThenStatement, environment, namespacePath);
                if (ifStatement.ElseStatement is not null)
                {
                    CheckStatementGrammar(ifStatement.ElseStatement, environment, namespacePath);
                }

                break;
            case WhileStatementSyntax whileStatement:
                CheckExpressionGrammar(whileStatement.Condition, environment, namespacePath);
                CheckStatementGrammar(whileStatement.Statement, environment, namespacePath);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerDeclaration is not null)
                {
                    CheckVariableDeclarationListGrammar(forStatement.InitializerDeclaration, environment, namespacePath);
                }

                if (forStatement.InitializerExpression is not null)
                {
                    CheckExpressionGrammar(forStatement.InitializerExpression, environment, namespacePath);
                }

                if (forStatement.Condition is not null)
                {
                    CheckExpressionGrammar(forStatement.Condition, environment, namespacePath);
                }

                if (forStatement.Incrementor is not null)
                {
                    CheckExpressionGrammar(forStatement.Incrementor, environment, namespacePath);
                }

                CheckStatementGrammar(forStatement.Statement, environment, namespacePath);
                break;
            case ForInStatementSyntax forInStatement:
                if (forInStatement.InitializerDeclaration is not null)
                {
                    CheckVariableDeclarationListGrammar(forInStatement.InitializerDeclaration, environment, namespacePath);
                }

                if (forInStatement.InitializerExpression is not null)
                {
                    CheckExpressionGrammar(forInStatement.InitializerExpression, environment, namespacePath);
                }

                CheckExpressionGrammar(forInStatement.Expression, environment, namespacePath);
                CheckStatementGrammar(forInStatement.Statement, environment, namespacePath);
                break;
            case ForOfStatementSyntax forOfStatement:
                if (forOfStatement.InitializerDeclaration is not null)
                {
                    CheckVariableDeclarationListGrammar(forOfStatement.InitializerDeclaration, environment, namespacePath);
                }

                if (forOfStatement.InitializerExpression is not null)
                {
                    CheckExpressionGrammar(forOfStatement.InitializerExpression, environment, namespacePath);
                }

                CheckExpressionGrammar(forOfStatement.Expression, environment, namespacePath);
                CheckStatementGrammar(forOfStatement.Statement, environment, namespacePath);
                break;
            case DoStatementSyntax doStatement:
                CheckStatementGrammar(doStatement.Statement, environment, namespacePath);
                CheckExpressionGrammar(doStatement.Condition, environment, namespacePath);
                break;
            case ThrowStatementSyntax throwStatement:
                CheckExpressionGrammar(throwStatement.Expression, environment, namespacePath);
                break;
            case LabeledStatementSyntax labeledStatement:
                CheckStatementGrammar(labeledStatement.Statement, environment, namespacePath);
                break;
            case WithStatementSyntax withStatement:
                CheckExpressionGrammar(withStatement.Expression, environment, namespacePath);
                CheckStatementGrammar(withStatement.Statement, environment, namespacePath);
                break;
            case SwitchStatementSyntax switchStatement:
                CheckExpressionGrammar(switchStatement.Expression, environment, namespacePath);
                foreach (var clause in switchStatement.Clauses)
                {
                    if (clause is CaseClauseSyntax caseClause)
                    {
                        CheckExpressionGrammar(caseClause.Expression, environment, namespacePath);
                    }

                    CheckStatementsGrammar(clause.Statements, environment, namespacePath);
                }

                break;
            case TryStatementSyntax tryStatement:
                CheckStatementsGrammar(tryStatement.TryBlock.Statements, environment, namespacePath);
                if (tryStatement.CatchClause is { } catchClause)
                {
                    if (catchClause.VariableDeclaration is { } catchDeclaration)
                    {
                        CheckVariableDeclarationGrammar(catchDeclaration, environment, namespacePath);
                    }

                    CheckStatementsGrammar(catchClause.Block.Statements, environment, namespacePath);
                }

                if (tryStatement.FinallyBlock is not null)
                {
                    CheckStatementsGrammar(tryStatement.FinallyBlock.Statements, environment, namespacePath);
                }

                break;
            case FunctionDeclarationSyntax functionDeclaration:
                CheckFunctionDeclarationGrammar(functionDeclaration, environment, namespacePath);
                break;
            case ClassDeclarationSyntax classDeclaration:
                CheckClassLikeGrammar(
                    classDeclaration.Name,
                    classDeclaration.TypeParameters,
                    classDeclaration.HeritageClauses,
                    classDeclaration.Members,
                    classDeclaration.Decorators,
                    environment,
                    namespacePath);
                break;
            case InterfaceDeclarationSyntax interfaceDeclaration:
                CheckReservedTypeName(interfaceDeclaration.Name, 2427);
                CheckDecoratorsGrammar(interfaceDeclaration.Decorators, environment, namespacePath);
                var interfaceEnvironment = CheckTypeParametersGrammar(
                    interfaceDeclaration.TypeParameters,
                    environment,
                    namespacePath);
                foreach (var extendedType in interfaceDeclaration.Extends)
                {
                    CheckTypeGrammar(extendedType, interfaceEnvironment, namespacePath);
                }

                foreach (var member in interfaceDeclaration.Members)
                {
                    CheckTypeElementGrammar(member, interfaceEnvironment, namespacePath);
                }

                break;
            case TypeAliasDeclarationSyntax typeAlias:
                CheckReservedTypeName(typeAlias.Name, 2457);
                CheckDecoratorsGrammar(typeAlias.Decorators, environment, namespacePath);
                var typeAliasEnvironment = CheckTypeParametersGrammar(
                    typeAlias.TypeParameters,
                    environment,
                    namespacePath);
                CheckTypeGrammar(typeAlias.Type, typeAliasEnvironment, namespacePath);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                CheckReservedTypeName(enumDeclaration.Name, 2431);
                CheckDecoratorsGrammar(enumDeclaration.Decorators, environment, namespacePath);
                foreach (var member in enumDeclaration.Members)
                {
                    if (member.Initializer is not null)
                    {
                        CheckExpressionGrammar(member.Initializer, environment, namespacePath);
                    }
                }

                break;
            case ModuleDeclarationSyntax moduleDeclaration:
                CheckDecoratorsGrammar(moduleDeclaration.Decorators, environment, namespacePath);
                var nestedNamespacePath = moduleDeclaration.Name is IdentifierNameSyntax moduleName
                    ? (namespacePath.Count == 0 ? [moduleName.Value] : [.. namespacePath, moduleName.Value])
                    : namespacePath;
                var pushedScopes = nestedNamespacePath.Count == 0
                    ? 0
                    : _resolver.PushNamespaceScopes(nestedNamespacePath);
                try
                {
                    if (moduleDeclaration.ModuleBlock is { } moduleBlock)
                    {
                        CheckStatementsGrammar(moduleBlock.Statements, environment, nestedNamespacePath);
                    }
                    else if (moduleDeclaration.Body is StatementSyntax nestedStatement)
                    {
                        CheckStatementGrammar(nestedStatement, environment, nestedNamespacePath);
                    }
                }
                finally
                {
                    if (pushedScopes > 0)
                    {
                        _resolver.PopNamespaceScopes(pushedScopes);
                    }
                }

                break;
            case ImportEqualsDeclarationSyntax importEquals:
                CheckDecoratorsGrammar(importEquals.Decorators, environment, namespacePath);
                if (importEquals.ModuleReference is ExternalModuleReferenceSyntax externalReference)
                {
                    CheckExpressionGrammar(externalReference.Expression, environment, namespacePath);
                }

                break;
            case ExportAssignmentSyntax exportAssignment:
                CheckExpressionGrammar(exportAssignment.Expression, environment, namespacePath);
                break;
        }
    }

    private void CheckVariableDeclarationListGrammar(
        VariableDeclarationListSyntax declarationList,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        foreach (var declaration in declarationList.Declarations)
        {
            CheckVariableDeclarationGrammar(declaration, environment, namespacePath);
        }
    }

    private void CheckVariableDeclarationGrammar(
        VariableDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        CheckNameGrammar(declaration.Name, environment, namespacePath);
        if (declaration.Type is not null)
        {
            CheckTypeGrammar(declaration.Type, environment, namespacePath);
        }

        if (declaration.Initializer is not null)
        {
            CheckExpressionGrammar(declaration.Initializer, environment, namespacePath);
        }
    }

    private void CheckDecoratorsGrammar(
        IReadOnlyList<DecoratorSyntax> decorators,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        for (var i = 0; i < decorators.Count; i++)
        {
            CheckExpressionGrammar(decorators[i].Expression, environment, namespacePath);
        }
    }

    private void CheckNameGrammar(
        NameSyntax name,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        switch (name)
        {
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    CheckBindingElementGrammar(element, environment, namespacePath);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    CheckBindingElementGrammar(element, environment, namespacePath);
                }

                break;
            case ComputedPropertyNameSyntax computedName:
                CheckExpressionGrammar(computedName.Expression, environment, namespacePath);
                break;
            case QualifiedNameSyntax qualifiedName:
                CheckNameGrammar(qualifiedName.Left, environment, namespacePath);
                break;
        }
    }

    private void CheckBindingElementGrammar(
        BindingElementSyntax element,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        if (element.PropertyName is not null)
        {
            CheckNameGrammar(element.PropertyName, environment, namespacePath);
        }

        CheckNameGrammar(element.Name, environment, namespacePath);
        if (element.Initializer is not null)
        {
            CheckExpressionGrammar(element.Initializer, environment, namespacePath);
        }
    }

    private IReadOnlyDictionary<string, TsType> CheckTypeParametersGrammar(
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        IReadOnlyDictionary<string, TsType> outerEnvironment,
        IReadOnlyList<string> namespacePath)
    {
        if (typeParameters.Count == 0)
        {
            return outerEnvironment;
        }

        var environment = _resolver.CreateTypeArgumentMapForGrammarCheck(typeParameters, outerEnvironment);
        foreach (var typeParameter in typeParameters)
        {
            CheckReservedTypeName(typeParameter.Name, 2368);
            if (typeParameter.Constraint is not null)
            {
                CheckTypeGrammar(typeParameter.Constraint, environment, namespacePath);
            }

            if (typeParameter.Default is not null)
            {
                CheckTypeGrammar(typeParameter.Default, environment, namespacePath);
            }
        }

        return environment;
    }

    private void CheckFunctionDeclarationGrammar(
        FunctionDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        CheckDecoratorsGrammar(declaration.Decorators, environment, namespacePath);
        var functionEnvironment = CheckTypeParametersGrammar(
            declaration.TypeParameters,
            environment,
            namespacePath);
        CheckParametersGrammar(
            declaration.Parameters,
            hasBody: declaration.Body is not null,
            functionEnvironment,
            namespacePath);
        if (declaration.ReturnType is not null)
        {
            CheckTypeGrammar(declaration.ReturnType, functionEnvironment, namespacePath);
        }

        if (declaration.Body is not null)
        {
            CheckStatementsGrammar(declaration.Body.Statements, functionEnvironment, namespacePath);
        }
    }

    private void CheckParametersGrammar(
        IReadOnlyList<ParameterSyntax> parameters,
        bool hasBody,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        var restNotLastReported = false;
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            ReportInvalidParameterPropertyBindingPattern(parameter);
            if (parameter.IsRest && i != parameters.Count - 1 && !restNotLastReported)
            {
                Report(
                    GetRestParameterDotDotDotSpan(parameter),
                    1014,
                    DiagnosticMessages.Format(1014));
                restNotLastReported = true;
            }

            if (parameter.Initializer is not null && !hasBody)
            {
                Report(parameter.Span, 2371, DiagnosticMessages.Format(2371));
            }

            // A mapped type over an infer-scoped tuple parameter cannot be resolved from the
            // outer type environment during this early grammar pass; leave its relation check
            // to the normal conditional-type resolution path.
            var isUnresolvedInferMappedRest =
                parameter.Type is MappedTypeSyntax mappedType &&
                mappedType.Constraint is KeyOfTypeSyntax keyOfType &&
                keyOfType.Type is TypeReferenceSyntax { TypeName: IdentifierNameSyntax mappedTarget } &&
                !environment.ContainsKey(mappedTarget.Value);
            if (parameter.IsRest &&
                parameter.Name is not (ObjectBindingPatternSyntax or ArrayBindingPatternSyntax) &&
                parameter.Type is not null &&
                !isUnresolvedInferMappedRest)
            {
                var parameterType = _resolver.ResolveTypeForGrammarCheck(parameter.Type, environment);
                if (!TypeRelations.IsAssignableTo(
                        TypeRelations.Materialize(parameterType),
                        AnyReadonlyArrayType))
                {
                    Report(parameter.Span, 2370, DiagnosticMessages.Format(2370));
                }
            }

            CheckDecoratorsGrammar(parameter.Decorators, environment, namespacePath);
            CheckNameGrammar(parameter.Name, environment, namespacePath);
            if (parameter.Type is not null)
            {
                CheckTypeGrammar(parameter.Type, environment, namespacePath);
            }

            if (parameter.Initializer is not null)
            {
                CheckExpressionGrammar(parameter.Initializer, environment, namespacePath);
            }
        }
    }

    private static TextSpan GetRestParameterDotDotDotSpan(ParameterSyntax parameter)
    {
        // TS1014 is reported on DotDotDotToken, while TS2370/TS2371 start at the parameter node.
        var searchStart = parameter.Span.Start;
        var searchEnd = parameter.Name.Span.Start;
        if (searchEnd > searchStart)
        {
            var prefix = parameter.Source.ToString(TextSpan.FromBounds(searchStart, searchEnd));
            var index = prefix.LastIndexOf("...", StringComparison.Ordinal);
            if (index >= 0)
            {
                return new TextSpan(searchStart + index, 3);
            }
        }

        return parameter.Span;
    }

    private void CheckClassLikeGrammar(
        IdentifierNameSyntax? name,
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        IReadOnlyList<HeritageClauseSyntax> heritageClauses,
        IReadOnlyList<ClassElementSyntax> members,
        IReadOnlyList<DecoratorSyntax> decorators,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        CheckReservedTypeName(name, 2414);
        CheckDecoratorsGrammar(decorators, environment, namespacePath);
        var classEnvironment = CheckTypeParametersGrammar(typeParameters, environment, namespacePath);
        foreach (var heritageClause in heritageClauses)
        {
            foreach (var heritageType in heritageClause.Types)
            {
                CheckExpressionGrammar(heritageType.Expression, classEnvironment, namespacePath);
                foreach (var typeArgument in heritageType.TypeArguments)
                {
                    CheckTypeGrammar(typeArgument, classEnvironment, namespacePath);
                }
            }
        }

        foreach (var member in members)
        {
            CheckClassElementGrammar(member, classEnvironment, namespacePath);
        }
    }

    private void CheckClassElementGrammar(
        ClassElementSyntax member,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        switch (member)
        {
            case ConstructorDeclarationSyntax constructorDeclaration:
                CheckDecoratorsGrammar(constructorDeclaration.Decorators, environment, namespacePath);
                var constructorEnvironment = CheckTypeParametersGrammar(
                    constructorDeclaration.TypeParameters,
                    environment,
                    namespacePath);
                CheckParametersGrammar(
                    constructorDeclaration.Parameters,
                    hasBody: constructorDeclaration.Body is not null,
                    constructorEnvironment,
                    namespacePath);
                if (constructorDeclaration.ReturnType is not null)
                {
                    CheckTypeGrammar(constructorDeclaration.ReturnType, constructorEnvironment, namespacePath);
                }

                if (constructorDeclaration.Body is not null)
                {
                    CheckStatementsGrammar(
                        constructorDeclaration.Body.Statements,
                        constructorEnvironment,
                        namespacePath);
                }

                break;
            case MethodDeclarationSyntax methodDeclaration:
                CheckDecoratorsGrammar(methodDeclaration.Decorators, environment, namespacePath);
                CheckNameGrammar(methodDeclaration.Name, environment, namespacePath);
                var methodEnvironment = CheckTypeParametersGrammar(
                    methodDeclaration.TypeParameters,
                    environment,
                    namespacePath);
                CheckParametersGrammar(
                    methodDeclaration.Parameters,
                    hasBody: methodDeclaration.Body is not null,
                    methodEnvironment,
                    namespacePath);
                if (methodDeclaration.ReturnType is not null)
                {
                    CheckTypeGrammar(methodDeclaration.ReturnType, methodEnvironment, namespacePath);
                }

                if (methodDeclaration.Body is not null)
                {
                    CheckStatementsGrammar(methodDeclaration.Body.Statements, methodEnvironment, namespacePath);
                }

                break;
            case GetAccessorDeclarationSyntax getterDeclaration:
                CheckDecoratorsGrammar(getterDeclaration.Decorators, environment, namespacePath);
                CheckNameGrammar(getterDeclaration.Name, environment, namespacePath);
                CheckParametersGrammar(
                    getterDeclaration.Parameters,
                    hasBody: getterDeclaration.Body is not null,
                    environment,
                    namespacePath);
                if (getterDeclaration.ReturnType is not null)
                {
                    CheckTypeGrammar(getterDeclaration.ReturnType, environment, namespacePath);
                }

                if (getterDeclaration.Body is not null)
                {
                    CheckStatementsGrammar(getterDeclaration.Body.Statements, environment, namespacePath);
                }

                break;
            case SetAccessorDeclarationSyntax setterDeclaration:
                CheckDecoratorsGrammar(setterDeclaration.Decorators, environment, namespacePath);
                CheckNameGrammar(setterDeclaration.Name, environment, namespacePath);
                CheckParametersGrammar(
                    setterDeclaration.Parameters,
                    hasBody: setterDeclaration.Body is not null,
                    environment,
                    namespacePath);
                if (setterDeclaration.ReturnType is not null)
                {
                    CheckTypeGrammar(setterDeclaration.ReturnType, environment, namespacePath);
                }

                if (setterDeclaration.Body is not null)
                {
                    CheckStatementsGrammar(setterDeclaration.Body.Statements, environment, namespacePath);
                }

                break;
            case PropertyDeclarationSyntax propertyDeclaration:
                CheckDecoratorsGrammar(propertyDeclaration.Decorators, environment, namespacePath);
                CheckNameGrammar(propertyDeclaration.Name, environment, namespacePath);
                if (propertyDeclaration.Type is not null)
                {
                    CheckTypeGrammar(propertyDeclaration.Type, environment, namespacePath);
                }

                if (propertyDeclaration.Initializer is not null)
                {
                    CheckExpressionGrammar(propertyDeclaration.Initializer, environment, namespacePath);
                }

                break;
            case ClassStaticBlockDeclarationSyntax staticBlock:
                CheckDecoratorsGrammar(staticBlock.Decorators, environment, namespacePath);
                CheckStatementsGrammar(staticBlock.Body.Statements, environment, namespacePath);
                break;
            case ClassIndexSignatureSyntax indexSignature:
                CheckTypeGrammar(indexSignature.KeyType, environment, namespacePath);
                CheckTypeGrammar(indexSignature.ValueType, environment, namespacePath);
                break;
        }
    }

    private void CheckTypeElementGrammar(
        TypeElementSyntax member,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        switch (member)
        {
            case PropertySignatureSyntax propertySignature:
                CheckNameGrammar(propertySignature.Name, environment, namespacePath);
                if (propertySignature.Type is not null)
                {
                    CheckTypeGrammar(propertySignature.Type, environment, namespacePath);
                }

                break;
            case MethodSignatureSyntax methodSignature:
                CheckNameGrammar(methodSignature.Name, environment, namespacePath);
                var methodEnvironment = CheckTypeParametersGrammar(
                    methodSignature.TypeParameters,
                    environment,
                    namespacePath);
                CheckParametersGrammar(
                    methodSignature.Parameters,
                    hasBody: false,
                    methodEnvironment,
                    namespacePath);
                if (methodSignature.ReturnType is not null)
                {
                    CheckTypeGrammar(methodSignature.ReturnType, methodEnvironment, namespacePath);
                }

                break;
            case CallSignatureSyntax callSignature:
                var callEnvironment = CheckTypeParametersGrammar(
                    callSignature.TypeParameters,
                    environment,
                    namespacePath);
                CheckParametersGrammar(
                    callSignature.Parameters,
                    hasBody: false,
                    callEnvironment,
                    namespacePath);
                if (callSignature.ReturnType is not null)
                {
                    CheckTypeGrammar(callSignature.ReturnType, callEnvironment, namespacePath);
                }

                break;
            case ConstructSignatureSyntax constructSignature:
                var constructEnvironment = CheckTypeParametersGrammar(
                    constructSignature.TypeParameters,
                    environment,
                    namespacePath);
                CheckParametersGrammar(
                    constructSignature.Parameters,
                    hasBody: false,
                    constructEnvironment,
                    namespacePath);
                if (constructSignature.ReturnType is not null)
                {
                    CheckTypeGrammar(constructSignature.ReturnType, constructEnvironment, namespacePath);
                }

                break;
            case IndexSignatureSyntax indexSignature:
                CheckTypeGrammar(indexSignature.KeyType, environment, namespacePath);
                CheckTypeGrammar(indexSignature.ValueType, environment, namespacePath);
                break;
        }
    }

    private void CheckTypeGrammar(
        TypeSyntax type,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        switch (type)
        {
            case LiteralTypeSyntax literalType:
                CheckExpressionGrammar(literalType.Literal, environment, namespacePath);
                break;
            case TypeReferenceSyntax typeReference:
                CheckNameGrammar(typeReference.TypeName, environment, namespacePath);
                foreach (var typeArgument in typeReference.TypeArguments)
                {
                    CheckTypeGrammar(typeArgument, environment, namespacePath);
                }

                break;
            case ArrayTypeSyntax arrayType:
                CheckTypeGrammar(arrayType.ElementType, environment, namespacePath);
                break;
            case TupleTypeSyntax tupleType:
                foreach (var element in tupleType.Elements)
                {
                    CheckTypeGrammar(element, environment, namespacePath);
                }

                break;
            case UnionTypeSyntax unionType:
                foreach (var member in unionType.Types)
                {
                    CheckTypeGrammar(member, environment, namespacePath);
                }

                break;
            case IntersectionTypeSyntax intersectionType:
                foreach (var member in intersectionType.Types)
                {
                    CheckTypeGrammar(member, environment, namespacePath);
                }

                break;
            case ParenthesizedTypeSyntax parenthesizedType:
                CheckTypeGrammar(parenthesizedType.Type, environment, namespacePath);
                break;
            case ObjectTypeSyntax objectType:
                foreach (var member in objectType.Members)
                {
                    CheckTypeElementGrammar(member, environment, namespacePath);
                }

                break;
            case ConditionalTypeSyntax conditionalType:
                CheckTypeGrammar(conditionalType.CheckType, environment, namespacePath);
                CheckTypeGrammar(conditionalType.ExtendsType, environment, namespacePath);
                CheckTypeGrammar(conditionalType.TrueType, environment, namespacePath);
                CheckTypeGrammar(conditionalType.FalseType, environment, namespacePath);
                break;
            case InferTypeSyntax inferType:
                CheckReservedTypeName(inferType.Name, 2368);
                if (inferType.Constraint is not null)
                {
                    CheckTypeGrammar(inferType.Constraint, environment, namespacePath);
                }

                break;
            case MappedTypeSyntax mappedType:
                CheckReservedTypeName(mappedType.TypeParameterName, 2368);
                CheckTypeGrammar(mappedType.Constraint, environment, namespacePath);
                if (mappedType.NameType is not null)
                {
                    CheckTypeGrammar(mappedType.NameType, environment, namespacePath);
                }

                if (mappedType.Type is not null)
                {
                    CheckTypeGrammar(mappedType.Type, environment, namespacePath);
                }

                break;
            case IndexedAccessTypeSyntax indexedAccessType:
                CheckTypeGrammar(indexedAccessType.ObjectType, environment, namespacePath);
                CheckTypeGrammar(indexedAccessType.IndexType, environment, namespacePath);
                break;
            case KeyOfTypeSyntax keyOfType:
                CheckTypeGrammar(keyOfType.Type, environment, namespacePath);
                break;
            case TypeOperatorSyntax typeOperator:
                CheckTypeGrammar(typeOperator.Type, environment, namespacePath);
                break;
            case TypeQuerySyntax typeQuery:
                CheckNameGrammar(typeQuery.ExpressionName, environment, namespacePath);
                foreach (var typeArgument in typeQuery.TypeArguments)
                {
                    CheckTypeGrammar(typeArgument, environment, namespacePath);
                }

                break;
            case TypePredicateSyntax { Type: { } predicateType }:
                CheckTypeGrammar(predicateType, environment, namespacePath);
                break;
            case FunctionTypeSyntax functionType:
                var functionEnvironment = CheckTypeParametersGrammar(
                    functionType.TypeParameters,
                    environment,
                    namespacePath);
                CheckParametersGrammar(
                    functionType.Parameters,
                    hasBody: false,
                    functionEnvironment,
                    namespacePath);
                if (functionType.ReturnType is not null)
                {
                    CheckTypeGrammar(functionType.ReturnType, functionEnvironment, namespacePath);
                }

                break;
            case RestTypeSyntax restType:
                CheckTypeGrammar(restType.Type, environment, namespacePath);
                break;
            case OptionalTypeSyntax optionalType:
                CheckTypeGrammar(optionalType.Type, environment, namespacePath);
                break;
            case NamedTupleMemberSyntax namedTupleMember:
                CheckTypeGrammar(namedTupleMember.Type, environment, namespacePath);
                break;
            case ImportTypeSyntax importType:
                CheckTypeGrammar(importType.Argument, environment, namespacePath);
                if (importType.Attributes is not null)
                {
                    CheckTypeGrammar(importType.Attributes, environment, namespacePath);
                }

                foreach (var typeArgument in importType.TypeArguments)
                {
                    CheckTypeGrammar(typeArgument, environment, namespacePath);
                }

                break;
            case TemplateLiteralTypeSyntax templateLiteralType:
                foreach (var span in templateLiteralType.Spans)
                {
                    CheckTypeGrammar(span.Type, environment, namespacePath);
                }

                break;
        }
    }

    private void CheckExpressionGrammar(
        ExpressionSyntax root,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        var stack = new Stack<(ExpressionSyntax Expression, IReadOnlyDictionary<string, TsType> Environment)>();
        stack.Push((root, environment));
        while (stack.Count > 0)
        {
            var (expression, currentEnvironment) = stack.Pop();
            switch (expression)
            {
                case IdentifierExpressionSyntax or LiteralExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or
                    MetaPropertySyntax or RegularExpressionLiteralSyntax or OmittedExpressionSyntax or JsxTextSyntax or
                    JsxOpeningFragmentSyntax or JsxClosingFragmentSyntax:
                    break;
                case ComputedPropertyNameSyntax computedName:
                    stack.Push((computedName.Expression, currentEnvironment));
                    break;
                case ParenthesizedExpressionSyntax parenthesizedExpression:
                    stack.Push((parenthesizedExpression.Expression, currentEnvironment));
                    break;
                case PrefixUnaryExpressionSyntax prefixUnaryExpression:
                    stack.Push((prefixUnaryExpression.Operand, currentEnvironment));
                    break;
                case PostfixUnaryExpressionSyntax postfixUnaryExpression:
                    stack.Push((postfixUnaryExpression.Operand, currentEnvironment));
                    break;
                case BinaryExpressionSyntax binaryExpression:
                    stack.Push((binaryExpression.Right, currentEnvironment));
                    stack.Push((binaryExpression.Left, currentEnvironment));
                    break;
                case AssignmentExpressionSyntax assignmentExpression:
                    stack.Push((assignmentExpression.Right, currentEnvironment));
                    stack.Push((assignmentExpression.Left, currentEnvironment));
                    break;
                case ConditionalExpressionSyntax conditionalExpression:
                    stack.Push((conditionalExpression.WhenFalse, currentEnvironment));
                    stack.Push((conditionalExpression.WhenTrue, currentEnvironment));
                    stack.Push((conditionalExpression.Condition, currentEnvironment));
                    break;
                case CallExpressionSyntax callExpression:
                    foreach (var typeArgument in callExpression.TypeArguments)
                    {
                        CheckTypeGrammar(typeArgument, currentEnvironment, namespacePath);
                    }

                    for (var i = callExpression.Arguments.Count - 1; i >= 0; i--)
                    {
                        stack.Push((callExpression.Arguments[i], currentEnvironment));
                    }

                    stack.Push((callExpression.Expression, currentEnvironment));
                    break;
                case NewExpressionSyntax newExpression:
                    foreach (var typeArgument in newExpression.TypeArguments)
                    {
                        CheckTypeGrammar(typeArgument, currentEnvironment, namespacePath);
                    }

                    for (var i = newExpression.Arguments.Count - 1; i >= 0; i--)
                    {
                        stack.Push((newExpression.Arguments[i], currentEnvironment));
                    }

                    stack.Push((newExpression.Expression, currentEnvironment));
                    break;
                case PropertyAccessExpressionSyntax propertyAccess:
                    stack.Push((propertyAccess.Expression, currentEnvironment));
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    stack.Push((elementAccess.ArgumentExpression, currentEnvironment));
                    stack.Push((elementAccess.Expression, currentEnvironment));
                    break;
                case ArrayLiteralExpressionSyntax arrayLiteral:
                    for (var i = arrayLiteral.Elements.Count - 1; i >= 0; i--)
                    {
                        stack.Push((arrayLiteral.Elements[i], currentEnvironment));
                    }

                    break;
                case ObjectLiteralExpressionSyntax objectLiteral:
                    CheckObjectLiteralGrammar(objectLiteral, currentEnvironment, namespacePath, stack);
                    break;
                case TemplateExpressionSyntax templateExpression:
                    for (var i = templateExpression.Spans.Count - 1; i >= 0; i--)
                    {
                        stack.Push((templateExpression.Spans[i].Expression, currentEnvironment));
                    }

                    break;
                case TaggedTemplateExpressionSyntax taggedTemplate:
                    foreach (var typeArgument in taggedTemplate.TypeArguments)
                    {
                        CheckTypeGrammar(typeArgument, currentEnvironment, namespacePath);
                    }

                    stack.Push((taggedTemplate.Template, currentEnvironment));
                    stack.Push((taggedTemplate.Tag, currentEnvironment));
                    break;
                case ArrowFunctionSyntax arrowFunction:
                    var arrowEnvironment = CheckTypeParametersGrammar(
                        arrowFunction.TypeParameters,
                        currentEnvironment,
                        namespacePath);
                    CheckParametersGrammar(
                        arrowFunction.Parameters,
                        hasBody: true,
                        arrowEnvironment,
                        namespacePath);
                    if (arrowFunction.ReturnType is not null)
                    {
                        CheckTypeGrammar(arrowFunction.ReturnType, arrowEnvironment, namespacePath);
                    }

                    if (arrowFunction.Body is BlockSyntax arrowBlock)
                    {
                        CheckStatementsGrammar(arrowBlock.Statements, arrowEnvironment, namespacePath);
                    }
                    else if (arrowFunction.Body is ExpressionSyntax arrowExpression)
                    {
                        stack.Push((arrowExpression, arrowEnvironment));
                    }

                    break;
                case FunctionExpressionSyntax functionExpression:
                    CheckFunctionDeclarationGrammar(functionExpression.Declaration, currentEnvironment, namespacePath);
                    break;
                case ClassExpressionSyntax classExpression:
                    CheckClassLikeGrammar(
                        classExpression.Name,
                        classExpression.TypeParameters,
                        classExpression.HeritageClauses,
                        classExpression.Members,
                        classExpression.Decorators,
                        currentEnvironment,
                        namespacePath);
                    break;
                case AsExpressionSyntax asExpression:
                    CheckTypeGrammar(asExpression.Type, currentEnvironment, namespacePath);
                    stack.Push((asExpression.Expression, currentEnvironment));
                    break;
                case NonNullExpressionSyntax nonNullExpression:
                    stack.Push((nonNullExpression.Expression, currentEnvironment));
                    break;
                case InstantiationExpressionSyntax instantiationExpression:
                    foreach (var typeArgument in instantiationExpression.TypeArguments)
                    {
                        CheckTypeGrammar(typeArgument, currentEnvironment, namespacePath);
                    }

                    stack.Push((instantiationExpression.Expression, currentEnvironment));
                    break;
                case TypeAssertionExpressionSyntax typeAssertion:
                    CheckTypeGrammar(typeAssertion.Type, currentEnvironment, namespacePath);
                    stack.Push((typeAssertion.Expression, currentEnvironment));
                    break;
                case YieldExpressionSyntax { Expression: { } yieldExpression }:
                    stack.Push((yieldExpression, currentEnvironment));
                    break;
                case SpreadElementSyntax spreadElement:
                    stack.Push((spreadElement.Expression, currentEnvironment));
                    break;
                case JsxAttributesSyntax jsxAttributes:
                    CheckJsxAttributesGrammar(jsxAttributes, currentEnvironment, namespacePath, stack);
                    break;
                case JsxOpeningElementSyntax jsxOpeningElement:
                    CheckJsxOpeningElementGrammar(jsxOpeningElement, currentEnvironment, namespacePath, stack);
                    break;
                case JsxSelfClosingElementSyntax jsxSelfClosingElement:
                    CheckJsxOpeningElementGrammar(
                        jsxSelfClosingElement.TagName,
                        jsxSelfClosingElement.TypeArguments,
                        jsxSelfClosingElement.Attributes,
                        currentEnvironment,
                        namespacePath,
                        stack);
                    break;
                case JsxClosingElementSyntax jsxClosingElement:
                    stack.Push((jsxClosingElement.TagName, currentEnvironment));
                    break;
                case JsxElementSyntax jsxElement:
                    CheckJsxOpeningElementGrammar(jsxElement.OpeningElement, currentEnvironment, namespacePath, stack);
                    for (var i = jsxElement.Children.Count - 1; i >= 0; i--)
                    {
                        stack.Push((jsxElement.Children[i], currentEnvironment));
                    }

                    stack.Push((jsxElement.ClosingElement, currentEnvironment));
                    break;
                case JsxFragmentSyntax jsxFragment:
                    for (var i = jsxFragment.Children.Count - 1; i >= 0; i--)
                    {
                        stack.Push((jsxFragment.Children[i], currentEnvironment));
                    }

                    break;
                case JsxExpressionSyntax { Expression: { } jsxExpression }:
                    stack.Push((jsxExpression, currentEnvironment));
                    break;
                case QualifiedNameSyntax qualifiedName:
                    stack.Push((qualifiedName.Left, currentEnvironment));
                    break;
            }
        }
    }

    private void CheckObjectLiteralGrammar(
        ObjectLiteralExpressionSyntax objectLiteral,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        Stack<(ExpressionSyntax Expression, IReadOnlyDictionary<string, TsType> Environment)> stack)
    {
        foreach (var property in objectLiteral.Properties)
        {
            switch (property)
            {
                case PropertyAssignmentSyntax propertyAssignment:
                    CheckNameGrammar(propertyAssignment.Name, environment, namespacePath);
                    stack.Push((propertyAssignment.Initializer, environment));
                    break;
                case ShorthandPropertyAssignmentSyntax { Initializer: { } shorthandInitializer }:
                    stack.Push((shorthandInitializer, environment));
                    break;
                case SpreadAssignmentSyntax spreadAssignment:
                    stack.Push((spreadAssignment.Expression, environment));
                    break;
                case ClassElementSyntax classElement:
                    CheckClassElementGrammar(classElement, environment, namespacePath);
                    break;
            }
        }
    }

    private void CheckJsxAttributesGrammar(
        JsxAttributesSyntax attributes,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        Stack<(ExpressionSyntax Expression, IReadOnlyDictionary<string, TsType> Environment)> stack)
    {
        foreach (var property in attributes.Properties)
        {
            switch (property)
            {
                case JsxAttributeSyntax jsxAttribute:
                    CheckNameGrammar(jsxAttribute.Name, environment, namespacePath);
                    if (jsxAttribute.Initializer is not null)
                    {
                        stack.Push((jsxAttribute.Initializer, environment));
                    }

                    break;
                case JsxSpreadAttributeSyntax jsxSpreadAttribute:
                    stack.Push((jsxSpreadAttribute.Expression, environment));
                    break;
            }
        }
    }

    private void CheckJsxOpeningElementGrammar(
        JsxOpeningElementSyntax openingElement,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        Stack<(ExpressionSyntax Expression, IReadOnlyDictionary<string, TsType> Environment)> stack)
    {
        CheckJsxOpeningElementGrammar(
            openingElement.TagName,
            openingElement.TypeArguments,
            openingElement.Attributes,
            environment,
            namespacePath,
            stack);
    }

    private void CheckJsxOpeningElementGrammar(
        ExpressionSyntax tagName,
        IReadOnlyList<TypeSyntax> typeArguments,
        JsxAttributesSyntax attributes,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        Stack<(ExpressionSyntax Expression, IReadOnlyDictionary<string, TsType> Environment)> stack)
    {
        stack.Push((tagName, environment));
        foreach (var typeArgument in typeArguments)
        {
            CheckTypeGrammar(typeArgument, environment, namespacePath);
        }

        CheckJsxAttributesGrammar(attributes, environment, namespacePath, stack);
    }
}
