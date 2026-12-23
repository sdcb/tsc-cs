using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private void CheckClassDeclarations()
    {
        CheckInterfaceMethodImplicitAnyReturnTypes(_sourceFile.Statements);

        if (_module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (var statement in _sourceFile.Statements)
        {
            CheckClassDeclarationStatement(statement, [], inAmbientContext: false);
        }
    }

    private void CheckInterfaceMethodImplicitAnyReturnTypes(IReadOnlyList<StatementSyntax> statements)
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
                    foreach (var method in interfaceDeclaration.Members.OfType<MethodSignatureSyntax>())
                    {
                        if (method.ReturnType is not null || method.AccessorKind == AccessorKind.Set)
                        {
                            continue;
                        }

                        Report(
                            method.Name.Span,
                            7010,
                            DiagnosticMessages.Format(7010, method.Name.Value, "any"));
                    }

                    break;
                case ModuleDeclarationSyntax { ModuleBlock: { } moduleBlock }:
                    CheckInterfaceMethodImplicitAnyReturnTypes(moduleBlock.Statements);
                    break;
            }
        }
    }

    private void CheckClassStaticBlocks(ClassDeclarationSyntax classDeclaration)
    {
        var staticBlocks = classDeclaration.Members.OfType<ClassStaticBlockDeclarationSyntax>().ToArray();
        if (staticBlocks.Length == 0)
        {
            return;
        }

        ObjectType? staticType = null;
        if (classDeclaration.Name is { } className)
        {
            var environment = _resolver.CreateTypeArgumentMap(classDeclaration.TypeParameters);
            var staticProperties = classDeclaration.Members
                .OfType<PropertyDeclarationSyntax>()
                .Where(static property => (property.Modifiers & SyntaxModifiers.Static) != 0)
                .Select(property => new TsProperty(
                    Unquote(property.Name.Value),
                    property.Type is null ? PrimitiveType.Any : _resolver.ResolveType(property.Type, environment),
                    property.IsOptional,
                    (property.Modifiers & SyntaxModifiers.Readonly) != 0))
                .ToArray();
            staticType = new ObjectType(
                $"typeof {className.Value}",
                () => staticProperties,
                environment);
        }

        foreach (var staticBlock in staticBlocks)
        {
            // Each block uses the class static `this` type but has its own control-flow state.
            _flow = _flow.Clone();
            var previousThis = _currentThisType;
            var previousStaticBlockClass = _currentStaticBlockClass;
            var previousStaticBlockControlContext = _inStaticBlockControlContext;
            var previousEnumMemberInitializerContext = _inEnumMemberInitializerContext;
            _currentThisType = staticType ?? previousThis;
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
        if (_currentStaticBlockClass is not { Name: { } className } ||
            !access.Name.Value.StartsWith('#'))
        {
            return;
        }

        var type = TypeRelations.Materialize(expressionType);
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

    private void CheckClassDeclarationStatement(
        StatementSyntax statement,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext)
    {
        switch (statement)
        {
            case ClassDeclarationSyntax classDeclaration:
                CheckClassFunctionDeclarationMerge(classDeclaration, namespacePath, inAmbientContext);
                var classSymbol = ResolveClassSymbol(namespacePath, classDeclaration);
                var pushedScopes = namespacePath.Count == 0 ? 0 : _resolver.PushNamespaceScopes(namespacePath);
                try
                {
                    CheckClassDeclaration(classDeclaration, classSymbol);
                }
                finally
                {
                    if (pushedScopes > 0)
                    {
                        _resolver.PopNamespaceScopes(pushedScopes);
                    }
                }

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

    private void CheckClassDeclaration(ClassDeclarationSyntax declaration, ClassSymbol? classSymbol)
    {
        CheckClassDecorators(declaration.Decorators);
        if ((declaration.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
        {
            return;
        }

        CheckInstanceFieldInitializerScoping(declaration);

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
            CheckFunctionDeclaration(function, typeEnvironment, thisType: instanceType);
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
        CollectAbstractMembers(baseClassSymbol.Declaration, abstractMembers, new HashSet<ClassDeclarationSyntax>(ReferenceEqualityComparer.Instance));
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
