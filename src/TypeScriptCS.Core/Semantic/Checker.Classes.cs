using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly Dictionary<ClassDeclarationSyntax, IReadOnlyList<string>> _classDeclarationNamespacePaths =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _resolvingClassStaticThisProperties =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _checkedInstanceFieldInitializerDiagnostics =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private int _activeClassBodyDepth;

    private void CheckClassDeclarations()
    {
        CheckInterfaceImplicitAnyDeclarations(_sourceFile.Statements);
        CheckForInOfTypeAnnotationGrammar(_sourceFile.Statements);

        if (_module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CheckPrivateIdentifierAssignmentsOutsideClassBodies();

        foreach (var statement in _sourceFile.Statements)
        {
            CheckClassDeclarationStatement(statement, [], inAmbientContext: false);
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
        _activeClassBodyDepth++;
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
        if (_activeClassBodyDepth == 0 && IsAnyLikePrivateIdentifierReceiver(type))
        {
            Report(
                access.Name.Span,
                18016,
                DiagnosticMessages.Format(18016));
            return;
        }

        if (_currentStaticBlockClass is not { Name: { } className })
        {
            return;
        }

        var staticClassName = $"typeof {className.Value}";
        if (type is not ObjectType objectType ||
            objectType.Name is null ||
            objectType.Name == className.Value ||
            objectType.Name == staticClassName ||
            !objectType.Properties.Any(property => property.Name == access.Name.Value))
        {
            return;
        }

        Report(
            access.Name.Span,
            18013,
            DiagnosticMessages.Format(18013, access.Name.Value, objectType.Name));
    }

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
            case ModuleDeclarationSyntax { ModuleBlock: { } moduleBlock } module:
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
            constructSignatures =
            [
                new ConstructorType(
                    ResolveClassConstructorParameters(declaration, effectiveEnvironment, null),
                    classSymbol.Type,
                    classSymbol.Name,
                    TypeResolver.GetTypeParameters(effectiveEnvironment, declaration.TypeParameters)),
            ];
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
                IsReadonly: true));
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
            properties.Add(new TsProperty(setterName, setterType, IsOptional: false, IsReadonly: false));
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
        CheckClassDecoratorUseBeforeDeclaration(declaration, inAmbientContext);
        CheckClassDecorators(declaration.Decorators);
        CheckLegacyConstructorParameterDecorators(declaration);
        CheckClassMemberDuplicates(declaration);
        CheckClassMemberImplementations(declaration, inAmbientContext);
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

        if ((declaration.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
        {
            return;
        }

        CheckInstanceFieldInitializerScoping(declaration);
        CheckInstanceFieldInitializerPropertyAccesses(declaration);

        var instanceType = classSymbol?.Type ??
            (declaration.Name is not null && _types.TryGetValue(declaration.Name.Value, out var typeSymbol)
                ? typeSymbol.Type
                : null);

        var assignedInConstructor = new HashSet<string>(StringComparer.Ordinal);
        foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            if (constructor.Body is not null)
            {
                CollectThisAssignments(constructor.Body, assignedInConstructor);
            }
        }

        var typeEnvironment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
        TsType? staticThisType = null;
        if (Strict)
        {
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

        CheckAbstractMemberImplementations(declaration);

        var previousActiveClassBodyDepth = _activeClassBodyDepth;
        _activeClassBodyDepth++;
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
            _activeClassBodyDepth = previousActiveClassBodyDepth;
        }
    }

    private static bool ContainsUndefinedType(TsType type) =>
        type is PrimitiveType { DisplayName: "undefined" } ||
        type is UnionType union && union.Types.Any(ContainsUndefinedType);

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
}
