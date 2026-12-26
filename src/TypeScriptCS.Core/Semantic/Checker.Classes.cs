using System.Runtime.CompilerServices;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly Dictionary<ClassDeclarationSyntax, IReadOnlyList<string>> _classDeclarationNamespacePaths =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly Dictionary<ClassDeclarationSyntax, ModuleBlockSyntax?> _classDeclarationNamespaceBlocks =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _resolvingClassStaticThisProperties =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _resolvingStaticBlockPropertyInference =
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
    private ModuleResolver? _importTypeModuleResolver;

    private ModuleBinder? ResolveImportTypeModule(ImportTypeSyntax importType)
    {
        if (_module is null || _linkContext is null)
        {
            return null;
        }

        if (importType.Argument is not LiteralTypeSyntax
            {
                Literal: LiteralExpressionSyntax
                {
                    Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
                } literal,
            })
        {
            return null;
        }

        var specifier = literal.CookedValue;
        _importTypeModuleResolver ??= new ModuleResolver(_linkContext.Options);
        var resolution = _importTypeModuleResolver.Resolve(
            _module.FilePath,
            specifier,
            GetImportTypeResolutionMode(importType.Attributes));
        var resolvedBinder = resolution is not null
            ? _linkContext.GetModule(resolution.FilePath)?.Binder
            : null;
        var ambientBinder = _linkContext.GetAmbientModule(specifier)?.Binder;
        if (ambientBinder is not null &&
            (resolvedBinder is null || !resolvedBinder.Module.Syntax.IsExternalModule))
        {
            // Ambient external modules in declaration packages often merge with a global
            // class/namespace (`declare namespace Mocha { ... }` + `export = Mocha`).
            // Re-expose the merged global namespace's exported members on the module face.
            return ambientBinder;
        }

        return resolvedBinder ?? ambientBinder;
    }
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
        EnsureAllClassStaticMemberCaches();

        foreach (var statement in _sourceFile.Statements)
        {
            CheckClassDeclarationStatement(statement, [], inAmbientContext: false, namespaceBlock: null);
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
        if (_sourceFile.Source.Bytes.IndexOf("for"u8) < 0)
        {
            return;
        }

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
        if (!Strict || _sourceFile.Source.Bytes.IndexOf("interface"u8) < 0)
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
            _resolver.CreateTypeArgumentMap(classDeclaration.TypeParameters, CurrentTypeEnvironment));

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

    private void CheckStaticBlockPropertyWriteTarget(ExpressionSyntax target)
    {
        if (_currentStaticBlockClass is null)
        {
            return;
        }

        target = UnwrapParentheses(target);
        switch (target)
        {
            case PropertyAccessExpressionSyntax access:
                CheckStaticBlockPropertyAccess(access);
                break;
            case AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment:
                CheckStaticBlockPropertyWriteTarget(assignment.Left);
                break;
            case BinaryExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } binary:
                CheckStaticBlockPropertyWriteTarget(binary.Left);
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            CheckStaticBlockPropertyWriteTarget(assignment.Initializer);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            CheckStaticBlockPropertyWriteTarget(shorthand.Name);
                            break;
                        case SpreadAssignmentSyntax spread:
                            CheckStaticBlockPropertyWriteTarget(spread.Expression);
                            break;
                    }
                }

                break;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                foreach (var element in arrayLiteral.Elements)
                {
                    CheckStaticBlockPropertyWriteTarget(element);
                }

                break;
            case SpreadElementSyntax spreadElement:
                CheckStaticBlockPropertyWriteTarget(spreadElement.Expression);
                break;
        }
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
            (_enclosingClassBodies.Any(body => ReferenceEquals(body, declaringClassBody)) ||
             (access.Span.Start >= declaringClassBody.Span.Start &&
              access.Span.End <= declaringClassBody.Span.End)))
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

    private enum ClassMemberAccessibility
    {
        Public,
        Protected,
        Private,
    }

    private static ClassMemberAccessibility GetClassMemberAccessibility(TsProperty property)
    {
        if (property.CheckFlags.HasAny(CheckFlags.ContainsPrivate))
        {
            return ClassMemberAccessibility.Private;
        }

        if (property.CheckFlags.HasAny(CheckFlags.ContainsPublic))
        {
            return ClassMemberAccessibility.Public;
        }

        return property.CheckFlags.HasAny(CheckFlags.ContainsProtected)
            ? ClassMemberAccessibility.Protected
            : ClassMemberAccessibility.Public;
    }

    private void CheckClassMemberAccessibility(PropertyAccessExpressionSyntax access, TsType expressionType)
    {
        if (access.Name.Value.StartsWith('#'))
        {
            return;
        }

        var receiverType = TypeRelations.Materialize(expressionType);
        if (receiverType.IsAny || receiverType is ErrorType)
        {
            return;
        }

        if (receiverType is TypeParameterType { Constraint: { } constraint })
        {
            receiverType = TypeRelations.Materialize(constraint);
        }

        if (!TryGetPropertyMetadataForWrite(expressionType, access.Name.Value, out var property))
        {
            return;
        }

        var accessibility = GetClassMemberAccessibility(property);
        if (accessibility == ClassMemberAccessibility.Public)
        {
            return;
        }

        var receiverObject = receiverType as ObjectType;
        var declaringClass = receiverObject is null
            ? null
            : TypeRelations.GetDeclaringClassSymbol(receiverObject, property);
        var declaringBody = declaringClass?.Declaration ??
            (property.Declaration is { } declaration ? FindPrivateIdentifierDeclaringClassBody(declaration) : null);
        var declaringName = declaringClass?.Name ??
            GetClassBodyName(declaringBody) ??
            receiverObject?.Name;
        if (declaringName is null)
        {
            return;
        }

        if (accessibility == ClassMemberAccessibility.Private)
        {
            if (!IsAccessWithinClassBody(access, declaringBody, declaringClass))
            {
                Report(
                    access.Name.Span,
                    2341,
                    DiagnosticMessages.Format(2341, access.Name.Value, declaringName));
            }

            return;
        }

        if (UnwrapParentheses(access.Expression) is SuperExpressionSyntax)
        {
            return;
        }

        var enclosingBody = FindEnclosingDerivedClassBody(declaringBody, declaringClass);
        var enclosingClass = enclosingBody is null ? null : GetClassSymbolForBody(enclosingBody);
        if (enclosingBody is null)
        {
            Report(
                access.Name.Span,
                2445,
                DiagnosticMessages.Format(2445, access.Name.Value, declaringName));
            return;
        }

        if (property.CheckFlags.HasAny(CheckFlags.ContainsStatic))
        {
            return;
        }

        if (enclosingClass is null ||
            receiverObject is null ||
            TypeRelations.Materialize(enclosingClass.Type) is not ObjectType enclosingType)
        {
            return;
        }

        if (receiverObject.GenericSymbol is not ClassSymbol receiverClass ||
            !TypeRelations.IsClassDerivedFrom(receiverClass, enclosingClass))
        {
            Report(
                access.Name.Span,
                2446,
                DiagnosticMessages.Format(
                    2446,
                    access.Name.Value,
                    enclosingType.DisplayName,
                    receiverType.DisplayName));
        }
    }

    private bool IsAccessWithinClassBody(
        PropertyAccessExpressionSyntax access,
        SyntaxNode? declaringBody,
        ClassSymbol? declaringClass)
    {
        if (declaringBody is not null)
        {
            if (_enclosingClassBodies.Any(body => ReferenceEquals(body, declaringBody)) ||
                ReferenceEquals(access.Source, declaringBody.Source) &&
                access.Span.Start >= declaringBody.Span.Start &&
                access.Span.End <= declaringBody.Span.End)
            {
                return true;
            }
        }

        if (declaringClass is null)
        {
            return false;
        }

        for (var i = _enclosingClassBodies.Count - 1; i >= 0; i--)
        {
            if (GetClassSymbolForBody(_enclosingClassBodies[i]) is { } bodyClass &&
                ReferenceEquals(bodyClass, declaringClass))
            {
                return true;
            }
        }

        return false;
    }

    private void CheckObjectDestructuringMemberAccessibility(
        TsType rawSource,
        string propertyName,
        SyntaxNode location,
        TextSpan nameSpan)
    {
        if (rawSource.IsAny || rawSource is ErrorType ||
            !TryGetPropertyMetadataForWrite(rawSource, propertyName, out var property) ||
            GetClassMemberAccessibility(property) != ClassMemberAccessibility.Private)
        {
            return;
        }

        var receiverObject = TypeRelations.Materialize(rawSource) as ObjectType;
        var declaringClass = receiverObject is null
            ? null
            : TypeRelations.GetDeclaringClassSymbol(receiverObject, property);
        var declaringBody = declaringClass?.Declaration ??
            (property.Declaration is { } declaration
                ? FindPrivateIdentifierDeclaringClassBody(declaration)
                : null);
        var declaringName = declaringClass?.Name ??
            GetClassBodyName(declaringBody) ??
            receiverObject?.Name;
        if (declaringName is null ||
            _enclosingClassBodies.Any(body => ReferenceEquals(body, declaringBody)) ||
            declaringBody is not null &&
            ReferenceEquals(location.Source, declaringBody.Source) &&
            nameSpan.Start >= declaringBody.Span.Start &&
            nameSpan.End <= declaringBody.Span.End)
        {
            return;
        }

        if (declaringClass is not null)
        {
            foreach (var body in _enclosingClassBodies)
            {
                if (GetClassSymbolForBody(body) is { } bodyClass &&
                    ReferenceEquals(bodyClass, declaringClass))
                {
                    return;
                }
            }
        }

        Report(nameSpan, 2341, DiagnosticMessages.Format(2341, propertyName, declaringName));
    }

    private SyntaxNode? FindEnclosingDerivedClassBody(
        SyntaxNode? declaringBody,
        ClassSymbol? declaringClass)
    {
        for (var i = _enclosingClassBodies.Count - 1; i >= 0; i--)
        {
            var body = _enclosingClassBodies[i];
            if (declaringBody is not null && ReferenceEquals(body, declaringBody))
            {
                return body;
            }

            if (declaringClass is not null &&
                GetClassSymbolForBody(body) is { } bodyClass &&
                TypeRelations.IsClassDerivedFrom(bodyClass, declaringClass))
            {
                return body;
            }
        }

        return null;
    }

    private ClassSymbol? GetClassSymbolForBody(SyntaxNode body)
    {
        if (body is not ClassDeclarationSyntax declaration || declaration.Name is not { } name)
        {
            return null;
        }

        if (_types.TryGetValue(name.Value, out var typeSymbol) &&
            typeSymbol is ClassSymbol directClass &&
            ReferenceEquals(directClass.Declaration, declaration))
        {
            return directClass;
        }

        if (_classDeclarationNamespacePaths.TryGetValue(declaration, out var namespacePath))
        {
            var scopedClass = ResolveClassSymbol(namespacePath, declaration);
            if (scopedClass is not null && ReferenceEquals(scopedClass.Declaration, declaration))
            {
                return scopedClass;
            }
        }

        return null;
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
                if (ClassDeclarationContainsMember(declaration, memberDeclaration))
                {
                    return declaration;
                }
            }
        }

        foreach (var typeSymbol in _types.Values)
        {
            if (typeSymbol is ClassSymbol classSymbol &&
                ClassDeclarationContainsMember(classSymbol.Declaration, memberDeclaration))
            {
                return classSymbol.Declaration;
            }
        }

        return null;
    }

    private static bool ClassDeclarationContainsMember(ClassDeclarationSyntax declaration, SyntaxNode member)
    {
        foreach (var candidate in declaration.Members)
        {
            if (ReferenceEquals(candidate, member))
            {
                return true;
            }

            if (candidate is ConstructorDeclarationSyntax constructor &&
                constructor.Parameters.Any(parameter => ReferenceEquals(parameter, member)))
            {
                return true;
            }
        }

        return false;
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
                if (forInStatement.InitializerExpression is { } forInTarget)
                {
                    ScanPrivateIdentifierAssignmentTarget(forInTarget, localNames);
                }

                ScanPrivateIdentifierAssignmentsInExpression(forInStatement.Expression, localNames);
                ScanPrivateIdentifierAssignmentsInStatement(forInStatement.Statement, namespacePath, localNames);
                return;
            case ForOfStatementSyntax forOfStatement:
                if (forOfStatement.InitializerExpression is { } forOfTarget)
                {
                    ScanPrivateIdentifierAssignmentTarget(forOfTarget, localNames);
                }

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
                        NameSyntax? memberName = element switch
                        {
                            PropertyAssignmentSyntax propertyAssignment => propertyAssignment.Name,
                            MethodDeclarationSyntax methodDeclaration => methodDeclaration.Name,
                            GetAccessorDeclarationSyntax getter => getter.Name,
                            SetAccessorDeclarationSyntax setter => setter.Name,
                            _ => null,
                        };
                        if (memberName is ComputedPropertyNameSyntax computed)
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
                            case MethodDeclarationSyntax methodDeclaration:
                                ScanPrivateAccessorOrMethodBody(
                                    methodDeclaration.Parameters,
                                    methodDeclaration.Body,
                                    currentLocalNames,
                                    stack);
                                break;
                            case GetAccessorDeclarationSyntax getter:
                                ScanPrivateAccessorOrMethodBody(
                                    getter.Parameters,
                                    getter.Body,
                                    currentLocalNames,
                                    stack);
                                break;
                            case SetAccessorDeclarationSyntax setter:
                                ScanPrivateAccessorOrMethodBody(
                                    setter.Parameters,
                                    setter.Body,
                                    currentLocalNames,
                                    stack);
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

    private void ScanPrivateAccessorOrMethodBody(
        IReadOnlyList<ParameterSyntax> parameters,
        BlockSyntax? body,
        IReadOnlySet<string>? enclosingLocals,
        Stack<(ExpressionSyntax? Expression, IReadOnlySet<string>? LocalNames)> pending)
    {
        var methodLocals = CreatePrivateAccessLocalNames(enclosingLocals, parameters, body);
        foreach (var parameter in parameters)
        {
            if (parameter.Initializer is { } initializer)
            {
                pending.Push((initializer, methodLocals));
            }
        }

        if (body is null)
        {
            return;
        }

        foreach (var child in body.Statements)
        {
            ScanPrivateIdentifierAssignmentsInStatement(child, [], methodLocals);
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

    private readonly HashSet<VariableDeclarationSyntax> _resolvingNamespaceClassVariableTypes =
        new(SyntaxIdentityComparer<VariableDeclarationSyntax>.Instance);

    private readonly record struct NamespaceClassScopeFrame(bool PushedNamespaceBlockDepth);

    private readonly record struct NamespaceClassResolutionContext(
        int ResolverNamespaceScopeCount,
        bool PushedAliasScope,
        Dictionary<string, ValueSymbol>[]? PreviousLocalValueScopes,
        Dictionary<string, TypeSymbol>[]? PreviousLocalTypeScopes);

    private readonly record struct NamespaceClassAliasTarget(
        bool Found,
        TypeSymbol? TypeSymbol,
        ValueSymbol? ValueSymbol,
        NamespaceScope? NamespaceScope,
        NamespaceScope? OwnerScope);

    private void CheckClassDeclarationStatement(
        StatementSyntax statement,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext,
        ModuleBlockSyntax? namespaceBlock)
    {
        switch (statement)
        {
            case ClassDeclarationSyntax classDeclaration:
                _classDeclarationNamespacePaths[classDeclaration] = namespacePath;
                _classDeclarationNamespaceBlocks[classDeclaration] = namespaceBlock;
                CheckLegacyAccessorDecoratorConflicts(classDeclaration);
                CheckClassFunctionDeclarationMerge(classDeclaration, namespacePath, inAmbientContext);
                var classBlockScope = namespaceBlock is null
                    ? null
                    : _resolver.FindNamespaceBlockScope(namespaceBlock);
                var classSymbol = ResolveClassSymbol(namespacePath, classDeclaration, classBlockScope);
                NamespaceScope? aliasTypeScope = null;
                if (namespacePath.Count > 0 &&
                    CreateNamespaceClassAliasTypeScopeForPath(namespacePath) is { } createdAliasScope)
                {
                    aliasTypeScope = createdAliasScope;
                }
                var pushedScopes = _resolver.PushNamespaceLookupScopes(
                    namespaceBlock,
                    namespacePath,
                    aliasTypeScope);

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
                CheckInterfaceMemberDuplicates(interfaceDeclaration, namespacePath);
                CheckInterfaceDeclarationHeritage(interfaceDeclaration, namespacePath, namespaceBlock);
                break;
            case ModuleDeclarationSyntax module
                when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(module) is { } moduleBlock:
                var ambient = inAmbientContext || (module.Modifiers & SyntaxModifiers.Declare) != 0;
                var nestedPath = module.Name is IdentifierNameSyntax moduleName
                    ? (namespacePath.Count == 0 ? [moduleName.Value] : [.. namespacePath, moduleName.Value])
                    : namespacePath;
                var scopeFrame = PushNamespaceClassScope(nestedPath, moduleBlock);
                try
                {
                    foreach (var nested in moduleBlock.Statements)
                    {
                        if (ambient)
                        {
                            if (nested is ClassDeclarationSyntax ambientClass)
                            {
                                CheckClassMemberImplicitAny(ambientClass, inAmbientContext: true);
                                continue;
                            }

                            if (nested is ModuleDeclarationSyntax)
                            {
                                CheckAmbientClassDeclarationStatement(nested);
                                continue;
                            }
                        }

                        CheckClassDeclarationStatement(nested, nestedPath, ambient, moduleBlock);
                    }
                }
                finally
                {
                    PopNamespaceClassScope(scopeFrame);
                }

                break;
        }
    }

    private NamespaceClassScopeFrame PushNamespaceClassScope(
        IReadOnlyList<string> namespacePath,
        ModuleBlockSyntax? namespaceBlock)
    {
        var blockScope = namespaceBlock is null
            ? null
            : _resolver.FindNamespaceBlockScope(namespaceBlock);
        IReadOnlyList<NamespaceScope> lookupScopes = blockScope is not null
            ? _resolver.GetNamespaceLookupChain(blockScope)
            : namespacePath.Count == 0
                ? []
                : _resolver.FindNamespaceScope(namespacePath) is { } namespaceScope
                    ? EnumerateNamespaceScopeChain(namespaceScope).ToArray()
                    : [];
        var valueScope = new Dictionary<string, ValueSymbol>(StringComparer.Ordinal);
        var typeScope = new Dictionary<string, TypeSymbol>(StringComparer.Ordinal);
        for (var index = lookupScopes.Count - 1; index >= 0; index--)
        {
            PopulateNamespaceClassValueScope(valueScope, lookupScopes[index]);
        }

        foreach (var scope in lookupScopes)
        {
            foreach (var pair in CreateNamespaceClassTypeScope(scope))
            {
                typeScope.TryAdd(pair.Key, pair.Value);
            }
        }

        _localScopes.Push(valueScope);
        _localTypeScopes.Push(typeScope);
        _namespaceBlockDepth++;
        return new NamespaceClassScopeFrame(PushedNamespaceBlockDepth: true);
    }

    private Dictionary<string, TypeSymbol> CreateNamespaceClassTypeScope(NamespaceScope namespaceScope)
    {
        var typeScope = new Dictionary<string, TypeSymbol>(StringComparer.Ordinal);
        foreach (var pair in namespaceScope.Types)
        {
            typeScope[pair.Key] = pair.Value;
        }

        foreach (var pair in namespaceScope.Namespaces)
        {
            if (pair.Value.AliasTargetPath is not { Count: > 0 } targetPath ||
                typeScope.ContainsKey(pair.Key))
            {
                continue;
            }

            var target = ResolveNamespaceClassAliasTarget(targetPath, namespaceScope);
            if (target.TypeSymbol is { } aliasType)
            {
                typeScope[pair.Key] = aliasType;
            }
        }

        return typeScope;
    }

    private void PopNamespaceClassScope(NamespaceClassScopeFrame frame)
    {
        if (frame.PushedNamespaceBlockDepth)
        {
            _namespaceBlockDepth--;
        }

        _localTypeScopes.Pop();
        _localScopes.Pop();
    }

    private static IEnumerable<NamespaceScope> EnumerateNamespaceScopeChain(NamespaceScope? scope)
    {
        for (var current = scope; current is not null; current = current.Parent)
        {
            yield return current;
        }
    }

    private void PopulateNamespaceClassValueScope(
        Dictionary<string, ValueSymbol> scope,
        NamespaceScope namespaceScope)
    {
        foreach (var pair in namespaceScope.Values)
        {
            scope[pair.Key] = CreateNamespaceClassValueSymbol(pair.Value, namespaceScope);
        }

        foreach (var pair in namespaceScope.NamespaceValueDeclarations)
        {
            if (!scope.ContainsKey(pair.Key))
            {
                scope[pair.Key] = CreateNamespaceClassValueSymbol(pair.Value, namespaceScope);
            }
        }

        foreach (var pair in namespaceScope.Namespaces)
        {
            if (pair.Value.AliasTargetPath is { Count: > 0 } aliasPath)
            {
                var target = ResolveNamespaceClassAliasTarget(aliasPath, namespaceScope);
                if (!target.Found)
                {
                    // Keep a local binding for unresolved aliases so their uses do not cascade
                    // into spurious TS2304 diagnostics; the binder reports the invalid alias
                    // target at its declaration.
                    scope.TryAdd(
                        pair.Key,
                        new ValueSymbol(pair.Key, default)
                        {
                            Type = PrimitiveType.Any,
                            IsTypeResolved = true,
                        });
                    continue;
                }

                var aliasValue = CreateNamespaceClassAliasValueSymbol(pair.Key, target);
                if (aliasValue is not null)
                {
                    scope[pair.Key] = aliasValue;
                }
                else
                {
                    // Type-only import-equals aliases do not introduce a value binding; value
                    // lookup falls through to the namespace type scope and reports TS2693.
                    scope.Remove(pair.Key);
                }

                continue;
            }

            if (scope.TryGetValue(pair.Key, out var existing) &&
                !ValueSymbol.IsNamespaceValueSymbol(existing))
            {
                continue;
            }

            scope[pair.Key] = new ValueSymbol(pair.Key, default)
            {
                Type = CreateNamespaceClassNamespaceObjectType(pair.Key, pair.Value),
                IsTypeResolved = true,
            };
        }
    }

    private ValueSymbol CreateNamespaceClassValueSymbol(
        ValueSymbol symbol,
        NamespaceScope? ownerScope)
    {
        if (symbol.VariableDeclaration is { } variableDeclaration)
        {
            if (symbol.IsTypeResolved &&
                symbol.Type is not null &&
                symbol.Type is not DeferredType &&
                (ownerScope is null || symbol.Type is not PrimitiveType { IsAny: true }))
            {
                return symbol;
            }

            return new ValueSymbol(symbol.Name, symbol.Span)
            {
                Modifiers = symbol.Modifiers,
                IsConst = symbol.IsConst,
                DeclarationKind = symbol.DeclarationKind,
                VariableDeclaration = variableDeclaration,
                DeferredTypeResolver = () => ResolveNamespaceClassVariableType(variableDeclaration, ownerScope, symbol.IsConst),
            };
        }

        if (symbol.IsFunction || symbol.FunctionDeclaration is not null)
        {
            if (symbol.IsTypeResolved &&
                symbol.Type is not null &&
                symbol.Type is not DeferredType &&
                symbol.Type is not PrimitiveType { IsAny: true })
            {
                return symbol;
            }

            var wrapper = new ValueSymbol(symbol.Name, symbol.Span)
            {
                Modifiers = symbol.Modifiers,
                IsFunction = true,
                FunctionDeclaration = symbol.FunctionDeclaration,
                DeferredTypeResolver = () => ResolveNamespaceClassFunctionType(symbol, ownerScope),
            };
            CopyFunctionDeclarations(symbol, wrapper);
            return wrapper;
        }

        if (symbol.ClassDeclaration is not null ||
            symbol.EnumDeclaration is not null ||
            symbol.DeclarationTypeSymbol is ClassSymbol or EnumSymbol)
        {
            if (symbol.IsTypeResolved &&
                symbol.Type is not null &&
                symbol.Type is not DeferredType &&
                symbol.Type is not PrimitiveType { IsAny: true })
            {
                return symbol;
            }

            var wrapper = new ValueSymbol(symbol.Name, symbol.Span)
            {
                Modifiers = symbol.Modifiers,
                IsConst = symbol.IsConst,
                DeclarationKind = symbol.DeclarationKind,
                ClassDeclaration = symbol.ClassDeclaration,
                EnumDeclaration = symbol.EnumDeclaration,
                DeclarationTypeSymbol = symbol.DeclarationTypeSymbol,
                ExportExpressionDeclaration = symbol.ExportExpressionDeclaration,
                DeferredTypeResolver = () => ResolveNamespaceClassSymbolType(symbol, ownerScope),
            };
            foreach (var declaration in symbol.EnumDeclarations)
            {
                if (!ReferenceEquals(declaration, wrapper.EnumDeclaration))
                {
                    wrapper.AddEnumDeclaration(declaration);
                }
            }

            return wrapper;
        }

        return symbol;
    }

    private static void CopyFunctionDeclarations(ValueSymbol source, ValueSymbol destination)
    {
        foreach (var declaration in source.FunctionDeclarations)
        {
            if (destination.FunctionDeclaration is null)
            {
                destination.FunctionDeclaration = declaration;
            }
            else if (!ReferenceEquals(destination.FunctionDeclaration, declaration))
            {
                destination.AddFunctionDeclaration(declaration);
            }
        }
    }

    private TsType ResolveNamespaceClassFunctionType(ValueSymbol symbol, NamespaceScope? ownerScope)
    {
        var context = PushNamespaceClassResolutionContext(ownerScope);
        try
        {
            if (symbol.IsTypeResolved &&
                symbol.Type is not null &&
                symbol.Type is not PrimitiveType { IsAny: true })
            {
                var rawType = symbol.Type;
                return rawType is DeferredType ? TypeRelations.Materialize(rawType) : rawType;
            }

            // The single-file checker stores namespace functions as resolved "any" stubs.
            var clone = new ValueSymbol(symbol.Name, symbol.Span)
            {
                Modifiers = symbol.Modifiers,
                IsFunction = true,
                FunctionDeclaration = symbol.FunctionDeclaration,
            };
            CopyFunctionDeclarations(symbol, clone);
            ResolveValueSymbolType(clone, topLevel: false);
            var cloneType = clone.Type;
            return cloneType is DeferredType
                ? TypeRelations.Materialize(cloneType)
                : cloneType ?? PrimitiveType.Any;
        }
        finally
        {
            PopNamespaceClassResolutionContext(context);
        }
    }

    private TsType ResolveNamespaceClassSymbolType(ValueSymbol symbol, NamespaceScope? ownerScope)
    {
        var context = PushNamespaceClassResolutionContext(ownerScope);
        try
        {
            ResolveValueSymbolType(symbol, topLevel: false);
            var rawType = symbol.Type;
            if (rawType is null)
            {
                return PrimitiveType.Any;
            }

            return rawType is DeferredType ? TypeRelations.Materialize(rawType) : rawType;
        }
        finally
        {
            PopNamespaceClassResolutionContext(context);
        }
    }

    private ValueSymbol? CreateNamespaceClassAliasValueSymbol(
        string aliasName,
        NamespaceClassAliasTarget target)
    {
        if (target.NamespaceScope is { } targetScope)
        {
            return new ValueSymbol(aliasName, default)
            {
                Type = CreateNamespaceClassNamespaceObjectType(aliasName, targetScope),
                IsTypeResolved = true,
            };
        }

        if (target.ValueSymbol is { } targetValue)
        {
            return CreateNamespaceClassValueSymbol(targetValue, target.OwnerScope);
        }

        return null;
    }

    private TsType ResolveNamespaceClassVariableType(
        VariableDeclarationSyntax declaration,
        NamespaceScope? ownerScope,
        bool isConst)
    {
        if (!_resolvingNamespaceClassVariableTypes.Add(declaration))
        {
            return PrimitiveType.Any;
        }

        var context = PushNamespaceClassResolutionContext(ownerScope);
        try
        {
            if (declaration.Type is { } declaredType)
            {
                return _resolver.ResolveType(declaredType, EmptyTypeEnvironment);
            }

            if (declaration.Initializer is { } initializer)
            {
                if (isConst && UnwrapInitializerExpression(initializer) is LiteralExpressionSyntax literal)
                {
                    return ResolveLiteral(literal, inConstContext: true);
                }

                return InferNamespaceClassVariableInitializerType(initializer);
            }

            return PrimitiveType.Any;
        }
        finally
        {
            PopNamespaceClassResolutionContext(context);
            _resolvingNamespaceClassVariableTypes.Remove(declaration);
        }
    }

    private static ExpressionSyntax UnwrapInitializerExpression(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    continue;
                case AsExpressionSyntax { Kind: SyntaxKind.SatisfiesExpression } satisfies:
                    expression = satisfies.Expression;
                    continue;
                default:
                    return expression;
            }
        }
    }

    private TsType InferNamespaceClassVariableInitializerType(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is AsExpressionSyntax { Kind: SyntaxKind.SatisfiesExpression } satisfiesExpression)
        {
            expression = satisfiesExpression.Expression;
        }

        // Resolve the value-side identifiers before invoking the resolver's simple
        // expression inference. Using a lazy value environment here would also feed
        // value-side types into type positions such as `as C` or `factory<C>()`,
        // where the namespace type scope must decide the meaning of `C`.
        ResolveNamespaceClassInferenceIdentifiers(expression);
        var inferred = _resolver.InferSimpleExpressionReturnType(expression, EmptyTypeEnvironment);
        return inferred ?? PrimitiveType.Any;
    }

    private void ResolveNamespaceClassInferenceIdentifiers(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                if (TryLookupLocalValue(identifier.Value, out var symbol) &&
                    !symbol.IsTypeResolved)
                {
                    ResolveValueSymbolType(symbol, topLevel: false);
                }

                break;
            case ParenthesizedExpressionSyntax parenthesized:
                ResolveNamespaceClassInferenceIdentifiers(parenthesized.Expression);
                break;
            case PropertyAccessExpressionSyntax access:
                ResolveNamespaceClassInferenceIdentifiers(access.Expression);
                break;
            case PrefixUnaryExpressionSyntax prefix:
                ResolveNamespaceClassInferenceIdentifiers(prefix.Operand);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                ResolveNamespaceClassInferenceIdentifiers(postfix.Operand);
                break;
            case BinaryExpressionSyntax binary:
                ResolveNamespaceClassInferenceIdentifiers(binary.Left);
                ResolveNamespaceClassInferenceIdentifiers(binary.Right);
                break;
            case ConditionalExpressionSyntax conditional:
                ResolveNamespaceClassInferenceIdentifiers(conditional.WhenTrue);
                ResolveNamespaceClassInferenceIdentifiers(conditional.WhenFalse);
                break;
            case NonNullExpressionSyntax nonNull:
                ResolveNamespaceClassInferenceIdentifiers(nonNull.Expression);
                break;
            case AsExpressionSyntax assertion:
                ResolveNamespaceClassInferenceIdentifiers(assertion.Expression);
                break;
            case TypeAssertionExpressionSyntax typeAssertion:
                ResolveNamespaceClassInferenceIdentifiers(typeAssertion.Expression);
                break;
            case CallExpressionSyntax call:
                ResolveNamespaceClassInferenceIdentifiers(call.Expression);
                ResolveNamespaceClassInferenceArguments(call.Arguments);
                break;
            case NewExpressionSyntax newExpression:
                ResolveNamespaceClassInferenceIdentifiers(newExpression.Expression);
                ResolveNamespaceClassInferenceArguments(newExpression.Arguments);
                break;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                foreach (var element in arrayLiteral.Elements)
                {
                    ResolveNamespaceClassInferenceIdentifiers(element);
                }

                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            if (assignment.Name is ComputedPropertyNameSyntax computed)
                            {
                                ResolveNamespaceClassInferenceIdentifiers(computed.Expression);
                            }

                            ResolveNamespaceClassInferenceIdentifiers(assignment.Initializer);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            if (TryLookupLocalValue(shorthand.Name.Value, out var shorthandSymbol) &&
                                !shorthandSymbol.IsTypeResolved)
                            {
                                ResolveValueSymbolType(shorthandSymbol, topLevel: false);
                            }

                            if (shorthand.Initializer is { } shorthandInitializer)
                            {
                                ResolveNamespaceClassInferenceIdentifiers(shorthandInitializer);
                            }

                            break;
                        case SpreadAssignmentSyntax spread:
                            ResolveNamespaceClassInferenceIdentifiers(spread.Expression);
                            break;
                    }
                }

                break;
            case SpreadElementSyntax spreadElement:
                ResolveNamespaceClassInferenceIdentifiers(spreadElement.Expression);
                break;
        }
    }

    private void ResolveNamespaceClassInferenceArguments(IReadOnlyList<ExpressionSyntax> arguments)
    {
        foreach (var argument in arguments)
        {
            ResolveNamespaceClassInferenceIdentifiers(argument);
        }
    }

    private NamespaceScope? CreateNamespaceClassAliasTypeScopeForPath(IReadOnlyList<string> namespacePath)
    {
        var chain = new List<NamespaceScope>();
        for (var length = namespacePath.Count; length >= 1; length--)
        {
            if (_resolver.FindNamespaceScope(namespacePath.Take(length).ToArray()) is not { } scope ||
                chain.Any(existing => ReferenceEquals(existing, scope)))
            {
                continue;
            }

            chain.Add(scope);
        }

        return CreateNamespaceClassAliasTypeScope(chain);
    }

    private NamespaceScope? CreateNamespaceClassAliasTypeScope(
        IReadOnlyList<NamespaceScope> scopesInnerToOuter)
    {
        NamespaceScope? aliasScope = null;
        foreach (var scope in scopesInnerToOuter)
        {
            foreach (var pair in scope.Namespaces)
            {
                if (pair.Value.AliasTargetPath is not { Count: > 0 } targetPath)
                {
                    continue;
                }

                aliasScope ??= new NamespaceScope("__namespaceClassAliases");
                if (aliasScope.Types.ContainsKey(pair.Key) ||
                    aliasScope.Namespaces.ContainsKey(pair.Key) ||
                    aliasScope.Values.ContainsKey(pair.Key))
                {
                    continue;
                }

                var target = ResolveNamespaceClassAliasTarget(targetPath, scope);
                if (!target.Found)
                {
                    continue;
                }

                if (target.TypeSymbol is { } typeSymbol)
                {
                    aliasScope.Types[pair.Key] = typeSymbol;
                    aliasScope.ExportedTypes[pair.Key] = typeSymbol;
                }

                if (target.ValueSymbol is { } valueSymbol)
                {
                    aliasScope.Values[pair.Key] = valueSymbol;
                    aliasScope.ExportedValues[pair.Key] = valueSymbol;
                }

                if (target.NamespaceScope is { } targetScope)
                {
                    aliasScope.Namespaces[pair.Key] = targetScope;
                    aliasScope.ExportedNamespaces.Add(pair.Key);
                }
            }
        }

        return aliasScope;
    }

    private NamespaceClassAliasTarget ResolveNamespaceClassAliasTarget(
        IReadOnlyList<string> targetPath,
        NamespaceScope? declaringScope)
    {
        return ResolveNamespaceClassAliasTargetCore(targetPath, declaringScope, depth: 0);
    }

    private NamespaceClassAliasTarget ResolveNamespaceClassAliasTargetCore(
        IReadOnlyList<string> targetPath,
        NamespaceScope? declaringScope,
        int depth)
    {
        if (depth > 16 || targetPath.Count == 0)
        {
            return default;
        }

        foreach (var scope in EnumerateNamespaceScopeChain(declaringScope))
        {
            if (TryResolveNamespaceClassAliasTargetInScope(scope, targetPath, depth, out var resolution))
            {
                return resolution;
            }
        }

        if (_resolver.FindNamespaceScope(targetPath) is { } targetNamespace)
        {
            return new NamespaceClassAliasTarget(true, null, null, targetNamespace, null);
        }

        if (_resolver.FindGlobalNamespaceScope(targetPath) is { } globalNamespace)
        {
            return new NamespaceClassAliasTarget(true, null, null, globalNamespace, null);
        }

        if (targetPath.Count >= 2)
        {
            var prefixCount = targetPath.Count - 1;
            if (_resolver.FindNamespaceScope(targetPath, prefixCount) is { } prefixScope &&
                TryLookupNamespaceClassAliasMember(prefixScope, targetPath[^1], out var member))
            {
                return member;
            }

            if (_resolver.FindGlobalNamespaceScope(targetPath, prefixCount) is { } globalPrefixScope &&
                TryLookupNamespaceClassAliasMember(globalPrefixScope, targetPath[^1], out var globalMember))
            {
                return globalMember;
            }
        }
        else
        {
            var name = targetPath[0];
            if (_types.TryGetValue(name, out var topLevelType))
            {
                return new NamespaceClassAliasTarget(true, topLevelType, null, null, null);
            }

            if (_values.TryGetValue(name, out var topLevelValue))
            {
                return new NamespaceClassAliasTarget(
                    true,
                    topLevelValue.DeclarationTypeSymbol,
                    topLevelValue,
                    null,
                    null);
            }
        }

        return default;
    }

    private bool TryResolveNamespaceClassAliasTargetInScope(
        NamespaceScope scope,
        IReadOnlyList<string> targetPath,
        int depth,
        out NamespaceClassAliasTarget resolution)
    {
        var currentScope = scope;
        for (var index = 0; index < targetPath.Count; index++)
        {
            var segment = targetPath[index];
            if (index == targetPath.Count - 1)
            {
                if (TryLookupNamespaceClassAliasMember(currentScope, segment, out resolution))
                {
                    return true;
                }

                if (currentScope.Namespaces.TryGetValue(segment, out var nested))
                {
                    if (nested.AliasTargetPath is { Count: > 0 } nestedPath)
                    {
                        resolution = ResolveNamespaceClassAliasTargetCore(nestedPath, currentScope, depth + 1);
                        return resolution.Found;
                    }

                    resolution = new NamespaceClassAliasTarget(true, null, null, nested, currentScope);
                    return true;
                }

                resolution = default;
                return false;
            }

            if (!currentScope.Namespaces.TryGetValue(segment, out var nestedScope))
            {
                resolution = default;
                return false;
            }

            if (nestedScope.AliasTargetPath is { Count: > 0 } nestedTargetPath)
            {
                var nestedResolution = ResolveNamespaceClassAliasTargetCore(nestedTargetPath, currentScope, depth + 1);
                if (!nestedResolution.Found || nestedResolution.NamespaceScope is null)
                {
                    resolution = default;
                    return false;
                }

                currentScope = nestedResolution.NamespaceScope;
                continue;
            }

            currentScope = nestedScope;
        }

        resolution = default;
        return false;
    }

    private static bool TryLookupNamespaceClassAliasMember(
        NamespaceScope scope,
        string name,
        out NamespaceClassAliasTarget resolution)
    {
        var hasValue = scope.ExportedValues.TryGetValue(name, out var valueSymbol) ||
                       scope.Values.TryGetValue(name, out valueSymbol) ||
                       scope.NamespaceValueDeclarations.TryGetValue(name, out valueSymbol);
        var hasType = scope.ExportedTypes.TryGetValue(name, out var typeSymbol) ||
                      scope.Types.TryGetValue(name, out typeSymbol);
        if (hasValue || hasType)
        {
            resolution = new NamespaceClassAliasTarget(
                true,
                hasType ? typeSymbol : valueSymbol?.DeclarationTypeSymbol,
                hasValue ? valueSymbol : null,
                null,
                scope);
            return true;
        }

        resolution = default;
        return false;
    }

    private NamespaceClassResolutionContext PushNamespaceClassResolutionContext(NamespaceScope? ownerScope)
    {
        var previousLocalValueScopes = _localScopes.ToArray();
        var previousLocalTypeScopes = _localTypeScopes.ToArray();
        _localScopes.Clear();
        _localTypeScopes.Clear();

        if (ownerScope is null)
        {
            return new NamespaceClassResolutionContext(
                0,
                false,
                previousLocalValueScopes,
                previousLocalTypeScopes);
        }

        var chain = _resolver.GetNamespaceLookupChain(ownerScope).ToList();

        for (var index = chain.Count - 1; index >= 0; index--)
        {
            var scope = chain[index];
            _resolver.PushNamespaceScope(scope);
            var valueScope = new Dictionary<string, ValueSymbol>(StringComparer.Ordinal);
            PopulateNamespaceClassValueScope(valueScope, scope);
            _localScopes.Push(valueScope);
            _localTypeScopes.Push(CreateNamespaceClassTypeScope(scope));
        }

        var pushedAliasScope = false;
        if (CreateNamespaceClassAliasTypeScope(chain) is { } aliasScope)
        {
            _resolver.PushNamespaceScope(aliasScope);
            pushedAliasScope = true;
        }

        return new NamespaceClassResolutionContext(
            chain.Count,
            pushedAliasScope,
            previousLocalValueScopes,
            previousLocalTypeScopes);
    }

    private void PopNamespaceClassResolutionContext(NamespaceClassResolutionContext context)
    {
        if (context.PreviousLocalValueScopes is not null)
        {
            _localScopes.Clear();
            _localTypeScopes.Clear();
            if (context.PreviousLocalTypeScopes is { } previousTypeScopes)
            {
                for (var index = previousTypeScopes.Length - 1; index >= 0; index--)
                {
                    _localTypeScopes.Push(previousTypeScopes[index]);
                }
            }

            for (var index = context.PreviousLocalValueScopes.Length - 1; index >= 0; index--)
            {
                _localScopes.Push(context.PreviousLocalValueScopes[index]);
            }
        }

        if (context.PushedAliasScope)
        {
            _resolver.PopNamespaceScopes(1);
        }

        if (context.ResolverNamespaceScopeCount > 0)
        {
            _resolver.PopNamespaceScopes(context.ResolverNamespaceScopeCount);
        }
    }

    private ObjectType CreateNamespaceClassNamespaceObjectType(
        string name,
        NamespaceScope namespaceScope,
        int depth = 0)
    {
        return new ObjectType(
            $"typeof {name}",
            () => CreateNamespaceClassNamespaceProperties(namespaceScope, depth));
    }

    private IReadOnlyList<TsProperty> CreateNamespaceClassNamespaceProperties(
        NamespaceScope namespaceScope,
        int depth)
    {
        var properties = new List<TsProperty>();
        if (depth > 16)
        {
            return properties;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var context = PushNamespaceClassResolutionContext(namespaceScope);
        try
        {
            foreach (var pair in namespaceScope.ExportedValues)
            {
                var symbol = pair.Value;
                if (namespaceScope.ExportedNamespaces.Contains(pair.Key) &&
                    ValueSymbol.IsNamespaceValueSymbol(symbol))
                {
                    continue;
                }

                var type = ResolveNamespaceClassValueType(symbol, namespaceScope);
                if (seen.Add(pair.Key))
                {
                    properties.Add(new TsProperty(pair.Key, type, false, false));
                }
            }

            foreach (var nestedName in namespaceScope.ExportedNamespaces)
            {
                if (!namespaceScope.Namespaces.TryGetValue(nestedName, out var nestedScope))
                {
                    continue;
                }

                if (nestedScope.AliasTargetPath is { Count: > 0 } targetPath)
                {
                    var target = ResolveNamespaceClassAliasTarget(targetPath, namespaceScope);
                    if (!target.Found)
                    {
                        if (seen.Add(nestedName))
                        {
                            properties.Add(new TsProperty(nestedName, PrimitiveType.Any, false, false));
                        }

                        continue;
                    }

                    if (target.NamespaceScope is { } targetNamespaceScope)
                    {
                        if (seen.Add(nestedName))
                        {
                            properties.Add(new TsProperty(
                                nestedName,
                                CreateNamespaceClassNamespaceObjectType(
                                    nestedName,
                                    targetNamespaceScope,
                                    depth + 1),
                                false,
                                false));
                        }

                        continue;
                    }

                    if (target.ValueSymbol is { } targetValue && seen.Add(nestedName))
                    {
                        properties.Add(new TsProperty(
                            nestedName,
                            ResolveNamespaceClassValueType(targetValue, target.OwnerScope ?? namespaceScope),
                            false,
                            false));
                    }

                    continue;
                }

                if (seen.Add(nestedName))
                {
                    properties.Add(new TsProperty(
                        nestedName,
                        CreateNamespaceClassNamespaceObjectType(nestedName, nestedScope, depth + 1),
                        false,
                        false));
                }
            }
        }
        finally
        {
            PopNamespaceClassResolutionContext(context);
        }

        return properties;
    }

    private TsType ResolveNamespaceClassValueType(ValueSymbol symbol, NamespaceScope? ownerScope)
    {
        var localSymbol = CreateNamespaceClassValueSymbol(symbol, ownerScope);
        if (!localSymbol.IsTypeResolved)
        {
            ResolveValueSymbolType(localSymbol, topLevel: false);
        }

        var rawType = localSymbol.Type;
        if (rawType is null)
        {
            return PrimitiveType.Any;
        }

        return rawType is DeferredType ? TypeRelations.Materialize(rawType) : rawType;
    }

    private void CheckInterfaceDeclarationHeritage(
        InterfaceDeclarationSyntax declaration,
        IReadOnlyList<string> namespacePath,
        ModuleBlockSyntax? namespaceBlock)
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
            var blockScope = namespaceBlock is null
                ? null
                : _resolver.FindNamespaceBlockScope(namespaceBlock);
            var scope = _resolver.FindNamespaceScope(namespacePath);
            interfaceSymbol =
                blockScope is not null && blockScope.Types.TryGetValue(declaration.Name.Value, out var blockType)
                    ? blockType as InterfaceSymbol
                    : scope is not null && scope.Types.TryGetValue(declaration.Name.Value, out var scopedType)
                        ? scopedType as InterfaceSymbol
                        : null;
        }

        if (interfaceSymbol is null)
        {
            return;
        }

        var pushedScopes = _resolver.PushNamespaceLookupScopes(namespaceBlock, namespacePath);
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
                if (baseType is ErrorType or PrimitiveType or LiteralType or EnumType or OpaqueType or TypeParameterType or UnionType)
                {
                    continue;
                }

                if (TypeResolver.IsProvisionalOrIncompleteType(derivedType) ||
                    TypeResolver.IsProvisionalOrIncompleteType(baseType))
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
        var mergeBlockScope = _classDeclarationNamespaceBlocks.TryGetValue(declaration, out var mergeBlock) &&
                              mergeBlock is not null
            ? _resolver.FindNamespaceBlockScope(mergeBlock)
            : null;
        if (declaration.Name is not { } name ||
            !TryResolveClassValueSymbol(namespacePath, name.Value, out var value, mergeBlockScope) ||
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
        out ValueSymbol value,
        NamespaceScope? blockScope = null)
    {
        if (namespacePath.Count == 0)
        {
            return _values.TryGetValue(name, out value!);
        }

        if (blockScope is not null &&
            (blockScope.Values.TryGetValue(name, out var blockValue) ||
             blockScope.NamespaceValueDeclarations.TryGetValue(name, out blockValue)))
        {
            value = blockValue;
            return true;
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

    private ClassSymbol? ResolveClassSymbol(
        IReadOnlyList<string> namespacePath,
        ClassDeclarationSyntax declaration,
        NamespaceScope? blockScope = null)
    {
        if (declaration.Name is not { } name)
        {
            return null;
        }

        if (namespacePath.Count == 0)
        {
            return _types.TryGetValue(name.Value, out var typeSymbol) ? typeSymbol as ClassSymbol : null;
        }

        if (blockScope is null &&
            _classDeclarationNamespaceBlocks.TryGetValue(declaration, out var recordedBlock) &&
            recordedBlock is not null)
        {
            blockScope = _resolver.FindNamespaceBlockScope(recordedBlock);
        }

        if (blockScope is not null &&
            blockScope.Types.TryGetValue(name.Value, out var blockType))
        {
            return blockType as ClassSymbol;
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
        EnsureClassStaticMemberCache(declaration);
        var namespacePath = _classDeclarationNamespacePaths.TryGetValue(declaration, out var recordedPath)
            ? recordedPath
            : [];
        var namespaceBlock = _classDeclarationNamespaceBlocks.GetValueOrDefault(declaration);
        var blockScope = namespaceBlock is null
            ? null
            : _resolver.FindNamespaceBlockScope(namespaceBlock);
        ValueSymbol? classValue = null;
        if (declaration.Name is { } className)
        {
            if (blockScope is not null &&
                blockScope.Values.TryGetValue(className.Value, out var blockCandidate) &&
                IsClassValueForDeclaration(blockCandidate, declaration))
            {
                classValue = blockCandidate;
            }
            else if (TryLookupValueIncludingGlobals(className.Value, out var candidate) &&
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
            constructSignatures = ResolveClassConstructSignatures(
                declaration,
                classSymbol.Type,
                effectiveEnvironment,
                classSymbol.Name);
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
            indexSignatures: valueType?.IndexSignatures ?? ResolveClassStaticIndexSignatures(declaration, effectiveEnvironment))
        {
            IsClassConstructorValue = true,
        };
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
                if (importedDeclaration is not null)
                {
                    ownerChecker.EnsureClassStaticMemberCache(importedDeclaration);
                }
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
        if (declaration is not null)
        {
            EnsureClassStaticMemberCache(declaration);
        }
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

    private void CheckAmbientClassDeclarationStatement(StatementSyntax statement)
    {
        // Ambient namespaces inherit the declare modifier for all nested declarations.
        if (statement is ModuleDeclarationSyntax { ModuleBlock: { } block })
        {
            foreach (var nested in block.Statements)
            {
                if (nested is ClassDeclarationSyntax classDeclaration)
                {
                    CheckClassMemberImplicitAny(classDeclaration, inAmbientContext: true);
                }
                else if (nested is ModuleDeclarationSyntax)
                {
                    CheckAmbientClassDeclarationStatement(nested);
                }
            }
        }
    }

    private void CheckClassDeclaration(ClassDeclarationSyntax declaration, ClassSymbol? classSymbol, bool inAmbientContext)
    {
        RegisterClassForUnusedPrivateMemberCheck(declaration, inAmbientContext);
        if (declaration.Name is null &&
            (declaration.Modifiers & SyntaxModifiers.Default) == 0)
        {
            Report(declaration.Span, 1211, DiagnosticMessages.Format(1211));
            if (classSymbol is null)
            {
                foreach (var heritage in declaration.HeritageClauses.SelectMany(static clause => clause.Types))
                {
                    if (heritage.Expression is IdentifierExpressionSyntax identifier &&
                        !TryLookupValueIncludingGlobals(identifier.Value, out _) &&
                        !TryLookupTypeIncludingGlobals(identifier.Value, out _))
                    {
                        Report(identifier.Span, 2304, DiagnosticMessages.Format(2304, identifier.Value));
                    }
                }
            }
        }

        foreach (var member in declaration.Members)
        {
            _classBodiesByMember[member] = declaration;
        }

        CheckClassHeritageDeclarationDiagnostics(declaration);
        CheckClassHeritageExpressions(declaration.HeritageClauses);
        CheckClassExtendsConstructorTypes(declaration);
        CheckClassExtendsPrivateMemberCompatibility(declaration);
        CheckClassMemberOverrides(declaration, classSymbol);
        CheckInstanceSuperClassFieldAccesses(declaration);
        CheckClassHeritageCircularTypeQueryArguments(declaration);
        CheckClassMemberComputedPropertyNames(declaration.Members);
        CheckClassMemberImplicitAny(declaration, inAmbientContext);
        CheckClassDecorators(declaration.Decorators, declaration);
        CheckLegacyConstructorParameterDecorators(declaration);
        var duplicateNamespacePath = _classDeclarationNamespacePaths.TryGetValue(
            declaration,
            out var storedNamespacePath)
            ? storedNamespacePath
            : [];
        CheckClassMemberDuplicates(declaration, duplicateNamespacePath);
        CheckClassMemberImplementations(declaration, inAmbientContext, duplicateNamespacePath);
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
                : _resolver.CreateTypeArgumentMap(declaration.TypeParameters, CurrentTypeEnvironment);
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
        var typeEnvironment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters, CurrentTypeEnvironment);
        CheckInstanceFieldInitializerScoping(declaration);
        CheckInstanceFieldInitializerPropertyAccesses(declaration);

        var instanceType = classSymbol?.Type ??
            (declaration.Name is not null && _types.TryGetValue(declaration.Name.Value, out var typeSymbol)
                ? typeSymbol.Type
                : null);

        TsType? staticThisType = null;
        CheckInstancePropertyInitialization(declaration, typeEnvironment, instanceType);
        ReportClassFieldOverwritesBaseProperty(
            declaration,
            typeEnvironment,
            duplicateNamespacePath);

        CheckAbstractMemberImplementations(declaration);

        var previousActiveClassBodyDepth = _activeClassBodyDepth;
        var previousClassBodyCount = _enclosingClassBodies.Count;
        _activeClassBodyDepth++;
        _enclosingClassBodies.Add(declaration);
        try
        {
            foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
            {
                if ((property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
                    property.Initializer is null)
                {
                    continue;
                }

                var isStatic = (property.Modifiers & SyntaxModifiers.Static) != 0;
                CheckClassPropertyInitializer(
                    property,
                    typeEnvironment,
                    isStatic
                        ? staticThisType ??= ResolveClassStaticThisType(declaration, typeEnvironment)
                        : instanceType ?? PrimitiveType.Any);
            }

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
                PushClassMemberCheckFrame(method);
                try
                {
                    CheckFunctionDeclaration(
                        function,
                        typeEnvironment,
                        thisType: isStatic
                            ? staticThisType ??= ResolveClassStaticThisType(declaration, typeEnvironment)
                            : instanceType,
                        isMethod: true,
                        allowThisType: !isStatic,
                        allowThisTypeInBody: !isStatic);
                }
                finally
                {
                    PopClassMemberCheckFrame();
                }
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
                TsType? constructorValueType = null;
                if (declaration.Name is { } className &&
                    TryLookupValue(className.Value, out var classValue))
                {
                    constructorValueType = classValue.Type;
                }

                PushClassMemberCheckFrame(constructor);
                try
                {
                    CheckFunctionDeclaration(
                        function,
                        typeEnvironment,
                        thisType: instanceType,
                        isConstructor: true,
                        newTargetType: constructorValueType,
                        allowThisTypeInBody: true);
                }
                finally
                {
                    PopClassMemberCheckFrame();
                }
            }

            foreach (var staticProperty in declaration.Members.OfType<PropertyDeclarationSyntax>())
            {
                // Resolve explicit `this` annotations on uninitialized static properties so
                // invalid static receivers report TS2526 even when the property is never accessed.
                if ((staticProperty.Modifiers & SyntaxModifiers.Static) != 0 &&
                    staticProperty.Type is ThisTypeSyntax)
                {
                    _ = _resolver.ResolveType(staticProperty.Type, typeEnvironment);
                }
            }

            CheckInstanceFieldInitializerContexts(declaration);

        }
        finally
        {
            _enclosingClassBodies.RemoveRange(
                previousClassBodyCount,
                _enclosingClassBodies.Count - previousClassBodyCount);
            _activeClassBodyDepth = previousActiveClassBodyDepth;
        }
    }

    private void CheckInstanceFieldInitializerContexts(ClassDeclarationSyntax declaration)
    {
        foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
        {
            if ((property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
                property.Initializer is null)
            {
                continue;
            }

            var previousClassFieldContext = _inClassFieldInitializerContext;
            _inClassFieldInitializerContext = true;
            try
            {
                CheckInstanceFieldInitializerContext(property.Initializer);
            }
            finally
            {
                _inClassFieldInitializerContext = previousClassFieldContext;
            }
        }
    }

    private void CheckInstanceFieldInitializerContext(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case MetaPropertySyntax metaProperty when
                metaProperty.Source.ToString(metaProperty.Span) == "new.target":
                Report(
                    metaProperty.Span,
                    17013,
                    DiagnosticMessages.Format(17013, "new.target"));
                return;
            case PrefixUnaryExpressionSyntax prefix:
                if (prefix.OperatorToken == SyntaxKind.AwaitKeyword)
                {
                    Report(
                        GetKeywordSpan(prefix.Span, "await"),
                        1308,
                        DiagnosticMessages.Format(1308));
                }

                CheckInstanceFieldInitializerContext(prefix.Operand);
                return;
            case PostfixUnaryExpressionSyntax postfix:
                CheckInstanceFieldInitializerContext(postfix.Operand);
                return;
            case BinaryExpressionSyntax binary:
                CheckInstanceFieldInitializerContext(binary.Left);
                CheckInstanceFieldInitializerContext(binary.Right);
                return;
            case AssignmentExpressionSyntax assignment:
                CheckInstanceFieldInitializerContext(assignment.Left);
                CheckInstanceFieldInitializerContext(assignment.Right);
                return;
            case ConditionalExpressionSyntax conditional:
                CheckInstanceFieldInitializerContext(conditional.Condition);
                CheckInstanceFieldInitializerContext(conditional.WhenTrue);
                CheckInstanceFieldInitializerContext(conditional.WhenFalse);
                return;
            case CallExpressionSyntax call:
                CheckInstanceFieldInitializerContext(call.Expression);
                foreach (var argument in call.Arguments)
                {
                    CheckInstanceFieldInitializerContext(argument);
                }

                return;
            case NewExpressionSyntax newExpression:
                CheckInstanceFieldInitializerContext(newExpression.Expression);
                foreach (var argument in newExpression.Arguments)
                {
                    CheckInstanceFieldInitializerContext(argument);
                }

                return;
            case PropertyAccessExpressionSyntax access:
                CheckInstanceFieldInitializerContext(access.Expression);
                return;
            case ElementAccessExpressionSyntax elementAccess:
                CheckInstanceFieldInitializerContext(elementAccess.Expression);
                CheckInstanceFieldInitializerContext(elementAccess.ArgumentExpression);
                return;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                foreach (var element in arrayLiteral.Elements)
                {
                    CheckInstanceFieldInitializerContext(element);
                }

                return;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            CheckInstanceFieldInitializerContext(assignment.Initializer);
                            break;
                        case ShorthandPropertyAssignmentSyntax { Initializer: { } initializer }:
                            CheckInstanceFieldInitializerContext(initializer);
                            break;
                        case SpreadAssignmentSyntax spread:
                            CheckInstanceFieldInitializerContext(spread.Expression);
                            break;
                    }
                }

                return;
            case SpreadElementSyntax spreadElement:
                CheckInstanceFieldInitializerContext(spreadElement.Expression);
                return;
            case AsExpressionSyntax asExpression:
                CheckInstanceFieldInitializerContext(asExpression.Expression);
                return;
            case TypeAssertionExpressionSyntax assertion:
                CheckInstanceFieldInitializerContext(assertion.Expression);
                return;
            case NonNullExpressionSyntax nonNull:
                CheckInstanceFieldInitializerContext(nonNull.Expression);
                return;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans)
                {
                    CheckInstanceFieldInitializerContext(span.Expression);
                }

                return;
            case TaggedTemplateExpressionSyntax taggedTemplate:
                CheckInstanceFieldInitializerContext(taggedTemplate.Tag);
                CheckInstanceFieldInitializerContext(taggedTemplate.Template);
                return;
        }
    }

    private void CheckClassPropertyInitializer(
        PropertyDeclarationSyntax property,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        TsType thisType)
    {
        if (property.Initializer is not { } initializer)
        {
            return;
        }

        var isStaticProperty = (property.Modifiers & SyntaxModifiers.Static) != 0;
        var declarationEnvironment = typeEnvironment;
        if (!isStaticProperty && !declarationEnvironment.ContainsKey("this"))
        {
            var declarationBuilder = new Dictionary<string, TsType>(typeEnvironment, StringComparer.Ordinal)
            {
                ["this"] = TypeResolver.CreatePolymorphicThisType(thisType),
            };
            declarationEnvironment = declarationBuilder;
        }

        var declaredType = property.Type is null
            ? null
            : _resolver.ResolveType(property.Type, declarationEnvironment);
        var previousFlow = _flow;
        var previousThis = _currentThisType;
        _typeEnvironments.Push(declarationEnvironment);
        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        _flow = new FlowState();
        _currentThisType = isStaticProperty
            ? thisType
            : TypeResolver.CreatePolymorphicThisType(thisType);
        try
        {
            ContextCheckResult result;
            if (declaredType is not null)
            {
                result = CheckExpressionWithContextPropagated(initializer, declaredType);
            }
            else
            {
                result = new ContextCheckResult(CheckExpression(initializer), false);
            }

            if (declaredType is null)
            {
                return;
            }

            var checkedInitializerType = WidenForAssignmentPreservingUniqueSymbols(result.Type, declaredType);
            var hadError = result.HadError;
            if (!hadError)
            {
                hadError = ReportFreshObjectLiteralExcessProperties(
                    checkedInitializerType,
                    declaredType,
                    initializer);
            }

            if (!hadError && !IsSameInstantiationOrAssignable(checkedInitializerType, declaredType))
            {
                var displayedInitializerType = GetFreshLiteralRelationDisplayType(
                    result.Type is LiteralType ? result.Type : checkedInitializerType,
                    declaredType,
                    initializer);
                ReportRelationFailure(
                    displayedInitializerType,
                    declaredType,
                    property.Name.Span,
                    2322);
            }
        }
        finally
        {
            _currentThisType = previousThis;
            _flow = previousFlow;
            _localScopes.Pop();
            _typeEnvironments.Pop();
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
        var namespaceBlock = _classDeclarationNamespaceBlocks.GetValueOrDefault(declaration);
        var blockScope = namespaceBlock is null
            ? null
            : _resolver.FindNamespaceBlockScope(namespaceBlock);
        foreach (var heritage in declaration.HeritageClauses
            .Where(static clause => clause.Token == SyntaxKind.ExtendsKeyword)
            .SelectMany(static clause => clause.Types))
        {
            if (IsNullHeritageExpression(heritage.Expression) ||
                !TryResolveHeritageValueType(
                    heritage.Expression,
                    namespacePath,
                    blockScope,
                    out var valueType,
                    out var resolvedValue))
            {
                continue;
            }

            if (!IsValidClassExtendsType(valueType))
            {
                Report(heritage.Expression.Span, 2507, DiagnosticMessages.Format(2507, valueType.DisplayName));
                continue;
            }

            var valueSymbol = resolvedValue;
            if (valueSymbol is ImportedValueSymbol imported && _linkContext is not null &&
                _linkContext.ResolveImportedValue(imported).Symbol is { } importedTarget)
            {
                valueSymbol = importedTarget;
            }

            var isClassValue = valueSymbol?.DeclarationTypeSymbol is ClassSymbol ||
                valueSymbol?.ClassDeclaration is not null;
            if (!isClassValue &&
                HasConstructSignatures(valueType) &&
                !HasMatchingConstructSignatureTypeArguments(valueType, heritage.TypeArguments.Count) &&
                !_diagnostics.Diagnostics.Any(diagnostic =>
                    diagnostic.Code == 2508 &&
                    diagnostic.Span.Start >= heritage.Expression.Span.Start &&
                    diagnostic.Span.End <= heritage.Expression.Span.End))
            {
                Report(heritage.Expression.Span, 2508, DiagnosticMessages.Format(2508));
            }

        }
    }

    private bool TryResolveHeritageValueType(
        ExpressionSyntax expression,
        IReadOnlyList<string> namespacePath,
        NamespaceScope? blockScope,
        out TsType valueType,
        out ValueSymbol? resolvedValue)
    {
        valueType = null!;
        resolvedValue = null;
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is not IdentifierExpressionSyntax identifier)
        {
            return false;
        }

        var name = identifier.Value;
        if (blockScope is not null)
        {
            foreach (var scope in _resolver.GetNamespaceLookupChain(blockScope))
            {
                if (scope.Values.TryGetValue(name, out var namespaceValue) ||
                    scope.NamespaceValueDeclarations.TryGetValue(name, out namespaceValue))
                {
                    resolvedValue = namespaceValue;
                    return TryGetHeritageValueType(namespaceValue, currentChecker: true, out valueType);
                }
            }
        }

        for (var length = namespacePath.Count; length > 0; length--)
        {
            var scopedPath = namespacePath.Take(length).ToArray();
            var scope = _resolver.FindNamespaceScope(scopedPath);
            if (scope is not null && scope.Values.TryGetValue(name, out var namespaceValue))
            {
                resolvedValue = namespaceValue;
                return TryGetHeritageValueType(namespaceValue, currentChecker: true, out valueType);
            }
        }

        if (_values.TryGetValue(name, out var topLevelValue))
        {
            resolvedValue = topLevelValue;
            return TryGetHeritageValueType(topLevelValue, currentChecker: true, out valueType);
        }

        if (_libraries is not null && _libraries.TryGetValue(name, out var libraryValue))
        {
            resolvedValue = libraryValue;
            return TryGetHeritageValueType(libraryValue, currentChecker: false, out valueType);
        }

        if (TryLookupProgramGlobalValue(name, out var globalValue))
        {
            resolvedValue = globalValue;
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

    private static bool HasConstructSignatures(TsType rawType) =>
        TypeRelations.Materialize(rawType) switch
        {
            ConstructorType => true,
            ObjectType objectType => objectType.ConstructSignatures.Count > 0,
            IntersectionType intersection => intersection.Types.Any(HasConstructSignatures),
            UnionType union => union.Types.Any(HasConstructSignatures),
            TypeParameterType { Constraint: { } constraint } => HasConstructSignatures(constraint),
            _ => false,
        };

    private static bool HasMatchingConstructSignatureTypeArguments(TsType rawType, int argumentCount)
    {
        var type = TypeRelations.Materialize(rawType);
        static bool accepts(IReadOnlyList<TypeParameterType> parameters, int count)
        {
            var required = 0;
            for (var i = 0; i < parameters.Count; i++)
            {
                if (parameters[i].DefaultType is null)
                {
                    required++;
                }
            }

            return count >= required && count <= parameters.Count;
        }

        return type switch
        {
            ConstructorType constructor => accepts(constructor.TypeParameters, argumentCount),
            ObjectType objectType => objectType.ConstructSignatures.Any(
                signature => accepts(signature.TypeParameters, argumentCount)),
            IntersectionType intersection => intersection.Types.Any(
                member => HasMatchingConstructSignatureTypeArguments(member, argumentCount)),
            UnionType union => union.Types.Any(
                member => HasMatchingConstructSignatureTypeArguments(member, argumentCount)),
            TypeParameterType { Constraint: { } constraint } =>
                HasMatchingConstructSignatureTypeArguments(constraint, argumentCount),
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
                if (computed.Expression is ThisExpressionSyntax thisExpression)
                {
                    Report(computed.Span, 1166, DiagnosticMessages.Format(1166));
                    Report(computed.Span, 2464, DiagnosticMessages.Format(2464));
                    Report(thisExpression.Span, 2465, DiagnosticMessages.Format(2465));
                    continue;
                }

                if (computed.Expression is IdentifierExpressionSyntax identifier &&
                    !TryLookupValueIncludingGlobals(identifier.Value, out _))
                {
                    _ = CheckExpression(identifier);
                    continue;
                }

                if (computed.Expression is not (
                        ThisExpressionSyntax or
                        IdentifierExpressionSyntax or
                        PropertyAccessExpressionSyntax))
                {
                    _ = CheckExpression(computed.Expression);
                }
            }
        }
    }

    private void CheckClassMemberImplicitAny(ClassDeclarationSyntax declaration, bool inAmbientContext)
    {
        if (!Strict ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var isAmbientDeclaration = inAmbientContext ||
            (declaration.Modifiers & SyntaxModifiers.Declare) != 0;

        // Provenance: pinned typescript-go internal/checker/checker.go
        // getTypeForVariableLikeDeclaration / checkPropertyDeclaration and
        // internal/checker/flow.go getFlowTypeInConstructor / getFlowTypeInStaticBlocks.
        // An unannotated property declaration (including an auto-accessor) is auto-typed and
        // infers its type from reachable `this` assignments in the constructor, or from static
        // blocks for static properties. TS7008 is retained only when the resulting flow type is
        // still auto/any (unassigned, nullable-only, or an evolving empty array).
        var propertyDeclarations = declaration.Members.OfType<PropertyDeclarationSyntax>().ToArray();
        if (propertyDeclarations.Length == 0)
        {
            return;
        }

        var typeEnvironment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters, CurrentTypeEnvironment);
        var namespacePath = _classDeclarationNamespacePaths.TryGetValue(declaration, out var recordedPath)
            ? recordedPath
            : [];
        Dictionary<string, ClassPropertyFlowState>? constructorExitState = null;
        var constructorHasExitAntecedent = false;
        var constructorAnalyzed = false;
        List<(bool HasExitAntecedent, Dictionary<string, ClassPropertyFlowState> ExitState)>? staticBlockFlows = null;

        foreach (var property in propertyDeclarations)
        {
            if (isAmbientDeclaration &&
                ((property.Modifiers & SyntaxModifiers.Private) != 0 ||
                 property.Name.Value.StartsWith('#')))
            {
                continue;
            }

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

            if (!TryGetClassPropertyDeclarationKey(property, typeEnvironment, namespacePath, out var propertyKey))
            {
                Report(property.Name.Span, 7008, DiagnosticMessages.Format(7008, propertyName, "any"));
                continue;
            }

            if ((property.Modifiers & SyntaxModifiers.Static) != 0)
            {
                var staticBlocks = declaration.Members.OfType<ClassStaticBlockDeclarationSyntax>().ToArray();
                if (staticBlocks.Length == 0)
                {
                    Report(property.Name.Span, 7008, DiagnosticMessages.Format(7008, propertyName, "any"));
                    continue;
                }

                if (staticBlockFlows is null)
                {
                    staticBlockFlows = [];
                    foreach (var staticBlock in staticBlocks)
                    {
                        var flow = AnalyzeClassAssignmentFlow(staticBlock.Body.Statements, typeEnvironment, namespacePath);
                        staticBlockFlows.Add((flow.HasExitAntecedent, flow.ExitState));
                    }
                }

                var inferred = false;
                var emptyArrayOnly = false;
                foreach (var (hasExitAntecedent, exitState) in staticBlockFlows)
                {
                    if (!hasExitAntecedent)
                    {
                        // An unreachable flow converts auto to any without reporting TS7008.
                        inferred = true;
                        break;
                    }

                    var state = exitState.TryGetValue(propertyKey, out var foundState)
                        ? foundState
                        : ClassPropertyFlowState.Unassigned;
                    if (state.Kind is ClassPropertyFlowKind.Unassigned or ClassPropertyFlowKind.Nullable)
                    {
                        continue;
                    }

                    inferred = true;
                    emptyArrayOnly = state.Kind == ClassPropertyFlowKind.EmptyArray;
                    break;
                }

                if (!inferred)
                {
                    Report(property.Name.Span, 7008, DiagnosticMessages.Format(7008, propertyName, "any"));
                }
                else if (emptyArrayOnly)
                {
                    Report(property.Name.Span, 7008, DiagnosticMessages.Format(7008, propertyName, "any[]"));
                }

                continue;
            }

            if (!constructorAnalyzed)
            {
                constructorAnalyzed = true;
                var constructor = declaration.Members
                    .OfType<ConstructorDeclarationSyntax>()
                    .FirstOrDefault(static candidate => candidate.Body is not null);
                if (constructor?.Body is not null)
                {
                    var flow = AnalyzeClassAssignmentFlow(constructor.Body.Statements, typeEnvironment, namespacePath);
                    constructorHasExitAntecedent = flow.HasExitAntecedent;
                    constructorExitState = flow.ExitState;
                }
            }

            if (constructorExitState is null)
            {
                Report(property.Name.Span, 7008, DiagnosticMessages.Format(7008, propertyName, "any"));
                continue;
            }

            if (!constructorHasExitAntecedent)
            {
                // Every reachable path throws, so typescript-go's return flow is unreachable
                // and converts auto to any without reporting an implicit-any diagnostic.
                continue;
            }

            var flowState = constructorExitState.TryGetValue(propertyKey, out var foundConstructorState)
                ? foundConstructorState
                : ClassPropertyFlowState.Unassigned;
            if (flowState.Kind == ClassPropertyFlowKind.Value)
            {
                continue;
            }

            if (flowState.Kind == ClassPropertyFlowKind.EmptyArray)
            {
                Report(property.Name.Span, 7008, DiagnosticMessages.Format(7008, propertyName, "any[]"));
                continue;
            }

            Report(property.Name.Span, 7008, DiagnosticMessages.Format(7008, propertyName, "any"));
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
            case TaggedTemplateExpressionSyntax taggedTemplate:
                CheckNestedClassExpressions(taggedTemplate.Tag);
                CheckNestedClassExpressions(taggedTemplate.Template);
                return;
            case TemplateExpressionSyntax templateExpression:
                foreach (var span in templateExpression.Spans)
                {
                    CheckNestedClassExpressions(span.Expression);
                }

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
                var hasInvalidSuper = _diagnostics.Diagnostics.Any(diagnostic =>
                    diagnostic.Code == 1034 &&
                    diagnostic.Span.Start >= constructor.Body.Span.Start &&
                    diagnostic.Span.End <= constructor.Body.Span.End);
                if (!hasInvalidSuper)
                {
                    Report(constructor.Span, 2377, DiagnosticMessages.Format(2377));
                }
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
        ConstructorType constructor,
        TsType classValueType)
    {
        if (_diagnosticSuppressionDepth > 0 ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            (expression.Modifiers & SyntaxModifiers.Declare) != 0 ||
            !_checkedClassExpressionMethodBodies.Add(expression))
        {
            return;
        }

        RegisterClassForUnusedPrivateMemberCheck(expression, inAmbientContext: false);

        var typeEnvironment = _resolver.CreateTypeArgumentMap(expression.TypeParameters, CurrentTypeEnvironment);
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
            foreach (var property in expression.Members.OfType<PropertyDeclarationSyntax>())
            {
                if ((property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
                    property.Initializer is null)
                {
                    continue;
                }

                var isStatic = (property.Modifiers & SyntaxModifiers.Static) != 0;
                CheckClassPropertyInitializer(
                    property,
                    typeEnvironment,
                    isStatic ? classValueType : constructor.InstanceType);
            }

            foreach (var method in expression.Members.OfType<MethodDeclarationSyntax>())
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
                PushClassMemberCheckFrame(method);
                try
                {
                    CheckFunctionDeclaration(
                        function,
                        typeEnvironment,
                        thisType: isStatic ? classValueType : constructor.InstanceType,
                        isMethod: true,
                        allowThisType: !isStatic,
                        allowThisTypeInBody: !isStatic);
                }
                finally
                {
                    PopClassMemberCheckFrame();
                }
            }

            foreach (var getter in expression.Members.OfType<GetAccessorDeclarationSyntax>())
            {
                if (getter.Body is null ||
                    (getter.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
                {
                    continue;
                }

                var getterName = getter.Name is IdentifierNameSyntax getterIdentifier
                    ? getterIdentifier
                    : new IdentifierNameSyntax(getter.Source, getter.Name.Span);
                var function = new FunctionDeclarationSyntax(
                    getter.Source,
                    getter.Span,
                    getter.Modifiers,
                    isGenerator: false,
                    getterName,
                    [],
                    getter.Parameters,
                    getter.ReturnType,
                    getter.Body);
                var isStaticGetter = (getter.Modifiers & SyntaxModifiers.Static) != 0;
                PushClassMemberCheckFrame(getter);
                try
                {
                    CheckFunctionDeclaration(
                        function,
                        typeEnvironment,
                        thisType: isStaticGetter ? classValueType : constructor.InstanceType,
                        isMethod: true,
                        allowThisType: !isStaticGetter,
                        allowThisTypeInBody: !isStaticGetter);
                }
                finally
                {
                    PopClassMemberCheckFrame();
                }
            }

            foreach (var setter in expression.Members.OfType<SetAccessorDeclarationSyntax>())
            {
                if (setter.Body is null ||
                    (setter.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
                {
                    continue;
                }

                var setterName = setter.Name is IdentifierNameSyntax setterIdentifier
                    ? setterIdentifier
                    : new IdentifierNameSyntax(setter.Source, setter.Name.Span);
                var function = new FunctionDeclarationSyntax(
                    setter.Source,
                    setter.Span,
                    setter.Modifiers,
                    isGenerator: false,
                    setterName,
                    [],
                    setter.Parameters,
                    setter.ReturnType,
                    setter.Body);
                var isStaticSetter = (setter.Modifiers & SyntaxModifiers.Static) != 0;
                PushClassMemberCheckFrame(setter);
                try
                {
                    CheckFunctionDeclaration(
                        function,
                        typeEnvironment,
                        thisType: isStaticSetter ? classValueType : constructor.InstanceType,
                        isMethod: true,
                        allowThisType: !isStaticSetter,
                        allowThisTypeInBody: !isStaticSetter,
                        isSetter: true);
                }
                finally
                {
                    PopClassMemberCheckFrame();
                }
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
                PushClassMemberCheckFrame(memberConstructor);
                try
                {
                    CheckFunctionDeclaration(
                        function,
                        typeEnvironment,
                        thisType: constructor.InstanceType,
                        isConstructor: true,
                        allowThisTypeInBody: true);
                }
                finally
                {
                    PopClassMemberCheckFrame();
                }
            }

            foreach (var staticBlock in expression.Members.OfType<ClassStaticBlockDeclarationSyntax>())
            {
                _flow = _flow.Clone();
                var previousThis = _currentThisType;
                var previousStaticBlockClass = _currentStaticBlockClass;
                var previousStaticBlockControlContext = _inStaticBlockControlContext;
                var previousEnumMemberInitializerContext = _inEnumMemberInitializerContext;
                _currentThisType = classValueType;
                _currentStaticBlockClass = null;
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

        var constructorLocals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            foreach (var parameter in constructor.Parameters)
            {
                CollectBindingNames(parameter.Name, constructorLocals);
            }

            CollectConstructorLocalNames(constructor, constructorLocals);
        }

        if (constructorLocals.Count == 0)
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
                if (constructorLocals.Contains(identifier.Value))
                {
                    Report(identifier.Span, 2301, DiagnosticMessages.Format(2301, propertyName, identifier.Value));
                }
            }
        }
    }

    // Provenance: pinned typescript-go internal/binder/nameresolver.go resolves a
    // property initializer against the constructor's locals container. That container
    // contains parameters, direct body-level lexical declarations, and `var` declarations
    // hoisted through nested control-flow blocks, but not locals inside nested functions,
    // classes, arrows, catch clauses, or nested lexical block scopes.
    private static void CollectConstructorLocalNames(
        ConstructorDeclarationSyntax constructor,
        HashSet<string> names)
    {
        if (constructor.Body is null)
        {
            return;
        }

        foreach (var statement in constructor.Body.Statements)
        {
            CollectConstructorDirectStatementLocals(statement, names);
        }
    }

    private static void CollectConstructorDirectStatementLocals(
        StatementSyntax statement,
        HashSet<string> names)
    {
        switch (statement)
        {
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
            default:
                CollectHoistedVarNames(statement, names);
                break;
        }
    }

    private static void CollectHoistedVarNames(StatementSyntax? statement, HashSet<string> names)
    {
        if (statement is null)
        {
            return;
        }

        switch (statement)
        {
            case BlockSyntax block:
                foreach (var child in block.Statements)
                {
                    CollectHoistedVarNames(child, names);
                }

                break;
            case VariableStatementSyntax { DeclarationList.DeclarationKind: SyntaxKind.VarKeyword } variableStatement:
                foreach (var declaration in variableStatement.DeclarationList.Declarations)
                {
                    CollectBindingNames(declaration.Name, names);
                }

                break;
            case IfStatementSyntax ifStatement:
                CollectHoistedVarNames(ifStatement.ThenStatement, names);
                CollectHoistedVarNames(ifStatement.ElseStatement, names);
                break;
            case WhileStatementSyntax whileStatement:
                CollectHoistedVarNames(whileStatement.Statement, names);
                break;
            case ForStatementSyntax forStatement:
                CollectHoistedVarDeclarationList(forStatement.InitializerDeclaration, names);
                CollectHoistedVarNames(forStatement.Statement, names);
                break;
            case ForInStatementSyntax forInStatement:
                CollectHoistedVarDeclarationList(forInStatement.InitializerDeclaration, names);
                CollectHoistedVarNames(forInStatement.Statement, names);
                break;
            case ForOfStatementSyntax forOfStatement:
                CollectHoistedVarDeclarationList(forOfStatement.InitializerDeclaration, names);
                CollectHoistedVarNames(forOfStatement.Statement, names);
                break;
            case DoStatementSyntax doStatement:
                CollectHoistedVarNames(doStatement.Statement, names);
                break;
            case LabeledStatementSyntax labeledStatement:
                CollectHoistedVarNames(labeledStatement.Statement, names);
                break;
            case WithStatementSyntax withStatement:
                CollectHoistedVarNames(withStatement.Statement, names);
                break;
            case SwitchStatementSyntax switchStatement:
                foreach (var clause in switchStatement.Clauses)
                {
                    foreach (var child in clause.Statements)
                    {
                        CollectHoistedVarNames(child, names);
                    }
                }

                break;
            case TryStatementSyntax tryStatement:
                CollectHoistedVarNames(tryStatement.TryBlock, names);
                if (tryStatement.CatchClause is { } catchClause)
                {
                    CollectHoistedVarNames(catchClause.Block, names);
                }

                CollectHoistedVarNames(tryStatement.FinallyBlock, names);
                break;
        }
    }

    private static void CollectHoistedVarDeclarationList(
        VariableDeclarationListSyntax? declarationList,
        HashSet<string> names)
    {
        if (declarationList is not { DeclarationKind: SyntaxKind.VarKeyword })
        {
            return;
        }

        foreach (var declaration in declarationList.Declarations)
        {
            CollectBindingNames(declaration.Name, names);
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
        var typeEnvironment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters, CurrentTypeEnvironment);
        var namespacePath = _classDeclarationNamespacePaths.TryGetValue(declaration, out var recordedPath)
            ? recordedPath
            : [];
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
                var initializedBeforeReference =
                    declaredBeforeReference &&
                    !referenceIsWithinDeclaration &&
                    (target.HasExclamation ||
                     target.Initializer is not null ||
                     StaticFieldInitializedByPriorStaticBlock(
                         declaration,
                         target,
                         access.Span.Start,
                         typeEnvironment,
                         namespacePath));
                if (referenceIsWithinDeclaration || !initializedBeforeReference)
                {
                    Report(access.Name.Span, 2729, DiagnosticMessages.Format(2729, propertyName));
                }
            }
        }
    }

    private bool StaticFieldInitializedByPriorStaticBlock(
        ClassDeclarationSyntax declaration,
        PropertyDeclarationSyntax target,
        int accessStart,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath)
    {
        if (!TryGetClassPropertyDeclarationKey(target, typeEnvironment, namespacePath, out var propertyKey))
        {
            return false;
        }

        foreach (var staticBlock in declaration.Members.OfType<ClassStaticBlockDeclarationSyntax>())
        {
            if (staticBlock.Span.Start <= target.Span.Start ||
                staticBlock.Span.End >= accessStart)
            {
                continue;
            }

            var flow = AnalyzeClassAssignmentFlow(
                staticBlock.Body.Statements,
                typeEnvironment,
                namespacePath);
            if (!flow.HasExitAntecedent ||
                !flow.ExitState.TryGetValue(propertyKey, out var state) ||
                !StaticFlowStateDefinitelyInitializes(state))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static bool StaticFlowStateDefinitelyInitializes(ClassPropertyFlowState state)
    {
        if (state.Kind is ClassPropertyFlowKind.Unassigned or ClassPropertyFlowKind.Nullable)
        {
            return false;
        }

        if (state.Kind == ClassPropertyFlowKind.EmptyArray)
        {
            return true;
        }

        return !FlowTypeContainsUndefined(state.Type);
    }

    private static bool FlowTypeContainsUndefined(TsType? rawType)
    {
        if (rawType is null)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        return type is PrimitiveType { DisplayName: "undefined" } ||
               type is UnionType union && union.Types.Any(FlowTypeContainsUndefined);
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
                    if (IsOmittedArrayBindingElement(element))
                    {
                        continue;
                    }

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
        // Provenance: pinned typescript-go internal/checker/checker.go
        // checkClassInheritedMembers switches on len(missedProperties): one member uses
        // TS2515, two through five use TS2654, and more than five use TS2655.
        if (missing.Length == 1)
        {
            Report(reportsSpan, 2515, DiagnosticMessages.Format(2515, classDisplay, missing[0], baseDisplay));
            return;
        }

        if (missing.Length > 5)
        {
            var memberList = string.Join(", ", missing.Take(4).Select(static member => $"'{member}'"));
            Report(
                reportsSpan,
                2655,
                DiagnosticMessages.Format(2655, classDisplay, baseDisplay, memberList, missing.Length - 4));
            return;
        }

        var missedList = string.Join(", ", missing.Select(static member => $"'{member}'"));
        Report(reportsSpan, 2654, DiagnosticMessages.Format(2654, classDisplay, baseDisplay, missedList));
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

    private void CheckInstancePropertyInitialization(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        TsType? instanceType)
    {
        if (!(Options?.EffectiveStrictPropertyInitialization ?? false))
        {
            return;
        }

        var namespacePath = _classDeclarationNamespacePaths.TryGetValue(declaration, out var recordedPath)
            ? recordedPath
            : [];
        var constructor = declaration.Members
            .OfType<ConstructorDeclarationSyntax>()
            .FirstOrDefault(static candidate => candidate.Body is not null);
        var memberTypeEnvironment = typeEnvironment;
        if (instanceType is not null && !memberTypeEnvironment.ContainsKey("this"))
        {
            var builder = new Dictionary<string, TsType>(typeEnvironment, StringComparer.Ordinal)
            {
                ["this"] = TypeResolver.CreatePolymorphicThisType(instanceType),
            };
            memberTypeEnvironment = builder;
        }

        Dictionary<string, ReadTrackingProperty>? constructorReadKeys = null;
        if (constructor?.Body is not null)
        {
            foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
            {
                if ((property.Modifiers & (SyntaxModifiers.Static | SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
                    property.IsOptional ||
                    property.HasExclamation ||
                    property.Initializer is not null)
                {
                    continue;
                }

                string? displayName = _sourceFile.Source.ToString(property.Name.Span);
                if (displayName.Length == 0)
                {
                    displayName = Unquote(property.Name.Value);
                }

                if (property.Type is null)
                {
                    if (TryGetClassPropertyDeclarationKey(
                            property,
                            memberTypeEnvironment,
                            namespacePath,
                            out var inferredKey))
                    {
                        (constructorReadKeys ??= new Dictionary<string, ReadTrackingProperty>(StringComparer.Ordinal))
                            .TryAdd(inferredKey, new ReadTrackingProperty(displayName, IsInferred: true));
                    }

                    continue;
                }

                var propertyType = TypeRelations.Materialize(
                    _resolver.ResolveType(property.Type, memberTypeEnvironment));
                if (propertyType.IsAny ||
                    propertyType is PrimitiveType { DisplayName: "unknown" } ||
                    ContainsUndefinedType(propertyType))
                {
                    continue;
                }

                var key = TryGetClassPropertyDeclarationKey(
                    property,
                    memberTypeEnvironment,
                    namespacePath,
                    out var resolvedKey)
                    ? resolvedKey
                    : Unquote(property.Name.Value);
                (constructorReadKeys ??= new Dictionary<string, ReadTrackingProperty>(StringComparer.Ordinal))
                    .TryAdd(key, new ReadTrackingProperty(displayName, IsInferred: false));
            }
        }

        var constructorFlow = constructor?.Body is null
            ? null
            : AnalyzeClassAssignmentFlow(
                constructor.Body.Statements,
                typeEnvironment,
                namespacePath,
                constructorReadKeys);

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

            // Provenance: pinned typescript-go internal/checker/checker.go
            // checkPropertyInitialization skips string/numeric literal-named members for
            // definite-assignment diagnostics (TS2564).
            if (property.Name is LiteralNameSyntax
                {
                    Kind: SyntaxKind.StringLiteral or SyntaxKind.NumericLiteral,
                })
            {
                continue;
            }

            var propertyType = TypeRelations.Materialize(_resolver.ResolveType(property.Type, memberTypeEnvironment));
            if (propertyType.IsAny || propertyType is PrimitiveType { DisplayName: "unknown" })
            {
                continue;
            }

            if (ContainsUndefinedType(propertyType))
            {
                continue;
            }

            var propertyName = Unquote(property.Name.Value);
            var lookupName = TryGetClassPropertyDeclarationKey(property, typeEnvironment, namespacePath, out var propertyKey)
                ? propertyKey
                : propertyName;
            if (constructorFlow is { HasExitAntecedent: false })
            {
                // Every normal completion path is absent (for example a constructor that
                // always throws), so strict definite assignment does not require a write.
                continue;
            }

            if (constructorFlow is not null &&
                constructorFlow.ExitState.TryGetValue(lookupName, out var exitState) &&
                exitState.DefinitelyAssigned)
            {
                continue;
            }

            Report(property.Name.Span, 2564, DiagnosticMessages.Format(2564, propertyName));
        }
    }

    private enum ClassPropertyFlowKind
    {
        Unassigned,
        Nullable,
        EmptyArray,
        Value,
    }

    private readonly record struct ClassPropertyFlowState(
        ClassPropertyFlowKind Kind,
        TsType? Type,
        bool DefinitelyAssigned = false)
    {
        public static ClassPropertyFlowState Unassigned => new(ClassPropertyFlowKind.Unassigned, null, false);

        public static ClassPropertyFlowState Nullable(TsType type, bool definitelyAssigned = false) =>
            new(ClassPropertyFlowKind.Nullable, type, definitelyAssigned);

        public static ClassPropertyFlowState EmptyArray => new(ClassPropertyFlowKind.EmptyArray, null, true);

        public static ClassPropertyFlowState Value(TsType type, bool definitelyAssigned = true) =>
            new(ClassPropertyFlowKind.Value, type, definitelyAssigned);
    }

    private readonly record struct ReadTrackingProperty(string DisplayName, bool IsInferred);

    private readonly record struct LocalConstantBinding(
        bool IsConst,
        TypeSyntax? Type,
        ExpressionSyntax? Initializer,
        VariableDeclarationSyntax Declaration);

    private sealed class ClassAssignmentFlowResult(
        bool hasExitAntecedent,
        Dictionary<string, ClassPropertyFlowState> exitState,
        HashSet<string> assignedKeys)
    {
        public bool HasExitAntecedent { get; } = hasExitAntecedent;

        public Dictionary<string, ClassPropertyFlowState> ExitState { get; } = exitState;

        public HashSet<string> AssignedKeys { get; } = assignedKeys;
    }

    private ClassAssignmentFlowResult AnalyzeClassAssignmentFlow(
        IReadOnlyList<StatementSyntax> statements,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath,
        IReadOnlyDictionary<string, ReadTrackingProperty>? readTrackingKeys = null) =>
        new ClassAssignmentFlowAnalyzer(this, typeEnvironment, namespacePath, readTrackingKeys).Analyze(statements);

    private TsType? TryInferStaticBlockPropertyType(
        ClassDeclarationSyntax declaration,
        PropertyDeclarationSyntax property,
        IReadOnlyDictionary<string, TsType> environment)
    {
        if (!Strict || !_resolvingStaticBlockPropertyInference.Add(declaration))
        {
            return null;
        }

        try
        {
            var namespacePath = _classDeclarationNamespacePaths.TryGetValue(declaration, out var recordedPath)
                ? recordedPath
                : [];
            if (!TryGetClassPropertyDeclarationKey(property, environment, namespacePath, out var propertyKey))
            {
                return null;
            }

            var staticBlocks = declaration.Members.OfType<ClassStaticBlockDeclarationSyntax>().ToArray();
            if (staticBlocks.Length == 0)
            {
                return null;
            }

            foreach (var staticBlock in staticBlocks)
            {
                var flow = AnalyzeClassAssignmentFlow(staticBlock.Body.Statements, environment, namespacePath);
                if (!flow.HasExitAntecedent)
                {
                    return PrimitiveType.Any;
                }

                var state = flow.ExitState.TryGetValue(propertyKey, out var foundState)
                    ? foundState
                    : ClassPropertyFlowState.Unassigned;
                if (state.Kind is ClassPropertyFlowKind.Unassigned or ClassPropertyFlowKind.Nullable)
                {
                    continue;
                }

                if (state.Kind == ClassPropertyFlowKind.EmptyArray)
                {
                    return new ArrayType(PrimitiveType.Any);
                }

                return state.Type is null ? PrimitiveType.Any : WidenType(state.Type);
            }

            return null;
        }
        finally
        {
            _resolvingStaticBlockPropertyInference.Remove(declaration);
        }
    }

    private static bool IsThisReceiver(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    continue;
                case NonNullExpressionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                default:
                    return expression is ThisExpressionSyntax;
            }
        }
    }

    private static bool TryGetClassPropertyDeclarationKey(PropertyDeclarationSyntax property, out string key)
    {
        switch (property.Name)
        {
            case IdentifierNameSyntax identifierName:
                key = Unquote(identifierName.Value);
                return true;
            case LiteralNameSyntax literalName when literalName.Kind == SyntaxKind.NumericLiteral:
                key = TemplateLiteralFormatting.FormatNumberLiteral(Unquote(literalName.Value));
                return true;
            case LiteralNameSyntax literalName:
                key = Unquote(literalName.Value);
                return true;
            case ComputedPropertyNameSyntax { Expression: LiteralExpressionSyntax literal }:
                return TryGetLiteralExpressionPropertyKey(literal, out key);
            default:
                key = string.Empty;
                return false;
        }
    }

    private bool TryGetClassPropertyDeclarationKey(
        PropertyDeclarationSyntax property,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath,
        out string key)
    {
        if (TryGetClassPropertyDeclarationKey(property, out key))
        {
            return true;
        }

        if (property.Name is ComputedPropertyNameSyntax computed &&
            TryResolveConstantEntityPropertyKey(
                computed.Expression,
                Array.Empty<Dictionary<string, LocalConstantBinding>>(),
                typeEnvironment,
                namespacePath,
                new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance),
                out key))
        {
            return true;
        }

        key = string.Empty;
        return false;
    }

    private static bool TryGetLiteralExpressionPropertyKey(LiteralExpressionSyntax literal, out string key)
    {
        switch (literal.Kind)
        {
            case SyntaxKind.StringLiteralExpression:
            case SyntaxKind.NoSubstitutionTemplateLiteral:
                key = literal.CookedValue;
                return true;
            case SyntaxKind.NumericLiteralExpression:
                key = TemplateLiteralFormatting.FormatNumberLiteral(literal.Text);
                return true;
            default:
                key = string.Empty;
                return false;
        }
    }

    private static bool TryGetLiteralKeyFromTypeSyntax(TypeSyntax type, out string key)
    {
        while (type is ParenthesizedTypeSyntax parenthesized)
        {
            type = parenthesized.Type;
        }

        if (type is LiteralTypeSyntax { Literal: LiteralExpressionSyntax literal })
        {
            return TryGetLiteralExpressionPropertyKey(literal, out key);
        }

        key = string.Empty;
        return false;
    }

    private static bool TryNormalizeClassPropertyKey(TsType rawType, out string key)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is LiteralType literal)
        {
            if (literal.BaseType.DisplayName == "number")
            {
                key = TemplateLiteralFormatting.FormatNumberLiteral(literal.Value);
                return true;
            }

            if (literal.BaseType.DisplayName == "string")
            {
                key = Unquote(literal.Value);
                return true;
            }

            if (literal.BaseType.DisplayName == "symbol")
            {
                key = literal.Value;
                return true;
            }
        }

        key = string.Empty;
        return false;
    }

    private bool TryGetThisAssignmentPropertyKey(
        ExpressionSyntax target,
        IReadOnlyList<Dictionary<string, LocalConstantBinding>> localScopes,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath,
        out string key)
    {
        target = UnwrapParentheses(target);
        switch (target)
        {
            case PropertyAccessExpressionSyntax { IsOptional: false } access when IsThisReceiver(access.Expression):
                key = access.Name.Value;
                return true;
            case ElementAccessExpressionSyntax { IsOptional: false } element when IsThisReceiver(element.Expression):
                return TryResolveElementAccessPropertyKey(
                    element.ArgumentExpression,
                    localScopes,
                    typeEnvironment,
                    namespacePath,
                    new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance),
                    out key);
            default:
                key = string.Empty;
                return false;
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // checkPropertyAccessExpression assumes an uninitialized receiver only when the access
    // receiver is literally the `this` keyword; optional accesses still qualify, while
    // parenthesized and non-null-wrapped receivers do not.
    private bool TryGetThisReadPropertyKey(
        ExpressionSyntax target,
        IReadOnlyList<Dictionary<string, LocalConstantBinding>> localScopes,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath,
        out string key)
    {
        switch (target)
        {
            case PropertyAccessExpressionSyntax { Expression: ThisExpressionSyntax } access:
                key = access.Name.Value;
                return true;
            case ElementAccessExpressionSyntax { Expression: ThisExpressionSyntax } element:
                return TryResolveElementAccessPropertyKey(
                    element.ArgumentExpression,
                    localScopes,
                    typeEnvironment,
                    namespacePath,
                    new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance),
                    out key);
            default:
                key = string.Empty;
                return false;
        }
    }

    private bool TryResolveElementAccessPropertyKey(
        ExpressionSyntax argument,
        IReadOnlyList<Dictionary<string, LocalConstantBinding>> localScopes,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath,
        HashSet<SyntaxNode> activeBindings,
        out string key)
    {
        switch (argument)
        {
            case LiteralExpressionSyntax literal:
                return TryGetLiteralExpressionPropertyKey(literal, out key);
            case IdentifierExpressionSyntax or PropertyAccessExpressionSyntax:
                return TryResolveConstantEntityPropertyKey(argument, localScopes, typeEnvironment, namespacePath, activeBindings, out key);
            default:
                key = string.Empty;
                return false;
        }
    }

    private bool TryResolveConstantEntityPropertyKey(
        ExpressionSyntax expression,
        IReadOnlyList<Dictionary<string, LocalConstantBinding>> localScopes,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath,
        HashSet<SyntaxNode> activeBindings,
        out string key)
    {
        var segments = new List<string>();
        if (!TryCollectEntityNameSegments(expression, segments))
        {
            key = string.Empty;
            return false;
        }

        segments.Reverse();
        if (segments.Count == 1)
        {
            var name = segments[0];
            for (var i = localScopes.Count - 1; i >= 0; i--)
            {
                if (localScopes[i].TryGetValue(name, out var binding))
                {
                    if (!binding.IsConst)
                    {
                        key = string.Empty;
                        return false;
                    }

                    return TryResolveLocalConstantPropertyKey(binding, localScopes, typeEnvironment, namespacePath, activeBindings, out key);
                }
            }

            if (TryLookupValueIncludingGlobals(name, out var symbol))
            {
                return TryResolveNamedConstantPropertyKey(symbol, out key);
            }

            key = string.Empty;
            return false;
        }

        if (segments.Count == 2 &&
            TryLookupValueIncludingGlobals(segments[0], out var enumContainer) &&
            ResolveEnumSymbolFromValue(enumContainer) is { } enumSymbol &&
            TryGetEnumMemberConstantPropertyKey(enumSymbol, segments[1], out key))
        {
            return true;
        }

        return TryResolveNamespaceConstantPropertyKey(segments, namespacePath, out key);
    }

    private EnumSymbol? ResolveEnumSymbolFromValue(ValueSymbol symbol)
    {
        var visited = new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
        var current = symbol;
        while (visited.Add(current))
        {
            if (current.DeclarationTypeSymbol is EnumSymbol enumSymbol)
            {
                return enumSymbol;
            }

            if (current is ImportedValueSymbol imported && _linkContext is not null)
            {
                var resolution = _linkContext.ResolveImportedValue(imported);
                if (resolution.Status == ValueResolutionStatus.Found &&
                    resolution.Symbol is { } resolved &&
                    !ReferenceEquals(resolved, current))
                {
                    current = resolved;
                    continue;
                }
            }

            break;
        }

        return null;
    }

    private static bool TryCollectEntityNameSegments(ExpressionSyntax expression, List<string> segments)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                segments.Add(identifier.Value);
                return true;
            case PropertyAccessExpressionSyntax { IsOptional: false } access when access.Name.Value.Length > 0:
                segments.Add(access.Name.Value);
                return TryCollectEntityNameSegments(access.Expression, segments);
            default:
                return false;
        }
    }

    private bool TryResolveLocalConstantPropertyKey(
        LocalConstantBinding binding,
        IReadOnlyList<Dictionary<string, LocalConstantBinding>> localScopes,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath,
        HashSet<SyntaxNode> activeBindings,
        out string key)
    {
        if (!activeBindings.Add(binding.Declaration))
        {
            key = string.Empty;
            return false;
        }

        try
        {
            if (binding.Type is not null && TryGetLiteralKeyFromTypeSyntax(binding.Type, out key))
            {
                return true;
            }

            if (binding.Initializer is not null)
            {
                return TryResolveConstantKeyFromExpression(binding.Initializer, localScopes, typeEnvironment, namespacePath, activeBindings, out key);
            }

            key = string.Empty;
            return false;
        }
        finally
        {
            activeBindings.Remove(binding.Declaration);
        }
    }

    private bool TryResolveConstantKeyFromExpression(
        ExpressionSyntax expression,
        IReadOnlyList<Dictionary<string, LocalConstantBinding>> localScopes,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath,
        HashSet<SyntaxNode> activeBindings,
        out string key)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                return TryGetLiteralExpressionPropertyKey(literal, out key);
            case IdentifierExpressionSyntax or PropertyAccessExpressionSyntax:
                return TryResolveConstantEntityPropertyKey(expression, localScopes, typeEnvironment, namespacePath, activeBindings, out key);
            case AsExpressionSyntax assertion:
                if (assertion.Type.Text.Trim() == "const")
                {
                    return TryResolveConstantKeyFromExpression(assertion.Expression, localScopes, typeEnvironment, namespacePath, activeBindings, out key);
                }

                if (TryGetLiteralKeyFromTypeSyntax(assertion.Type, out key))
                {
                    return true;
                }

                return false;
            case TypeAssertionExpressionSyntax typeAssertion:
                if (TryGetLiteralKeyFromTypeSyntax(typeAssertion.Type, out key))
                {
                    return true;
                }

                return false;
            default:
                key = string.Empty;
                return false;
        }
    }

    private bool TryResolveNamedConstantPropertyKey(ValueSymbol symbol, out string key) =>
        TryResolveNamedConstantPropertyKey(symbol, new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance), out key);

    private bool TryResolveNamedConstantPropertyKey(
        ValueSymbol symbol,
        HashSet<ValueSymbol> visited,
        out string key)
    {
        if (!visited.Add(symbol))
        {
            key = string.Empty;
            return false;
        }

        if (symbol.IsConst && symbol.VariableDeclaration is not null)
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            if (TryNormalizeClassPropertyKey(symbol.Type, out key))
            {
                return true;
            }

            if (IsUniqueSymbolConstantDeclaration(symbol.VariableDeclaration))
            {
                key = "\0unique_symbol:" + symbol.VariableDeclaration.Source.FilePath + ":" + symbol.Span.Start;
                return true;
            }

            key = string.Empty;
            return false;
        }

        if (symbol is ImportedValueSymbol imported && _linkContext is not null)
        {
            var resolution = _linkContext.ResolveImportedValue(imported);
            if (resolution.Status == ValueResolutionStatus.Found &&
                resolution.Owner is { } owner &&
                resolution.Symbol is { } resolved)
            {
                if (resolved is ImportedValueSymbol nestedImported &&
                    !ReferenceEquals(nestedImported, imported))
                {
                    if (TryResolveNamedConstantPropertyKey(nestedImported, visited, out key))
                    {
                        return true;
                    }
                }
                else if (resolved.IsConst && resolved.VariableDeclaration is not null)
                {
                    owner.Module.Checker.ResolveValueSymbolType(resolved, topLevel: false);
                    if (TryNormalizeClassPropertyKey(resolved.Type, out key))
                    {
                        return true;
                    }
                }
            }
        }

        key = string.Empty;
        return false;
    }

    private static bool IsUniqueSymbolConstantDeclaration(VariableDeclarationSyntax declaration)
    {
        if (declaration.Type is TypeOperatorSyntax { OperatorToken: SyntaxKind.UniqueKeyword })
        {
            return true;
        }

        var initializer = declaration.Initializer;
        while (initializer is ParenthesizedExpressionSyntax parenthesized)
        {
            initializer = parenthesized.Expression;
        }

        if (initializer is CallExpressionSyntax call)
        {
            var callee = call.Expression;
            while (callee is ParenthesizedExpressionSyntax parenthesizedCallee)
            {
                callee = parenthesizedCallee.Expression;
            }

            return callee is IdentifierExpressionSyntax { Value: "Symbol" } ||
                   callee is PropertyAccessExpressionSyntax
                   {
                       Name.Value: "for",
                       Expression: IdentifierExpressionSyntax { Value: "Symbol" },
                   };
        }

        return false;
    }

    private bool TryResolveNamespaceConstantPropertyKey(
        IReadOnlyList<string> segments,
        IReadOnlyList<string> namespacePath,
        out string key)
    {
        for (var prefixLength = segments.Count - 1; prefixLength >= 1; prefixLength--)
        {
            var prefix = segments.Take(prefixLength).ToArray();
            var scope = FindClassNamespaceScope(prefix, namespacePath);
            if (scope is null)
            {
                continue;
            }

            var remaining = segments.Count - prefixLength;
            if (remaining == 1 &&
                scope.ExportedValues.TryGetValue(segments[^1], out var memberSymbol) &&
                memberSymbol.IsConst &&
                memberSymbol.VariableDeclaration is not null)
            {
                if (!memberSymbol.IsTypeResolved)
                {
                    ResolveValueSymbolType(memberSymbol, topLevel: false);
                }

                if (TryNormalizeClassPropertyKey(memberSymbol.Type, out key))
                {
                    return true;
                }
            }
            else if (remaining == 2)
            {
                var enumName = segments[^2];
                EnumSymbol? enumSymbol = null;
                if (scope.ExportedValues.TryGetValue(enumName, out var enumValue))
                {
                    enumSymbol = enumValue.DeclarationTypeSymbol as EnumSymbol;
                }

                if (enumSymbol is null && scope.ExportedTypes.TryGetValue(enumName, out var enumType))
                {
                    enumSymbol = enumType as EnumSymbol;
                }

                if (enumSymbol is not null &&
                    TryGetEnumMemberConstantPropertyKey(enumSymbol, segments[^1], out key))
                {
                    return true;
                }
            }
        }

        if (TryResolveModuleNamespaceEntityKey(segments, out key))
        {
            return true;
        }

        key = string.Empty;
        return false;
    }

    private bool TryResolveModuleNamespaceEntityKey(IReadOnlyList<string> segments, out string key)
    {
        key = string.Empty;
        if (segments.Count < 2 ||
            _linkContext is null ||
            !TryLookupValueIncludingGlobals(segments[0], out var root))
        {
            return false;
        }

        if (!root.IsTypeResolved)
        {
            ResolveValueSymbolType(root, topLevel: false);
        }

        var currentBinder = GetModuleNamespaceBinder(root);
        if (currentBinder is null)
        {
            return false;
        }

        for (var i = 1; i < segments.Count; i++)
        {
            var lookup = _linkContext.LookupExport(currentBinder, segments[i]);
            if (lookup.Status != ExportLookupStatus.Found ||
                lookup.Binding is not { } binding ||
                binding.Owner is not { } owner ||
                binding.ValueSymbol is not { } valueSymbol)
            {
                return false;
            }

            if (i == segments.Count - 1)
            {
                if (binding.IsTypeOnly)
                {
                    return false;
                }

                return owner.Module.Checker.TryResolveNamedConstantPropertyKey(valueSymbol, out key);
            }

            if (i == segments.Count - 2 &&
                owner.Module.Checker.ResolveEnumSymbolFromValue(valueSymbol) is { } enumSymbol)
            {
                return owner.Module.Checker.TryGetEnumMemberConstantPropertyKey(enumSymbol, segments[i + 1], out key);
            }

            owner.Module.Checker.ResolveValueSymbolType(valueSymbol, topLevel: false);
            currentBinder = GetModuleNamespaceBinder(valueSymbol);
            if (currentBinder is null)
            {
                return false;
            }
        }

        return false;
    }

    private static ModuleBinder? GetModuleNamespaceBinder(ValueSymbol symbol)
    {
        var type = TypeRelations.Materialize(symbol.Type);
        if (type is ModuleNamespaceType namespaceType)
        {
            return namespaceType.Target;
        }

        return symbol is NamespaceValueSymbol { NamespaceType: { } importedNamespaceType }
            ? importedNamespaceType.Target
            : null;
    }

    private NamespaceScope? FindClassNamespaceScope(IReadOnlyList<string> path, IReadOnlyList<string> classNamespace)
    {
        var scope = _resolver.FindNamespaceScope(path);
        if (scope is not null)
        {
            return scope;
        }

        if (classNamespace.Count == 0)
        {
            return null;
        }

        for (var length = classNamespace.Count; length > 0; length--)
        {
            var combined = classNamespace.Take(length).Concat(path).ToArray();
            scope = _resolver.FindNamespaceScope(combined);
            if (scope is not null)
            {
                return scope;
            }
        }

        return null;
    }

    private bool TryGetEnumMemberConstantPropertyKey(EnumSymbol enumSymbol, string memberName, out string key)
    {
        var declarations = enumSymbol.AllDeclarations
            .Where(item => ReferenceEquals(item.Source, _sourceFile.Source))
            .ToArray();
        if (declarations.Length == 0)
        {
            declarations = enumSymbol.AllDeclarations.ToArray();
        }

        if (declarations.Length == 0)
        {
            key = string.Empty;
            return false;
        }

        if (!_enumEvaluationGroups.TryGetValue(declarations[0], out var group))
        {
            group = new EnumEvaluationGroup(declarations);
            foreach (var declaration in declarations)
            {
                _enumEvaluationGroups[declaration] = group;
                foreach (var member in declaration.Members)
                {
                    group.MembersByName.TryAdd(GetEnumMemberName(member.Name), declaration);
                }
            }
        }

        foreach (var declaration in declarations)
        {
            var values = EnsureEnumDeclarationValues(group, declaration);
            if (values.TryGetValue(memberName, out var value) && value.IsKnown)
            {
                key = value.IsString ? value.Text : FormatEnumNumber(value.Number);
                return true;
            }
        }

        key = string.Empty;
        return false;
    }

    // Provenance: pinned typescript-go internal/checker/flow.go getFlowTypeInConstructor,
    // getFlowTypeInStaticBlocks, getTypeAtFlowAssignment and getTypeAtFlowBranchLabel. The
    // analyzer follows the subset of control flow needed to decide whether an auto-typed
    // property receives a non-nullable value from a reachable `this` assignment.
    private sealed class ClassAssignmentFlowAnalyzer(
        Checker checker,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath,
        IReadOnlyDictionary<string, ReadTrackingProperty>? readTrackingKeys = null)
    {
        private readonly Checker _checker = checker;
        private readonly IReadOnlyDictionary<string, TsType> _typeEnvironment = typeEnvironment;
        private readonly IReadOnlyList<string> _namespacePath = namespacePath;
        private readonly IReadOnlyDictionary<string, ReadTrackingProperty>? _readTrackingKeys = readTrackingKeys;
        private readonly List<(string Key, string DisplayName, TextSpan Span)> _pendingInferredReads = [];
        private readonly List<Dictionary<string, LocalConstantBinding>> _localConstants = [new(StringComparer.Ordinal)];
        private readonly List<Dictionary<string, ClassPropertyFlowState>> _exitStates = [];
        private readonly Stack<List<Dictionary<string, ClassPropertyFlowState>>> _breakTargets = new();
        private readonly Stack<List<Dictionary<string, ClassPropertyFlowState>>> _continueTargets = new();
        private readonly Stack<List<Dictionary<string, ClassPropertyFlowState>>> _exceptionTargets = new();
        private readonly Stack<List<Dictionary<string, ClassPropertyFlowState>>> _iifeReturnTargets = new();
        private readonly List<(string Label, List<Dictionary<string, ClassPropertyFlowState>> Breaks)> _labelBreakTargets = [];
        private readonly HashSet<string> _assignedKeys = new(StringComparer.Ordinal);
        private readonly HashSet<VariableDeclarationSyntax> _activeLocalBindings = new(ReferenceEqualityComparer.Instance);
        private Dictionary<string, ClassPropertyFlowState>? _current;

        public ClassAssignmentFlowResult Analyze(IReadOnlyList<StatementSyntax> statements)
        {
            _current = new Dictionary<string, ClassPropertyFlowState>(StringComparer.Ordinal);
            AnalyzeStatements(statements);
            if (_current is not null)
            {
                _exitStates.Add(CloneState(_current));
            }

            var merged = new Dictionary<string, ClassPropertyFlowState>(StringComparer.Ordinal);
            if (_exitStates.Count > 0)
            {
                merged = CloneState(_exitStates[0]);
                for (var i = 1; i < _exitStates.Count; i++)
                {
                    merged = MergeStates(merged, _exitStates[i]);
                }
            }

            ReportPendingInferredReads(merged);

            return new ClassAssignmentFlowResult(_exitStates.Count > 0, merged, _assignedKeys);
        }

        private void ReportPendingInferredReads(Dictionary<string, ClassPropertyFlowState> exitState)
        {
            foreach (var (key, displayName, span) in _pendingInferredReads)
            {
                if (!exitState.TryGetValue(key, out var state) ||
                    state.Kind is ClassPropertyFlowKind.Unassigned or ClassPropertyFlowKind.Nullable)
                {
                    continue;
                }

                var inferredType = TypeRelations.Materialize(GetRepresentativeType(state));
                if (inferredType.IsAny ||
                    inferredType is PrimitiveType { DisplayName: "unknown" } ||
                    ContainsUndefinedType(inferredType))
                {
                    continue;
                }

                _checker.Report(span, 2565, DiagnosticMessages.Format(2565, displayName));
            }
        }

        private static Dictionary<string, ClassPropertyFlowState> CloneState(
            Dictionary<string, ClassPropertyFlowState> state) =>
            new(state, StringComparer.Ordinal);

        private static ClassPropertyFlowState GetState(
            Dictionary<string, ClassPropertyFlowState> state,
            string key) => state.TryGetValue(key, out var value) ? value : ClassPropertyFlowState.Unassigned;

        private static Dictionary<string, ClassPropertyFlowState> MergeStates(
            Dictionary<string, ClassPropertyFlowState> left,
            Dictionary<string, ClassPropertyFlowState> right)
        {
            var merged = new Dictionary<string, ClassPropertyFlowState>(StringComparer.Ordinal);
            foreach (var pair in left)
            {
                var rightState = GetState(right, pair.Key);
                var combined = MergeFlowStates(pair.Value, rightState);
                if (combined.Kind != ClassPropertyFlowKind.Unassigned)
                {
                    merged[pair.Key] = combined;
                }
            }

            foreach (var pair in right)
            {
                if (left.ContainsKey(pair.Key))
                {
                    continue;
                }

                var leftState = ClassPropertyFlowState.Unassigned;
                var combined = MergeFlowStates(leftState, pair.Value);
                if (combined.Kind != ClassPropertyFlowKind.Unassigned)
                {
                    merged[pair.Key] = combined;
                }
            }

            return merged;
        }

        private static ClassPropertyFlowState MergeFlowStates(
            ClassPropertyFlowState left,
            ClassPropertyFlowState right)
        {
            if (left.Kind == ClassPropertyFlowKind.Unassigned && right.Kind == ClassPropertyFlowKind.Unassigned)
            {
                return ClassPropertyFlowState.Unassigned;
            }

            if (left.Kind is ClassPropertyFlowKind.Unassigned or ClassPropertyFlowKind.Nullable &&
                right.Kind is ClassPropertyFlowKind.Unassigned or ClassPropertyFlowKind.Nullable)
            {
                return ClassPropertyFlowState.Nullable(
                    CombineRepresentativeTypes(GetRepresentativeType(left), GetRepresentativeType(right)),
                    left.DefinitelyAssigned && right.DefinitelyAssigned);
            }

            if (left.Kind == ClassPropertyFlowKind.EmptyArray && right.Kind == ClassPropertyFlowKind.EmptyArray)
            {
                return new ClassPropertyFlowState(
                    ClassPropertyFlowKind.EmptyArray,
                    null,
                    left.DefinitelyAssigned && right.DefinitelyAssigned);
            }

            return ClassPropertyFlowState.Value(
                CombineRepresentativeTypes(GetRepresentativeType(left), GetRepresentativeType(right)),
                left.DefinitelyAssigned && right.DefinitelyAssigned);
        }

        private static TsType GetRepresentativeType(ClassPropertyFlowState state) => state.Kind switch
        {
            ClassPropertyFlowKind.Unassigned => PrimitiveType.Undefined,
            ClassPropertyFlowKind.Nullable => state.Type ?? PrimitiveType.Undefined,
            ClassPropertyFlowKind.EmptyArray => new ArrayType(PrimitiveType.Any),
            _ => state.Type ?? PrimitiveType.Any,
        };

        private static TsType CombineRepresentativeTypes(TsType left, TsType right)
        {
            var materializedLeft = TypeRelations.Materialize(left);
            var materializedRight = TypeRelations.Materialize(right);
            if (ReferenceEquals(materializedLeft, materializedRight))
            {
                return materializedLeft;
            }

            return Checker.CreateCollapsedUnion([materializedLeft, materializedRight]);
        }

        private static Dictionary<string, ClassPropertyFlowState>? MergePaths(
            Dictionary<string, ClassPropertyFlowState>? left,
            Dictionary<string, ClassPropertyFlowState>? right)
        {
            if (left is null)
            {
                return right is null ? null : CloneState(right);
            }

            if (right is null)
            {
                return CloneState(left);
            }

            return MergeStates(left, right);
        }

        private static Dictionary<string, ClassPropertyFlowState>? MergePathList(
            IReadOnlyList<Dictionary<string, ClassPropertyFlowState>> paths)
        {
            Dictionary<string, ClassPropertyFlowState>? merged = null;
            foreach (var path in paths)
            {
                merged = MergePaths(merged, path);
            }

            return merged;
        }

        private void SetCurrent(Dictionary<string, ClassPropertyFlowState>? state) => _current = state;

        private void PushLocalScope() => _localConstants.Add(new Dictionary<string, LocalConstantBinding>(StringComparer.Ordinal));

        private void PopLocalScope() => _localConstants.RemoveAt(_localConstants.Count - 1);

        private bool TryLookupLocalBinding(string name, out LocalConstantBinding binding)
        {
            for (var i = _localConstants.Count - 1; i >= 0; i--)
            {
                if (_localConstants[i].TryGetValue(name, out binding))
                {
                    return true;
                }
            }

            binding = default;
            return false;
        }

        private void AnalyzeStatements(IReadOnlyList<StatementSyntax> statements)
        {
            foreach (var statement in statements)
            {
                if (_current is null)
                {
                    break;
                }

                AnalyzeStatement(statement);
                if (_exceptionTargets.Count > 0 && _current is not null)
                {
                    _exceptionTargets.Peek().Add(CloneState(_current));
                }
            }
        }

        private static bool TryGetDirectBooleanLiteral(ExpressionSyntax expression, out bool value)
        {
            switch (expression.Kind)
            {
                case SyntaxKind.TrueLiteralExpression:
                    value = true;
                    return true;
                case SyntaxKind.FalseLiteralExpression:
                    value = false;
                    return true;
                default:
                    value = false;
                    return false;
            }
        }

        private void AnalyzeStatement(StatementSyntax statement)
        {
            if (_current is null)
            {
                return;
            }

            switch (statement)
            {
                case BlockSyntax block:
                    PushLocalScope();
                    try
                    {
                        AnalyzeStatements(block.Statements);
                    }
                    finally
                    {
                        PopLocalScope();
                    }

                    break;
                case VariableStatementSyntax variableStatement:
                    AnalyzeVariableDeclarationList(variableStatement.DeclarationList);
                    break;
                case ExpressionStatementSyntax expressionStatement:
                    AnalyzeExpression(expressionStatement.Expression);
                    break;
                case IfStatementSyntax ifStatement:
                    AnalyzeIfStatement(ifStatement);
                    break;
                case ReturnStatementSyntax returnStatement:
                    if (returnStatement.Expression is not null)
                    {
                        AnalyzeExpression(returnStatement.Expression);
                    }

                    if (_current is not null)
                    {
                        if (_iifeReturnTargets.Count > 0)
                        {
                            _iifeReturnTargets.Peek().Add(CloneState(_current));
                        }
                        else
                        {
                            _exitStates.Add(CloneState(_current));
                        }

                        SetCurrent(null);
                    }

                    break;
                case ThrowStatementSyntax throwStatement:
                    AnalyzeExpression(throwStatement.Expression);
                    if (_current is not null)
                    {
                        if (_exceptionTargets.Count > 0)
                        {
                            _exceptionTargets.Peek().Add(CloneState(_current));
                        }

                        SetCurrent(null);
                    }

                    break;
                case BreakStatementSyntax breakStatement:
                    if (breakStatement.Label is { } breakLabel)
                    {
                        for (var labelIndex = _labelBreakTargets.Count - 1; labelIndex >= 0; labelIndex--)
                        {
                            if (_labelBreakTargets[labelIndex].Label == breakLabel.Value)
                            {
                                if (_current is not null)
                                {
                                    _labelBreakTargets[labelIndex].Breaks.Add(CloneState(_current));
                                }

                                break;
                            }
                        }
                    }
                    else if (_breakTargets.Count > 0 && _current is not null)
                    {
                        _breakTargets.Peek().Add(CloneState(_current));
                    }

                    SetCurrent(null);
                    break;
                case ContinueStatementSyntax:
                    if (_continueTargets.Count > 0 && _current is not null)
                    {
                        _continueTargets.Peek().Add(CloneState(_current));
                    }

                    SetCurrent(null);
                    break;
                case WhileStatementSyntax whileStatement:
                    AnalyzeWhileStatement(whileStatement);
                    break;
                case DoStatementSyntax doStatement:
                    AnalyzeDoStatement(doStatement);
                    break;
                case ForStatementSyntax forStatement:
                    AnalyzeForStatement(forStatement);
                    break;
                case ForInStatementSyntax forInStatement:
                    AnalyzeExpression(forInStatement.Expression);
                    AnalyzeForInOfStatement(
                        forInStatement.InitializerDeclaration,
                        forInStatement.InitializerExpression,
                        forInStatement.Statement,
                        ClassPropertyFlowState.Value(PrimitiveType.String));
                    break;
                case ForOfStatementSyntax forOfStatement:
                    AnalyzeExpression(forOfStatement.Expression);
                    var iteratedType = GetRepresentativeType(
                        ClassifyAssignedExpression(forOfStatement.Expression));
                    if (Checker.TryGetIterableElementType(iteratedType, out var iteratedElementType))
                    {
                        iteratedElementType = Checker.WidenType(iteratedElementType);
                    }
                    else
                    {
                        iteratedElementType = PrimitiveType.Any;
                    }

                    AnalyzeForInOfStatement(
                        forOfStatement.InitializerDeclaration,
                        forOfStatement.InitializerExpression,
                        forOfStatement.Statement,
                        ClassPropertyFlowState.Value(iteratedElementType));
                    break;
                case SwitchStatementSyntax switchStatement:
                    AnalyzeSwitchStatement(switchStatement);
                    break;
                case TryStatementSyntax tryStatement:
                    AnalyzeTryStatement(tryStatement);
                    break;
                case LabeledStatementSyntax labeledStatement:
                    var labeledBreaks = new List<Dictionary<string, ClassPropertyFlowState>>();
                    _labelBreakTargets.Add((labeledStatement.Label.Value, labeledBreaks));
                    try
                    {
                        AnalyzeStatement(labeledStatement.Statement);
                    }
                    finally
                    {
                        _labelBreakTargets.RemoveAt(_labelBreakTargets.Count - 1);
                    }

                    SetCurrent(MergePaths(_current, MergePathList(labeledBreaks)));
                    break;
                case WithStatementSyntax withStatement:
                    AnalyzeExpression(withStatement.Expression);
                    AnalyzeStatement(withStatement.Statement);
                    break;
            }
        }

        private void AnalyzeVariableDeclarationList(VariableDeclarationListSyntax list)
        {
            if (_current is null)
            {
                return;
            }

            var isConst = list.DeclarationKind == SyntaxKind.ConstKeyword;
            foreach (var declaration in list.Declarations)
            {
                if (declaration.Initializer is not null)
                {
                    AnalyzeExpression(declaration.Initializer);
                }

                if (declaration.Name is IdentifierNameSyntax identifier)
                {
                    _localConstants[^1][identifier.Value] = new LocalConstantBinding(
                        isConst,
                        declaration.Type,
                        declaration.Initializer,
                        declaration);
                }
            }
        }

        private void AnalyzeIfStatement(IfStatementSyntax ifStatement)
        {
            AnalyzeExpression(ifStatement.Condition);
            if (_current is null)
            {
                return;
            }

            if (TryGetDirectBooleanLiteral(ifStatement.Condition, out var constant))
            {
                if (constant)
                {
                    AnalyzeStatement(ifStatement.ThenStatement);
                }
                else if (ifStatement.ElseStatement is not null)
                {
                    AnalyzeStatement(ifStatement.ElseStatement);
                }

                return;
            }

            var entry = CloneState(_current);
            SetCurrent(CloneState(entry));
            AnalyzeStatement(ifStatement.ThenStatement);
            var thenState = _current;
            SetCurrent(CloneState(entry));
            if (ifStatement.ElseStatement is not null)
            {
                AnalyzeStatement(ifStatement.ElseStatement);
            }

            var elseState = _current;
            SetCurrent(MergePaths(thenState, elseState));
        }

        private void AnalyzeWhileStatement(WhileStatementSyntax whileStatement)
        {
            AnalyzeExpression(whileStatement.Condition);
            if (_current is null)
            {
                return;
            }

            if (TryGetDirectBooleanLiteral(whileStatement.Condition, out var constant))
            {
                if (!constant)
                {
                    return;
                }

                var infiniteEntry = CloneState(_current);
                var infiniteBreaks = new List<Dictionary<string, ClassPropertyFlowState>>();
                var infiniteContinues = new List<Dictionary<string, ClassPropertyFlowState>>();
                _breakTargets.Push(infiniteBreaks);
                _continueTargets.Push(infiniteContinues);
                try
                {
                    SetCurrent(CloneState(infiniteEntry));
                    AnalyzeStatement(whileStatement.Statement);
                }
                finally
                {
                    _breakTargets.Pop();
                    _continueTargets.Pop();
                }

                SetCurrent(MergePathList(infiniteBreaks));
                return;
            }

            var entry = CloneState(_current);
            var breaks = new List<Dictionary<string, ClassPropertyFlowState>>();
            var continues = new List<Dictionary<string, ClassPropertyFlowState>>();
            _breakTargets.Push(breaks);
            _continueTargets.Push(continues);
            Dictionary<string, ClassPropertyFlowState>? bodyEnd;
            try
            {
                SetCurrent(CloneState(entry));
                AnalyzeStatement(whileStatement.Statement);
                bodyEnd = _current;
            }
            finally
            {
                _breakTargets.Pop();
                _continueTargets.Pop();
            }

            var after = MergePaths(entry, bodyEnd);
            after = MergePaths(after, MergePathList(breaks));
            after = MergePaths(after, MergePathList(continues));
            SetCurrent(after);
        }

        private void AnalyzeDoStatement(DoStatementSyntax doStatement)
        {
            var entry = CloneState(_current!);
            var breaks = new List<Dictionary<string, ClassPropertyFlowState>>();
            var continues = new List<Dictionary<string, ClassPropertyFlowState>>();
            _breakTargets.Push(breaks);
            _continueTargets.Push(continues);
            Dictionary<string, ClassPropertyFlowState>? bodyEnd;
            try
            {
                SetCurrent(CloneState(entry));
                AnalyzeStatement(doStatement.Statement);
                bodyEnd = _current;
            }
            finally
            {
                _breakTargets.Pop();
                _continueTargets.Pop();
            }

            bodyEnd = MergePaths(bodyEnd, MergePathList(continues));
            Dictionary<string, ClassPropertyFlowState>? after;
            if (bodyEnd is null)
            {
                after = MergePathList(breaks);
            }
            else
            {
                SetCurrent(CloneState(bodyEnd));
                AnalyzeExpression(doStatement.Condition);
                var afterCondition = _current;
                after = TryGetDirectBooleanLiteral(doStatement.Condition, out var constant) && constant
                    ? MergePathList(breaks)
                    : MergePaths(afterCondition, MergePathList(breaks));
            }

            SetCurrent(after);
        }

        private void AnalyzeForStatement(ForStatementSyntax forStatement)
        {
            PushLocalScope();
            try
            {
                if (forStatement.InitializerDeclaration is not null)
                {
                    AnalyzeVariableDeclarationList(forStatement.InitializerDeclaration);
                }

                if (forStatement.InitializerExpression is not null)
                {
                    AnalyzeExpression(forStatement.InitializerExpression);
                }

                if (_current is null)
                {
                    return;
                }

                if (forStatement.Condition is not null)
                {
                    AnalyzeExpression(forStatement.Condition);
                    if (_current is null)
                    {
                        return;
                    }

                    if (TryGetDirectBooleanLiteral(forStatement.Condition, out var constant) && !constant)
                    {
                        return;
                    }
                }

                var entry = CloneState(_current);
                var breaks = new List<Dictionary<string, ClassPropertyFlowState>>();
                var continues = new List<Dictionary<string, ClassPropertyFlowState>>();
                _breakTargets.Push(breaks);
                _continueTargets.Push(continues);
                Dictionary<string, ClassPropertyFlowState>? bodyEnd;
                try
                {
                    SetCurrent(CloneState(entry));
                    AnalyzeStatement(forStatement.Statement);
                    bodyEnd = _current;
                }
                finally
                {
                    _breakTargets.Pop();
                    _continueTargets.Pop();
                }

                bodyEnd = MergePaths(bodyEnd, MergePathList(continues));
                if (bodyEnd is not null && forStatement.Incrementor is not null)
                {
                    SetCurrent(CloneState(bodyEnd));
                    AnalyzeExpression(forStatement.Incrementor);
                    bodyEnd = _current;
                }

                var isConstantTrue = forStatement.Condition is null ||
                    TryGetDirectBooleanLiteral(forStatement.Condition, out var conditionConstant) && conditionConstant;
                var after = isConstantTrue
                    ? MergePathList(breaks)
                    : MergePaths(MergePaths(entry, bodyEnd), MergePathList(breaks));
                SetCurrent(after);
            }
            finally
            {
                PopLocalScope();
            }
        }

        private void AnalyzeForInOfStatement(
            VariableDeclarationListSyntax? initializerDeclaration,
            ExpressionSyntax? initializerExpression,
            StatementSyntax statement,
            ClassPropertyFlowState assignedState)
        {
            if (_current is null)
            {
                return;
            }

            PushLocalScope();
            try
            {
                if (initializerDeclaration is not null)
                {
                    AnalyzeVariableDeclarationList(initializerDeclaration);
                }

                var entry = CloneState(_current);
                if (initializerExpression is not null)
                {
                    AnalyzeDestructuringAssignmentTarget(initializerExpression, assignedState);
                }

                if (_current is null)
                {
                    return;
                }

                var loopEntry = CloneState(_current);
                var breaks = new List<Dictionary<string, ClassPropertyFlowState>>();
                var continues = new List<Dictionary<string, ClassPropertyFlowState>>();
                _breakTargets.Push(breaks);
                _continueTargets.Push(continues);
                Dictionary<string, ClassPropertyFlowState>? bodyEnd;
                try
                {
                    SetCurrent(CloneState(loopEntry));
                    AnalyzeStatement(statement);
                    bodyEnd = _current;
                }
                finally
                {
                    _breakTargets.Pop();
                    _continueTargets.Pop();
                }

                bodyEnd = MergePaths(bodyEnd, MergePathList(continues));
                var after = MergePaths(MergePaths(entry, bodyEnd), MergePathList(breaks));
                SetCurrent(after);
            }
            finally
            {
                PopLocalScope();
            }
        }

        private void AnalyzeSwitchStatement(SwitchStatementSyntax switchStatement)
        {
            AnalyzeExpression(switchStatement.Expression);
            if (_current is null)
            {
                return;
            }

            var entry = CloneState(_current);
            var breaks = new List<Dictionary<string, ClassPropertyFlowState>>();
            _breakTargets.Push(breaks);
            PushLocalScope();
            try
            {
                Dictionary<string, ClassPropertyFlowState>? fallthrough = null;
                var hasDefault = false;
                foreach (var clause in switchStatement.Clauses)
                {
                    // Every case/default clause has both a direct-dispatch antecedent from the
                    // switch expression and a fallthrough antecedent from the previous clause.
                    SetCurrent(CloneState(MergePaths(entry, fallthrough) ?? entry));
                    if (clause is CaseClauseSyntax caseClause)
                    {
                        AnalyzeExpression(caseClause.Expression);
                    }
                    else
                    {
                        hasDefault = true;
                    }

                    foreach (var statement in clause.Statements)
                    {
                        if (_current is null)
                        {
                            break;
                        }

                        AnalyzeStatement(statement);
                    }

                    fallthrough = _current;
                }

                var after = MergePathList(breaks);
                after = MergePaths(after, fallthrough);
                if (!hasDefault)
                {
                    after = MergePaths(after, entry);
                }

                SetCurrent(after);
            }
            finally
            {
                PopLocalScope();
                _breakTargets.Pop();
            }
        }

        private void AnalyzeTryStatement(TryStatementSyntax tryStatement)
        {
            var entry = CloneState(_current!);
            var exitStateStart = _exitStates.Count;
            var exceptions = new List<Dictionary<string, ClassPropertyFlowState>> { CloneState(entry) };
            _exceptionTargets.Push(exceptions);
            try
            {
                SetCurrent(CloneState(entry));
                AnalyzeStatement(tryStatement.TryBlock);
            }
            finally
            {
                _exceptionTargets.Pop();
            }

            var normalTry = _current;
            Dictionary<string, ClassPropertyFlowState>? normalCatch = null;
            if (tryStatement.CatchClause is not null)
            {
                var catchStart = MergePathList(exceptions);
                catchStart = MergePaths(catchStart, normalTry);
                SetCurrent(catchStart);
                PushLocalScope();
                try
                {
                    if (tryStatement.CatchClause.VariableDeclaration is
                        { Name: IdentifierNameSyntax catchName } catchDeclaration)
                    {
                        _localConstants[^1][catchName.Value] = new LocalConstantBinding(
                            IsConst: false,
                            catchDeclaration.Type,
                            catchDeclaration.Initializer,
                            catchDeclaration);
                    }

                    AnalyzeStatement(tryStatement.CatchClause.Block);
                    normalCatch = _current;
                }
                finally
                {
                    PopLocalScope();
                }
            }

            var afterTry = MergePaths(normalTry, normalCatch);
            if (tryStatement.FinallyBlock is null)
            {
                SetCurrent(afterTry);
                return;
            }

            // Returns recorded while analyzing try/catch still execute the finally block.
            // Remove those premature exit states and replay finally over their merged state
            // before recording the completed exits.
            List<Dictionary<string, ClassPropertyFlowState>>? abruptExitStates = null;
            if (_exitStates.Count > exitStateStart)
            {
                abruptExitStates = _exitStates.GetRange(
                    exitStateStart,
                    _exitStates.Count - exitStateStart);
                _exitStates.RemoveRange(exitStateStart, _exitStates.Count - exitStateStart);
            }

            var hadNormalPath = afterTry is not null;
            var finallyStart = MergePaths(afterTry, MergePathList(exceptions)) ??
                               afterTry ??
                               CloneState(entry);
            SetCurrent(CloneState(finallyStart));
            AnalyzeStatement(tryStatement.FinallyBlock);
            var afterFinally = _current;

            if (abruptExitStates is not null &&
                MergePathList(abruptExitStates) is { } abruptStart)
            {
                SetCurrent(CloneState(abruptStart));
                AnalyzeStatement(tryStatement.FinallyBlock);
                if (_current is not null)
                {
                    _exitStates.Add(CloneState(_current));
                }
            }

            SetCurrent(hadNormalPath ? afterFinally : null);
        }

        private void AnalyzeExpression(ExpressionSyntax expression)
        {
            if (_current is null)
            {
                return;
            }

            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    AnalyzeExpression(parenthesized.Expression);
                    break;
                case AssignmentExpressionSyntax assignment:
                    AnalyzeAssignment(assignment);
                    break;
                case ConditionalExpressionSyntax conditional:
                    AnalyzeConditionalExpression(conditional);
                    break;
                case BinaryExpressionSyntax binary:
                    AnalyzeBinaryExpression(binary);
                    break;
                case PrefixUnaryExpressionSyntax prefix:
                    AnalyzePrefixUnaryExpression(prefix);
                    break;
                case PostfixUnaryExpressionSyntax postfix:
                    AnalyzePostfixUnaryExpression(postfix);
                    break;
                case CallExpressionSyntax call:
                    var directIifeBody = TryGetDirectSynchronousIifeBody(call);
                    if (directIifeBody is null)
                    {
                        AnalyzeExpression(call.Expression);
                    }

                    foreach (var argument in call.Arguments)
                    {
                        AnalyzeExpression(argument);
                    }

                    if (directIifeBody is not null && _current is not null)
                    {
                        var iifeEntryState = _current;
                        var iifeReturnStates = new List<Dictionary<string, ClassPropertyFlowState>>();
                        _iifeReturnTargets.Push(iifeReturnStates);
                        PushLocalScope();
                        try
                        {
                            if (directIifeBody is BlockSyntax block)
                            {
                                AnalyzeStatements(block.Statements);
                            }
                            else if (directIifeBody is ExpressionSyntax bodyExpression)
                            {
                                AnalyzeExpression(bodyExpression);
                            }
                        }
                        finally
                        {
                            PopLocalScope();
                            _iifeReturnTargets.Pop();
                        }

                        if (iifeEntryState is not null)
                        {
                            if (_current is not null)
                            {
                                iifeReturnStates.Add(CloneState(_current));
                            }

                            if (iifeReturnStates.Count == 0)
                            {
                                SetCurrent(null);
                            }
                            else
                            {
                                var mergedIifeState = iifeReturnStates[0];
                                for (var stateIndex = 1; stateIndex < iifeReturnStates.Count; stateIndex++)
                                {
                                    mergedIifeState = MergeStates(
                                        mergedIifeState,
                                        iifeReturnStates[stateIndex]);
                                }

                                SetCurrent(mergedIifeState);
                            }
                        }
                    }

                    break;
                case NewExpressionSyntax creation:
                    AnalyzeExpression(creation.Expression);
                    foreach (var argument in creation.Arguments)
                    {
                        AnalyzeExpression(argument);
                    }

                    break;
                case ArrayLiteralExpressionSyntax array:
                    foreach (var element in array.Elements)
                    {
                        AnalyzeExpression(element);
                    }

                    break;
                case ObjectLiteralExpressionSyntax objectLiteral:
                    foreach (var property in objectLiteral.Properties)
                    {
                        switch (property)
                        {
                            case PropertyAssignmentSyntax propertyAssignment:
                                if (propertyAssignment.Name is ComputedPropertyNameSyntax computed)
                                {
                                    AnalyzeExpression(computed.Expression);
                                }

                                AnalyzeExpression(propertyAssignment.Initializer);
                                break;
                            case ShorthandPropertyAssignmentSyntax { Initializer: { } shorthandInitializer }:
                                AnalyzeExpression(shorthandInitializer);
                                break;
                            case SpreadAssignmentSyntax spreadAssignment:
                                AnalyzeExpression(spreadAssignment.Expression);
                                break;
                            case MethodDeclarationSyntax { Name: ComputedPropertyNameSyntax computedName }:
                                AnalyzeExpression(computedName.Expression);
                                break;
                        }
                    }

                    break;
                case SpreadElementSyntax spread:
                    AnalyzeExpression(spread.Expression);
                    break;
                case TemplateExpressionSyntax template:
                    foreach (var span in template.Spans)
                    {
                        AnalyzeExpression(span.Expression);
                    }

                    break;
                case TaggedTemplateExpressionSyntax taggedTemplate:
                    AnalyzeExpression(taggedTemplate.Tag);
                    AnalyzeExpression(taggedTemplate.Template);
                    break;
                case AsExpressionSyntax assertion:
                    AnalyzeExpression(assertion.Expression);
                    break;
                case TypeAssertionExpressionSyntax typeAssertion:
                    AnalyzeExpression(typeAssertion.Expression);
                    break;
                case NonNullExpressionSyntax nonNull:
                    AnalyzeExpression(nonNull.Expression);
                    break;
                case InstantiationExpressionSyntax instantiation:
                    AnalyzeExpression(instantiation.Expression);
                    break;
                case YieldExpressionSyntax { Expression: { } yielded }:
                    AnalyzeExpression(yielded);
                    break;
                case PropertyAccessExpressionSyntax access:
                    ReportUnassignedThisPropertyRead(access);
                    AnalyzeExpression(access.Expression);
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    ReportUnassignedThisPropertyRead(elementAccess);
                    AnalyzeExpression(elementAccess.Expression);
                    AnalyzeExpression(elementAccess.ArgumentExpression);
                    break;
                case JsxExpressionSyntax { Expression: { } jsxExpression }:
                    AnalyzeExpression(jsxExpression);
                    break;
            }
        }

        private void AnalyzeAssignment(AssignmentExpressionSyntax assignment)
        {
            switch (assignment.Left)
            {
                case PropertyAccessExpressionSyntax access:
                    AnalyzeExpression(access.Expression);
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    AnalyzeExpression(elementAccess.Expression);
                    AnalyzeExpression(elementAccess.ArgumentExpression);
                    break;
                case ParenthesizedExpressionSyntax:
                    AnalyzeExpression(assignment.Left);
                    break;
            }

            if (_current is null)
            {
                return;
            }

            if (IsReadModifyWriteOperator(assignment.OperatorToken))
            {
                ReportUnassignedThisPropertyRead(assignment.Left);
            }

            AnalyzeExpression(assignment.Right);
            if (_current is null)
            {
                return;
            }

            if (UnwrapParentheses(assignment.Left) is ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax)
            {
                AnalyzeDestructuringAssignmentTarget(
                    assignment.Left,
                    ClassifyAssignedExpression(assignment.Right));
                return;
            }

            if (!_checker.TryGetThisAssignmentPropertyKey(
                    assignment.Left,
                    _localConstants,
                    _typeEnvironment,
                    _namespacePath,
                    out var key))
            {
                return;
            }

            _assignedKeys.Add(key);
            var assigned = ClassifyAssignedExpression(assignment.Right);
            switch (assignment.OperatorToken)
            {
                case SyntaxKind.EqualsToken:
                    _current[key] = assigned;
                    break;
                case SyntaxKind.QuestionQuestionEqualsToken:
                case SyntaxKind.BarBarEqualsToken:
                    _current[key] = assigned;
                    break;
                case SyntaxKind.AmpersandAmpersandEqualsToken:
                    var prior = GetState(_current, key);
                    var merged = MergeFlowStates(prior, assigned);
                    if (merged.Kind == ClassPropertyFlowKind.Unassigned)
                    {
                        _current.Remove(key);
                    }
                    else
                    {
                        _current[key] = merged;
                    }

                    break;
                default:
                    // Compound assignment keeps the antecedent base type; an uninitialized
                    // auto-typed property therefore stays auto/nullable.
                    break;
            }
        }

        private void AnalyzeDestructuringAssignmentTarget(
            ExpressionSyntax rawTarget,
            ClassPropertyFlowState assignedState)
        {
            if (_current is null)
            {
                return;
            }

            var target = UnwrapParentheses(rawTarget);
            if (target is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignmentDefault)
            {
                AnalyzeExpression(assignmentDefault.Right);
                if (_current is null)
                {
                    return;
                }

                assignedState = MergeFlowStates(
                    assignedState,
                    ClassifyAssignedExpression(assignmentDefault.Right));
                target = UnwrapParentheses(assignmentDefault.Left);
            }
            else if (target is BinaryExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } binaryDefault)
            {
                AnalyzeExpression(binaryDefault.Right);
                if (_current is null)
                {
                    return;
                }

                assignedState = MergeFlowStates(
                    assignedState,
                    ClassifyAssignedExpression(binaryDefault.Right));
                target = UnwrapParentheses(binaryDefault.Left);
            }

            switch (target)
            {
                case ObjectLiteralExpressionSyntax objectPattern:
                    foreach (var property in objectPattern.Properties)
                    {
                        switch (property)
                        {
                            case PropertyAssignmentSyntax assignment:
                                AnalyzeDestructuringAssignmentTarget(assignment.Initializer, assignedState);
                                break;
                            case SpreadAssignmentSyntax spread:
                                AnalyzeDestructuringAssignmentTarget(spread.Expression, assignedState);
                                break;
                        }
                    }

                    break;
                case ArrayLiteralExpressionSyntax arrayPattern:
                    foreach (var element in arrayPattern.Elements)
                    {
                        if (element is OmittedExpressionSyntax)
                        {
                            continue;
                        }

                        var elementTarget = element is SpreadElementSyntax spreadElement
                            ? spreadElement.Expression
                            : element;
                        AnalyzeDestructuringAssignmentTarget(elementTarget, assignedState);
                    }

                    break;
                case PropertyAccessExpressionSyntax access:
                    if (_checker.TryGetThisAssignmentPropertyKey(
                            access,
                            _localConstants,
                            _typeEnvironment,
                            _namespacePath,
                            out var accessKey))
                    {
                        _assignedKeys.Add(accessKey);
                        _current[accessKey] = assignedState;
                    }
                    else
                    {
                        AnalyzeExpression(access.Expression);
                    }

                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    if (_checker.TryGetThisAssignmentPropertyKey(
                            elementAccess,
                            _localConstants,
                            _typeEnvironment,
                            _namespacePath,
                            out var elementKey))
                    {
                        _assignedKeys.Add(elementKey);
                        _current[elementKey] = assignedState;
                    }
                    else
                    {
                        AnalyzeExpression(elementAccess.Expression);
                        AnalyzeExpression(elementAccess.ArgumentExpression);
                    }

                    break;
            }
        }

        private void AnalyzeConditionalExpression(ConditionalExpressionSyntax conditional)
        {
            AnalyzeExpression(conditional.Condition);
            if (_current is null)
            {
                return;
            }

            if (TryGetDirectBooleanLiteral(conditional.Condition, out var constant))
            {
                AnalyzeExpression(constant ? conditional.WhenTrue : conditional.WhenFalse);
                return;
            }

            var entry = CloneState(_current);
            SetCurrent(CloneState(entry));
            AnalyzeExpression(conditional.WhenTrue);
            var whenTrue = _current;
            SetCurrent(CloneState(entry));
            AnalyzeExpression(conditional.WhenFalse);
            var whenFalse = _current;
            SetCurrent(MergePaths(whenTrue, whenFalse));
        }

        private static SyntaxNode? TryGetDirectSynchronousIifeBody(CallExpressionSyntax call)
        {
            ExpressionSyntax callee = call.Expression;
            while (callee is ParenthesizedExpressionSyntax parenthesized)
            {
                callee = parenthesized.Expression;
            }

            return callee switch
            {
                ArrowFunctionSyntax arrow when (arrow.Modifiers & SyntaxModifiers.Async) == 0 => arrow.Body,
                FunctionExpressionSyntax
                {
                    Declaration: { Body: { } body } declaration,
                } when !declaration.IsGenerator && (declaration.Modifiers & SyntaxModifiers.Async) == 0 => body,
                _ => null,
            };
        }

        private void AnalyzeBinaryExpression(BinaryExpressionSyntax binary)
        {
            switch (binary.OperatorToken)
            {
                case SyntaxKind.AmpersandAmpersandToken:
                case SyntaxKind.BarBarToken:
                case SyntaxKind.QuestionQuestionToken:
                    AnalyzeExpression(binary.Left);
                    if (_current is null)
                    {
                        return;
                    }

                    if (binary.OperatorToken is SyntaxKind.AmpersandAmpersandToken or SyntaxKind.BarBarToken &&
                        TryGetDirectBooleanLiteral(binary.Left, out var leftBoolean))
                    {
                        var analyzeRight = binary.OperatorToken == SyntaxKind.AmpersandAmpersandToken
                            ? leftBoolean
                            : !leftBoolean;
                        if (analyzeRight)
                        {
                            AnalyzeExpression(binary.Right);
                        }

                        return;
                    }

                    var entry = CloneState(_current);
                    AnalyzeExpression(binary.Right);
                    var afterRight = _current;
                    SetCurrent(MergePaths(entry, afterRight));
                    break;
                default:
                    AnalyzeExpression(binary.Left);
                    AnalyzeExpression(binary.Right);
                    break;
            }
        }

        private void AnalyzePrefixUnaryExpression(PrefixUnaryExpressionSyntax prefix)
        {
            if (prefix.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
            {
                ReportUnassignedThisPropertyRead(prefix.Operand);
                RecordMutationTarget(prefix.Operand);
                AnalyzeExpressionOperand(prefix.Operand);
                return;
            }

            AnalyzeExpression(prefix.Operand);
        }

        private void AnalyzePostfixUnaryExpression(PostfixUnaryExpressionSyntax postfix)
        {
            if (postfix.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
            {
                ReportUnassignedThisPropertyRead(postfix.Operand);
                RecordMutationTarget(postfix.Operand);
                AnalyzeExpressionOperand(postfix.Operand);
                return;
            }

            AnalyzeExpression(postfix.Operand);
        }

        private void RecordMutationTarget(ExpressionSyntax operand)
        {
            if (_current is null)
            {
                return;
            }

            if (_checker.TryGetThisAssignmentPropertyKey(
                    operand,
                    _localConstants,
                    _typeEnvironment,
                    _namespacePath,
                    out var key))
            {
                _assignedKeys.Add(key);
            }
        }

        private static bool IsReadModifyWriteOperator(SyntaxKind operatorToken) =>
            operatorToken is not (
                SyntaxKind.EqualsToken or
                SyntaxKind.QuestionQuestionEqualsToken or
                SyntaxKind.BarBarEqualsToken or
                SyntaxKind.AmpersandAmpersandEqualsToken);

        private void ReportUnassignedThisPropertyRead(ExpressionSyntax rawExpression)
        {
            if (_readTrackingKeys is null || _current is null)
            {
                return;
            }

            var expression = Checker.UnwrapParentheses(rawExpression);
            if (expression is not (PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax))
            {
                return;
            }

            if (!_checker.TryGetThisReadPropertyKey(
                    expression,
                    _localConstants,
                    _typeEnvironment,
                    _namespacePath,
                    out var key) ||
                !_readTrackingKeys.TryGetValue(key, out var tracking))
            {
                return;
            }

            if (_current.TryGetValue(key, out var state) &&
                state.DefinitelyAssigned &&
                state.Kind is ClassPropertyFlowKind.Value or ClassPropertyFlowKind.EmptyArray)
            {
                return;
            }

            var displayName = tracking.DisplayName;
            if (displayName.StartsWith('\0'))
            {
                displayName = "property";
            }

            var errorSpan = expression switch
            {
                PropertyAccessExpressionSyntax propertyAccess => propertyAccess.Name.Span,
                ElementAccessExpressionSyntax elementAccess => elementAccess.ArgumentExpression.Span,
                _ => expression.Span,
            };

            if (tracking.IsInferred)
            {
                _pendingInferredReads.Add((key, displayName, errorSpan));
                return;
            }

            _checker.Report(errorSpan, 2565, DiagnosticMessages.Format(2565, displayName));
        }

        private void AnalyzeExpressionOperand(ExpressionSyntax operand)
        {
            switch (operand)
            {
                case PropertyAccessExpressionSyntax access:
                    AnalyzeExpression(access.Expression);
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    AnalyzeExpression(elementAccess.Expression);
                    AnalyzeExpression(elementAccess.ArgumentExpression);
                    break;
                case ParenthesizedExpressionSyntax parenthesized:
                    AnalyzeExpressionOperand(parenthesized.Expression);
                    break;
                default:
                    AnalyzeExpression(operand);
                    break;
            }
        }

        private ClassPropertyFlowState ClassifyAssignedExpression(ExpressionSyntax expression)
        {
            var unwrapped = Checker.UnwrapParentheses(expression);
            if (unwrapped is ArrayLiteralExpressionSyntax { Elements.Count: 0 })
            {
                return ClassPropertyFlowState.EmptyArray;
            }

            var inferredType = TypeRelations.Materialize(InferExpressionType(expression));
            if (IsNullableOnlyType(inferredType))
            {
                return ClassPropertyFlowState.Nullable(inferredType, definitelyAssigned: true);
            }

            return ClassPropertyFlowState.Value(Checker.WidenType(inferredType));
        }

        private static bool IsNullableOnlyType(TsType rawType)
        {
            var type = TypeRelations.Materialize(rawType);
            return type switch
            {
                PrimitiveType { DisplayName: "null" or "undefined" } => true,
                UnionType union => union.Types.Count > 0 && union.Types.All(static member => IsNullableOnlyType(member)),
                _ => false,
            };
        }

        private TsType InferExpressionType(ExpressionSyntax expression)
        {
            while (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
            }

            switch (expression)
            {
                case LiteralExpressionSyntax literal:
                    return Checker.ResolveLiteral(literal);
                case TemplateExpressionSyntax:
                    return PrimitiveType.String;
                case IdentifierExpressionSyntax identifier:
                    if (TryLookupLocalBinding(identifier.Value, out var binding))
                    {
                        return InferLocalBindingType(binding);
                    }

                    if (identifier.Value == "undefined")
                    {
                        return PrimitiveType.Undefined;
                    }

                    return _checker._resolver.InferSimpleExpressionReturnType(identifier, _typeEnvironment);
                case ConditionalExpressionSyntax conditional:
                    return CombineRepresentativeTypes(
                        InferExpressionType(conditional.WhenTrue),
                        InferExpressionType(conditional.WhenFalse));
                case BinaryExpressionSyntax binary:
                    return InferBinaryExpressionType(binary);
                case PrefixUnaryExpressionSyntax prefix:
                    return prefix.OperatorToken switch
                    {
                        SyntaxKind.VoidKeyword => PrimitiveType.Undefined,
                        SyntaxKind.ExclamationToken => PrimitiveType.Boolean,
                        SyntaxKind.TypeOfKeyword => TypeResolver.TypeOfType,
                        SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.TildeToken => PrimitiveType.Number,
                        _ => _checker._resolver.InferSimpleExpressionReturnType(prefix, _typeEnvironment),
                    };
                case AsExpressionSyntax assertion:
                    if (assertion.Type.Text.Trim() == "const")
                    {
                        return InferExpressionType(assertion.Expression);
                    }

                    if (TryInferSimpleTypeSyntax(assertion.Type, out var assertedType))
                    {
                        return assertedType;
                    }

                    return assertion.Kind == SyntaxKind.SatisfiesExpression
                        ? InferExpressionType(assertion.Expression)
                        : PrimitiveType.Any;
                case TypeAssertionExpressionSyntax typeAssertion:
                    return TryInferSimpleTypeSyntax(typeAssertion.Type, out var typeAssertedType)
                        ? typeAssertedType
                        : _checker._resolver.InferSimpleExpressionReturnType(typeAssertion, _typeEnvironment);
                case NonNullExpressionSyntax nonNull:
                    var nonNullType = TypeRelations.Materialize(InferExpressionType(nonNull.Expression));
                    return IsNullableOnlyType(nonNullType) ? PrimitiveType.Any : nonNullType;
                case ArrayLiteralExpressionSyntax array:
                    if (array.Elements.Count == 0)
                    {
                        return new ArrayType(PrimitiveType.Never);
                    }

                    var elementTypes = new List<TsType>(array.Elements.Count);
                    foreach (var element in array.Elements)
                    {
                        if (element is OmittedExpressionSyntax)
                        {
                            continue;
                        }

                        if (element is SpreadElementSyntax spread)
                        {
                            var spreadType = TypeRelations.Materialize(InferExpressionType(spread.Expression));
                            elementTypes.Add(spreadType is ArrayType spreadArray ? spreadArray.ElementType : PrimitiveType.Any);
                        }
                        else
                        {
                            elementTypes.Add(InferExpressionType(element));
                        }
                    }

                    var elementType = elementTypes.Count == 0
                        ? PrimitiveType.Never
                        : elementTypes.Count == 1
                            ? elementTypes[0]
                            : Checker.CreateCollapsedUnion(elementTypes);
                    return new ArrayType(Checker.WidenType(elementType));
                default:
                    return _checker._resolver.InferSimpleExpressionReturnType(expression, _typeEnvironment);
            }
        }

        private TsType InferBinaryExpressionType(BinaryExpressionSyntax binary)
        {
            switch (binary.OperatorToken)
            {
                case SyntaxKind.BarBarToken:
                case SyntaxKind.QuestionQuestionToken:
                    return CombineRepresentativeTypes(
                        InferExpressionType(binary.Left),
                        InferExpressionType(binary.Right));
                case SyntaxKind.AmpersandAmpersandToken:
                    return InferExpressionType(binary.Right);
                default:
                    var left = TypeRelations.Materialize(InferExpressionType(binary.Left));
                    var right = TypeRelations.Materialize(InferExpressionType(binary.Right));
                    if (binary.OperatorToken == SyntaxKind.PlusToken &&
                        (IsStringLikeType(left) || IsStringLikeType(right)))
                    {
                        return PrimitiveType.String;
                    }

                    return binary.OperatorToken switch
                    {
                        SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.AsteriskToken or SyntaxKind.SlashToken or
                        SyntaxKind.PercentToken or SyntaxKind.AsteriskAsteriskToken or SyntaxKind.AmpersandToken or
                        SyntaxKind.BarToken or SyntaxKind.CaretToken or SyntaxKind.LessThanLessThanToken or
                        SyntaxKind.GreaterThanGreaterThanToken or SyntaxKind.GreaterThanGreaterThanGreaterThanToken => PrimitiveType.Number,
                        SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken or SyntaxKind.EqualsEqualsEqualsToken or
                        SyntaxKind.ExclamationEqualsEqualsToken or SyntaxKind.LessThanToken or SyntaxKind.LessThanEqualsToken or
                        SyntaxKind.GreaterThanToken or SyntaxKind.GreaterThanEqualsToken or SyntaxKind.InKeyword or
                        SyntaxKind.InstanceOfKeyword => PrimitiveType.Boolean,
                        _ => _checker._resolver.InferSimpleExpressionReturnType(binary, _typeEnvironment),
                    };
            }
        }

        private static bool IsStringLikeType(TsType type) =>
            type is PrimitiveType { DisplayName: "string" } or LiteralType { BaseType.DisplayName: "string" };

        private TsType InferLocalBindingType(LocalConstantBinding binding)
        {
            if (!_activeLocalBindings.Add(binding.Declaration))
            {
                return PrimitiveType.Any;
            }

            try
            {
                if (binding.Type is not null && TryInferSimpleTypeSyntax(binding.Type, out var declaredType))
                {
                    return declaredType;
                }

                if (binding.Initializer is not null)
                {
                    return InferExpressionType(binding.Initializer);
                }

                return PrimitiveType.Any;
            }
            finally
            {
                _activeLocalBindings.Remove(binding.Declaration);
            }
        }

        private static bool TryInferSimpleTypeSyntax(TypeSyntax type, out TsType result)
        {
            while (type is ParenthesizedTypeSyntax parenthesized)
            {
                type = parenthesized.Type;
            }

            switch (type)
            {
                case KeywordTypeSyntax keyword:
                    result = keyword.Kind switch
                    {
                        SyntaxKind.AnyType => PrimitiveType.Any,
                        SyntaxKind.UnknownType => PrimitiveType.Unknown,
                        SyntaxKind.NumberType => PrimitiveType.Number,
                        SyntaxKind.StringType => PrimitiveType.String,
                        SyntaxKind.BooleanType => PrimitiveType.Boolean,
                        SyntaxKind.VoidType => PrimitiveType.Void,
                        SyntaxKind.UndefinedType => PrimitiveType.Undefined,
                        SyntaxKind.NullType => PrimitiveType.Null,
                        SyntaxKind.NeverType => PrimitiveType.Never,
                        SyntaxKind.ObjectKeywordType => PrimitiveType.Object,
                        SyntaxKind.BigIntType => PrimitiveType.BigInt,
                        SyntaxKind.SymbolType => PrimitiveType.Symbol,
                        _ => PrimitiveType.Any,
                    };
                    return true;
                case LiteralTypeSyntax { Literal: LiteralExpressionSyntax literal }:
                    result = Checker.ResolveLiteral(literal);
                    return true;
                case UnionTypeSyntax union:
                    var members = new List<TsType>(union.Types.Count);
                    foreach (var member in union.Types)
                    {
                        if (!TryInferSimpleTypeSyntax(member, out var memberType))
                        {
                            result = PrimitiveType.Any;
                            return false;
                        }

                        members.Add(memberType);
                    }

                    result = members.Count == 0 ? PrimitiveType.Never : Checker.CreateCollapsedUnion(members);
                    return true;
                default:
                    result = PrimitiveType.Any;
                    return false;
            }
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
        try
        {
            if (IsDeclarationSourceFile)
            {
                CheckTopLevelRequiredDeclareModifierGrammar(statements);
            }

            var inAmbientContext =
                _module?.IsAmbientContext == true ||
                IsDeclarationSourceFile;
            CheckStatementsGrammar(
                statements,
                EmptyTypeEnvironment,
                [],
                inAmbientContext,
                ambientState: new AmbientStatementState());
        }
        catch (InsufficientExecutionStackException)
        {
            // Deeply nested syntax is valid; stop the optional grammar pre-pass before
            // exhausting the physical stack so semantic and emit phases can still finish.
        }
    }

    private sealed class AmbientStatementState
    {
        public bool HasReportedStatementError { get; set; }
    }

    private void CheckTopLevelRequiredDeclareModifierGrammar(IReadOnlyList<StatementSyntax> statements)
    {
        for (var i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            if (statement is not (
                VariableStatementSyntax or
                FunctionDeclarationSyntax or
                ClassDeclarationSyntax or
                EnumDeclarationSyntax or
                ModuleDeclarationSyntax))
            {
                continue;
            }

            var modifiers = GetStatementModifiers(statement);
            if ((modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Export | SyntaxModifiers.Default)) != 0)
            {
                continue;
            }

            // Provenance: pinned typescript-go internal/checker/grammarchecks.go
            // checkGrammarTopLevelElementForRequiredDeclareModifier (TS1046).
            Report(statement.Span, 1046, DiagnosticMessages.Format(1046));
            return;
        }
    }

    private void CheckStatementsGrammar(
        IReadOnlyList<StatementSyntax> statements,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext = false,
        bool inAmbientModuleBlock = false,
        AmbientStatementState? ambientState = null,
        bool statementsAreDirectBlockChildren = true)
    {
        ambientState ??= new AmbientStatementState();
        for (var i = 0; i < statements.Count; i++)
        {
            CheckStatementGrammar(
                statements[i],
                environment,
                namespacePath,
                inAmbientContext,
                inAmbientModuleBlock,
                ambientState,
                statementsAreDirectBlockChildren);
        }
    }

    private void CheckStatementGrammar(
        StatementSyntax statement,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext = false,
        bool inAmbientModuleBlock = false,
        AmbientStatementState? ambientState = null,
        bool isDirectBlockChild = true)
    {
        try
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            CheckStatementGrammarCore(
                statement,
                environment,
                namespacePath,
                inAmbientContext,
                inAmbientModuleBlock,
                ambientState,
                isDirectBlockChild);
        }
        catch (InsufficientExecutionStackException)
        {
            // Deeply nested syntax is valid; stop this branch of the optional grammar pre-pass
            // without discarding diagnostics from sibling statements.
        }
    }

    private void CheckStatementGrammarCore(
        StatementSyntax statement,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext,
        bool inAmbientModuleBlock,
        AmbientStatementState? ambientState,
        bool isDirectBlockChild)
    {
        var combinedDeclareAsyncReported =
            ReportCombinedDeclareAsyncModifierError(statement, inAmbientContext, inAmbientModuleBlock);
        // Provenance: pinned typescript-go internal/checker/grammarchecks.go
        // checkGrammarStatementInAmbientContext reports TS1036 once per containing block.
        if (inAmbientContext &&
            isDirectBlockChild &&
            !IsAmbientDeclarationStatement(statement) &&
            ambientState is { HasReportedStatementError: false })
        {
            Report(statement.Span, 1036, DiagnosticMessages.Format(1036));
            ambientState.HasReportedStatementError = true;
        }

        if (inAmbientModuleBlock &&
            !combinedDeclareAsyncReported &&
            (GetStatementModifiers(statement) & SyntaxModifiers.Declare) != 0)
        {
            Report(
                FindKeywordSpan(statement.Span, "declare"u8),
                1038,
                DiagnosticMessages.Format(1038, "declare"));
        }

        switch (statement)
        {
            case BlockSyntax block:
                CheckStatementsGrammar(
                    block.Statements,
                    environment,
                    namespacePath,
                    inAmbientContext,
                    ambientState: new AmbientStatementState());
                break;
            case VariableStatementSyntax variableStatement:
                CheckDecoratorsGrammar(variableStatement.Decorators, environment, namespacePath);
                CheckVariableDeclarationListGrammar(
                    variableStatement.DeclarationList,
                    environment,
                    namespacePath,
                    inAmbientContext || (variableStatement.Modifiers & SyntaxModifiers.Declare) != 0);
                break;
            case ExpressionStatementSyntax expressionStatement:
                CheckExpressionGrammar(
                    expressionStatement.Expression,
                    environment,
                    namespacePath,
                    inAmbientContext);
                break;
            case ReturnStatementSyntax { Expression: { } returnExpression }:
                CheckExpressionGrammar(returnExpression, environment, namespacePath, inAmbientContext);
                break;
            case IfStatementSyntax ifStatement:
                CheckExpressionGrammar(ifStatement.Condition, environment, namespacePath, inAmbientContext);
                CheckStatementGrammar(
                    ifStatement.ThenStatement,
                    environment,
                    namespacePath,
                    inAmbientContext,
                    isDirectBlockChild: false);
                if (ifStatement.ElseStatement is not null)
                {
                    CheckStatementGrammar(
                        ifStatement.ElseStatement,
                        environment,
                        namespacePath,
                        inAmbientContext,
                        isDirectBlockChild: false);
                }

                break;
            case WhileStatementSyntax whileStatement:
                CheckExpressionGrammar(whileStatement.Condition, environment, namespacePath, inAmbientContext);
                CheckStatementGrammar(
                    whileStatement.Statement,
                    environment,
                    namespacePath,
                    inAmbientContext,
                    isDirectBlockChild: false);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerDeclaration is not null)
                {
                    CheckVariableDeclarationListGrammar(forStatement.InitializerDeclaration, environment, namespacePath, inAmbientContext);
                }

                if (forStatement.InitializerExpression is not null)
                {
                    CheckExpressionGrammar(forStatement.InitializerExpression, environment, namespacePath, inAmbientContext);
                }

                if (forStatement.Condition is not null)
                {
                    CheckExpressionGrammar(forStatement.Condition, environment, namespacePath, inAmbientContext);
                }

                if (forStatement.Incrementor is not null)
                {
                    CheckExpressionGrammar(forStatement.Incrementor, environment, namespacePath, inAmbientContext);
                }

                CheckStatementGrammar(
                    forStatement.Statement,
                    environment,
                    namespacePath,
                    inAmbientContext,
                    isDirectBlockChild: false);
                break;
            case ForInStatementSyntax forInStatement:
                if (forInStatement.InitializerDeclaration is not null)
                {
                    CheckVariableDeclarationListGrammar(
                        forInStatement.InitializerDeclaration,
                        environment,
                        namespacePath,
                        inAmbientContext,
                        allowMissingInitializer: true);
                }

                if (forInStatement.InitializerExpression is not null)
                {
                    CheckExpressionGrammar(forInStatement.InitializerExpression, environment, namespacePath, inAmbientContext);
                }

                CheckExpressionGrammar(forInStatement.Expression, environment, namespacePath, inAmbientContext);
                CheckStatementGrammar(
                    forInStatement.Statement,
                    environment,
                    namespacePath,
                    inAmbientContext,
                    isDirectBlockChild: false);
                break;
            case ForOfStatementSyntax forOfStatement:
                if (forOfStatement.InitializerDeclaration is not null)
                {
                    CheckVariableDeclarationListGrammar(
                        forOfStatement.InitializerDeclaration,
                        environment,
                        namespacePath,
                        inAmbientContext,
                        allowMissingInitializer: true);
                }

                if (forOfStatement.InitializerExpression is not null)
                {
                    CheckExpressionGrammar(forOfStatement.InitializerExpression, environment, namespacePath, inAmbientContext);
                }

                CheckExpressionGrammar(forOfStatement.Expression, environment, namespacePath, inAmbientContext);
                CheckStatementGrammar(
                    forOfStatement.Statement,
                    environment,
                    namespacePath,
                    inAmbientContext,
                    isDirectBlockChild: false);
                break;
            case DoStatementSyntax doStatement:
                CheckStatementGrammar(
                    doStatement.Statement,
                    environment,
                    namespacePath,
                    inAmbientContext,
                    isDirectBlockChild: false);
                CheckExpressionGrammar(doStatement.Condition, environment, namespacePath, inAmbientContext);
                break;
            case ThrowStatementSyntax throwStatement:
                CheckExpressionGrammar(throwStatement.Expression, environment, namespacePath, inAmbientContext);
                break;
            case LabeledStatementSyntax labeledStatement:
                CheckStatementGrammar(
                    labeledStatement.Statement,
                    environment,
                    namespacePath,
                    inAmbientContext,
                    isDirectBlockChild: false);
                break;
            case WithStatementSyntax withStatement:
                CheckExpressionGrammar(withStatement.Expression, environment, namespacePath, inAmbientContext);
                CheckStatementGrammar(
                    withStatement.Statement,
                    environment,
                    namespacePath,
                    inAmbientContext,
                    isDirectBlockChild: false);
                break;
            case SwitchStatementSyntax switchStatement:
                CheckExpressionGrammar(switchStatement.Expression, environment, namespacePath, inAmbientContext);
                foreach (var clause in switchStatement.Clauses)
                {
                    if (clause is CaseClauseSyntax caseClause)
                    {
                        CheckExpressionGrammar(caseClause.Expression, environment, namespacePath, inAmbientContext);
                    }

                    CheckStatementsGrammar(
                        clause.Statements,
                        environment,
                        namespacePath,
                        inAmbientContext,
                        ambientState: new AmbientStatementState(),
                        statementsAreDirectBlockChildren: false);
                }

                break;
            case TryStatementSyntax tryStatement:
                CheckStatementsGrammar(
                    tryStatement.TryBlock.Statements,
                    environment,
                    namespacePath,
                    inAmbientContext,
                    ambientState: new AmbientStatementState());
                if (tryStatement.CatchClause is { } catchClause)
                {
                    if (catchClause.VariableDeclaration is { } catchDeclaration)
                    {
                        CheckVariableDeclarationGrammar(
                            catchDeclaration,
                            environment,
                            namespacePath,
                            inAmbientContext,
                            allowMissingInitializer: true);
                    }

                    CheckStatementsGrammar(
                        catchClause.Block.Statements,
                        environment,
                        namespacePath,
                        inAmbientContext,
                        ambientState: new AmbientStatementState());
                }

                if (tryStatement.FinallyBlock is not null)
                {
                    CheckStatementsGrammar(
                        tryStatement.FinallyBlock.Statements,
                        environment,
                        namespacePath,
                        inAmbientContext,
                        ambientState: new AmbientStatementState());
                }

                break;
            case FunctionDeclarationSyntax functionDeclaration:
                CheckFunctionDeclarationGrammar(functionDeclaration, environment, namespacePath, inAmbientContext);
                break;
            case ClassDeclarationSyntax classDeclaration:
                CheckClassLikeGrammar(
                    classDeclaration.Name,
                    classDeclaration.TypeParameters,
                    classDeclaration.HeritageClauses,
                    classDeclaration.Members,
                    classDeclaration.Decorators,
                    environment,
                    namespacePath,
                    inAmbientContext || (classDeclaration.Modifiers & SyntaxModifiers.Declare) != 0,
                    allowLegacyParameterDecorators: Options?.EffectiveExperimentalDecorators == true);
                break;
            case InterfaceDeclarationSyntax interfaceDeclaration:
                CheckReservedTypeName(interfaceDeclaration.Name, 2427);
                CheckDecoratorsGrammar(interfaceDeclaration.Decorators, environment, namespacePath);
                var isAmbientInterface =
                    inAmbientContext ||
                    (interfaceDeclaration.Modifiers & SyntaxModifiers.Declare) != 0;
                var interfaceEnvironment = CheckTypeParametersGrammar(
                    interfaceDeclaration.TypeParameters,
                    environment,
                    namespacePath,
                    isAmbientInterface);
                foreach (var extendedType in interfaceDeclaration.Extends)
                {
                    CheckTypeGrammar(extendedType, interfaceEnvironment, namespacePath, isAmbientInterface);
                }

                foreach (var member in interfaceDeclaration.Members)
                {
                    CheckTypeElementGrammar(
                        member,
                        interfaceEnvironment,
                        namespacePath,
                        isInterface: true,
                        inAmbientContext: isAmbientInterface);
                }

                break;
            case TypeAliasDeclarationSyntax typeAlias:
                CheckReservedTypeName(typeAlias.Name, 2457);
                CheckDecoratorsGrammar(typeAlias.Decorators, environment, namespacePath);
                var isAmbientTypeAlias =
                    inAmbientContext ||
                    (typeAlias.Modifiers & SyntaxModifiers.Declare) != 0;
                var typeAliasEnvironment = CheckTypeParametersGrammar(
                    typeAlias.TypeParameters,
                    environment,
                    namespacePath,
                    isAmbientTypeAlias);
                CheckTypeGrammar(typeAlias.Type, typeAliasEnvironment, namespacePath, isAmbientTypeAlias);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                var isAmbientEnum =
                    inAmbientContext ||
                    (enumDeclaration.Modifiers & SyntaxModifiers.Declare) != 0;
                if (Options?.ErasableSyntaxOnly == true && !isAmbientEnum)
                {
                    Report(enumDeclaration.Name.Span, 1294, DiagnosticMessages.Format(1294));
                }

                CheckReservedTypeName(enumDeclaration.Name, 2431);
                CheckDecoratorsGrammar(enumDeclaration.Decorators, environment, namespacePath);
                foreach (var member in enumDeclaration.Members)
                {
                    if (member.Initializer is not null)
                    {
                        CheckExpressionGrammar(member.Initializer, environment, namespacePath, isAmbientEnum);
                    }
                }

                break;
            case ModuleDeclarationSyntax moduleDeclaration:
                CheckDecoratorsGrammar(moduleDeclaration.Decorators, environment, namespacePath);
                var isAmbientModule =
                    inAmbientContext ||
                    (moduleDeclaration.Modifiers & SyntaxModifiers.Declare) != 0;
                if (Options?.ErasableSyntaxOnly == true &&
                    !isAmbientModule &&
                    IsRuntimeNamespaceDeclaration(moduleDeclaration))
                {
                    var namespaceSpan = moduleDeclaration.Name is IdentifierNameSyntax namespaceName
                        ? namespaceName.Span
                        : moduleDeclaration.Span;
                    Report(namespaceSpan, 1294, DiagnosticMessages.Format(1294));
                }

                var nestedNamespacePath = moduleDeclaration.Name is IdentifierNameSyntax moduleName
                    ? (namespacePath.Count == 0 ? [moduleName.Value] : [.. namespacePath, moduleName.Value])
                    : namespacePath;
                var nestedAmbientContext =
                    isAmbientModule ||
                    (moduleDeclaration.Modifiers & SyntaxModifiers.Declare) != 0;
                var pushedScopes = moduleDeclaration.ModuleBlock is { } grammarNamespaceBlock
                    ? _resolver.PushNamespaceLookupScopes(grammarNamespaceBlock, nestedNamespacePath)
                    : nestedNamespacePath.Count == 0
                        ? 0
                        : _resolver.PushNamespaceScopes(nestedNamespacePath);
                try
                {
                    if (moduleDeclaration.ModuleBlock is { } moduleBlock)
                    {
                        CheckStatementsGrammar(
                            moduleBlock.Statements,
                            environment,
                            nestedNamespacePath,
                            nestedAmbientContext,
                            inAmbientModuleBlock: nestedAmbientContext,
                            ambientState: new AmbientStatementState());
                    }
                    else if (moduleDeclaration.Body is StatementSyntax nestedStatement)
                    {
                        CheckStatementGrammar(
                            nestedStatement,
                            environment,
                            nestedNamespacePath,
                            nestedAmbientContext,
                            isDirectBlockChild: false);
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
                if (Options?.ErasableSyntaxOnly == true && !inAmbientContext)
                {
                    Report(importEquals.Span, 1294, DiagnosticMessages.Format(1294));
                }

                if (importEquals.ModuleReference is ExternalModuleReferenceSyntax externalReference)
                {
                    CheckExpressionGrammar(
                        externalReference.Expression,
                        environment,
                        namespacePath,
                        inAmbientContext);
                }

                break;
            case ExportAssignmentSyntax exportAssignment:
                if (Options?.ErasableSyntaxOnly == true &&
                    exportAssignment.IsExportEquals &&
                    !inAmbientContext)
                {
                    Report(exportAssignment.Span, 1294, DiagnosticMessages.Format(1294));
                }

                CheckExpressionGrammar(exportAssignment.Expression, environment, namespacePath, inAmbientContext);
                break;
        }
    }

    private bool IsRuntimeNamespaceDeclaration(ModuleDeclarationSyntax declaration)
    {
        // Provenance: pinned typescript-go internal/ast/utilities.go
        // GetModuleInstanceState / isInstantiatedModule. Only type-only declarations do
        // not instantiate a namespace; all other statements do unless the namespace only
        // contains const enums and preserveConstEnums is disabled.
        var state = GetNamespaceInstanceState(declaration);
        if (state == NamespaceInstanceState.Instantiated)
        {
            return true;
        }

        return state == NamespaceInstanceState.ConstEnumOnly &&
            (Options?.PreserveConstEnums == true || Options?.EffectiveIsolatedModules == true);
    }

    private enum NamespaceInstanceState
    {
        NonInstantiated,
        ConstEnumOnly,
        Instantiated,
    }

    private static NamespaceInstanceState GetNamespaceInstanceState(ModuleDeclarationSyntax declaration)
    {
        if (declaration.ModuleBlock is { } block)
        {
            return GetNamespaceBlockInstanceState(block.Statements);
        }

        return declaration.Body switch
        {
            ModuleDeclarationSyntax nested => GetNamespaceInstanceState(nested),
            null => NamespaceInstanceState.Instantiated,
            _ => NamespaceInstanceState.Instantiated,
        };
    }

    private static NamespaceInstanceState GetNamespaceBlockInstanceState(
        IReadOnlyList<StatementSyntax> statements)
    {
        var state = NamespaceInstanceState.NonInstantiated;
        foreach (var statement in statements)
        {
            var child = statement switch
            {
                InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax =>
                    NamespaceInstanceState.NonInstantiated,
                ImportDeclarationSyntax or ImportEqualsDeclarationSyntax =>
                    NamespaceInstanceState.NonInstantiated,
                EnumDeclarationSyntax enumDeclaration =>
                    (enumDeclaration.Modifiers & SyntaxModifiers.Const) != 0
                        ? NamespaceInstanceState.ConstEnumOnly
                        : NamespaceInstanceState.Instantiated,
                ModuleDeclarationSyntax moduleDeclaration =>
                    GetNamespaceInstanceState(moduleDeclaration),
                ExportDeclarationSyntax { IsTypeOnly: true } =>
                    NamespaceInstanceState.NonInstantiated,
                _ => NamespaceInstanceState.Instantiated,
            };

            if (child == NamespaceInstanceState.Instantiated)
            {
                return child;
            }

            if (child > state)
            {
                state = child;
            }
        }

        return state;
    }

    private bool IsDeclarationSourceFile =>
        _module?.IsDeclarationFile == true ||
        SourceModule.IsDeclarationPath(_sourceFile.Source.FilePath);

    private bool IsSourceFileAmbientContext =>
        _module?.IsAmbientContext == true ||
        IsDeclarationSourceFile;

    private static bool IsAmbientDeclarationStatement(StatementSyntax statement) => statement is
        VariableStatementSyntax or
        FunctionDeclarationSyntax or
        ClassDeclarationSyntax or
        InterfaceDeclarationSyntax or
        TypeAliasDeclarationSyntax or
        EnumDeclarationSyntax or
        ModuleDeclarationSyntax or
        ImportDeclarationSyntax or
        ImportEqualsDeclarationSyntax or
        NamespaceExportDeclarationSyntax or
        ExportDeclarationSyntax or
        ExportAssignmentSyntax;

    private static SyntaxModifiers GetStatementModifiers(StatementSyntax statement) => statement switch
    {
        VariableStatementSyntax variableStatement => variableStatement.Modifiers,
        FunctionDeclarationSyntax functionDeclaration => functionDeclaration.Modifiers,
        ClassDeclarationSyntax classDeclaration => classDeclaration.Modifiers,
        InterfaceDeclarationSyntax interfaceDeclaration => interfaceDeclaration.Modifiers,
        TypeAliasDeclarationSyntax typeAlias => typeAlias.Modifiers,
        EnumDeclarationSyntax enumDeclaration => enumDeclaration.Modifiers,
        ModuleDeclarationSyntax moduleDeclaration => moduleDeclaration.Modifiers,
        ImportEqualsDeclarationSyntax importEquals => importEquals.Modifiers,
        _ => SyntaxModifiers.None,
    };

    // Provenance: pinned typescript-go internal/scanner/scanner.go GetErrorRangeForNode,
    // internal/ast/utilities.go GetNameOfDeclaration and GetAssignedName. Function and
    // class expression initializers use their declaration/assigned name for TS1039/TS1254.
    private static TextSpan GetAmbientInitializerErrorSpan(
        ExpressionSyntax initializer,
        IdentifierNameSyntax? assignedVariableName = null)
    {
        switch (initializer)
        {
            case FunctionExpressionSyntax functionExpression
                when !string.IsNullOrEmpty(functionExpression.Declaration.Name.Value):
                return functionExpression.Declaration.Name.Span;
            case FunctionExpressionSyntax when assignedVariableName is not null:
                return assignedVariableName.Span;
            case ClassExpressionSyntax { Name: { } className }
                when !string.IsNullOrEmpty(className.Value):
                return className.Span;
            default:
                return initializer.Span;
        }
    }

    private TextSpan FindKeywordSpan(TextSpan container, ReadOnlySpan<byte> keyword)
    {
        var start = Math.Clamp(container.Start, 0, _sourceFile.Source.Length);
        var end = Math.Clamp(container.End, start, _sourceFile.Source.Length);
        var relative = _sourceFile.Source.Bytes[start..end].IndexOf(keyword);
        return relative >= 0
            ? new TextSpan(start + relative, keyword.Length)
            : container;
    }

    private void ReportAmbientAsyncDeclaration(
        SyntaxModifiers modifiers,
        TextSpan declarationSpan,
        TypeSyntax? returnType,
        IReadOnlyDictionary<string, TsType> environment,
        bool reportModifierError = true)
    {
        if ((modifiers & SyntaxModifiers.Async) == 0)
        {
            return;
        }

        if (reportModifierError)
        {
            Report(
                FindKeywordSpan(declarationSpan, "async"u8),
                1040,
                DiagnosticMessages.Format(1040, "async"));
        }

        if (returnType is null)
        {
            return;
        }

        var resolved = _resolver.ResolveType(returnType, environment);
        if (!IsPromiseReturnType(resolved))
        {
            Report(
                returnType.Span,
                1064,
                DiagnosticMessages.Format(1064, resolved.DisplayName));
        }
    }

    private bool ReportCombinedDeclareAsyncModifierError(
        StatementSyntax statement,
        bool inAmbientContext,
        bool inAmbientModuleBlock)
    {
        var modifiers = GetStatementModifiers(statement);
        if ((modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Async)) !=
            (SyntaxModifiers.Declare | SyntaxModifiers.Async))
        {
            return false;
        }

        if (!Parser.TryGetCombinedDeclareAsyncModifierSpans(
                statement,
                out var declareSpan,
                out var asyncSpan))
        {
            declareSpan = FindKeywordSpan(statement.Span, "declare"u8);
            asyncSpan = FindKeywordSpan(statement.Span, "async"u8);
        }

        var declarePrecedesAsync = declareSpan.Start < asyncSpan.Start;
        // Provenance: pinned typescript-go internal/checker/grammarchecks.go
        // checkGrammarModifiers selects its first modifier error in traversal order:
        // declare in an ambient ModuleBlock is TS1038 at declare; async in an ambient
        // context is TS1040 at async; a non-ambient conflict is TS1040 at the second
        // modifier (declare after async, or async after declare).
        if (inAmbientModuleBlock && declarePrecedesAsync)
        {
            Report(declareSpan, 1038, DiagnosticMessages.Format(1038, "declare"));
        }
        else if (inAmbientContext || inAmbientModuleBlock || declarePrecedesAsync)
        {
            Report(asyncSpan, 1040, DiagnosticMessages.Format(1040, "async"));
        }
        else
        {
            Report(declareSpan, 1040, DiagnosticMessages.Format(1040, "async"));
        }

        return true;
    }

    private void CheckVariableDeclarationListGrammar(
        VariableDeclarationListSyntax declarationList,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext = false,
        bool allowMissingInitializer = false)
    {
        foreach (var declaration in declarationList.Declarations)
        {
            CheckVariableDeclarationGrammar(
                declaration,
                environment,
                namespacePath,
                inAmbientContext,
                declarationList.DeclarationKind,
                declarationList.IsUsing,
                declarationList.IsAwaitUsing,
                allowMissingInitializer);
        }
    }

    private void CheckVariableDeclarationGrammar(
        VariableDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext = false,
        SyntaxKind? declarationKind = null,
        bool isUsing = false,
        bool isAwaitUsing = false,
        bool allowMissingInitializer = false)
    {
        if (!inAmbientContext &&
            !allowMissingInitializer &&
            declaration.Initializer is null)
        {
            if (declaration.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
            {
                // Provenance: pinned typescript-go internal/checker/grammarchecks.go
                // checkGrammarVariableDeclaration (TS1182).
                Report(declaration.Name.Span, 1182, DiagnosticMessages.Format(1182));
                if (Strict && declaration.Type is null)
                {
                    var bindingNames = new List<(string Name, TextSpan Span)>();
                    CollectParameterBindingNames(declaration.Name, bindingNames);
                    foreach (var (bindingName, bindingSpan) in bindingNames)
                    {
                        Report(
                            bindingSpan,
                            7031,
                            DiagnosticMessages.Format(7031, bindingName, "any"));
                    }
                }
            }
            else if (isAwaitUsing)
            {
                Report(declaration.Name.Span, 1155, DiagnosticMessages.Format(1155, "await using"));
            }
            else if (isUsing)
            {
                Report(declaration.Name.Span, 1155, DiagnosticMessages.Format(1155, "using"));
            }
            else if (declarationKind == SyntaxKind.ConstKeyword)
            {
                Report(declaration.Name.Span, 1155, DiagnosticMessages.Format(1155, "const"));
            }
        }

        if (declaration.HasExclamation)
        {
            var assertionSpan = GetDefiniteAssignmentAssertionSpan(declaration);
            if (declaration.Initializer is not null)
            {
                Report(assertionSpan, 1263, DiagnosticMessages.Format(1263));
            }

            if (declaration.Type is null)
            {
                Report(assertionSpan, 1264, DiagnosticMessages.Format(1264));
            }
        }

        CheckNameGrammar(declaration.Name, environment, namespacePath);
        if (inAmbientContext && declaration.Initializer is not null)
        {
            var initializerErrorSpan = GetAmbientInitializerErrorSpan(
                declaration.Initializer,
                declaration.Name as IdentifierNameSyntax);
            // Provenance: pinned typescript-go internal/checker/grammarchecks.go
            // checkAmbientInitializer. Only an unannotated const may use the restricted
            // literal/enum-reference initializer form in an ambient context.
            if (declarationKind == SyntaxKind.ConstKeyword && declaration.Type is null)
            {
                if (!IsValidAmbientConstInitializer(declaration.Initializer))
                {
                    Report(initializerErrorSpan, 1254, DiagnosticMessages.Format(1254));
                }
            }
            else
            {
                Report(initializerErrorSpan, 1039, DiagnosticMessages.Format(1039));
            }
        }

        if (declaration.Type is not null)
        {
            CheckTypeGrammar(declaration.Type, environment, namespacePath, inAmbientContext);
        }

        if (declaration.Initializer is not null)
        {
            CheckExpressionGrammar(declaration.Initializer, environment, namespacePath, inAmbientContext);
        }
    }

    private TextSpan GetDefiniteAssignmentAssertionSpan(VariableDeclarationSyntax declaration)
    {
        var searchStart = declaration.Name.Span.End;
        var searchEnd = declaration.Type?.Span.Start ??
            declaration.Initializer?.Span.Start ??
            declaration.Span.End;
        if (searchEnd > searchStart)
        {
            var relative = _sourceFile.Source.Bytes[searchStart..searchEnd].IndexOf((byte)'!');
            if (relative >= 0)
            {
                return new TextSpan(searchStart + relative, 1);
            }
        }

        return declaration.Name.Span;
    }

    private bool IsValidAmbientConstInitializer(ExpressionSyntax expression) =>
        expression switch
        {
            LiteralExpressionSyntax literal => literal.Kind is
                SyntaxKind.StringLiteralExpression or
                SyntaxKind.NumericLiteralExpression or
                SyntaxKind.BigIntLiteralExpression or
                SyntaxKind.NoSubstitutionTemplateLiteral or
                SyntaxKind.TrueLiteralExpression or
                SyntaxKind.FalseLiteralExpression,
            PrefixUnaryExpressionSyntax
            {
                OperatorToken: SyntaxKind.MinusToken,
                Operand: LiteralExpressionSyntax
                {
                    Kind: SyntaxKind.NumericLiteralExpression or SyntaxKind.BigIntLiteralExpression,
                },
            } => true,
            PropertyAccessExpressionSyntax { IsOptional: false } propertyAccess when
                IsEntityNameExpression(propertyAccess.Expression) =>
                IsSimpleLiteralEnumReference(propertyAccess),
            ElementAccessExpressionSyntax { IsOptional: false } elementAccess when
                IsEntityNameExpression(elementAccess.Expression) &&
                IsStringOrNumericLiteralLike(elementAccess.ArgumentExpression) =>
                IsSimpleLiteralEnumReference(elementAccess),
            _ => false,
        };

    private static bool IsStringOrNumericLiteralLike(ExpressionSyntax expression) =>
        expression is LiteralExpressionSyntax
        {
            Kind: SyntaxKind.StringLiteralExpression or
                SyntaxKind.NumericLiteralExpression or
                SyntaxKind.NoSubstitutionTemplateLiteral,
        };

    private static bool IsEntityNameExpression(ExpressionSyntax expression) =>
        expression switch
        {
            IdentifierExpressionSyntax => true,
            PropertyAccessExpressionSyntax { IsOptional: false } propertyAccess =>
                IsEntityNameExpression(propertyAccess.Expression),
            _ => false,
        };

    private bool IsSimpleLiteralEnumReference(ExpressionSyntax expression)
    {
        if (TryResolveEnumSymbolForSwitchCase(expression) is not { } enumSymbol)
        {
            return false;
        }

        return expression switch
        {
            PropertyAccessExpressionSyntax propertyAccess =>
                HasEnumMember(enumSymbol, propertyAccess.Name.Value),
            ElementAccessExpressionSyntax elementAccess when
                TryEvalPropertyKey(elementAccess.ArgumentExpression, out var memberName) =>
                HasEnumMember(enumSymbol, memberName),
            _ => false,
        };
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
                CheckBindingElementsGrammar(objectPattern.Elements, objectPattern.TrailingCommaSpan, environment, namespacePath);
                break;
            case ArrayBindingPatternSyntax arrayPattern:
                CheckBindingElementsGrammar(arrayPattern.Elements, arrayPattern.TrailingCommaSpan, environment, namespacePath);
                break;
            case ComputedPropertyNameSyntax computedName:
                CheckExpressionGrammar(computedName.Expression, environment, namespacePath);
                break;
            case QualifiedNameSyntax qualifiedName:
                CheckNameGrammar(qualifiedName.Left, environment, namespacePath);
                break;
        }
    }

    private void CheckBindingElementsGrammar(
        IReadOnlyList<BindingElementSyntax> elements,
        TextSpan? trailingCommaSpan,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        for (var index = 0; index < elements.Count; index++)
        {
            CheckBindingElementGrammar(
                elements[index],
                isLast: index == elements.Count - 1,
                trailingCommaSpan,
                environment,
                namespacePath);
        }
    }

    private void CheckBindingElementGrammar(
        BindingElementSyntax element,
        bool isLast,
        TextSpan? trailingCommaSpan,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath)
    {
        if (element.IsRest)
        {
            // Provenance: pinned typescript-go internal/checker/grammarchecks.go
            // checkGrammarBindingElement (1518-1536). grammarErrorOnNode maps a binding
            // element to its binding name via scanner.GetErrorRangeForNode, so TS2462 and
            // TS2566 start at element.Name rather than the leading `...`.
            if (!isLast)
            {
                Report(element.Name.Span, 2462, DiagnosticMessages.Format(2462));
            }
            else
            {
                if (trailingCommaSpan is { } commaSpan)
                {
                    Report(commaSpan, 1013, DiagnosticMessages.Format(1013));
                }

                if (element.PropertyName is not null)
                {
                    Report(element.Name.Span, 2566, DiagnosticMessages.Format(2566));
                }
                else if (element.Initializer is not null)
                {
                    Report(
                        GetBindingElementInitializerEqualsSpan(element.Name, element.Initializer),
                        1186,
                        DiagnosticMessages.Format(1186));
                }
            }
        }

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

    private static TextSpan GetBindingElementInitializerEqualsSpan(
        NameSyntax name,
        ExpressionSyntax initializer) =>
        new(
            TypeScriptCS.Emit.SourceMap.SourceMapRanges.SkipTrivia(
                name.Source,
                name.Span.End,
                initializer.Span.Start),
            1);

    private IReadOnlyDictionary<string, TsType> CheckTypeParametersGrammar(
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        IReadOnlyDictionary<string, TsType> outerEnvironment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext = false)
    {
        if (typeParameters.Count == 0)
        {
            return outerEnvironment;
        }

        var environment = _resolver.CreateTypeArgumentMapForGrammarCheck(typeParameters, outerEnvironment);
        HashSet<string>? seenNames = null;
        var seenDefault = false;
        foreach (var typeParameter in typeParameters)
        {
            CheckReservedTypeName(typeParameter.Name, 2368);
            if (typeParameter.Constraint is not null)
            {
                CheckTypeGrammar(typeParameter.Constraint, environment, namespacePath, inAmbientContext);
            }

            if (typeParameter.Default is not null)
            {
                CheckTypeGrammar(typeParameter.Default, environment, namespacePath, inAmbientContext);
                seenDefault = true;
            }
            else if (seenDefault)
            {
                Report(typeParameter.Span, 2706, DiagnosticMessages.Format(2706));
            }

            seenNames ??= new HashSet<string>(StringComparer.Ordinal);
            if (!seenNames.Add(typeParameter.Name.Value))
            {
                Report(
                    typeParameter.Name.Span,
                    2300,
                    DiagnosticMessages.Format(2300, typeParameter.Name.Value));
            }
        }

        return environment;
    }

    private void CheckFunctionDeclarationGrammar(
        FunctionDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext = false)
    {
        CheckDecoratorsGrammar(declaration.Decorators, environment, namespacePath);
        var isAmbientFunction =
            inAmbientContext || (declaration.Modifiers & SyntaxModifiers.Declare) != 0;
        var functionEnvironment = CheckTypeParametersGrammar(
            declaration.TypeParameters,
            environment,
            namespacePath,
            isAmbientFunction);
        if (isAmbientFunction)
        {
            ReportAmbientAsyncDeclaration(
                declaration.Modifiers,
                declaration.Span,
                declaration.ReturnType,
                functionEnvironment,
                reportModifierError:
                    (declaration.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Async)) !=
                    (SyntaxModifiers.Declare | SyntaxModifiers.Async));
            if (declaration.Body is not null)
            {
                Report(declaration.Body.Span, 1183, DiagnosticMessages.Format(1183));
            }
        }

        CheckParametersGrammar(
            declaration.Parameters,
            hasBody: declaration.Body is not null,
            functionEnvironment,
            namespacePath,
            isAmbient: isAmbientFunction);
        ReportUseStrictParameterListGrammar(declaration.Parameters, declaration.Body);
        if (declaration.ReturnType is not null)
        {
            CheckTypeGrammar(declaration.ReturnType, functionEnvironment, namespacePath, isAmbientFunction);
        }

        if (Strict &&
            declaration.Body is null &&
            declaration.ReturnType is null &&
            declaration.Name.Value.Length > 0)
        {
            Report(
                declaration.Name.Span,
                7010,
                DiagnosticMessages.Format(7010, declaration.Name.Value, "any"));
        }

        if (declaration.Body is not null)
        {
            CheckStatementsGrammar(
                declaration.Body.Statements,
                functionEnvironment,
                namespacePath,
                inAmbientContext: isAmbientFunction,
                ambientState: new AmbientStatementState
                {
                    HasReportedStatementError = isAmbientFunction,
                });
        }
    }

    private void CheckParametersGrammar(
        IReadOnlyList<ParameterSyntax> parameters,
        bool hasBody,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool isConstructor = false,
        bool isConstructorDeclaration = false,
        bool isAccessor = false,
        bool isArrow = false,
        bool allowLegacyParameterDecorators = false,
        bool isAmbient = false)
    {
        var grammarReported = false;
        var seenOptionalParameter = false;
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (!allowLegacyParameterDecorators &&
                parameter.Decorators.Count > 0 &&
                parameter.Name is not IdentifierNameSyntax { Value: "this" })
            {
                Report(parameter.Decorators[0].Span, 1206, DiagnosticMessages.Format(1206));
            }

            ReportInvalidParameterPropertyBindingPattern(parameter);
            ReportParameterModifierDiagnostics(
                parameter,
                isConstructor,
                isConstructorDeclaration,
                hasBody,
                isAccessor,
                isFirstParameter: i == 0,
                isArrow);
            if (hasBody &&
                parameter.Initializer is null &&
                parameter.IsOptional &&
                parameter.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
            {
                // Provenance: pinned typescript-go internal/checker/checker.go
                // checkParameter reports optional binding pattern parameters in bodies.
                Report(parameter.Span, 2463, DiagnosticMessages.Format(2463));
            }

            if (parameter.IsRest)
            {
                if (i != parameters.Count - 1 && !grammarReported)
                {
                    Report(
                        GetRestParameterDotDotDotSpan(parameter),
                        1014,
                        DiagnosticMessages.Format(1014));
                    grammarReported = true;
                }

                if (i == parameters.Count - 1 &&
                    !isAmbient &&
                    parameter.TrailingCommaSpan is { } trailingCommaSpan)
                {
                    Report(
                        trailingCommaSpan,
                        1013,
                        DiagnosticMessages.Format(1013));
                }

                if (parameter.IsOptional && !grammarReported)
                {
                    Report(
                        GetParameterQuestionTokenSpan(parameter),
                        1047,
                        DiagnosticMessages.Format(1047));
                    grammarReported = true;
                }

                if (parameter.Initializer is not null && !grammarReported)
                {
                    Report(parameter.Name.Span, 1048, DiagnosticMessages.Format(1048));
                    grammarReported = true;
                }
            }
            else if (parameter.IsOptional)
            {
                seenOptionalParameter = true;
                if (parameter.Initializer is not null && !grammarReported)
                {
                    Report(parameter.Name.Span, 1015, DiagnosticMessages.Format(1015));
                    grammarReported = true;
                }
            }
            else if (seenOptionalParameter && parameter.Initializer is null && !grammarReported)
            {
                Report(parameter.Name.Span, 1016, DiagnosticMessages.Format(1016));
                grammarReported = true;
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
                if (parameter.IsOptional ||
                    !TypeRelations.IsAssignableTo(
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
                CheckTypeGrammar(parameter.Type, environment, namespacePath, isAmbient);
            }

            if (parameter.Initializer is not null)
            {
                // A bodyless signature reports TS2371 and does not visit nested
                // implementations as ambient bodies; implementations inherit ambient context.
                CheckExpressionGrammar(
                    parameter.Initializer,
                    environment,
                    namespacePath,
                    inAmbientContext: hasBody && isAmbient);
            }
        }
    }

    private void ReportUseStrictParameterListGrammar(
        IReadOnlyList<ParameterSyntax> parameters,
        BlockSyntax? body)
    {
        var target = (Options?.Target ?? "es2025").Trim().ToLowerInvariant();
        if (target is "es3" or "es5" or "es6" or "es2015" || body is null)
        {
            return;
        }

        ExpressionStatementSyntax? useStrictDirective = null;
        foreach (var statement in body.Statements)
        {
            if (statement is not ExpressionStatementSyntax
                {
                    Expression: LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression } literal,
                } expressionStatement)
            {
                break;
            }

            // Provenance: pinned binder.go isUseStrictPrologueDirective and checker
            // grammarchecks.go checkGrammarForUseStrictSimpleParameterList.
            var text = literal.Source.Slice(literal.Span);
            if (text.SequenceEqual("\"use strict\""u8) || text.SequenceEqual("'use strict'"u8))
            {
                useStrictDirective = expressionStatement;
                break;
            }
        }

        if (useStrictDirective is null)
        {
            return;
        }

        List<ParameterSyntax>? nonSimple = null;
        foreach (var parameter in parameters)
        {
            if (parameter.Initializer is not null ||
                parameter.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax ||
                parameter.IsRest)
            {
                (nonSimple ??= []).Add(parameter);
            }
        }

        if (nonSimple is null)
        {
            return;
        }

        foreach (var parameter in nonSimple)
        {
            Report(parameter.Span, 1346, DiagnosticMessages.Format(1346));
        }

        Report(useStrictDirective.Span, 1347, DiagnosticMessages.Format(1347));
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

    private static TextSpan GetParameterQuestionTokenSpan(ParameterSyntax parameter)
    {
        var searchStart = parameter.Name.Span.End;
        var searchEnd = parameter.Type?.Span.Start ?? parameter.Span.End;
        if (searchEnd > searchStart)
        {
            var suffix = parameter.Source.ToString(TextSpan.FromBounds(searchStart, searchEnd));
            var index = suffix.IndexOf('?');
            if (index >= 0)
            {
                return new TextSpan(searchStart + index, 1);
            }
        }

        return parameter.Span;
    }

    private bool CheckAccessorGrammar(
        NameSyntax name,
        IReadOnlyList<ParameterSyntax> parameters,
        TypeSyntax? returnType,
        bool isGetter)
    {
        var hasThisParameter = parameters.Count > 0 &&
            parameters[0].Name is IdentifierNameSyntax { Value: "this" or "new" };
        var validParameterCount = isGetter
            ? parameters.Count == (hasThisParameter ? 1 : 0)
            : parameters.Count == (hasThisParameter ? 2 : 1);
        if (!validParameterCount)
        {
            var code = isGetter ? 1054 : 1049;
            Report(name.Span, code, DiagnosticMessages.Format(code));
            return true;
        }

        if (isGetter)
        {
            return false;
        }

        if (returnType is not null)
        {
            Report(name.Span, 1095, DiagnosticMessages.Format(1095));
            return true;
        }

        var valueParameter = hasThisParameter ? parameters[1] : parameters[0];
        if (valueParameter.IsRest)
        {
            Report(
                GetRestParameterDotDotDotSpan(valueParameter),
                1053,
                DiagnosticMessages.Format(1053));
            return true;
        }
        else if (valueParameter.IsOptional)
        {
            Report(
                GetParameterQuestionTokenSpan(valueParameter),
                1051,
                DiagnosticMessages.Format(1051));
            return true;
        }
        else if (valueParameter.Initializer is not null)
        {
            Report(name.Span, 1052, DiagnosticMessages.Format(1052));
            return true;
        }

        return false;
    }

    private void CheckComputedPropertyNameCommaGrammar(NameSyntax name)
    {
        if (name is ComputedPropertyNameSyntax
            {
                Expression: BinaryExpressionSyntax { OperatorToken: SyntaxKind.CommaToken } comma,
            })
        {
            // Provenance: pinned internal/checker/grammarchecks.go checkGrammarComputedPropertyName.
            // Property declarations, signatures and binding patterns use separate grammar paths
            // and must not inherit this diagnostic.
            Report(comma.Span, 1171, DiagnosticMessages.Format(1171));
        }
    }

    private void CheckClassLikeGrammar(
        IdentifierNameSyntax? name,
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        IReadOnlyList<HeritageClauseSyntax> heritageClauses,
        IReadOnlyList<ClassElementSyntax> members,
        IReadOnlyList<DecoratorSyntax> decorators,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext = false,
        bool allowLegacyParameterDecorators = false)
    {
        CheckReservedTypeName(name, 2414);
        CheckDecoratorsGrammar(decorators, environment, namespacePath);
        var classEnvironment = CheckTypeParametersGrammar(
            typeParameters,
            environment,
            namespacePath,
            inAmbientContext);
        foreach (var heritageClause in heritageClauses)
        {
            // Provenance: pinned typescript-go internal/checker/grammarchecks.go
            // checkGrammarClassDeclarationHeritageClauses reports TS1174 at the first token
            // of the second class extends type.
            if (heritageClause.Token == SyntaxKind.ExtendsKeyword && heritageClause.Types.Count > 1)
            {
                Report(
                    heritageClause.Types[1].Span,
                    1174,
                    DiagnosticMessages.Format(1174));
            }

            foreach (var heritageType in heritageClause.Types)
            {
                CheckExpressionGrammar(
                    heritageType.Expression,
                    classEnvironment,
                    namespacePath,
                    inAmbientContext);
                foreach (var typeArgument in heritageType.TypeArguments)
                {
                    CheckTypeGrammar(typeArgument, classEnvironment, namespacePath, inAmbientContext);
                }
            }
        }

        foreach (var member in members)
        {
            CheckClassElementGrammar(
                member,
                classEnvironment,
                namespacePath,
                inAmbientContext,
                allowLegacyParameterDecorators);
        }
    }

    private void CheckClassElementGrammar(
        ClassElementSyntax member,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext = false,
        bool allowLegacyParameterDecorators = false)
    {
        switch (member)
        {
            case ConstructorDeclarationSyntax constructorDeclaration:
                if (Options?.EffectiveExperimentalDecorators == true &&
                    constructorDeclaration.Decorators.Count > 0)
                {
                    Report(
                        constructorDeclaration.Decorators[0].Span,
                        1206,
                        DiagnosticMessages.Format(1206));
                }

                CheckDecoratorsGrammar(constructorDeclaration.Decorators, environment, namespacePath);
                var constructorEnvironment = CheckTypeParametersGrammar(
                    constructorDeclaration.TypeParameters,
                    environment,
                    namespacePath,
                    inAmbientContext);
                CheckParametersGrammar(
                    constructorDeclaration.Parameters,
                    hasBody: constructorDeclaration.Body is not null,
                    constructorEnvironment,
                    namespacePath,
                    isConstructor: true,
                    isConstructorDeclaration: true,
                    allowLegacyParameterDecorators: allowLegacyParameterDecorators && constructorDeclaration.Body is not null,
                    isAmbient: inAmbientContext);
                ReportUseStrictParameterListGrammar(constructorDeclaration.Parameters, constructorDeclaration.Body);
                if (constructorDeclaration.ReturnType is not null)
                {
                    CheckTypeGrammar(
                        constructorDeclaration.ReturnType,
                        constructorEnvironment,
                        namespacePath,
                        inAmbientContext);
                }

                if (inAmbientContext && constructorDeclaration.Body is not null)
                {
                    Report(constructorDeclaration.Body.Span, 1183, DiagnosticMessages.Format(1183));
                }

                if (constructorDeclaration.Body is not null)
                {
                    CheckStatementsGrammar(
                        constructorDeclaration.Body.Statements,
                        constructorEnvironment,
                        namespacePath,
                        inAmbientContext: inAmbientContext,
                        ambientState: new AmbientStatementState
                        {
                            HasReportedStatementError = inAmbientContext,
                        });
                }

                break;
            case MethodDeclarationSyntax methodDeclaration:
                CheckDecoratorsGrammar(methodDeclaration.Decorators, environment, namespacePath);
                CheckNameGrammar(methodDeclaration.Name, environment, namespacePath);
                CheckComputedPropertyNameCommaGrammar(methodDeclaration.Name);
                // Provenance: pinned typescript-go internal/checker/checker.go
                // checkMethodDeclaration reports TS1245 on the declaration name after grammar checks.
                if ((methodDeclaration.Modifiers & SyntaxModifiers.Abstract) != 0 &&
                    methodDeclaration.Body is not null)
                {
                    Report(
                        methodDeclaration.Name.Span,
                        1245,
                        DiagnosticMessages.Format(1245, methodDeclaration.Name.Text));
                }
                var methodEnvironment = CheckTypeParametersGrammar(
                    methodDeclaration.TypeParameters,
                    environment,
                    namespacePath,
                    inAmbientContext);
                if (inAmbientContext)
                {
                    ReportAmbientAsyncDeclaration(
                        methodDeclaration.Modifiers,
                        methodDeclaration.Span,
                        methodDeclaration.ReturnType,
                        methodEnvironment);
                    if (methodDeclaration.Body is not null)
                    {
                        Report(methodDeclaration.Body.Span, 1183, DiagnosticMessages.Format(1183));
                    }
                }

                CheckParametersGrammar(
                    methodDeclaration.Parameters,
                    hasBody: methodDeclaration.Body is not null,
                    methodEnvironment,
                    namespacePath,
                    allowLegacyParameterDecorators: allowLegacyParameterDecorators && methodDeclaration.Body is not null,
                    isAmbient: inAmbientContext);
                ReportUseStrictParameterListGrammar(methodDeclaration.Parameters, methodDeclaration.Body);
                if (methodDeclaration.ReturnType is not null)
                {
                    CheckTypeGrammar(
                        methodDeclaration.ReturnType,
                        methodEnvironment,
                        namespacePath,
                        inAmbientContext);
                }

                if (methodDeclaration.Body is not null)
                {
                    CheckStatementsGrammar(
                        methodDeclaration.Body.Statements,
                        methodEnvironment,
                        namespacePath,
                        inAmbientContext: inAmbientContext,
                        ambientState: new AmbientStatementState
                        {
                            HasReportedStatementError = inAmbientContext,
                        });
                }

                break;
            case GetAccessorDeclarationSyntax getterDeclaration:
                CheckDecoratorsGrammar(getterDeclaration.Decorators, environment, namespacePath);
                CheckNameGrammar(getterDeclaration.Name, environment, namespacePath);
                var getterGrammarFailed = CheckAccessorGrammar(
                    getterDeclaration.Name,
                    getterDeclaration.Parameters,
                    getterDeclaration.ReturnType,
                    isGetter: true);
                if (!getterGrammarFailed)
                {
                    CheckComputedPropertyNameCommaGrammar(getterDeclaration.Name);
                }

                CheckParametersGrammar(
                    getterDeclaration.Parameters,
                    hasBody: getterDeclaration.Body is not null,
                    environment,
                    namespacePath,
                    isAccessor: true,
                    isAmbient: inAmbientContext);
                ReportUseStrictParameterListGrammar(getterDeclaration.Parameters, getterDeclaration.Body);
                if (getterDeclaration.ReturnType is not null)
                {
                    CheckTypeGrammar(getterDeclaration.ReturnType, environment, namespacePath, inAmbientContext);
                }

                if (inAmbientContext && getterDeclaration.Body is not null)
                {
                    Report(getterDeclaration.Body.Span, 1183, DiagnosticMessages.Format(1183));
                }

                if (getterDeclaration.Body is not null)
                {
                    CheckStatementsGrammar(
                        getterDeclaration.Body.Statements,
                        environment,
                        namespacePath,
                        inAmbientContext: inAmbientContext,
                        ambientState: new AmbientStatementState
                        {
                            HasReportedStatementError = inAmbientContext,
                        });
                }

                break;
            case SetAccessorDeclarationSyntax setterDeclaration:
                CheckDecoratorsGrammar(setterDeclaration.Decorators, environment, namespacePath);
                CheckNameGrammar(setterDeclaration.Name, environment, namespacePath);
                var setterGrammarFailed = CheckAccessorGrammar(
                    setterDeclaration.Name,
                    setterDeclaration.Parameters,
                    setterDeclaration.ReturnType,
                    isGetter: false);
                if (!setterGrammarFailed)
                {
                    CheckComputedPropertyNameCommaGrammar(setterDeclaration.Name);
                }

                CheckParametersGrammar(
                    setterDeclaration.Parameters,
                    hasBody: setterDeclaration.Body is not null,
                    environment,
                    namespacePath,
                    isAccessor: true,
                    allowLegacyParameterDecorators: allowLegacyParameterDecorators && setterDeclaration.Body is not null,
                    isAmbient: inAmbientContext);
                ReportUseStrictParameterListGrammar(setterDeclaration.Parameters, setterDeclaration.Body);
                if (setterDeclaration.ReturnType is not null)
                {
                    CheckTypeGrammar(setterDeclaration.ReturnType, environment, namespacePath, inAmbientContext);
                }

                if (inAmbientContext && setterDeclaration.Body is not null)
                {
                    Report(setterDeclaration.Body.Span, 1183, DiagnosticMessages.Format(1183));
                }

                if (setterDeclaration.Body is not null)
                {
                    CheckStatementsGrammar(
                        setterDeclaration.Body.Statements,
                        environment,
                        namespacePath,
                        inAmbientContext: inAmbientContext,
                        ambientState: new AmbientStatementState
                        {
                            HasReportedStatementError = inAmbientContext,
                        });
                }

                break;
            case PropertyDeclarationSyntax propertyDeclaration:
                CheckDecoratorsGrammar(propertyDeclaration.Decorators, environment, namespacePath);
                CheckNameGrammar(propertyDeclaration.Name, environment, namespacePath);
                if (propertyDeclaration.Name is LiteralNameSyntax
                    {
                        Kind: SyntaxKind.StringLiteral,
                        } literalName &&
                    JsStringLiteralDecoder.DecodeQuoted(literalName.Source.Slice(literalName.Span)).Value == "constructor")
                {
                    // Provenance: pinned internal/checker/grammarchecks.go checkGrammarProperty.
                    Report(literalName.Span, 18006, DiagnosticMessages.Format(18006));
                }

                if (propertyDeclaration.Type is not null)
                {
                    CheckTypeGrammar(propertyDeclaration.Type, environment, namespacePath, inAmbientContext);
                }

                if (propertyDeclaration.Initializer is not null)
                {
                    if (inAmbientContext)
                    {
                        var initializerErrorSpan = GetAmbientInitializerErrorSpan(propertyDeclaration.Initializer);
                        var isReadonly = (propertyDeclaration.Modifiers & SyntaxModifiers.Readonly) != 0;
                        if (isReadonly && propertyDeclaration.Type is null)
                        {
                            if (!IsValidAmbientConstInitializer(propertyDeclaration.Initializer))
                            {
                                Report(initializerErrorSpan, 1254, DiagnosticMessages.Format(1254));
                            }
                        }
                        else
                        {
                            Report(initializerErrorSpan, 1039, DiagnosticMessages.Format(1039));
                        }
                    }

                    CheckExpressionGrammar(
                        propertyDeclaration.Initializer,
                        environment,
                        namespacePath,
                        inAmbientContext);
                }

                // Provenance: pinned typescript-go internal/checker/checker.go
                // checkPropertyDeclaration reports TS1267 on the declaration name after grammar checks.
                if ((propertyDeclaration.Modifiers & SyntaxModifiers.Abstract) != 0 &&
                    propertyDeclaration.Initializer is not null)
                {
                    Report(
                        propertyDeclaration.Name.Span,
                        1267,
                        DiagnosticMessages.Format(1267, propertyDeclaration.Name.Text));
                }

                break;
            case ClassStaticBlockDeclarationSyntax staticBlock:
                CheckDecoratorsGrammar(staticBlock.Decorators, environment, namespacePath);
                // Provenance: pinned typescript-go internal/checker/checker.go
                // checkClassStaticBlockDeclaration. Ambient static blocks do not report TS1183;
                // their first statement reports TS1036 through checkGrammarStatementInAmbientContext.
                CheckStatementsGrammar(
                    staticBlock.Body.Statements,
                    environment,
                    namespacePath,
                    inAmbientContext,
                    ambientState: new AmbientStatementState());
                break;
            case ClassIndexSignatureSyntax indexSignature:
                // Provenance: pinned typescript-go internal/ast/utilities.go NodeCanBeDecorated
                // rejects index signatures in both decorator modes; legacy decorators otherwise
                // return early from the member-signature checker and miss TS1206.
                if (Options?.EffectiveExperimentalDecorators == true && indexSignature.HasDecorators)
                {
                    Report(indexSignature.Decorators[0].Span, 1206, DiagnosticMessages.Format(1206));
                }

                CheckTypeGrammar(indexSignature.KeyType, environment, namespacePath, inAmbientContext);
                CheckTypeGrammar(indexSignature.ValueType, environment, namespacePath, inAmbientContext);
                break;
        }
    }

    private void CheckTypeElementGrammar(
        TypeElementSyntax member,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool isInterface = false,
        bool inAmbientContext = false)
    {
        switch (member)
        {
            case PropertySignatureSyntax propertySignature:
                CheckNameGrammar(propertySignature.Name, environment, namespacePath);
                if (propertySignature.Type is not null)
                {
                    CheckTypeGrammar(propertySignature.Type, environment, namespacePath, inAmbientContext);
                }

                if (propertySignature.Initializer is not null)
                {
                    var code = isInterface ? 1246 : 1247;
                    Report(
                        propertySignature.Initializer.Span,
                        code,
                        DiagnosticMessages.Format(code));
                    CheckExpressionGrammar(
                        propertySignature.Initializer,
                        environment,
                        namespacePath,
                        inAmbientContext);
                }

                break;
            case MethodSignatureSyntax methodSignature:
                CheckNameGrammar(methodSignature.Name, environment, namespacePath);
                var methodEnvironment = CheckTypeParametersGrammar(
                    methodSignature.TypeParameters,
                    environment,
                    namespacePath,
                    inAmbientContext);
                CheckParametersGrammar(
                    methodSignature.Parameters,
                    hasBody: false,
                    methodEnvironment,
                    namespacePath,
                    isAmbient: inAmbientContext || IsSourceFileAmbientContext);
                if (methodSignature.ReturnType is not null)
                {
                    CheckTypeGrammar(methodSignature.ReturnType, methodEnvironment, namespacePath, inAmbientContext);
                }

                break;
            case CallSignatureSyntax callSignature:
                var callEnvironment = CheckTypeParametersGrammar(
                    callSignature.TypeParameters,
                    environment,
                    namespacePath,
                    inAmbientContext);
                CheckParametersGrammar(
                    callSignature.Parameters,
                    hasBody: false,
                    callEnvironment,
                    namespacePath,
                    isAmbient: inAmbientContext || IsSourceFileAmbientContext);
                if (callSignature.ReturnType is not null)
                {
                    CheckTypeGrammar(callSignature.ReturnType, callEnvironment, namespacePath, inAmbientContext);
                }

                break;
            case ConstructSignatureSyntax constructSignature:
                var constructEnvironment = CheckTypeParametersGrammar(
                    constructSignature.TypeParameters,
                    environment,
                    namespacePath,
                    inAmbientContext);
                CheckParametersGrammar(
                    constructSignature.Parameters,
                    hasBody: false,
                    constructEnvironment,
                    namespacePath,
                    isConstructor: true,
                    isAmbient: inAmbientContext || IsSourceFileAmbientContext);
                if (constructSignature.ReturnType is not null)
                {
                    CheckTypeGrammar(constructSignature.ReturnType, constructEnvironment, namespacePath, inAmbientContext);
                }

                break;
            case IndexSignatureSyntax indexSignature:
                CheckTypeGrammar(indexSignature.KeyType, environment, namespacePath, inAmbientContext);
                CheckTypeGrammar(indexSignature.ValueType, environment, namespacePath, inAmbientContext);
                break;
        }
    }

    private void CheckTypeGrammar(
        TypeSyntax type,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext = false)
    {
        switch (type)
        {
            case LiteralTypeSyntax literalType:
                CheckExpressionGrammar(
                    literalType.Literal,
                    environment,
                    namespacePath,
                    inAmbientContext);
                break;
            case TypeReferenceSyntax typeReference:
                CheckNameGrammar(typeReference.TypeName, environment, namespacePath);
                foreach (var typeArgument in typeReference.TypeArguments)
                {
                    CheckTypeGrammar(typeArgument, environment, namespacePath, inAmbientContext);
                }

                break;
            case ArrayTypeSyntax arrayType:
                CheckTypeGrammar(arrayType.ElementType, environment, namespacePath, inAmbientContext);
                break;
            case TupleTypeSyntax tupleType:
                foreach (var element in tupleType.Elements)
                {
                    CheckTypeGrammar(element, environment, namespacePath, inAmbientContext);
                }

                break;
            case UnionTypeSyntax unionType:
                foreach (var member in unionType.Types)
                {
                    CheckTypeGrammar(member, environment, namespacePath, inAmbientContext);
                }

                break;
            case IntersectionTypeSyntax intersectionType:
                foreach (var member in intersectionType.Types)
                {
                    CheckTypeGrammar(member, environment, namespacePath, inAmbientContext);
                }

                break;
            case ParenthesizedTypeSyntax parenthesizedType:
                CheckTypeGrammar(parenthesizedType.Type, environment, namespacePath, inAmbientContext);
                break;
            case ObjectTypeSyntax objectType:
                foreach (var member in objectType.Members)
                {
                    CheckTypeElementGrammar(
                        member,
                        environment,
                        namespacePath,
                        inAmbientContext: inAmbientContext);
                }

                break;
            case ConditionalTypeSyntax conditionalType:
                CheckTypeGrammar(conditionalType.CheckType, environment, namespacePath, inAmbientContext);
                CheckTypeGrammar(conditionalType.ExtendsType, environment, namespacePath, inAmbientContext);
                CheckTypeGrammar(
                    conditionalType.TrueType,
                    _resolver.CreateConditionalTrueGrammarEnvironment(conditionalType, environment),
                    namespacePath,
                    inAmbientContext);
                CheckTypeGrammar(conditionalType.FalseType, environment, namespacePath, inAmbientContext);
                break;
            case InferTypeSyntax inferType:
                CheckReservedTypeName(inferType.Name, 2368);
                if (inferType.Constraint is not null)
                {
                    CheckTypeGrammar(inferType.Constraint, environment, namespacePath, inAmbientContext);
                }

                break;
            case MappedTypeSyntax mappedType:
                CheckReservedTypeName(mappedType.TypeParameterName, 2368);
                CheckTypeGrammar(mappedType.Constraint, environment, namespacePath, inAmbientContext);
                var mappedEnvironment = new Dictionary<string, TsType>(environment, StringComparer.Ordinal)
                {
                    [mappedType.TypeParameterName.Value] = new TypeParameterType(
                        mappedType.TypeParameterName.Value,
                        identity: mappedType),
                };
                if (mappedType.NameType is not null)
                {
                    CheckTypeGrammar(mappedType.NameType, mappedEnvironment, namespacePath, inAmbientContext);
                }

                if (mappedType.Type is not null)
                {
                    CheckTypeGrammar(mappedType.Type, mappedEnvironment, namespacePath, inAmbientContext);
                }

                break;
            case IndexedAccessTypeSyntax indexedAccessType:
                CheckTypeGrammar(indexedAccessType.ObjectType, environment, namespacePath, inAmbientContext);
                CheckTypeGrammar(indexedAccessType.IndexType, environment, namespacePath, inAmbientContext);
                break;
            case KeyOfTypeSyntax keyOfType:
                CheckTypeGrammar(keyOfType.Type, environment, namespacePath, inAmbientContext);
                break;
            case TypeOperatorSyntax typeOperator:
                CheckTypeGrammar(typeOperator.Type, environment, namespacePath, inAmbientContext);
                break;
            case TypeQuerySyntax typeQuery:
                CheckNameGrammar(typeQuery.ExpressionName, environment, namespacePath);
                foreach (var typeArgument in typeQuery.TypeArguments)
                {
                    CheckTypeGrammar(typeArgument, environment, namespacePath, inAmbientContext);
                }

                break;
            case TypePredicateSyntax { Type: { } predicateType }:
                CheckTypeGrammar(predicateType, environment, namespacePath, inAmbientContext);
                break;
            case FunctionTypeSyntax functionType:
                var functionEnvironment = CheckTypeParametersGrammar(
                    functionType.TypeParameters,
                    environment,
                    namespacePath,
                    inAmbientContext);
                CheckParametersGrammar(
                    functionType.Parameters,
                    hasBody: false,
                    functionEnvironment,
                    namespacePath,
                    isConstructor: functionType.IsConstructor,
                    isAmbient: inAmbientContext || IsSourceFileAmbientContext);
                if (functionType.ReturnType is not null)
                {
                    CheckTypeGrammar(functionType.ReturnType, functionEnvironment, namespacePath, inAmbientContext);
                }

                break;
            case RestTypeSyntax restType:
                CheckTypeGrammar(restType.Type, environment, namespacePath, inAmbientContext);
                break;
            case OptionalTypeSyntax optionalType:
                CheckTypeGrammar(optionalType.Type, environment, namespacePath, inAmbientContext);
                break;
            case NamedTupleMemberSyntax namedTupleMember:
                CheckTypeGrammar(namedTupleMember.Type, environment, namespacePath, inAmbientContext);
                break;
            case ImportTypeSyntax importType:
                CheckImportTypeEsmCjsMismatch(importType);
                CheckTypeGrammar(importType.Argument, environment, namespacePath, inAmbientContext);
                if (importType.Attributes is not null)
                {
                    CheckTypeGrammar(importType.Attributes, environment, namespacePath, inAmbientContext);
                }

                foreach (var typeArgument in importType.TypeArguments)
                {
                    CheckTypeGrammar(typeArgument, environment, namespacePath, inAmbientContext);
                }

                break;
            case TemplateLiteralTypeSyntax templateLiteralType:
                foreach (var span in templateLiteralType.Spans)
                {
                    CheckTypeGrammar(span.Type, environment, namespacePath, inAmbientContext);
                }

                break;
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // resolveExternalModule (TS1542 branch for ImportType) and ast.HasResolutionModeOverride.
    // The parser represents import-type attributes as an ObjectTypeSyntax rather than an
    // ImportAttributesSyntax, so accept a valid `{ with: { "resolution-mode": ... } }`
    // shape before treating the usage as a CommonJS-to-ESM type import mismatch.
    private void CheckImportTypeEsmCjsMismatch(ImportTypeSyntax importType)
    {
        if (_module is null ||
            _linkContext is null ||
            _module.ImpliedNodeFormat == ModuleFormat.EsModule ||
            _linkContext.Options.Module is not ("node16" or "node18") ||
            HasImportTypeResolutionModeOverride(importType.Attributes))
        {
            return;
        }

        if (importType.Argument is not LiteralTypeSyntax
            {
                Literal: LiteralExpressionSyntax
                {
                    Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
                } literal,
            })
        {
            return;
        }

        _importTypeModuleResolver ??= new ModuleResolver(_linkContext.Options);
        var resolution = _importTypeModuleResolver.Resolve(_module.FilePath, literal.CookedValue);
        if (resolution is null)
        {
            return;
        }

        var target = _linkContext.GetModule(resolution.FilePath) ??
                     _linkContext.GetAmbientModule(literal.CookedValue);
        if (target is null ||
            target.ImpliedNodeFormat != ModuleFormat.EsModule ||
            !target.Syntax.IsExternalModule)
        {
            return;
        }

        Report(importType.Argument.Span, 1542, DiagnosticMessages.Format(1542));
    }

    private static bool HasImportTypeResolutionModeOverride(TypeSyntax? attributes)
        => GetImportTypeResolutionMode(attributes) != ModuleFormat.None;

    private static ModuleFormat GetImportTypeResolutionMode(TypeSyntax? attributes)
    {
        if (attributes is not ObjectTypeSyntax outerObject)
        {
            return ModuleFormat.None;
        }

        foreach (var outerMember in outerObject.Members)
        {
            if (outerMember is not PropertySignatureSyntax
                {
                    Name: IdentifierNameSyntax { Value: "with" },
                    Type: ObjectTypeSyntax attributeObject,
                })
            {
                continue;
            }

            foreach (var attribute in attributeObject.Members)
            {
                if (attribute is not PropertySignatureSyntax property ||
                    property.Type is not LiteralTypeSyntax
                    {
                        Literal: LiteralExpressionSyntax
                        {
                            Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
                        } value,
                    })
                {
                    continue;
                }

                var name = property.Name switch
                {
                    LiteralNameSyntax { Kind: SyntaxKind.StringLiteral } literalName =>
                        JsStringLiteralDecoder.DecodeQuoted(literalName.Source.Slice(literalName.Span)).Value,
                    IdentifierNameSyntax identifierName => identifierName.Value,
                    _ => null,
                };
                if (name == "resolution-mode" && value.CookedValue is "import" or "require")
                {
                    return value.CookedValue == "import" ? ModuleFormat.EsModule : ModuleFormat.CommonJs;
                }
            }
        }

        return ModuleFormat.None;
    }

    private void CheckExpressionGrammar(
        ExpressionSyntax root,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext = false)
    {
        if (IsTriviallyGrammarCheckedExpression(root, 0))
        {
            return;
        }

        var stack = new Stack<(ExpressionSyntax Expression, IReadOnlyDictionary<string, TsType> Environment, bool InAmbientContext)>();
        stack.Push((root, environment, inAmbientContext));
        while (stack.Count > 0)
        {
            var (expression, currentEnvironment, currentAmbientContext) = stack.Pop();
            switch (expression)
            {
                case IdentifierExpressionSyntax or LiteralExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or
                    MetaPropertySyntax or RegularExpressionLiteralSyntax or OmittedExpressionSyntax or JsxTextSyntax or
                    JsxOpeningFragmentSyntax or JsxClosingFragmentSyntax:
                    break;
                case ComputedPropertyNameSyntax computedName:
                    stack.Push((computedName.Expression, currentEnvironment, currentAmbientContext));
                    break;
                case ParenthesizedExpressionSyntax parenthesizedExpression:
                    stack.Push((parenthesizedExpression.Expression, currentEnvironment, currentAmbientContext));
                    break;
                case PrefixUnaryExpressionSyntax prefixUnaryExpression:
                    stack.Push((prefixUnaryExpression.Operand, currentEnvironment, currentAmbientContext));
                    break;
                case PostfixUnaryExpressionSyntax postfixUnaryExpression:
                    stack.Push((postfixUnaryExpression.Operand, currentEnvironment, currentAmbientContext));
                    break;
                case BinaryExpressionSyntax binaryExpression:
                    stack.Push((binaryExpression.Right, currentEnvironment, currentAmbientContext));
                    stack.Push((binaryExpression.Left, currentEnvironment, currentAmbientContext));
                    break;
                case AssignmentExpressionSyntax assignmentExpression:
                    stack.Push((assignmentExpression.Right, currentEnvironment, currentAmbientContext));
                    if (assignmentExpression.OperatorToken == SyntaxKind.EqualsToken &&
                        assignmentExpression.Left is ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax)
                    {
                        PushDestructuringPatternGrammar(
                            assignmentExpression.Left,
                            currentEnvironment,
                            currentAmbientContext,
                            stack);
                    }
                    else
                    {
                        stack.Push((assignmentExpression.Left, currentEnvironment, currentAmbientContext));
                    }

                    break;
                case ConditionalExpressionSyntax conditionalExpression:
                    stack.Push((conditionalExpression.WhenFalse, currentEnvironment, currentAmbientContext));
                    stack.Push((conditionalExpression.WhenTrue, currentEnvironment, currentAmbientContext));
                    stack.Push((conditionalExpression.Condition, currentEnvironment, currentAmbientContext));
                    break;
                case CallExpressionSyntax callExpression:
                    foreach (var typeArgument in callExpression.TypeArguments)
                    {
                        CheckTypeGrammar(typeArgument, currentEnvironment, namespacePath, currentAmbientContext);
                    }

                    for (var i = callExpression.Arguments.Count - 1; i >= 0; i--)
                    {
                        stack.Push((callExpression.Arguments[i], currentEnvironment, currentAmbientContext));
                    }

                    stack.Push((callExpression.Expression, currentEnvironment, currentAmbientContext));
                    break;
                case NewExpressionSyntax newExpression:
                    foreach (var typeArgument in newExpression.TypeArguments)
                    {
                        CheckTypeGrammar(typeArgument, currentEnvironment, namespacePath, currentAmbientContext);
                    }

                    for (var i = newExpression.Arguments.Count - 1; i >= 0; i--)
                    {
                        stack.Push((newExpression.Arguments[i], currentEnvironment, currentAmbientContext));
                    }

                    stack.Push((newExpression.Expression, currentEnvironment, currentAmbientContext));
                    break;
                case PropertyAccessExpressionSyntax propertyAccess:
                    stack.Push((propertyAccess.Expression, currentEnvironment, currentAmbientContext));
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    stack.Push((elementAccess.ArgumentExpression, currentEnvironment, currentAmbientContext));
                    stack.Push((elementAccess.Expression, currentEnvironment, currentAmbientContext));
                    break;
                case ArrayLiteralExpressionSyntax arrayLiteral:
                    for (var i = arrayLiteral.Elements.Count - 1; i >= 0; i--)
                    {
                        stack.Push((arrayLiteral.Elements[i], currentEnvironment, currentAmbientContext));
                    }

                    break;
                case ObjectLiteralExpressionSyntax objectLiteral:
                    CheckObjectLiteralGrammar(
                        objectLiteral,
                        currentEnvironment,
                        namespacePath,
                        currentAmbientContext,
                        stack);
                    break;
                case TemplateExpressionSyntax templateExpression:
                    for (var i = templateExpression.Spans.Count - 1; i >= 0; i--)
                    {
                        stack.Push((templateExpression.Spans[i].Expression, currentEnvironment, currentAmbientContext));
                    }

                    break;
                case TaggedTemplateExpressionSyntax taggedTemplate:
                    foreach (var typeArgument in taggedTemplate.TypeArguments)
                    {
                        CheckTypeGrammar(typeArgument, currentEnvironment, namespacePath, currentAmbientContext);
                    }

                    stack.Push((taggedTemplate.Template, currentEnvironment, currentAmbientContext));
                    stack.Push((taggedTemplate.Tag, currentEnvironment, currentAmbientContext));
                    break;
                case ArrowFunctionSyntax arrowFunction:
                    var arrowFilePath = _sourceFile.Source.FilePath;
                    if (arrowFunction.TypeParameters.Count == 1 &&
                        !arrowFunction.HasTrailingTypeParameterComma &&
                        arrowFunction.TypeParameters[0].Constraint is null &&
                        (arrowFilePath.EndsWith(".mts", StringComparison.Ordinal) ||
                         arrowFilePath.EndsWith(".cts", StringComparison.Ordinal)))
                    {
                        // Provenance: pinned internal/checker/grammarchecks.go checkGrammarArrowFunction.
                        Report(
                            arrowFunction.TypeParameters[0].Span,
                            7060,
                            DiagnosticMessages.Format(7060));
                    }

                    var arrowEnvironment = CheckTypeParametersGrammar(
                        arrowFunction.TypeParameters,
                        currentEnvironment,
                        namespacePath,
                        currentAmbientContext);
                    CheckParametersGrammar(
                        arrowFunction.Parameters,
                        hasBody: true,
                        arrowEnvironment,
                        namespacePath,
                        isArrow: true,
                        isAmbient: currentAmbientContext);
                    ReportUseStrictParameterListGrammar(
                        arrowFunction.Parameters,
                        arrowFunction.Body as BlockSyntax);
                    if (arrowFunction.ReturnType is not null)
                    {
                        CheckTypeGrammar(
                            arrowFunction.ReturnType,
                            arrowEnvironment,
                            namespacePath,
                            currentAmbientContext);
                    }

                    if (arrowFunction.Body is BlockSyntax arrowBlock)
                    {
                        if (currentAmbientContext)
                        {
                            Report(arrowBlock.Span, 1183, DiagnosticMessages.Format(1183));
                        }

                        CheckStatementsGrammar(
                            arrowBlock.Statements,
                            arrowEnvironment,
                            namespacePath,
                            inAmbientContext: currentAmbientContext,
                            ambientState: new AmbientStatementState
                            {
                                HasReportedStatementError = currentAmbientContext,
                            });
                    }
                    else if (arrowFunction.Body is ExpressionSyntax arrowExpression)
                    {
                        stack.Push((arrowExpression, arrowEnvironment, currentAmbientContext));
                    }

                    break;
                case FunctionExpressionSyntax functionExpression:
                    CheckFunctionDeclarationGrammar(
                        functionExpression.Declaration,
                        currentEnvironment,
                        namespacePath,
                        currentAmbientContext);
                    break;
                case ClassExpressionSyntax classExpression:
                    CheckClassLikeGrammar(
                        classExpression.Name,
                        classExpression.TypeParameters,
                        classExpression.HeritageClauses,
                        classExpression.Members,
                        classExpression.Decorators,
                        currentEnvironment,
                        namespacePath,
                        inAmbientContext: currentAmbientContext);
                    break;
                case AsExpressionSyntax asExpression:
                    CheckTypeGrammar(asExpression.Type, currentEnvironment, namespacePath, currentAmbientContext);
                    stack.Push((asExpression.Expression, currentEnvironment, currentAmbientContext));
                    break;
                case NonNullExpressionSyntax nonNullExpression:
                    stack.Push((nonNullExpression.Expression, currentEnvironment, currentAmbientContext));
                    break;
                case InstantiationExpressionSyntax instantiationExpression:
                    foreach (var typeArgument in instantiationExpression.TypeArguments)
                    {
                        CheckTypeGrammar(typeArgument, currentEnvironment, namespacePath, currentAmbientContext);
                    }

                    stack.Push((instantiationExpression.Expression, currentEnvironment, currentAmbientContext));
                    break;
                case TypeAssertionExpressionSyntax typeAssertion:
                    CheckTypeGrammar(typeAssertion.Type, currentEnvironment, namespacePath, currentAmbientContext);
                    stack.Push((typeAssertion.Expression, currentEnvironment, currentAmbientContext));
                    break;
                case YieldExpressionSyntax { Expression: { } yieldExpression }:
                    stack.Push((yieldExpression, currentEnvironment, currentAmbientContext));
                    break;
                case SpreadElementSyntax spreadElement:
                    stack.Push((spreadElement.Expression, currentEnvironment, currentAmbientContext));
                    break;
                case JsxAttributesSyntax jsxAttributes:
                    CheckJsxAttributesGrammar(
                        jsxAttributes,
                        currentEnvironment,
                        namespacePath,
                        currentAmbientContext,
                        stack);
                    break;
                case JsxOpeningElementSyntax jsxOpeningElement:
                    CheckJsxOpeningElementGrammar(
                        jsxOpeningElement,
                        currentEnvironment,
                        namespacePath,
                        currentAmbientContext,
                        stack);
                    break;
                case JsxSelfClosingElementSyntax jsxSelfClosingElement:
                    CheckJsxOpeningElementGrammar(
                        jsxSelfClosingElement.TagName,
                        jsxSelfClosingElement.TypeArguments,
                        jsxSelfClosingElement.Attributes,
                        currentEnvironment,
                        namespacePath,
                        currentAmbientContext,
                        stack);
                    break;
                case JsxClosingElementSyntax jsxClosingElement:
                    stack.Push((jsxClosingElement.TagName, currentEnvironment, currentAmbientContext));
                    break;
                case JsxElementSyntax jsxElement:
                    CheckJsxOpeningElementGrammar(
                        jsxElement.OpeningElement,
                        currentEnvironment,
                        namespacePath,
                        currentAmbientContext,
                        stack);
                    for (var i = jsxElement.Children.Count - 1; i >= 0; i--)
                    {
                        stack.Push((jsxElement.Children[i], currentEnvironment, currentAmbientContext));
                    }

                    stack.Push((jsxElement.ClosingElement, currentEnvironment, currentAmbientContext));
                    break;
                case JsxFragmentSyntax jsxFragment:
                    for (var i = jsxFragment.Children.Count - 1; i >= 0; i--)
                    {
                        stack.Push((jsxFragment.Children[i], currentEnvironment, currentAmbientContext));
                    }

                    break;
                case JsxExpressionSyntax { Expression: { } jsxExpression }:
                    stack.Push((jsxExpression, currentEnvironment, currentAmbientContext));
                    break;
                case QualifiedNameSyntax qualifiedName:
                    stack.Push((qualifiedName.Left, currentEnvironment, currentAmbientContext));
                    break;
            }
        }
    }

    private void CheckInvalidSuperExpressions(ExpressionSyntax expression, bool allowDirectSuper)
    {
        switch (expression)
        {
            case SuperExpressionSyntax superExpression:
                if (!allowDirectSuper)
                {
                    Report(superExpression.Span, 1034, DiagnosticMessages.Format(1034));
                }

                return;
            case ParenthesizedExpressionSyntax parenthesized:
                CheckInvalidSuperExpressions(parenthesized.Expression, allowDirectSuper: false);
                return;
            case AsExpressionSyntax asExpression:
                CheckInvalidSuperExpressions(asExpression.Expression, allowDirectSuper: false);
                return;
            case TypeAssertionExpressionSyntax typeAssertion:
                CheckInvalidSuperExpressions(typeAssertion.Expression, allowDirectSuper: false);
                return;
            case NonNullExpressionSyntax nonNull:
                CheckInvalidSuperExpressions(nonNull.Expression, allowDirectSuper: false);
                return;
            case InstantiationExpressionSyntax instantiation:
                CheckInvalidSuperExpressions(instantiation.Expression, allowDirectSuper: false);
                return;
            case CallExpressionSyntax call:
                CheckInvalidSuperExpressions(call.Expression, allowDirectSuper: true);
                foreach (var argument in call.Arguments)
                {
                    CheckInvalidSuperExpressions(argument, allowDirectSuper: false);
                }

                return;
            case NewExpressionSyntax newExpression:
                CheckInvalidSuperExpressions(newExpression.Expression, allowDirectSuper: false);
                foreach (var argument in newExpression.Arguments)
                {
                    CheckInvalidSuperExpressions(argument, allowDirectSuper: false);
                }

                return;
            case PropertyAccessExpressionSyntax propertyAccess:
                CheckInvalidSuperExpressions(propertyAccess.Expression, allowDirectSuper: true);
                return;
            case ElementAccessExpressionSyntax elementAccess:
                CheckInvalidSuperExpressions(elementAccess.Expression, allowDirectSuper: true);
                CheckInvalidSuperExpressions(elementAccess.ArgumentExpression, allowDirectSuper: false);
                return;
            case BinaryExpressionSyntax binary:
                CheckInvalidSuperExpressions(binary.Left, allowDirectSuper: false);
                CheckInvalidSuperExpressions(binary.Right, allowDirectSuper: false);
                return;
            case AssignmentExpressionSyntax assignment:
                CheckInvalidSuperExpressions(assignment.Left, allowDirectSuper: false);
                CheckInvalidSuperExpressions(assignment.Right, allowDirectSuper: false);
                return;
            case ConditionalExpressionSyntax conditional:
                CheckInvalidSuperExpressions(conditional.Condition, allowDirectSuper: false);
                CheckInvalidSuperExpressions(conditional.WhenTrue, allowDirectSuper: false);
                CheckInvalidSuperExpressions(conditional.WhenFalse, allowDirectSuper: false);
                return;
            case PrefixUnaryExpressionSyntax prefix:
                CheckInvalidSuperExpressions(prefix.Operand, allowDirectSuper: false);
                return;
            case PostfixUnaryExpressionSyntax postfix:
                CheckInvalidSuperExpressions(postfix.Operand, allowDirectSuper: false);
                return;
            case SpreadElementSyntax spread:
                CheckInvalidSuperExpressions(spread.Expression, allowDirectSuper: false);
                return;
            case YieldExpressionSyntax { Expression: { } yielded }:
                CheckInvalidSuperExpressions(yielded, allowDirectSuper: false);
                return;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements)
                {
                    CheckInvalidSuperExpressions(element, allowDirectSuper: false);
                }

                return;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var member in objectLiteral.Properties)
                {
                    switch (member)
                    {
                        case PropertyAssignmentSyntax propertyAssignment:
                            if (propertyAssignment.Name is ComputedPropertyNameSyntax propertyComputedName)
                            {
                                CheckInvalidSuperExpressions(propertyComputedName.Expression, allowDirectSuper: false);
                            }

                            CheckInvalidSuperExpressions(propertyAssignment.Initializer, allowDirectSuper: false);
                            break;
                        case ShorthandPropertyAssignmentSyntax { Initializer: { } shorthandInitializer }:
                            CheckInvalidSuperExpressions(shorthandInitializer, allowDirectSuper: false);
                            break;
                        case SpreadAssignmentSyntax spreadAssignment:
                            CheckInvalidSuperExpressions(spreadAssignment.Expression, allowDirectSuper: false);
                            break;
                        case MethodDeclarationSyntax method:
                            if (method.Name is ComputedPropertyNameSyntax methodComputedName)
                            {
                                CheckInvalidSuperExpressions(methodComputedName.Expression, allowDirectSuper: false);
                            }

                            break;
                        case GetAccessorDeclarationSyntax getter:
                            if (getter.Name is ComputedPropertyNameSyntax getterComputedName)
                            {
                                CheckInvalidSuperExpressions(getterComputedName.Expression, allowDirectSuper: false);
                            }

                            break;
                        case SetAccessorDeclarationSyntax setter:
                            if (setter.Name is ComputedPropertyNameSyntax setterComputedName)
                            {
                                CheckInvalidSuperExpressions(setterComputedName.Expression, allowDirectSuper: false);
                            }

                            break;
                    }
                }

                return;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans)
                {
                    CheckInvalidSuperExpressions(span.Expression, allowDirectSuper: false);
                }

                return;
            case TaggedTemplateExpressionSyntax tagged:
                CheckInvalidSuperExpressions(tagged.Tag, allowDirectSuper: false);
                CheckInvalidSuperExpressions(tagged.Template, allowDirectSuper: false);
                return;
            case ArrowFunctionSyntax arrow:
                foreach (var parameter in arrow.Parameters)
                {
                    if (parameter.Initializer is not null)
                    {
                        CheckInvalidSuperExpressions(parameter.Initializer, allowDirectSuper: false);
                    }
                }

                if (arrow.Body is ExpressionSyntax arrowExpression)
                {
                    CheckInvalidSuperExpressions(arrowExpression, allowDirectSuper: false);
                }

                return;
            case ClassExpressionSyntax classExpression:
                foreach (var heritageClause in classExpression.HeritageClauses)
                {
                    foreach (var heritageType in heritageClause.Types)
                    {
                        CheckInvalidSuperExpressions(heritageType.Expression, allowDirectSuper: false);
                    }
                }

                return;
            case JsxExpressionSyntax { Expression: { } jsxExpression }:
                CheckInvalidSuperExpressions(jsxExpression, allowDirectSuper: false);
                return;
            case JsxElementSyntax jsxElement:
                CheckInvalidSuperExpressions(jsxElement.OpeningElement, allowDirectSuper: false);
                foreach (var child in jsxElement.Children)
                {
                    CheckInvalidSuperExpressions(child, allowDirectSuper: false);
                }

                CheckInvalidSuperExpressions(jsxElement.ClosingElement, allowDirectSuper: false);
                return;
            case JsxFragmentSyntax jsxFragment:
                foreach (var child in jsxFragment.Children)
                {
                    CheckInvalidSuperExpressions(child, allowDirectSuper: false);
                }

                return;
            case JsxOpeningElementSyntax jsxOpening:
                CheckInvalidSuperExpressions(jsxOpening.TagName, allowDirectSuper: false);
                CheckInvalidSuperExpressions(jsxOpening.Attributes, allowDirectSuper: false);
                return;
            case JsxSelfClosingElementSyntax jsxSelfClosing:
                CheckInvalidSuperExpressions(jsxSelfClosing.TagName, allowDirectSuper: false);
                CheckInvalidSuperExpressions(jsxSelfClosing.Attributes, allowDirectSuper: false);
                return;
            case JsxClosingElementSyntax jsxClosing:
                CheckInvalidSuperExpressions(jsxClosing.TagName, allowDirectSuper: false);
                return;
            case JsxAttributesSyntax jsxAttributes:
                foreach (var attribute in jsxAttributes.Properties)
                {
                    switch (attribute)
                    {
                        case JsxAttributeSyntax { Initializer: { } initializer }:
                            CheckInvalidSuperExpressions(initializer, allowDirectSuper: false);
                            break;
                        case JsxSpreadAttributeSyntax spreadAttribute:
                            CheckInvalidSuperExpressions(spreadAttribute.Expression, allowDirectSuper: false);
                            break;
                    }
                }

                return;
        }
    }

    private static bool IsTriviallyGrammarCheckedExpression(ExpressionSyntax expression, int depth)
    {
        if (depth > 16)
        {
            return false;
        }

        switch (expression)
        {
            case IdentifierExpressionSyntax or LiteralExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or
                MetaPropertySyntax or RegularExpressionLiteralSyntax or OmittedExpressionSyntax or JsxTextSyntax or
                JsxOpeningFragmentSyntax or JsxClosingFragmentSyntax:
                return true;
            case ParenthesizedExpressionSyntax parenthesized:
                return IsTriviallyGrammarCheckedExpression(parenthesized.Expression, depth + 1);
            case PrefixUnaryExpressionSyntax prefix:
                return IsTriviallyGrammarCheckedExpression(prefix.Operand, depth + 1);
            case PostfixUnaryExpressionSyntax postfix:
                return IsTriviallyGrammarCheckedExpression(postfix.Operand, depth + 1);
            case NonNullExpressionSyntax nonNull:
                return IsTriviallyGrammarCheckedExpression(nonNull.Expression, depth + 1);
            case SpreadElementSyntax spread:
                return IsTriviallyGrammarCheckedExpression(spread.Expression, depth + 1);
            case ArrayLiteralExpressionSyntax array:
                for (var i = 0; i < array.Elements.Count; i++)
                {
                    if (!IsTriviallyGrammarCheckedExpression(array.Elements[i], depth + 1))
                    {
                        return false;
                    }
                }

                return true;
            case ObjectLiteralExpressionSyntax objectLiteral:
                for (var i = 0; i < objectLiteral.Properties.Count; i++)
                {
                    switch (objectLiteral.Properties[i])
                    {
                        case PropertyAssignmentSyntax
                        {
                            Name: IdentifierNameSyntax or LiteralNameSyntax,
                        } propertyAssignment:
                            if (!IsTriviallyGrammarCheckedExpression(propertyAssignment.Initializer, depth + 1))
                            {
                                return false;
                            }

                            break;
                        case ShorthandPropertyAssignmentSyntax { Initializer: { } shorthandInitializer }:
                            if (!IsTriviallyGrammarCheckedExpression(shorthandInitializer, depth + 1))
                            {
                                return false;
                            }

                            break;
                        case ShorthandPropertyAssignmentSyntax:
                            break;
                        case SpreadAssignmentSyntax spreadAssignment:
                            if (!IsTriviallyGrammarCheckedExpression(spreadAssignment.Expression, depth + 1))
                            {
                                return false;
                            }

                            break;
                        default:
                            return false;
                    }
                }

                return true;
            default:
                return false;
        }
    }

    private void CheckObjectLiteralGrammar(
        ObjectLiteralExpressionSyntax objectLiteral,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext,
        Stack<(ExpressionSyntax Expression, IReadOnlyDictionary<string, TsType> Environment, bool InAmbientContext)> stack)
    {
        foreach (var property in objectLiteral.Properties)
        {
            // Provenance: pinned typescript-go internal/checker/grammarchecks.go
            // checkGrammarMethod reports TS1005 at node.End()-1 when an object-literal
            // method has no body.
            if (property is MethodDeclarationSyntax { Body: null } bodylessMethod)
            {
                var errorStart = Math.Max(bodylessMethod.Span.Start, bodylessMethod.Span.End - 1);
                Report(new TextSpan(errorStart, 1), 1005, DiagnosticMessages.Format(1005, "{"));
            }

            switch (property)
            {
                case PropertyAssignmentSyntax propertyAssignment:
                    CheckNameGrammar(propertyAssignment.Name, environment, namespacePath);
                    CheckComputedPropertyNameCommaGrammar(propertyAssignment.Name);
                    stack.Push((propertyAssignment.Initializer, environment, inAmbientContext));
                    break;
                case ShorthandPropertyAssignmentSyntax { Initializer: { } shorthandInitializer }:
                    stack.Push((shorthandInitializer, environment, inAmbientContext));
                    break;
                case SpreadAssignmentSyntax spreadAssignment:
                    stack.Push((spreadAssignment.Expression, environment, inAmbientContext));
                    break;
                case ClassElementSyntax classElement:
                    CheckClassElementGrammar(classElement, environment, namespacePath, inAmbientContext);
                    break;
            }
        }
    }

    private static void PushDestructuringPatternGrammar(
        ExpressionSyntax pattern,
        IReadOnlyDictionary<string, TsType> environment,
        bool inAmbientContext,
        Stack<(ExpressionSyntax Expression, IReadOnlyDictionary<string, TsType> Environment, bool InAmbientContext)> stack)
    {
        while (pattern is ParenthesizedExpressionSyntax parenthesized)
        {
            pattern = parenthesized.Expression;
        }

        if (pattern is BinaryExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } binaryDefault)
        {
            PushDestructuringPatternGrammar(binaryDefault.Left, environment, inAmbientContext, stack);
            stack.Push((binaryDefault.Right, environment, inAmbientContext));
            return;
        }

        if (pattern is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignmentDefault)
        {
            PushDestructuringPatternGrammar(assignmentDefault.Left, environment, inAmbientContext, stack);
            stack.Push((assignmentDefault.Right, environment, inAmbientContext));
            return;
        }

        if (pattern is ObjectLiteralExpressionSyntax objectPattern)
        {
            foreach (var property in objectPattern.Properties)
            {
                switch (property)
                {
                    case PropertyAssignmentSyntax assignment:
                        if (assignment.Name is ComputedPropertyNameSyntax computedName)
                        {
                            stack.Push((computedName.Expression, environment, inAmbientContext));
                        }

                        PushDestructuringPatternGrammar(
                            assignment.Initializer,
                            environment,
                            inAmbientContext,
                            stack);
                        break;
                    case ShorthandPropertyAssignmentSyntax { Initializer: { } initializer }:
                        stack.Push((initializer, environment, inAmbientContext));
                        break;
                    case SpreadAssignmentSyntax spread:
                        PushDestructuringPatternGrammar(
                            spread.Expression,
                            environment,
                            inAmbientContext,
                            stack);
                        break;
                }
            }

            return;
        }

        if (pattern is ArrayLiteralExpressionSyntax arrayPattern)
        {
            foreach (var element in arrayPattern.Elements)
            {
                if (element is OmittedExpressionSyntax)
                {
                    continue;
                }

                PushDestructuringPatternGrammar(
                    element is SpreadElementSyntax spread ? spread.Expression : element,
                    environment,
                    inAmbientContext,
                    stack);
            }

            return;
        }

        stack.Push((pattern, environment, inAmbientContext));
    }

    private void CheckJsxAttributesGrammar(
        JsxAttributesSyntax attributes,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext,
        Stack<(ExpressionSyntax Expression, IReadOnlyDictionary<string, TsType> Environment, bool InAmbientContext)> stack)
    {
        foreach (var property in attributes.Properties)
        {
            switch (property)
            {
                case JsxAttributeSyntax jsxAttribute:
                    CheckNameGrammar(jsxAttribute.Name, environment, namespacePath);
                    if (jsxAttribute.Initializer is not null)
                    {
                        stack.Push((jsxAttribute.Initializer, environment, inAmbientContext));
                    }

                    break;
                case JsxSpreadAttributeSyntax jsxSpreadAttribute:
                    stack.Push((jsxSpreadAttribute.Expression, environment, inAmbientContext));
                    break;
            }
        }
    }

    private void CheckJsxOpeningElementGrammar(
        JsxOpeningElementSyntax openingElement,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext,
        Stack<(ExpressionSyntax Expression, IReadOnlyDictionary<string, TsType> Environment, bool InAmbientContext)> stack)
    {
        CheckJsxOpeningElementGrammar(
            openingElement.TagName,
            openingElement.TypeArguments,
            openingElement.Attributes,
            environment,
            namespacePath,
            inAmbientContext,
            stack);
    }

    private void CheckJsxOpeningElementGrammar(
        ExpressionSyntax tagName,
        IReadOnlyList<TypeSyntax> typeArguments,
        JsxAttributesSyntax attributes,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext,
        Stack<(ExpressionSyntax Expression, IReadOnlyDictionary<string, TsType> Environment, bool InAmbientContext)> stack)
    {
        stack.Push((tagName, environment, inAmbientContext));
        foreach (var typeArgument in typeArguments)
        {
            CheckTypeGrammar(typeArgument, environment, namespacePath, inAmbientContext);
        }

        CheckJsxAttributesGrammar(attributes, environment, namespacePath, inAmbientContext, stack);
    }
}
