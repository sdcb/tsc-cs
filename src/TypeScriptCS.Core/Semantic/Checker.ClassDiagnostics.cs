using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly HashSet<ClassDeclarationSyntax> _rewrittenClassScopeMissingMemberDeclarations =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);

    // Provenance: pinned typescript-go internal/checker/checker.go
    // onFailedToResolveSymbol / checkAndReportErrorForMissingPrefix. A bare identifier
    // that fails to resolve inside a class body suggests a matching static member
    // (TS2662) or, when the nearest non-arrow this container is an instance member,
    // a matching instance member (TS2663).
    private void RewriteClassScopeMissingMemberDiagnostics(ClassDeclarationSyntax declaration)
    {
        if ((declaration.Modifiers & SyntaxModifiers.Declare) != 0 ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            _diagnostics.Count == 0 ||
            !_rewrittenClassScopeMissingMemberDeclarations.Add(declaration))
        {
            return;
        }

        var className = declaration.Name?.Value;
        if (string.IsNullOrEmpty(className))
        {
            return;
        }

        var instanceAllowedByStart = new Dictionary<int, bool>();
        CollectClassMemberBodyIdentifiers(declaration, instanceAllowedByStart);
        if (instanceAllowedByStart.Count == 0)
        {
            return;
        }

        var diagnostics = _diagnostics.Diagnostics;
        HashSet<string>? staticMemberNames = null;
        HashSet<string>? instanceMemberNames = null;
        var replacements = new Dictionary<int, (int Code, string Message)>();
        var firstChanged = -1;
        for (var i = 0; i < diagnostics.Count; i++)
        {
            var diagnostic = diagnostics[i];
            if (diagnostic.Code is not (2304 or 2552) ||
                !instanceAllowedByStart.TryGetValue(diagnostic.Span.Start, out var allowInstance))
            {
                continue;
            }

            var name = _sourceFile.Source.ToString(diagnostic.Span);
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            staticMemberNames ??= CollectClassStaticMemberNames(declaration);
            if (staticMemberNames.Contains(name))
            {
                replacements[i] = (2662, DiagnosticMessages.Format(2662, name, className));
                firstChanged = firstChanged < 0 ? i : firstChanged;
                continue;
            }

            if (!allowInstance)
            {
                continue;
            }

            instanceMemberNames ??= CollectClassInstanceMemberNames(declaration);
            if (instanceMemberNames.Contains(name))
            {
                replacements[i] = (2663, DiagnosticMessages.Format(2663, name));
                firstChanged = firstChanged < 0 ? i : firstChanged;
            }
        }

        if (firstChanged < 0)
        {
            return;
        }

        var tail = new List<Diagnostic>(diagnostics.Count - firstChanged);
        for (var i = firstChanged; i < diagnostics.Count; i++)
        {
            var diagnostic = diagnostics[i];
            if (!string.Equals(diagnostic.FilePath, _sourceFile.Source.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            tail.Add(replacements.TryGetValue(i, out var replacement)
                ? diagnostic with { Code = replacement.Code, Message = replacement.Message }
                : diagnostic);
        }

        _diagnostics.Truncate(firstChanged);
        foreach (var diagnostic in tail)
        {
            _diagnostics.Report(
                _sourceFile.Source,
                diagnostic.Span,
                diagnostic.Severity,
                diagnostic.Code,
                diagnostic.Message);
        }
    }

    private HashSet<string> CollectClassStaticMemberNames(ClassDeclarationSyntax declaration)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var environment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
        var staticType = TypeRelations.Materialize(ResolveClassStaticThisType(declaration, environment));
        if (staticType is ObjectType objectType)
        {
            foreach (var property in objectType.Properties)
            {
                names.Add(property.Name);
            }
        }

        return names;
    }

    private HashSet<string> CollectClassInstanceMemberNames(ClassDeclarationSyntax declaration)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        ClassSymbol? classSymbol = null;
        if (declaration.Name is { } name)
        {
            if (_types.TryGetValue(name.Value, out var typeSymbol) &&
                typeSymbol is ClassSymbol candidate &&
                ReferenceEquals(candidate.Declaration, declaration))
            {
                classSymbol = candidate;
            }
            else if (TryLookupValueIncludingGlobals(name.Value, out var valueSymbol) &&
                     valueSymbol.DeclarationTypeSymbol is ClassSymbol resolved)
            {
                classSymbol = resolved;
            }
        }

        if (classSymbol is not null &&
            TypeRelations.Materialize(classSymbol.Type) is ObjectType instanceType)
        {
            foreach (var property in instanceType.Properties)
            {
                names.Add(property.Name);
            }
        }

        return names;
    }

    private static bool IsStaticClassElement(ClassElementSyntax member) => member switch
    {
        MethodDeclarationSyntax method => (method.Modifiers & SyntaxModifiers.Static) != 0,
        GetAccessorDeclarationSyntax getter => (getter.Modifiers & SyntaxModifiers.Static) != 0,
        SetAccessorDeclarationSyntax setter => (setter.Modifiers & SyntaxModifiers.Static) != 0,
        PropertyDeclarationSyntax property => (property.Modifiers & SyntaxModifiers.Static) != 0,
        ClassStaticBlockDeclarationSyntax => true,
        _ => false,
    };

    private void CollectClassMemberBodyIdentifiers(
        ClassDeclarationSyntax declaration,
        Dictionary<int, bool> instanceAllowedByStart)
    {
        foreach (var member in declaration.Members)
        {
            var allowInstance = !IsStaticClassElement(member);
            switch (member)
            {
                case MethodDeclarationSyntax { Body: { } methodBody }:
                    CollectClassBodyIdentifiers(methodBody, allowInstance, instanceAllowedByStart);
                    break;
                case ConstructorDeclarationSyntax { Body: { } constructorBody }:
                    CollectClassBodyIdentifiers(constructorBody, allowInstance, instanceAllowedByStart);
                    break;
                case GetAccessorDeclarationSyntax { Body: { } getterBody }:
                    CollectClassBodyIdentifiers(getterBody, allowInstance, instanceAllowedByStart);
                    break;
                case SetAccessorDeclarationSyntax { Body: { } setterBody }:
                    CollectClassBodyIdentifiers(setterBody, allowInstance, instanceAllowedByStart);
                    break;
                case ClassStaticBlockDeclarationSyntax { Body: { } staticBlockBody }:
                    CollectClassBodyIdentifiers(staticBlockBody, allowInstance, instanceAllowedByStart);
                    break;
                case PropertyDeclarationSyntax { Initializer: { } initializer }:
                    CollectClassExpressionIdentifiers(initializer, allowInstance, instanceAllowedByStart);
                    break;
            }
        }
    }

    private static void CollectClassBodyIdentifiers(
        BlockSyntax block,
        bool allowInstance,
        Dictionary<int, bool> instanceAllowedByStart)
    {
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case BlockSyntax nestedBlock:
                    CollectClassBodyIdentifiers(nestedBlock, allowInstance, instanceAllowedByStart);
                    break;
                case ExpressionStatementSyntax expressionStatement:
                    CollectClassExpressionIdentifiers(expressionStatement.Expression, allowInstance, instanceAllowedByStart);
                    break;
                case ReturnStatementSyntax { Expression: { } returnExpression }:
                    CollectClassExpressionIdentifiers(returnExpression, allowInstance, instanceAllowedByStart);
                    break;
                case ThrowStatementSyntax throwStatement:
                    CollectClassExpressionIdentifiers(throwStatement.Expression, allowInstance, instanceAllowedByStart);
                    break;
                case VariableStatementSyntax variableStatement:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        if (declaration.Initializer is not null)
                        {
                            CollectClassExpressionIdentifiers(declaration.Initializer, allowInstance, instanceAllowedByStart);
                        }
                    }

                    break;
                case FunctionDeclarationSyntax { Body: { } nestedBody }:
                    // A nested non-arrow function is its own this container; only static
                    // members of the enclosing class remain eligible suggestions.
                    CollectClassBodyIdentifiers(nestedBody, allowInstance: false, instanceAllowedByStart);
                    break;
            }
        }
    }

    private static void CollectClassExpressionIdentifiers(
        ExpressionSyntax expression,
        bool allowInstance,
        Dictionary<int, bool> instanceAllowedByStart)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                instanceAllowedByStart.TryAdd(identifier.Span.Start, allowInstance);
                return;
            case ParenthesizedExpressionSyntax parenthesized:
                CollectClassExpressionIdentifiers(parenthesized.Expression, allowInstance, instanceAllowedByStart);
                return;
            case CallExpressionSyntax call:
                CollectClassExpressionIdentifiers(call.Expression, allowInstance, instanceAllowedByStart);
                foreach (var argument in call.Arguments)
                {
                    CollectClassExpressionIdentifiers(argument, allowInstance, instanceAllowedByStart);
                }

                return;
            case ArrowFunctionSyntax arrow:
                // Arrow functions capture their enclosing this container.
                foreach (var parameter in arrow.Parameters)
                {
                    if (parameter.Initializer is not null)
                    {
                        CollectClassExpressionIdentifiers(parameter.Initializer, allowInstance, instanceAllowedByStart);
                    }
                }

                if (arrow.Body is ExpressionSyntax arrowExpression)
                {
                    CollectClassExpressionIdentifiers(arrowExpression, allowInstance, instanceAllowedByStart);
                }
                else if (arrow.Body is BlockSyntax arrowBlock)
                {
                    CollectClassBodyIdentifiers(arrowBlock, allowInstance, instanceAllowedByStart);
                }

                return;
            case FunctionExpressionSyntax functionExpression:
                CollectClassFunctionIdentifiers(functionExpression.Declaration, allowInstance: false, instanceAllowedByStart);
                return;
            case PropertyAccessExpressionSyntax propertyAccess:
                CollectClassExpressionIdentifiers(propertyAccess.Expression, allowInstance, instanceAllowedByStart);
                return;
            case ElementAccessExpressionSyntax elementAccess:
                CollectClassExpressionIdentifiers(elementAccess.Expression, allowInstance, instanceAllowedByStart);
                CollectClassExpressionIdentifiers(elementAccess.ArgumentExpression, allowInstance, instanceAllowedByStart);
                return;
            case NewExpressionSyntax newExpression:
                CollectClassExpressionIdentifiers(newExpression.Expression, allowInstance, instanceAllowedByStart);
                foreach (var argument in newExpression.Arguments)
                {
                    CollectClassExpressionIdentifiers(argument, allowInstance, instanceAllowedByStart);
                }

                return;
            case BinaryExpressionSyntax binary:
                CollectClassExpressionIdentifiers(binary.Left, allowInstance, instanceAllowedByStart);
                CollectClassExpressionIdentifiers(binary.Right, allowInstance, instanceAllowedByStart);
                return;
            case AssignmentExpressionSyntax assignment:
                CollectClassExpressionIdentifiers(assignment.Left, allowInstance, instanceAllowedByStart);
                CollectClassExpressionIdentifiers(assignment.Right, allowInstance, instanceAllowedByStart);
                return;
            case ConditionalExpressionSyntax conditional:
                CollectClassExpressionIdentifiers(conditional.Condition, allowInstance, instanceAllowedByStart);
                CollectClassExpressionIdentifiers(conditional.WhenTrue, allowInstance, instanceAllowedByStart);
                CollectClassExpressionIdentifiers(conditional.WhenFalse, allowInstance, instanceAllowedByStart);
                return;
            case PrefixUnaryExpressionSyntax prefix:
                CollectClassExpressionIdentifiers(prefix.Operand, allowInstance, instanceAllowedByStart);
                return;
            case PostfixUnaryExpressionSyntax postfix:
                CollectClassExpressionIdentifiers(postfix.Operand, allowInstance, instanceAllowedByStart);
                return;
            case AsExpressionSyntax asExpression:
                CollectClassExpressionIdentifiers(asExpression.Expression, allowInstance, instanceAllowedByStart);
                return;
            case TypeAssertionExpressionSyntax typeAssertion:
                CollectClassExpressionIdentifiers(typeAssertion.Expression, allowInstance, instanceAllowedByStart);
                return;
            case NonNullExpressionSyntax nonNull:
                CollectClassExpressionIdentifiers(nonNull.Expression, allowInstance, instanceAllowedByStart);
                return;
            case InstantiationExpressionSyntax instantiation:
                CollectClassExpressionIdentifiers(instantiation.Expression, allowInstance, instanceAllowedByStart);
                return;
            case SpreadElementSyntax spread:
                CollectClassExpressionIdentifiers(spread.Expression, allowInstance, instanceAllowedByStart);
                return;
            case YieldExpressionSyntax { Expression: { } yielded }:
                CollectClassExpressionIdentifiers(yielded, allowInstance, instanceAllowedByStart);
                return;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements)
                {
                    CollectClassExpressionIdentifiers(element, allowInstance, instanceAllowedByStart);
                }

                return;
            case ObjectLiteralExpressionSyntax literal:
                foreach (var property in literal.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            if (assignment.Name is ComputedPropertyNameSyntax computed)
                            {
                                CollectClassExpressionIdentifiers(computed.Expression, allowInstance, instanceAllowedByStart);
                            }

                            CollectClassExpressionIdentifiers(assignment.Initializer, allowInstance, instanceAllowedByStart);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            instanceAllowedByStart.TryAdd(shorthand.Name.Span.Start, allowInstance);
                            if (shorthand.Initializer is not null)
                            {
                                CollectClassExpressionIdentifiers(shorthand.Initializer, allowInstance, instanceAllowedByStart);
                            }

                            break;
                        case SpreadAssignmentSyntax spreadAssignment:
                            CollectClassExpressionIdentifiers(spreadAssignment.Expression, allowInstance, instanceAllowedByStart);
                            break;
                        case MethodDeclarationSyntax method:
                            if (method.Name is ComputedPropertyNameSyntax methodComputed)
                            {
                                CollectClassExpressionIdentifiers(methodComputed.Expression, allowInstance, instanceAllowedByStart);
                            }

                            if (method.Body is not null)
                            {
                                CollectClassBodyIdentifiers(method.Body, allowInstance: false, instanceAllowedByStart);
                            }

                            break;
                        case GetAccessorDeclarationSyntax getter:
                            if (getter.Name is ComputedPropertyNameSyntax getterComputed)
                            {
                                CollectClassExpressionIdentifiers(getterComputed.Expression, allowInstance, instanceAllowedByStart);
                            }

                            if (getter.Body is not null)
                            {
                                CollectClassBodyIdentifiers(getter.Body, allowInstance: false, instanceAllowedByStart);
                            }

                            break;
                        case SetAccessorDeclarationSyntax setter:
                            if (setter.Name is ComputedPropertyNameSyntax setterComputed)
                            {
                                CollectClassExpressionIdentifiers(setterComputed.Expression, allowInstance, instanceAllowedByStart);
                            }

                            if (setter.Body is not null)
                            {
                                CollectClassBodyIdentifiers(setter.Body, allowInstance: false, instanceAllowedByStart);
                            }

                            break;
                    }
                }

                return;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans)
                {
                    CollectClassExpressionIdentifiers(span.Expression, allowInstance, instanceAllowedByStart);
                }

                return;
            case TaggedTemplateExpressionSyntax tagged:
                CollectClassExpressionIdentifiers(tagged.Tag, allowInstance, instanceAllowedByStart);
                CollectClassExpressionIdentifiers(tagged.Template, allowInstance, instanceAllowedByStart);
                return;
        }
    }

    private static void CollectClassFunctionIdentifiers(
        FunctionDeclarationSyntax function,
        bool allowInstance,
        Dictionary<int, bool> instanceAllowedByStart)
    {
        foreach (var parameter in function.Parameters)
        {
            if (parameter.Initializer is not null)
            {
                CollectClassExpressionIdentifiers(parameter.Initializer, allowInstance, instanceAllowedByStart);
            }
        }

        if (function.Body is not null)
        {
            CollectClassBodyIdentifiers(function.Body, allowInstance, instanceAllowedByStart);
        }
    }

    internal enum DuplicateMemberKind
    {
        Property,
        Method,
        Accessor,
    }

    internal readonly record struct DuplicateMemberDeclaration(
        string Name,
        TextSpan NameSpan,
        DuplicateMemberKind Kind,
        bool IsStatic,
        AccessorKind AccessorKind = AccessorKind.None);

    private const int PairwiseDuplicateMemberScanLimit = 8;

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkObjectTypeForDuplicateDeclarations /
    // reportDuplicateMemberErrors and internal/binder/binder.go declareSymbolEx.
    internal static void ReportDuplicateMembers(
        SourceText source,
        DiagnosticBag diagnostics,
        IReadOnlyList<DuplicateMemberDeclaration> members)
    {
        var memberCount = members.Count;
        if (memberCount < 2)
        {
            return;
        }

        if (memberCount <= PairwiseDuplicateMemberScanLimit)
        {
            ReportDuplicateMembersPairwise(source, diagnostics, members);
            return;
        }

        ReportDuplicateMembersGrouped(source, diagnostics, members, memberCount);
    }

    private static void ReportDuplicateMembersPairwise(
        SourceText source,
        DiagnosticBag diagnostics,
        IReadOnlyList<DuplicateMemberDeclaration> members)
    {
        var memberCount = members.Count;
        for (var firstIndex = 0; firstIndex < memberCount; firstIndex++)
        {
            var first = members[firstIndex];
            var hasEarlierMatch = false;
            for (var priorIndex = 0; priorIndex < firstIndex; priorIndex++)
            {
                if (IsSameMemberGroup(first, members[priorIndex]))
                {
                    hasEarlierMatch = true;
                    break;
                }
            }

            if (hasEarlierMatch)
            {
                continue;
            }

            var matchCount = 1;
            var allMethods = first.Kind == DuplicateMemberKind.Method;
            var allAccessors = first.Kind == DuplicateMemberKind.Accessor;
            var hasGetter = first.AccessorKind == AccessorKind.Get;
            var hasSetter = first.AccessorKind == AccessorKind.Set;
            for (var matchIndex = firstIndex + 1; matchIndex < memberCount; matchIndex++)
            {
                var candidate = members[matchIndex];
                if (!IsSameMemberGroup(first, candidate))
                {
                    continue;
                }

                matchCount++;
                allMethods &= candidate.Kind == DuplicateMemberKind.Method;
                allAccessors &= candidate.Kind == DuplicateMemberKind.Accessor;
                hasGetter |= candidate.AccessorKind == AccessorKind.Get;
                hasSetter |= candidate.AccessorKind == AccessorKind.Set;
            }

            if (matchCount < 2 ||
                allMethods ||
                (matchCount == 2 && allAccessors && hasGetter && hasSetter))
            {
                continue;
            }

            var message = DiagnosticMessages.Format(2300, first.Name);
            for (var matchIndex = firstIndex; matchIndex < memberCount; matchIndex++)
            {
                var candidate = members[matchIndex];
                if (IsSameMemberGroup(first, candidate))
                {
                    diagnostics.ReportError(source, candidate.NameSpan, 2300, message);
                }
            }
        }
    }

    private static void ReportDuplicateMembersGrouped(
        SourceText source,
        DiagnosticBag diagnostics,
        IReadOnlyList<DuplicateMemberDeclaration> members,
        int memberCount)
    {
        var groupsByKey = new Dictionary<
            (bool IsStatic, string Name),
            (int FirstIndex, List<DuplicateMemberDeclaration>? Members)>(memberCount);
        List<(int FirstIndex, bool IsStatic, string Name)>? duplicateKeys = null;
        for (var memberIndex = 0; memberIndex < memberCount; memberIndex++)
        {
            var member = members[memberIndex];
            var key = (member.IsStatic, member.Name);
            if (!groupsByKey.TryGetValue(key, out var entry))
            {
                groupsByKey.Add(key, (memberIndex, null));
                continue;
            }

            if (entry.Members is null)
            {
                var group = new List<DuplicateMemberDeclaration>(2)
                {
                    members[entry.FirstIndex],
                    member,
                };
                groupsByKey[key] = (entry.FirstIndex, group);
                (duplicateKeys ??= []).Add((entry.FirstIndex, key.IsStatic, key.Name));
            }
            else
            {
                entry.Members.Add(member);
            }
        }

        if (duplicateKeys is null)
        {
            return;
        }

        duplicateKeys.Sort(static (left, right) => left.FirstIndex.CompareTo(right.FirstIndex));
        for (var keyIndex = 0; keyIndex < duplicateKeys.Count; keyIndex++)
        {
            var key = duplicateKeys[keyIndex];
            var group = groupsByKey[(key.IsStatic, key.Name)].Members!;
            if (IsCompatibleMemberGroup(group))
            {
                continue;
            }

            var message = DiagnosticMessages.Format(2300, key.Name);
            for (var memberIndex = 0; memberIndex < group.Count; memberIndex++)
            {
                diagnostics.ReportError(source, group[memberIndex].NameSpan, 2300, message);
            }
        }
    }

    private static bool IsSameMemberGroup(
        DuplicateMemberDeclaration left,
        DuplicateMemberDeclaration right) =>
        left.IsStatic == right.IsStatic && left.Name == right.Name;

    private static bool IsCompatibleMemberGroup(List<DuplicateMemberDeclaration> group)
    {
        // Methods merge as overloads; a single getter/setter pair is also legal.
        var allMethods = true;
        var allAccessors = true;
        var hasGetter = false;
        var hasSetter = false;
        for (var i = 0; i < group.Count; i++)
        {
            var member = group[i];
            allMethods &= member.Kind == DuplicateMemberKind.Method;
            allAccessors &= member.Kind == DuplicateMemberKind.Accessor;
            hasGetter |= member.AccessorKind == AccessorKind.Get;
            hasSetter |= member.AccessorKind == AccessorKind.Set;
        }

        return allMethods ||
               (group.Count == 2 && allAccessors && hasGetter && hasSetter);
    }

    private void CheckClassMemberDuplicates(ClassDeclarationSyntax declaration)
    {
        if (declaration.Members.Count == 0 ||
            (declaration.Members.Count == 1 && declaration.Members[0] is not ConstructorDeclarationSyntax))
        {
            return;
        }

        var members = new List<DuplicateMemberDeclaration>(declaration.Members.Count);
        for (var memberIndex = 0; memberIndex < declaration.Members.Count; memberIndex++)
        {
            var member = declaration.Members[memberIndex];
            switch (member)
            {
                case PropertyDeclarationSyntax property when TryGetDuplicateMemberName(property.Name, out var propertyName):
                    members.Add(new DuplicateMemberDeclaration(
                        propertyName,
                        property.Name.Span,
                        (property.Modifiers & SyntaxModifiers.Accessor) != 0
                            ? DuplicateMemberKind.Accessor
                            : DuplicateMemberKind.Property,
                        (property.Modifiers & SyntaxModifiers.Static) != 0));
                    break;
                case MethodDeclarationSyntax method when TryGetDuplicateMemberName(method.Name, out var methodName):
                    members.Add(new DuplicateMemberDeclaration(
                        methodName,
                        method.Name.Span,
                        DuplicateMemberKind.Method,
                        (method.Modifiers & SyntaxModifiers.Static) != 0));
                    break;
                case GetAccessorDeclarationSyntax getter when TryGetDuplicateMemberName(getter.Name, out var getterName):
                    members.Add(new DuplicateMemberDeclaration(
                        getterName,
                        getter.Name.Span,
                        DuplicateMemberKind.Accessor,
                        (getter.Modifiers & SyntaxModifiers.Static) != 0,
                        AccessorKind.Get));
                    break;
                case SetAccessorDeclarationSyntax setter when TryGetDuplicateMemberName(setter.Name, out var setterName):
                    members.Add(new DuplicateMemberDeclaration(
                        setterName,
                        setter.Name.Span,
                        DuplicateMemberKind.Accessor,
                        (setter.Modifiers & SyntaxModifiers.Static) != 0,
                        AccessorKind.Set));
                    break;
                case ConstructorDeclarationSyntax constructor:
                    foreach (var parameter in constructor.Parameters)
                    {
                        if (parameter.Name is not IdentifierNameSyntax parameterName ||
                            (parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) == 0)
                        {
                            continue;
                        }

                        members.Add(new DuplicateMemberDeclaration(
                            parameterName.Value,
                            parameterName.Span,
                            DuplicateMemberKind.Property,
                            IsStatic: false));
                    }

                    break;
            }
        }

        ReportDuplicateMembers(declaration.Source, _diagnostics, members);
    }

    private void CheckInterfaceMemberDuplicates(InterfaceDeclarationSyntax declaration)
    {
        if (declaration.Members.Count < 2)
        {
            return;
        }

        var members = new List<DuplicateMemberDeclaration>(declaration.Members.Count);
        for (var memberIndex = 0; memberIndex < declaration.Members.Count; memberIndex++)
        {
            var member = declaration.Members[memberIndex];
            switch (member)
            {
                case PropertySignatureSyntax property when TryGetDuplicateMemberName(property.Name, out var propertyName):
                    members.Add(new DuplicateMemberDeclaration(
                        propertyName,
                        property.Name.Span,
                        DuplicateMemberKind.Property,
                        (property.Modifiers & SyntaxModifiers.Static) != 0));
                    break;
                case MethodSignatureSyntax method when TryGetDuplicateMemberName(method.Name, out var methodName):
                    var kind = method.AccessorKind is AccessorKind.Get or AccessorKind.Set
                        ? DuplicateMemberKind.Accessor
                        : DuplicateMemberKind.Method;
                    members.Add(new DuplicateMemberDeclaration(
                        methodName,
                        method.Name.Span,
                        kind,
                        (method.Modifiers & SyntaxModifiers.Static) != 0,
                        method.AccessorKind));
                    break;
            }
        }

        ReportDuplicateMembers(declaration.Source, _diagnostics, members);
    }

    private static bool TryGetDuplicateMemberName(NameSyntax name, out string propertyName)
    {
        if (name is ComputedPropertyNameSyntax computed &&
            computed.Expression is not LiteralExpressionSyntax)
        {
            propertyName = string.Empty;
            return false;
        }

        propertyName = GetPropertyName(name);
        return true;
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkFunctionOrConstructorSymbolWorker /
    // reportImplementationExpectedError.
    private void CheckClassMemberImplementations(ClassDeclarationSyntax declaration, bool inAmbientContext)
    {
        if (inAmbientContext ||
            (declaration.Modifiers & SyntaxModifiers.Declare) != 0 ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var constructors = new List<ConstructorDeclarationSyntax>();
        foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            if ((constructor.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
            {
                continue;
            }

            constructors.Add(constructor);
        }

        if (constructors.Count > 0 && constructors.All(static constructor => constructor.Body is null))
        {
            var missing = constructors[^1];
            Report(missing.Span, 2390, DiagnosticMessages.Format(2390));
        }

        var methodsByKey = new Dictionary<
            (bool IsStatic, string Name),
            List<(int MemberIndex, MethodDeclarationSyntax Method)>>();
        var methodOrder = new List<(bool IsStatic, string Name)>();
        for (var memberIndex = 0; memberIndex < declaration.Members.Count; memberIndex++)
        {
            if (declaration.Members[memberIndex] is not MethodDeclarationSyntax method ||
                !TryGetDuplicateMemberName(method.Name, out var methodName))
            {
                continue;
            }

            var key = ((method.Modifiers & SyntaxModifiers.Static) != 0, methodName);
            if (!methodsByKey.TryGetValue(key, out var group))
            {
                group = [];
                methodsByKey[key] = group;
                methodOrder.Add(key);
            }

            group.Add((memberIndex, method));
        }

        foreach (var key in methodOrder)
        {
            var group = methodsByKey[key];
            var hasAbstract = group.Any(static entry =>
                (entry.Method.Modifiers & SyntaxModifiers.Abstract) != 0);
            var hasConcrete = group.Any(static entry =>
                (entry.Method.Modifiers & SyntaxModifiers.Abstract) == 0);
            if (hasAbstract && hasConcrete)
            {
                var canonical = group.FirstOrDefault(static entry => entry.Method.Body is not null).Method ??
                    group[0].Method;
                var canonicalIsAbstract = (canonical.Modifiers & SyntaxModifiers.Abstract) != 0;
                foreach (var entry in group)
                {
                    var isAbstract = (entry.Method.Modifiers & SyntaxModifiers.Abstract) != 0;
                    if (isAbstract != canonicalIsAbstract)
                    {
                        Report(entry.Method.Name.Span, 2512, DiagnosticMessages.Format(2512));
                    }
                }
            }

            for (var index = 1; index < group.Count; index++)
            {
                var previous = group[index - 1];
                var current = group[index];
                if (current.MemberIndex == previous.MemberIndex + 1)
                {
                    continue;
                }

                ReportMissingMethodImplementation(previous.Method);
            }

            var last = group[^1].Method;
            if (last.Body is null &&
                !last.IsOptional &&
                (last.Modifiers & SyntaxModifiers.Abstract) == 0)
            {
                ReportMissingMethodImplementation(last);
            }
        }
    }

    private void CheckClassExtendsPrivateMemberCompatibility(ClassDeclarationSyntax declaration)
    {
        if (declaration.Name is not { } derivedName)
        {
            return;
        }

        PrepareClassHeritageDeclarations();
        if (_classHeritageDeclarations is null ||
            !_classHeritageDeclarations.TryGetValue(declaration, out var info))
        {
            return;
        }

        foreach (var baseInfo in info.Bases)
        {
            if (baseInfo.TargetClass is not { Name: { } baseName } baseDeclaration)
            {
                continue;
            }

            if (FindConflictingPrivateMemberName(declaration, baseDeclaration, isStatic: false) is { } instanceMember)
            {
                Report(
                    derivedName.Span,
                    2415,
                    DiagnosticMessages.Format(2415, derivedName.Value, baseName.Value) + "\n  " +
                    DiagnosticMessages.Format(2442, instanceMember));
            }

            if (FindConflictingPrivateMemberName(declaration, baseDeclaration, isStatic: true) is { } staticMember)
            {
                Report(
                    derivedName.Span,
                    2417,
                    DiagnosticMessages.Format(2417, $"typeof {derivedName.Value}", $"typeof {baseName.Value}") + "\n  " +
                    DiagnosticMessages.Format(2442, staticMember));
            }
        }
    }

    private string? FindConflictingPrivateMemberName(
        ClassDeclarationSyntax derivedDeclaration,
        ClassDeclarationSyntax baseDeclaration,
        bool isStatic)
    {
        var basePrivateNames = new HashSet<string>(StringComparer.Ordinal);
        CollectPrivateMemberNames(
            baseDeclaration,
            isStatic,
            basePrivateNames,
            new HashSet<ClassDeclarationSyntax>(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance));
        if (basePrivateNames.Count == 0)
        {
            return null;
        }

        foreach (var member in derivedDeclaration.Members)
        {
            if (IsStaticClassElement(member) != isStatic ||
                !IsPrivateModifierMember(member) ||
                GetNamedClassMemberName(member) is not { } name ||
                name.StartsWith('#'))
            {
                continue;
            }

            if (basePrivateNames.Contains(name))
            {
                return name;
            }
        }

        return null;
    }

    private void CollectPrivateMemberNames(
        ClassDeclarationSyntax declaration,
        bool isStatic,
        HashSet<string> names,
        HashSet<ClassDeclarationSyntax> visited)
    {
        if (!visited.Add(declaration))
        {
            return;
        }

        if (_classHeritageDeclarations is not null &&
            _classHeritageDeclarations.TryGetValue(declaration, out var info))
        {
            foreach (var baseInfo in info.Bases)
            {
                if (baseInfo.TargetClass is { } ancestor)
                {
                    CollectPrivateMemberNames(ancestor, isStatic, names, visited);
                }
            }
        }

        foreach (var member in declaration.Members)
        {
            if (IsStaticClassElement(member) != isStatic ||
                !IsPrivateModifierMember(member) ||
                GetNamedClassMemberName(member) is not { } name ||
                name.StartsWith('#'))
            {
                continue;
            }

            names.Add(name);
        }
    }

    private static bool IsPrivateModifierMember(ClassElementSyntax member)
    {
        var modifiers = member switch
        {
            PropertyDeclarationSyntax property => property.Modifiers,
            MethodDeclarationSyntax method => method.Modifiers,
            GetAccessorDeclarationSyntax getter => getter.Modifiers,
            SetAccessorDeclarationSyntax setter => setter.Modifiers,
            _ => SyntaxModifiers.None,
        };
        return (modifiers & SyntaxModifiers.Private) != 0;
    }

    private static string? GetNamedClassMemberName(ClassElementSyntax member)
    {
        var name = member switch
        {
            PropertyDeclarationSyntax property => property.Name,
            MethodDeclarationSyntax method => method.Name,
            GetAccessorDeclarationSyntax getter => getter.Name,
            SetAccessorDeclarationSyntax setter => setter.Name,
            _ => null,
        };
        return name is not null && TryGetDuplicateMemberName(name, out var normalized)
            ? normalized
            : null;
    }

    private void ReportMissingMethodImplementation(MethodDeclarationSyntax method)
    {
        var code = (method.Modifiers & SyntaxModifiers.Abstract) != 0 ? 2516 : 2391;
        Report(method.Name.Span, code, DiagnosticMessages.Format(code));
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkClassLikeDeclaration / issueMemberSpecificError and
    // internal/checker/relater.go propertyRelatedTo.
    private void CheckClassImplementsInterfaces(
        ClassDeclarationSyntax declaration,
        ClassSymbol? classSymbol,
        TsType? rawInstanceType,
        IReadOnlyDictionary<string, TsType> environment)
    {
        ObjectType? instanceType = null;
        foreach (var clause in declaration.HeritageClauses)
        {
            if (clause.Token != SyntaxKind.ImplementsKeyword)
            {
                continue;
            }

            foreach (var implemented in clause.Types)
            {
                var resolved = TypeRelations.Materialize(_resolver.ResolveClassHeritageType(implemented, environment));
                if (resolved is not ObjectType targetType)
                {
                    continue;
                }

                instanceType ??= rawInstanceType is null
                    ? null
                    : TypeRelations.Materialize(rawInstanceType) as ObjectType;
                if (instanceType is null)
                {
                    continue;
                }

                var className = classSymbol?.Name ?? declaration.Name?.Value ?? "default";
                var interfaceName = targetType.DisplayName;
                var diagnosticSpan = declaration.Name?.Span ?? declaration.Span;

                if (TryGetPrivatePropertyMismatch(instanceType, targetType, className, interfaceName, out var privateMessage))
                {
                    Report(diagnosticSpan, 2420, privateMessage);
                    continue;
                }

                if (!TypeRelations.TryCheckAssignable(instanceType, targetType, out var failure))
                {
                    Report(diagnosticSpan, 2420, FormatClassImplementationFailure(className, interfaceName, failure));
                }
            }
        }
    }

    private static bool TryGetPrivatePropertyMismatch(
        ObjectType source,
        ObjectType target,
        string className,
        string interfaceName,
        out string message)
    {
        var sourceProperties = source.Properties;
        foreach (var targetProperty in target.Properties)
        {
            var sourceProperty = sourceProperties.FirstOrDefault(property => property.Name == targetProperty.Name);
            if (sourceProperty is null)
            {
                continue;
            }

            var sourcePrivate = sourceProperty.CheckFlags.HasAny(CheckFlags.ContainsPrivate);
            var targetPrivate = targetProperty.CheckFlags.HasAny(CheckFlags.ContainsPrivate);
            if (!sourcePrivate && !targetPrivate)
            {
                continue;
            }

            var propertyName = targetProperty.DeclarationName ?? targetProperty.Name;
            if (sourcePrivate && targetPrivate)
            {
                if (SameMemberDeclaration(sourceProperty, targetProperty))
                {
                    continue;
                }

                message = DiagnosticMessages.Format(2420, className, interfaceName) +
                    "\n  " + DiagnosticMessages.Format(2442, propertyName);
                return true;
            }

            var privateOwner = sourcePrivate ? className : interfaceName;
            var otherOwner = sourcePrivate ? interfaceName : className;
            message = DiagnosticMessages.Format(2420, className, interfaceName) +
                "\n  " + DiagnosticMessages.Format(2325, propertyName, privateOwner, otherOwner);
            return true;
        }

        message = string.Empty;
        return false;
    }

    private static bool SameMemberDeclaration(TsProperty left, TsProperty right)
    {
        if (left.Declaration is not null && right.Declaration is not null)
        {
            return ReferenceEquals(left.Declaration, right.Declaration);
        }

        // Synthetic members carry no syntax declaration; retain the conservative span fallback
        // only when neither side has a real declaration identity.
        if (left.Declaration is null && right.Declaration is null &&
            left.NameSpan is { } leftSpan && right.NameSpan is { } rightSpan)
        {
            return leftSpan == rightSpan;
        }

        return true;
    }

    private static string FormatClassImplementationFailure(
        string className,
        string interfaceName,
        RelationFailure failure)
    {
        var message = DiagnosticMessages.Format(2420, className, interfaceName);
        if (failure.Chain.Count > 0)
        {
            message += "\n" + string.Join("\n", failure.Chain);
        }
        else if (!string.IsNullOrEmpty(failure.Message) &&
                 !failure.Message.StartsWith("Type '", StringComparison.Ordinal))
        {
            message += "\n  " + failure.Message;
        }

        return message;
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkPropertyAccessExpression /
    // errorIfWritingToReadonlyIndex and checkIndexedAccess.
    private bool TryGetReadonlyIndexSignatureForPropertyWrite(
        TsType rawBaseType,
        string propertyName,
        out string ownerDisplayName)
    {
        ownerDisplayName = string.Empty;
        var type = TypeRelations.Materialize(rawBaseType);
        if (type is not ObjectType objectType)
        {
            return false;
        }

        if (objectType.Properties.Any(property => property.Name == propertyName) ||
            propertyName == "prototype" && objectType.ConstructSignatures.Count > 0 ||
            (objectType.CallSignatures.Count > 0 || objectType.ConstructSignatures.Count > 0) &&
                TryGetFunctionLikePropertyType(propertyName, out _) ||
            TryGetObjectPrototypePropertyType(propertyName, out _))
        {
            return false;
        }

        var signature = LookupApplicableIndexForUnionOrIntersection(objectType, propertyName);
        if (signature?.IsReadonly != true)
        {
            return false;
        }

        ownerDisplayName = type.DisplayName;
        return true;
    }

    private bool TryGetReadonlyIndexSignatureForElementAccess(
        TsType rawBaseType,
        TsType rawIndexType,
        out string ownerDisplayName)
    {
        ownerDisplayName = string.Empty;
        var type = TypeRelations.Materialize(rawBaseType);
        switch (type)
        {
            case ObjectType objectType:
            {
                var indexType = TypeRelations.Materialize(rawIndexType);
                if (TypeOperations.TryGetLiteralKey(indexType, out var keyName) &&
                    objectType.Properties.Any(property => property.Name == keyName))
                {
                    return false;
                }

                var signature = FindApplicableIndexSignature(objectType, indexType);
                if (signature?.IsReadonly != true)
                {
                    return false;
                }

                ownerDisplayName = type.DisplayName;
                return true;
            }
            case ArrayType { IsReadonly: true }:
            case TupleType { IsReadonly: true }:
                ownerDisplayName = type.DisplayName;
                return true;
            case UnionType union:
            {
                var displayName = type.DisplayName;
                foreach (var member in union.Types)
                {
                    if (member is PrimitiveType { DisplayName: "null" or "undefined" } or ErrorType)
                    {
                        continue;
                    }

                    if (!TryGetReadonlyIndexSignatureForElementAccess(member, rawIndexType, out _))
                    {
                        return false;
                    }
                }

                ownerDisplayName = displayName;
                return true;
            }
            default:
                return false;
        }
    }

    private static IndexSignatureType? FindApplicableIndexSignature(ObjectType objectType, TsType indexType)
    {
        var keyKind = GetIndexKeyKind(indexType);
        if (keyKind is null)
        {
            return null;
        }

        // Prefer an exact numeric key over the string fallback for B[2].
        foreach (var signature in objectType.IndexSignatures)
        {
            if (TypeRelations.Materialize(signature.KeyType).DisplayName == keyKind)
            {
                return signature;
            }
        }

        if (keyKind == "number")
        {
            foreach (var signature in objectType.IndexSignatures)
            {
                if (TypeRelations.Materialize(signature.KeyType).DisplayName == "string")
                {
                    return signature;
                }
            }
        }

        return null;
    }

    private static string? GetIndexKeyKind(TsType indexType) => indexType switch
    {
        LiteralType { BaseType.DisplayName: "string" } => "string",
        LiteralType { BaseType.DisplayName: "number" } => "number",
        PrimitiveType { DisplayName: "string" or "number" or "symbol" } primitive => primitive.DisplayName,
        _ => null,
    };

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go class static index signatures are exposed on the
    // constructor/static side (typeof Class), not on the instance type.
    private IReadOnlyList<IndexSignatureType> ResolveClassStaticIndexSignatures(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment) =>
        _resolver.ResolveClassStaticIndexSignatures(declaration, environment);
}


