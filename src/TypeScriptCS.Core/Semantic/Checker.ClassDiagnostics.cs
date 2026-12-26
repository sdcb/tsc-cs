using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly HashSet<ClassDeclarationSyntax> _rewrittenClassScopeMissingMemberDeclarations =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _checkedClassMemberOverrideDeclarations =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _checkedInstanceSuperFieldDeclarations =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _checkedHeritageCircularTypeQueryDeclarations =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private Dictionary<ClassDeclarationSyntax, HashSet<ClassDeclarationSyntax>>? _classHeritageTypeQueryDependencies;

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
            CollectClassBodyIdentifiers(statement, allowInstance, instanceAllowedByStart);
        }
    }

    private static void CollectClassBodyIdentifiers(
        StatementSyntax statement,
        bool allowInstance,
        Dictionary<int, bool> instanceAllowedByStart)
    {
        switch (statement)
        {
                case BlockSyntax nestedBlock:
                    CollectClassBodyIdentifiers(nestedBlock, allowInstance, instanceAllowedByStart);
                    break;
                case IfStatementSyntax ifStatement:
                    CollectClassExpressionIdentifiers(ifStatement.Condition, allowInstance, instanceAllowedByStart);
                    CollectClassBodyIdentifiers(ifStatement.ThenStatement, allowInstance, instanceAllowedByStart);
                    if (ifStatement.ElseStatement is not null)
                    {
                        CollectClassBodyIdentifiers(ifStatement.ElseStatement, allowInstance, instanceAllowedByStart);
                    }

                    break;
                case WhileStatementSyntax whileStatement:
                    CollectClassExpressionIdentifiers(whileStatement.Condition, allowInstance, instanceAllowedByStart);
                    CollectClassBodyIdentifiers(whileStatement.Statement, allowInstance, instanceAllowedByStart);
                    break;
                case DoStatementSyntax doStatement:
                    CollectClassBodyIdentifiers(doStatement.Statement, allowInstance, instanceAllowedByStart);
                    CollectClassExpressionIdentifiers(doStatement.Condition, allowInstance, instanceAllowedByStart);
                    break;
                case ForStatementSyntax forStatement:
                    if (forStatement.InitializerDeclaration is not null)
                    {
                        foreach (var declaration in forStatement.InitializerDeclaration.Declarations)
                        {
                            if (declaration.Initializer is not null)
                            {
                                CollectClassExpressionIdentifiers(declaration.Initializer, allowInstance, instanceAllowedByStart);
                            }
                        }
                    }

                    if (forStatement.InitializerExpression is not null)
                    {
                        CollectClassExpressionIdentifiers(forStatement.InitializerExpression, allowInstance, instanceAllowedByStart);
                    }

                    if (forStatement.Condition is not null)
                    {
                        CollectClassExpressionIdentifiers(forStatement.Condition, allowInstance, instanceAllowedByStart);
                    }

                    if (forStatement.Incrementor is not null)
                    {
                        CollectClassExpressionIdentifiers(forStatement.Incrementor, allowInstance, instanceAllowedByStart);
                    }

                    CollectClassBodyIdentifiers(forStatement.Statement, allowInstance, instanceAllowedByStart);
                    break;
                case ForInStatementSyntax forInStatement:
                    if (forInStatement.InitializerDeclaration is not null)
                    {
                        foreach (var declaration in forInStatement.InitializerDeclaration.Declarations)
                        {
                            if (declaration.Initializer is not null)
                            {
                                CollectClassExpressionIdentifiers(declaration.Initializer, allowInstance, instanceAllowedByStart);
                            }
                        }
                    }

                    if (forInStatement.InitializerExpression is not null)
                    {
                        CollectClassExpressionIdentifiers(forInStatement.InitializerExpression, allowInstance, instanceAllowedByStart);
                    }

                    CollectClassExpressionIdentifiers(forInStatement.Expression, allowInstance, instanceAllowedByStart);
                    CollectClassBodyIdentifiers(forInStatement.Statement, allowInstance, instanceAllowedByStart);
                    break;
                case ForOfStatementSyntax forOfStatement:
                    if (forOfStatement.InitializerDeclaration is not null)
                    {
                        foreach (var declaration in forOfStatement.InitializerDeclaration.Declarations)
                        {
                            if (declaration.Initializer is not null)
                            {
                                CollectClassExpressionIdentifiers(declaration.Initializer, allowInstance, instanceAllowedByStart);
                            }
                        }
                    }

                    if (forOfStatement.InitializerExpression is not null)
                    {
                        CollectClassExpressionIdentifiers(forOfStatement.InitializerExpression, allowInstance, instanceAllowedByStart);
                    }

                    CollectClassExpressionIdentifiers(forOfStatement.Expression, allowInstance, instanceAllowedByStart);
                    CollectClassBodyIdentifiers(forOfStatement.Statement, allowInstance, instanceAllowedByStart);
                    break;
                case SwitchStatementSyntax switchStatement:
                    CollectClassExpressionIdentifiers(switchStatement.Expression, allowInstance, instanceAllowedByStart);
                    foreach (var clause in switchStatement.Clauses)
                    {
                        if (clause is CaseClauseSyntax caseClause)
                        {
                            CollectClassExpressionIdentifiers(caseClause.Expression, allowInstance, instanceAllowedByStart);
                        }

                        foreach (var child in clause.Statements)
                        {
                            CollectClassBodyIdentifiers(child, allowInstance, instanceAllowedByStart);
                        }
                    }

                    break;
                case TryStatementSyntax tryStatement:
                    CollectClassBodyIdentifiers(tryStatement.TryBlock, allowInstance, instanceAllowedByStart);
                    if (tryStatement.CatchClause is { } catchClause)
                    {
                        if (catchClause.VariableDeclaration?.Initializer is { } catchInitializer)
                        {
                            CollectClassExpressionIdentifiers(catchInitializer, allowInstance, instanceAllowedByStart);
                        }

                        CollectClassBodyIdentifiers(catchClause.Block, allowInstance, instanceAllowedByStart);
                    }

                    if (tryStatement.FinallyBlock is not null)
                    {
                        CollectClassBodyIdentifiers(tryStatement.FinallyBlock, allowInstance, instanceAllowedByStart);
                    }

                    break;
                case WithStatementSyntax withStatement:
                    CollectClassExpressionIdentifiers(withStatement.Expression, allowInstance, instanceAllowedByStart);
                    CollectClassBodyIdentifiers(withStatement.Statement, allowInstance, instanceAllowedByStart);
                    break;
                case LabeledStatementSyntax labeledStatement:
                    CollectClassBodyIdentifiers(labeledStatement.Statement, allowInstance, instanceAllowedByStart);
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
                case FunctionDeclarationSyntax nestedFunction:
                    // A nested non-arrow function is its own this container; only static
                    // members of the enclosing class remain eligible suggestions.
                    foreach (var parameter in nestedFunction.Parameters)
                    {
                        if (parameter.Initializer is not null)
                        {
                            CollectClassExpressionIdentifiers(
                                parameter.Initializer,
                                allowInstance: false,
                                instanceAllowedByStart);
                        }
                    }

                    if (nestedFunction.Body is { } nestedBody)
                    {
                        CollectClassBodyIdentifiers(nestedBody, allowInstance: false, instanceAllowedByStart);
                    }

                break;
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

            if (matchCount < 2 || allMethods)
            {
                continue;
            }

            if (allAccessors)
            {
                if (!(matchCount == 2 && hasGetter && hasSetter))
                {
                    var accessorGroup = new List<DuplicateMemberDeclaration>(matchCount);
                    for (var matchIndex = firstIndex; matchIndex < memberCount; matchIndex++)
                    {
                        if (IsSameMemberGroup(first, members[matchIndex]))
                        {
                            accessorGroup.Add(members[matchIndex]);
                        }
                    }

                    ReportAccessorConflicts(source, diagnostics, accessorGroup);
                }

                continue;
            }

            var declarationName = first.NameSpan.Length > 0
                ? source.ToString(first.NameSpan)
                : first.Name;
            var message = DiagnosticMessages.Format(2300, declarationName);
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
            if (group.All(static member => member.Kind == DuplicateMemberKind.Accessor))
            {
                ReportAccessorConflicts(source, diagnostics, group);
                continue;
            }

            if (IsCompatibleMemberGroup(group))
            {
                continue;
            }

            var declarationName = group[0].NameSpan.Length > 0
                ? source.ToString(group[0].NameSpan)
                : key.Name;
            var message = DiagnosticMessages.Format(2300, declarationName);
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

    private static void ReportAccessorConflicts(
        SourceText source,
        DiagnosticBag diagnostics,
        IReadOnlyList<DuplicateMemberDeclaration> accessors)
    {
        if (accessors.Count < 2 ||
            accessors.Any(static accessor => accessor.AccessorKind is not (AccessorKind.Get or AccessorKind.Set)))
        {
            return;
        }

        if (accessors.Count == 2 &&
            accessors[0].AccessorKind != accessors[1].AccessorKind)
        {
            return;
        }

        var declarationName = accessors[0].NameSpan.Length > 0
            ? source.ToString(accessors[0].NameSpan)
            : accessors[0].Name;
        var message = DiagnosticMessages.Format(2300, declarationName);
        var activeDeclarations = new List<int> { 0 };
        var activeHasGetter = accessors[0].AccessorKind == AccessorKind.Get;
        var activeHasSetter = accessors[0].AccessorKind == AccessorKind.Set;
        var reported = new HashSet<int>();
        void ReportIndex(int index)
        {
            if (reported.Add(index))
            {
                diagnostics.ReportError(source, accessors[index].NameSpan, 2300, message);
            }
        }

        for (var i = 1; i < accessors.Count; i++)
        {
            var isGetter = accessors[i].AccessorKind == AccessorKind.Get;
            var isSetter = accessors[i].AccessorKind == AccessorKind.Set;
            var conflicts = isGetter ? activeHasGetter : activeHasSetter;
            if (conflicts)
            {
                for (var j = 0; j < activeDeclarations.Count; j++)
                {
                    ReportIndex(activeDeclarations[j]);
                }

                ReportIndex(i);
                // Provenance: pinned internal/binder/binder.go declareSymbolEx keeps the
                // original symbol table entry after a conflict; the rejected declaration's
                // new symbol is not written back. Later declarations therefore still merge
                // with or conflict against the original accumulating accessor flags.
            }
            else
            {
                activeDeclarations.Add(i);
                activeHasGetter |= isGetter;
                activeHasSetter |= isSetter;
            }
        }
    }

    private void CheckClassMemberDuplicates(
        ClassDeclarationSyntax declaration,
        IReadOnlyList<string> namespacePath)
    {
        if (declaration.Members.Count == 0 ||
            (declaration.Members.Count == 1 && declaration.Members[0] is not ConstructorDeclarationSyntax))
        {
            return;
        }

        var members = new List<DuplicateMemberDeclaration>(declaration.Members.Count);
        HashSet<string>? earlierParameterProperties = null;
        for (var memberIndex = 0; memberIndex < declaration.Members.Count; memberIndex++)
        {
            var member = declaration.Members[memberIndex];
            switch (member)
            {
                case PropertyDeclarationSyntax property when TryGetResolvedDuplicateMemberName(property.Name, namespacePath, out var propertyName):
                    if (IsLateBoundComputedName(property.Name) &&
                        earlierParameterProperties?.Contains(propertyName) == true)
                    {
                        break;
                    }
                    members.Add(new DuplicateMemberDeclaration(
                        propertyName,
                        property.Name.Span,
                        (property.Modifiers & SyntaxModifiers.Accessor) != 0
                            ? DuplicateMemberKind.Accessor
                            : DuplicateMemberKind.Property,
                        (property.Modifiers & SyntaxModifiers.Static) != 0));
                    break;
                case MethodDeclarationSyntax method when TryGetResolvedDuplicateMemberName(method.Name, namespacePath, out var methodName):
                    if (IsLateBoundComputedName(method.Name) &&
                        earlierParameterProperties?.Contains(methodName) == true)
                    {
                        break;
                    }
                    members.Add(new DuplicateMemberDeclaration(
                        methodName,
                        method.Name.Span,
                        DuplicateMemberKind.Method,
                        (method.Modifiers & SyntaxModifiers.Static) != 0));
                    break;
                case GetAccessorDeclarationSyntax getter when TryGetResolvedDuplicateMemberName(getter.Name, namespacePath, out var getterName):
                    if (IsLateBoundComputedName(getter.Name) &&
                        earlierParameterProperties?.Contains(getterName) == true)
                    {
                        break;
                    }
                    members.Add(new DuplicateMemberDeclaration(
                        getterName,
                        getter.Name.Span,
                        DuplicateMemberKind.Accessor,
                        (getter.Modifiers & SyntaxModifiers.Static) != 0,
                        AccessorKind.Get));
                    break;
                case SetAccessorDeclarationSyntax setter when TryGetResolvedDuplicateMemberName(setter.Name, namespacePath, out var setterName):
                    if (IsLateBoundComputedName(setter.Name) &&
                        earlierParameterProperties?.Contains(setterName) == true)
                    {
                        break;
                    }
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
                        (earlierParameterProperties ??= new HashSet<string>(StringComparer.Ordinal))
                            .Add(parameterName.Value);
                    }

                    break;
            }
        }

        ReportDuplicateMembers(declaration.Source, _diagnostics, members);
        CheckAccessorPairModifiers(declaration, namespacePath);
    }

    private static bool IsLateBoundComputedName(NameSyntax name) =>
        name is ComputedPropertyNameSyntax { Expression: not LiteralExpressionSyntax };

    private void CheckAccessorPairModifiers(
        ClassDeclarationSyntax declaration,
        IReadOnlyList<string> namespacePath)
    {
        var checkedKeys = new HashSet<(bool IsStatic, string Name)>();
        foreach (var member in declaration.Members)
        {
            if (member is not GetAccessorDeclarationSyntax getter ||
                !TryGetResolvedDuplicateMemberName(getter.Name, namespacePath, out var getterName))
            {
                continue;
            }

            var isStatic = (getter.Modifiers & SyntaxModifiers.Static) != 0;
            if (!checkedKeys.Add((isStatic, getterName)))
            {
                continue;
            }

            SetAccessorDeclarationSyntax? setter = null;
            foreach (var candidate in declaration.Members)
            {
                if (candidate is SetAccessorDeclarationSyntax candidateSetter &&
                    ((candidateSetter.Modifiers & SyntaxModifiers.Static) != 0) == isStatic &&
                    TryGetResolvedDuplicateMemberName(candidateSetter.Name, namespacePath, out var setterName) &&
                    string.Equals(setterName, getterName, StringComparison.Ordinal))
                {
                    setter = candidateSetter;
                    break;
                }
            }

            if (setter is null)
            {
                continue;
            }

            var getterAbstract = (getter.Modifiers & SyntaxModifiers.Abstract) != 0;
            var setterAbstract = (setter.Modifiers & SyntaxModifiers.Abstract) != 0;
            if (getterAbstract != setterAbstract)
            {
                Report(getter.Name.Span, 2676, DiagnosticMessages.Format(2676));
                Report(setter.Name.Span, 2676, DiagnosticMessages.Format(2676));
            }

            var getterProtected = (getter.Modifiers & SyntaxModifiers.Protected) != 0;
            var getterPrivate = (getter.Modifiers & SyntaxModifiers.Private) != 0;
            var setterProtected = (setter.Modifiers & SyntaxModifiers.Protected) != 0;
            var setterPrivate = (setter.Modifiers & SyntaxModifiers.Private) != 0;
            if ((getterProtected && !(setterProtected || setterPrivate)) ||
                (getterPrivate && !setterPrivate))
            {
                Report(getter.Name.Span, 2808, DiagnosticMessages.Format(2808));
                Report(setter.Name.Span, 2808, DiagnosticMessages.Format(2808));
            }
        }
    }

    private void CheckInterfaceMemberDuplicates(
        InterfaceDeclarationSyntax declaration,
        IReadOnlyList<string> namespacePath)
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
                case PropertySignatureSyntax property when TryGetResolvedDuplicateMemberName(property.Name, namespacePath, out var propertyName):
                    members.Add(new DuplicateMemberDeclaration(
                        propertyName,
                        property.Name.Span,
                        DuplicateMemberKind.Property,
                        (property.Modifiers & SyntaxModifiers.Static) != 0));
                    break;
                case MethodSignatureSyntax method when TryGetResolvedDuplicateMemberName(method.Name, namespacePath, out var methodName):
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

    private bool TryGetResolvedDuplicateMemberName(
        NameSyntax name,
        IReadOnlyList<string> namespacePath,
        out string propertyName)
    {
        if (TryGetDuplicateMemberName(name, out propertyName))
        {
            return true;
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // lateBindMember/addDeclarationToLateBoundSymbol resolves computed keys that
        // evaluate to a usable property name (string, number, enum, or unique symbol).
        if (name is ComputedPropertyNameSyntax computed &&
            TryResolveConstantEntityPropertyKey(
                computed.Expression,
                Array.Empty<Dictionary<string, LocalConstantBinding>>(),
                EmptyTypeEnvironment,
                namespacePath,
                new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance),
                out propertyName))
        {
            return true;
        }

        propertyName = string.Empty;
        return false;
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkFunctionOrConstructorSymbolWorker /
    // reportImplementationExpectedError.
    private void CheckClassMemberImplementations(
        ClassDeclarationSyntax declaration,
        bool inAmbientContext,
        IReadOnlyList<string> namespacePath)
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
        else if (constructors.Count(static constructor => constructor.Body is not null) > 1)
        {
            foreach (var constructor in constructors.Where(static constructor => constructor.Body is not null))
            {
                Report(constructor.Span, 2392, DiagnosticMessages.Format(2392));
            }
        }

        var methodsByKey = new Dictionary<
            (bool IsStatic, string Name),
            List<(int MemberIndex, MethodDeclarationSyntax Method)>>();
        var methodOrder = new List<(bool IsStatic, string Name)>();
        for (var memberIndex = 0; memberIndex < declaration.Members.Count; memberIndex++)
        {
            if (declaration.Members[memberIndex] is not MethodDeclarationSyntax method ||
                !TryGetResolvedDuplicateMemberName(method.Name, namespacePath, out var methodName))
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
            var implementationCount = group.Count(static entry => entry.Method.Body is not null);
            if (implementationCount > 1)
            {
                for (var index = 0; index < group.Count; index++)
                {
                    Report(
                        group[index].Method.Name.Span,
                        2393,
                        DiagnosticMessages.Format(2393));
                }

                continue;
            }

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
                if (!IsValidClassImplementsEntityName(implemented.Expression))
                {
                    Report(implemented.Expression.Span, 2500, DiagnosticMessages.Format(2500));
                    continue;
                }

                var resolved = TypeRelations.Materialize(_resolver.ResolveImplementedInterfaceType(implemented, environment));
                if (resolved is not (ObjectType or IntersectionType))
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
                var targetClass = resolved is ObjectType { GenericSymbol: ClassSymbol resolvedClass }
                    ? resolvedClass
                    : null;
                var implementationCode = targetClass is not null ? 2720 : 2420;
                var interfaceName = targetClass?.Name ?? resolved.DisplayName;
                var diagnosticSpan = declaration.Name?.Span ?? declaration.Span;

                if (resolved is ObjectType targetType &&
                    TryGetPrivatePropertyMismatch(
                        instanceType,
                        targetType,
                        className,
                        interfaceName,
                        implementationCode,
                        out var privateMessage))
                {
                    Report(diagnosticSpan, implementationCode, privateMessage);
                    continue;
                }

                if (!TypeRelations.TryCheckAssignable(instanceType, resolved, out var failure))
                {
                    Report(
                        diagnosticSpan,
                        implementationCode,
                        FormatClassImplementationFailure(
                            className,
                            interfaceName,
                            failure,
                            implementationCode));
                }
            }
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // checkClassLikeDeclaration emits TS2500 when an implements target is not an
    // identifier or dotted identifier chain (optional chains are excluded as well).
    private void CheckClassExpressionImplementsSyntax(ClassExpressionSyntax expression)
    {
        foreach (var clause in expression.HeritageClauses)
        {
            if (clause.Token != SyntaxKind.ImplementsKeyword)
            {
                continue;
            }

            foreach (var implemented in clause.Types)
            {
                if (!IsValidClassImplementsEntityName(implemented.Expression))
                {
                    Report(implemented.Expression.Span, 2500, DiagnosticMessages.Format(2500));
                }
            }
        }
    }

    private static bool IsValidClassImplementsEntityName(ExpressionSyntax expression)
    {
        while (expression is PropertyAccessExpressionSyntax propertyAccess)
        {
            if (propertyAccess.IsOptional)
            {
                return false;
            }

            expression = propertyAccess.Expression;
        }

        return expression is IdentifierExpressionSyntax;
    }

    private static bool TryGetPrivatePropertyMismatch(
        ObjectType source,
        ObjectType target,
        string className,
        string interfaceName,
        int implementationCode,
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

                message = DiagnosticMessages.Format(implementationCode, className, interfaceName) +
                    "\n  " + DiagnosticMessages.Format(2442, propertyName);
                return true;
            }

            var privateOwner = sourcePrivate ? className : interfaceName;
            var otherOwner = sourcePrivate ? interfaceName : className;
            message = DiagnosticMessages.Format(implementationCode, className, interfaceName) +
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
        RelationFailure failure,
        int implementationCode = 2420)
    {
        var message = DiagnosticMessages.Format(implementationCode, className, interfaceName);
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

    private enum ClassInstanceMemberKind
    {
        None,
        PropertyField,
        PrivatePropertyField,
        ParameterProperty,
        Accessor,
        Method,
        Ignored,
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // checkKindsOfPropertyMemberOverrides. A concrete instance property on a base class
    // cannot be overridden by an accessor (getter/setter or auto-accessor). Private and
    // abstract properties, accessors, and methods either do not participate or already
    // have their own dedicated diagnostics.
    private void CheckClassMemberOverrides(ClassDeclarationSyntax declaration, ClassSymbol? classSymbol)
    {
        if (!_checkedClassMemberOverrideDeclarations.Add(declaration) ||
            declaration.Members.Count == 0 ||
            !TryGetDirectBaseClassDeclaration(declaration, out var baseDeclaration, out var baseSymbol) ||
            baseDeclaration is null)
        {
            return;
        }

        var derivedName = FormatClassDisplayName(declaration);
        var baseName = baseDeclaration.Name?.Value ?? "default";
        if (baseSymbol is not null &&
            _classHeritageDeclarations is not null &&
            _classHeritageDeclarations.TryGetValue(declaration, out var heritageInfo))
        {
            foreach (var baseInfo in heritageInfo.Bases)
            {
                if (ReferenceEquals(
                        baseInfo.TargetClass ?? baseInfo.TargetClassSymbol?.Declaration,
                        baseDeclaration))
                {
                    baseName = FormatBaseDisplayName(baseSymbol, baseInfo.Heritage, declaration);
                    break;
                }
            }
        }

        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in declaration.Members)
        {
            if (IsStaticClassElement(member) ||
                GetClassElementName(member) is not { } name ||
                name.StartsWith('#'))
            {
                continue;
            }

            if (!seenNames.Add(name) || IsPrivateModifierMember(member))
            {
                continue;
            }

            var derivedKind = member switch
            {
                PropertyDeclarationSyntax property when (property.Modifiers & SyntaxModifiers.Accessor) != 0 =>
                    ClassInstanceMemberKind.Accessor,
                PropertyDeclarationSyntax => ClassInstanceMemberKind.PropertyField,
                GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax => ClassInstanceMemberKind.Accessor,
                MethodDeclarationSyntax => ClassInstanceMemberKind.Method,
                _ => ClassInstanceMemberKind.None,
            };
            if (derivedKind != ClassInstanceMemberKind.Accessor)
            {
                continue;
            }

            if (!TryLookupInheritedClassInstanceMember(baseDeclaration, name, out var baseKind, out _) ||
                baseKind is not (ClassInstanceMemberKind.PropertyField or ClassInstanceMemberKind.ParameterProperty))
            {
                continue;
            }

            if (GetClassElementNameSpan(member) is not { } nameSpan)
            {
                continue;
            }

            Report(nameSpan, 2611, DiagnosticMessages.Format(2611, name, baseName, derivedName));
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // checkKindsOfPropertyMemberOverrides (TS2612 branch under useDefineForClassFields).
    private void ReportClassFieldOverwritesBaseProperty(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath)
    {
        if (!EmitStandardClassFields ||
            (declaration.Modifiers & SyntaxModifiers.Abstract) != 0 ||
            !TryGetDirectBaseClassDeclaration(declaration, out var baseDeclaration, out var baseSymbol) ||
            baseDeclaration is null ||
            (baseDeclaration.Modifiers & SyntaxModifiers.Abstract) != 0)
        {
            return;
        }

        var baseName = baseSymbol?.Name ?? baseDeclaration.Name?.Value ?? "base";
        ConstructorDeclarationSyntax? constructor = null;
        ClassAssignmentFlowResult? constructorFlow = null;
        var hasLookedUpConstructor = false;
        foreach (var member in declaration.Members)
        {
            if (member is not PropertyDeclarationSyntax property ||
                IsStaticClassElement(property) ||
                (property.Modifiers & (SyntaxModifiers.Abstract | SyntaxModifiers.Declare | SyntaxModifiers.Accessor)) != 0 ||
                property.Initializer is not null ||
                IsPrivateModifierMember(property) ||
                GetClassElementName(property) is not { } name ||
                name.StartsWith('#'))
            {
                continue;
            }

            if (!TryLookupInheritedClassInstanceMember(baseDeclaration, name, out var baseKind, out _) ||
                baseKind is not (ClassInstanceMemberKind.PropertyField or ClassInstanceMemberKind.ParameterProperty))
            {
                continue;
            }

            if (property.HasExclamation)
            {
                Report(property.Name.Span, 2612, DiagnosticMessages.Format(2612, name, baseName));
                continue;
            }

            if (!hasLookedUpConstructor)
            {
                hasLookedUpConstructor = true;
                constructor = declaration.Members
                    .OfType<ConstructorDeclarationSyntax>()
                    .FirstOrDefault(static candidate => candidate.Body is not null);
                if (constructor?.Body is not null)
                {
                    constructorFlow = AnalyzeClassAssignmentFlow(
                        constructor.Body.Statements,
                        typeEnvironment,
                        namespacePath);
                }
            }

            if (constructor is null || property.Name is not IdentifierNameSyntax)
            {
                Report(property.Name.Span, 2612, DiagnosticMessages.Format(2612, name, baseName));
                continue;
            }

            if (!StrictNullChecks || constructorFlow is null)
            {
                Report(property.Name.Span, 2612, DiagnosticMessages.Format(2612, name, baseName));
                continue;
            }

            if (!constructorFlow.HasExitAntecedent)
            {
                continue;
            }

            var key = TryGetClassPropertyDeclarationKey(property, typeEnvironment, namespacePath, out var resolvedKey)
                ? resolvedKey
                : name;
            if (constructorFlow.ExitState.TryGetValue(key, out var state) && state.DefinitelyAssigned)
            {
                continue;
            }

            Report(property.Name.Span, 2612, DiagnosticMessages.Format(2612, name, baseName));
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // checkPropertyAccessibilityAtLocation's isSuper prelude: instance class fields
    // (non-static, non-accessor PropertyDeclaration) cannot be read through `super`.
    // This check runs before private/protected accessibility rules and applies to all
    // such fields regardless of visibility.
    private void CheckInstanceSuperClassFieldAccesses(ClassDeclarationSyntax declaration)
    {
        if (!_checkedInstanceSuperFieldDeclarations.Add(declaration) ||
            declaration.Members.Count == 0 ||
            !TryGetDirectBaseClassDeclaration(declaration, out var baseDeclaration, out _) ||
            baseDeclaration is null)
        {
            return;
        }

        var accesses = new List<PropertyAccessExpressionSyntax>();
        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case MethodDeclarationSyntax { Body: { } methodBody } method when
                    (method.Modifiers & SyntaxModifiers.Static) == 0:
                    CollectInstanceSuperPropertyAccesses(methodBody, accesses);
                    break;
                case GetAccessorDeclarationSyntax { Body: { } getterBody } getter when
                    (getter.Modifiers & SyntaxModifiers.Static) == 0:
                    CollectInstanceSuperPropertyAccesses(getterBody, accesses);
                    break;
                case SetAccessorDeclarationSyntax { Body: { } setterBody } setter when
                    (setter.Modifiers & SyntaxModifiers.Static) == 0:
                    CollectInstanceSuperPropertyAccesses(setterBody, accesses);
                    break;
                case ConstructorDeclarationSyntax { Body: { } constructorBody }:
                    CollectInstanceSuperPropertyAccesses(constructorBody, accesses);
                    break;
                case PropertyDeclarationSyntax { Initializer: { } initializer } property when
                    (property.Modifiers & SyntaxModifiers.Static) == 0:
                    CollectInstanceSuperPropertyAccesses(initializer, accesses);
                    break;
            }
        }

        foreach (var access in accesses)
        {
            if (access.IsOptional)
            {
                continue;
            }

            var memberName = access.Name.Value;
            if (!TryLookupInheritedClassInstanceMember(
                    baseDeclaration,
                    memberName,
                    out var kind,
                    out _) ||
                kind is not (ClassInstanceMemberKind.PropertyField or ClassInstanceMemberKind.PrivatePropertyField))
            {
                continue;
            }

            Report(access.Name.Span, 2855, DiagnosticMessages.Format(2855, memberName));
        }
    }

    private bool TryGetDirectBaseClassDeclaration(
        ClassDeclarationSyntax declaration,
        out ClassDeclarationSyntax? baseDeclaration,
        out ClassSymbol? baseSymbol)
    {
        baseDeclaration = null;
        baseSymbol = null;
        PrepareClassHeritageDeclarations();
        if (_classHeritageDeclarations is null ||
            !_classHeritageDeclarations.TryGetValue(declaration, out var info))
        {
            return false;
        }

        foreach (var baseInfo in info.Bases)
        {
            baseSymbol = baseInfo.TargetClassSymbol;
            baseDeclaration = baseInfo.TargetClass ?? baseSymbol?.Declaration;
            if (baseDeclaration is not null || baseSymbol is not null)
            {
                return true;
            }
        }

        return false;
    }

    private bool TryLookupInheritedClassInstanceMember(
        ClassDeclarationSyntax startDeclaration,
        string name,
        out ClassInstanceMemberKind kind,
        out ClassDeclarationSyntax? owner)
    {
        var visited = new HashSet<ClassDeclarationSyntax>(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
        ClassDeclarationSyntax? current = startDeclaration;
        while (current is not null && visited.Add(current))
        {
            var ownKind = LookupOwnClassInstanceMember(current, name);
            if (ownKind != ClassInstanceMemberKind.None)
            {
                kind = ownKind;
                owner = current;
                return true;
            }

            if (!TryGetDirectBaseClassDeclaration(current, out var next, out _))
            {
                break;
            }

            current = next;
        }

        kind = ClassInstanceMemberKind.None;
        owner = null;
        return false;
    }

    private static ClassInstanceMemberKind LookupOwnClassInstanceMember(
        ClassDeclarationSyntax declaration,
        string name)
    {
        foreach (var member in declaration.Members)
        {
            if (IsStaticClassElement(member))
            {
                continue;
            }

            switch (member)
            {
                case PropertyDeclarationSyntax property when GetNormalizedMemberName(property.Name) == name:
                    if ((property.Modifiers & SyntaxModifiers.Abstract) != 0)
                    {
                        return ClassInstanceMemberKind.Ignored;
                    }

                    return (property.Modifiers & SyntaxModifiers.Accessor) != 0
                        ? ClassInstanceMemberKind.Accessor
                        : (property.Modifiers & SyntaxModifiers.Private) != 0
                            ? ClassInstanceMemberKind.PrivatePropertyField
                            : ClassInstanceMemberKind.PropertyField;
                case GetAccessorDeclarationSyntax getter when GetNormalizedMemberName(getter.Name) == name:
                    return (getter.Modifiers & SyntaxModifiers.Private) != 0
                        ? ClassInstanceMemberKind.Ignored
                        : ClassInstanceMemberKind.Accessor;
                case SetAccessorDeclarationSyntax setter when GetNormalizedMemberName(setter.Name) == name:
                    return (setter.Modifiers & SyntaxModifiers.Private) != 0
                        ? ClassInstanceMemberKind.Ignored
                        : ClassInstanceMemberKind.Accessor;
                case MethodDeclarationSyntax method when GetNormalizedMemberName(method.Name) == name:
                    return (method.Modifiers & SyntaxModifiers.Private) != 0
                        ? ClassInstanceMemberKind.Ignored
                        : ClassInstanceMemberKind.Method;
                case ConstructorDeclarationSyntax constructor:
                    foreach (var parameter in constructor.Parameters)
                    {
                        if (parameter.Name is not IdentifierNameSyntax parameterName ||
                            parameterName.Value != name ||
                            (parameter.Modifiers &
                             (SyntaxModifiers.Public |
                              SyntaxModifiers.Private |
                              SyntaxModifiers.Protected |
                              SyntaxModifiers.Readonly)) == 0)
                        {
                            continue;
                        }

                        return (parameter.Modifiers & SyntaxModifiers.Private) != 0
                            ? ClassInstanceMemberKind.Ignored
                            : ClassInstanceMemberKind.ParameterProperty;
                    }

                    break;
            }
        }

        return ClassInstanceMemberKind.None;
    }

    private static string? GetClassElementName(ClassElementSyntax member)
    {
        var name = member switch
        {
            PropertyDeclarationSyntax property => property.Name,
            MethodDeclarationSyntax method => method.Name,
            GetAccessorDeclarationSyntax getter => getter.Name,
            SetAccessorDeclarationSyntax setter => setter.Name,
            _ => null,
        };
        return name is null ? null : GetNormalizedMemberName(name);
    }

    private static string? GetNormalizedMemberName(NameSyntax name) =>
        TryGetDuplicateMemberName(name, out var normalized) ? normalized : null;

    private static TextSpan? GetClassElementNameSpan(ClassElementSyntax member) => member switch
    {
        PropertyDeclarationSyntax property => property.Name.Span,
        MethodDeclarationSyntax method => method.Name.Span,
        GetAccessorDeclarationSyntax getter => getter.Name.Span,
        SetAccessorDeclarationSyntax setter => setter.Name.Span,
        _ => null,
    };

    private static void CollectInstanceSuperPropertyAccesses(
        SyntaxNode? node,
        List<PropertyAccessExpressionSyntax> accesses)
    {
        if (node is null)
        {
            return;
        }

        switch (node)
        {
            case PropertyAccessExpressionSyntax propertyAccess:
                if (!propertyAccess.IsOptional && propertyAccess.Expression is SuperExpressionSyntax)
                {
                    accesses.Add(propertyAccess);
                    return;
                }

                CollectInstanceSuperPropertyAccesses(propertyAccess.Expression, accesses);
                return;
            case ArrowFunctionSyntax arrow:
                foreach (var parameter in arrow.Parameters)
                {
                    CollectInstanceSuperPropertyAccesses(parameter.Initializer, accesses);
                }

                CollectInstanceSuperPropertyAccesses(arrow.Body, accesses);
                return;
            case FunctionDeclarationSyntax or FunctionExpressionSyntax or ClassDeclarationSyntax or ClassExpressionSyntax:
                return;
            case BlockSyntax block:
                CollectInstanceSuperPropertyAccesses(block.Statements, accesses);
                return;
            case VariableStatementSyntax variableStatement:
                CollectInstanceSuperPropertyAccesses(variableStatement.DeclarationList, accesses);
                return;
            case VariableDeclarationListSyntax declarationList:
                CollectInstanceSuperPropertyAccesses(declarationList.Declarations, accesses);
                return;
            case VariableDeclarationSyntax declaration:
                CollectInstanceSuperPropertyAccesses(declaration.Name, accesses);
                CollectInstanceSuperPropertyAccesses(declaration.Initializer, accesses);
                return;
            case BindingElementSyntax bindingElement:
                CollectInstanceSuperPropertyAccesses(bindingElement.PropertyName, accesses);
                CollectInstanceSuperPropertyAccesses(bindingElement.Name, accesses);
                CollectInstanceSuperPropertyAccesses(bindingElement.Initializer, accesses);
                return;
            case ObjectBindingPatternSyntax objectBindingPattern:
                CollectInstanceSuperPropertyAccesses(objectBindingPattern.Elements, accesses);
                return;
            case ArrayBindingPatternSyntax arrayBindingPattern:
                CollectInstanceSuperPropertyAccesses(arrayBindingPattern.Elements, accesses);
                return;
            case ComputedPropertyNameSyntax computedPropertyName:
                CollectInstanceSuperPropertyAccesses(computedPropertyName.Expression, accesses);
                return;
            case ExpressionStatementSyntax expressionStatement:
                CollectInstanceSuperPropertyAccesses(expressionStatement.Expression, accesses);
                return;
            case ReturnStatementSyntax returnStatement:
                CollectInstanceSuperPropertyAccesses(returnStatement.Expression, accesses);
                return;
            case ThrowStatementSyntax throwStatement:
                CollectInstanceSuperPropertyAccesses(throwStatement.Expression, accesses);
                return;
            case IfStatementSyntax ifStatement:
                CollectInstanceSuperPropertyAccesses(ifStatement.Condition, accesses);
                CollectInstanceSuperPropertyAccesses(ifStatement.ThenStatement, accesses);
                CollectInstanceSuperPropertyAccesses(ifStatement.ElseStatement, accesses);
                return;
            case WhileStatementSyntax whileStatement:
                CollectInstanceSuperPropertyAccesses(whileStatement.Condition, accesses);
                CollectInstanceSuperPropertyAccesses(whileStatement.Statement, accesses);
                return;
            case ForStatementSyntax forStatement:
                CollectInstanceSuperPropertyAccesses(forStatement.InitializerDeclaration, accesses);
                CollectInstanceSuperPropertyAccesses(forStatement.InitializerExpression, accesses);
                CollectInstanceSuperPropertyAccesses(forStatement.Condition, accesses);
                CollectInstanceSuperPropertyAccesses(forStatement.Incrementor, accesses);
                CollectInstanceSuperPropertyAccesses(forStatement.Statement, accesses);
                return;
            case ForInStatementSyntax forInStatement:
                CollectInstanceSuperPropertyAccesses(forInStatement.InitializerDeclaration, accesses);
                CollectInstanceSuperPropertyAccesses(forInStatement.InitializerExpression, accesses);
                CollectInstanceSuperPropertyAccesses(forInStatement.Expression, accesses);
                CollectInstanceSuperPropertyAccesses(forInStatement.Statement, accesses);
                return;
            case ForOfStatementSyntax forOfStatement:
                CollectInstanceSuperPropertyAccesses(forOfStatement.InitializerDeclaration, accesses);
                CollectInstanceSuperPropertyAccesses(forOfStatement.InitializerExpression, accesses);
                CollectInstanceSuperPropertyAccesses(forOfStatement.Expression, accesses);
                CollectInstanceSuperPropertyAccesses(forOfStatement.Statement, accesses);
                return;
            case DoStatementSyntax doStatement:
                CollectInstanceSuperPropertyAccesses(doStatement.Statement, accesses);
                CollectInstanceSuperPropertyAccesses(doStatement.Condition, accesses);
                return;
            case LabeledStatementSyntax labeledStatement:
                CollectInstanceSuperPropertyAccesses(labeledStatement.Statement, accesses);
                return;
            case WithStatementSyntax withStatement:
                CollectInstanceSuperPropertyAccesses(withStatement.Expression, accesses);
                CollectInstanceSuperPropertyAccesses(withStatement.Statement, accesses);
                return;
            case SwitchStatementSyntax switchStatement:
                CollectInstanceSuperPropertyAccesses(switchStatement.Expression, accesses);
                CollectInstanceSuperPropertyAccesses(switchStatement.CaseBlock, accesses);
                return;
            case CaseBlockSyntax caseBlock:
                CollectInstanceSuperPropertyAccesses(caseBlock.Clauses, accesses);
                return;
            case CaseClauseSyntax caseClause:
                CollectInstanceSuperPropertyAccesses(caseClause.Expression, accesses);
                CollectInstanceSuperPropertyAccesses(caseClause.Statements, accesses);
                return;
            case DefaultClauseSyntax defaultClause:
                CollectInstanceSuperPropertyAccesses(defaultClause.Statements, accesses);
                return;
            case TryStatementSyntax tryStatement:
                CollectInstanceSuperPropertyAccesses(tryStatement.TryBlock, accesses);
                CollectInstanceSuperPropertyAccesses(tryStatement.CatchClause, accesses);
                CollectInstanceSuperPropertyAccesses(tryStatement.FinallyBlock, accesses);
                return;
            case CatchClauseSyntax catchClause:
                CollectInstanceSuperPropertyAccesses(catchClause.VariableDeclaration, accesses);
                CollectInstanceSuperPropertyAccesses(catchClause.Block, accesses);
                return;
            case CallExpressionSyntax callExpression:
                CollectInstanceSuperPropertyAccesses(callExpression.Expression, accesses);
                CollectInstanceSuperPropertyAccesses(callExpression.Arguments, accesses);
                return;
            case NewExpressionSyntax newExpression:
                CollectInstanceSuperPropertyAccesses(newExpression.Expression, accesses);
                CollectInstanceSuperPropertyAccesses(newExpression.Arguments, accesses);
                return;
            case ElementAccessExpressionSyntax elementAccess:
                CollectInstanceSuperPropertyAccesses(elementAccess.Expression, accesses);
                CollectInstanceSuperPropertyAccesses(elementAccess.ArgumentExpression, accesses);
                return;
            case BinaryExpressionSyntax binaryExpression:
                CollectInstanceSuperPropertyAccesses(binaryExpression.Left, accesses);
                CollectInstanceSuperPropertyAccesses(binaryExpression.Right, accesses);
                return;
            case AssignmentExpressionSyntax assignmentExpression:
                CollectInstanceSuperPropertyAccesses(assignmentExpression.Left, accesses);
                CollectInstanceSuperPropertyAccesses(assignmentExpression.Right, accesses);
                return;
            case ConditionalExpressionSyntax conditionalExpression:
                CollectInstanceSuperPropertyAccesses(conditionalExpression.Condition, accesses);
                CollectInstanceSuperPropertyAccesses(conditionalExpression.WhenTrue, accesses);
                CollectInstanceSuperPropertyAccesses(conditionalExpression.WhenFalse, accesses);
                return;
            case ParenthesizedExpressionSyntax parenthesizedExpression:
                CollectInstanceSuperPropertyAccesses(parenthesizedExpression.Expression, accesses);
                return;
            case PrefixUnaryExpressionSyntax prefixUnary:
                CollectInstanceSuperPropertyAccesses(prefixUnary.Operand, accesses);
                return;
            case PostfixUnaryExpressionSyntax postfixUnary:
                CollectInstanceSuperPropertyAccesses(postfixUnary.Operand, accesses);
                return;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                CollectInstanceSuperPropertyAccesses(arrayLiteral.Elements, accesses);
                return;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            CollectInstanceSuperPropertyAccesses(assignment.Name, accesses);
                            CollectInstanceSuperPropertyAccesses(assignment.Initializer, accesses);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            CollectInstanceSuperPropertyAccesses(shorthand.Initializer, accesses);
                            break;
                        case SpreadAssignmentSyntax spreadAssignment:
                            CollectInstanceSuperPropertyAccesses(spreadAssignment.Expression, accesses);
                            break;
                    }
                }

                return;
            case SpreadElementSyntax spreadElement:
                CollectInstanceSuperPropertyAccesses(spreadElement.Expression, accesses);
                return;
            case AsExpressionSyntax asExpression:
                CollectInstanceSuperPropertyAccesses(asExpression.Expression, accesses);
                return;
            case TypeAssertionExpressionSyntax typeAssertion:
                CollectInstanceSuperPropertyAccesses(typeAssertion.Expression, accesses);
                return;
            case NonNullExpressionSyntax nonNullExpression:
                CollectInstanceSuperPropertyAccesses(nonNullExpression.Expression, accesses);
                return;
            case InstantiationExpressionSyntax instantiationExpression:
                CollectInstanceSuperPropertyAccesses(instantiationExpression.Expression, accesses);
                return;
            case TemplateExpressionSyntax templateExpression:
                foreach (var span in templateExpression.Spans)
                {
                    CollectInstanceSuperPropertyAccesses(span.Expression, accesses);
                }

                return;
            case TaggedTemplateExpressionSyntax taggedTemplate:
                CollectInstanceSuperPropertyAccesses(taggedTemplate.Tag, accesses);
                CollectInstanceSuperPropertyAccesses(taggedTemplate.Template, accesses);
                return;
            case YieldExpressionSyntax yieldExpression:
                CollectInstanceSuperPropertyAccesses(yieldExpression.Expression, accesses);
                return;
            case JsxElementSyntax jsxElement:
                CollectInstanceSuperPropertyAccesses(jsxElement.OpeningElement, accesses);
                CollectInstanceSuperPropertyAccesses(jsxElement.Children, accesses);
                CollectInstanceSuperPropertyAccesses(jsxElement.ClosingElement, accesses);
                return;
            case JsxFragmentSyntax jsxFragment:
                CollectInstanceSuperPropertyAccesses(jsxFragment.Children, accesses);
                return;
            case JsxOpeningElementSyntax jsxOpeningElement:
                CollectInstanceSuperPropertyAccesses(jsxOpeningElement.TagName, accesses);
                CollectInstanceSuperPropertyAccesses(jsxOpeningElement.Attributes, accesses);
                return;
            case JsxSelfClosingElementSyntax jsxSelfClosingElement:
                CollectInstanceSuperPropertyAccesses(jsxSelfClosingElement.TagName, accesses);
                CollectInstanceSuperPropertyAccesses(jsxSelfClosingElement.Attributes, accesses);
                return;
            case JsxClosingElementSyntax jsxClosingElement:
                CollectInstanceSuperPropertyAccesses(jsxClosingElement.TagName, accesses);
                return;
            case JsxAttributesSyntax jsxAttributes:
                CollectInstanceSuperPropertyAccesses(jsxAttributes.Properties, accesses);
                return;
            case JsxAttributeSyntax jsxAttribute:
                CollectInstanceSuperPropertyAccesses(jsxAttribute.Initializer, accesses);
                return;
            case JsxSpreadAttributeSyntax jsxSpreadAttribute:
                CollectInstanceSuperPropertyAccesses(jsxSpreadAttribute.Expression, accesses);
                return;
            case JsxExpressionSyntax jsxExpression:
                CollectInstanceSuperPropertyAccesses(jsxExpression.Expression, accesses);
                return;
        }
    }

    private static void CollectInstanceSuperPropertyAccesses(
        IEnumerable<SyntaxNode>? nodes,
        List<PropertyAccessExpressionSyntax> accesses)
    {
        if (nodes is null)
        {
            return;
        }

        foreach (var child in nodes)
        {
            CollectInstanceSuperPropertyAccesses(child, accesses);
        }
    }

    // Provenance: issue #60202 / internal/checker/checker.go getBaseConstructorTypeOfClass
    // and getDefaultConstructSignatures. When a heritage expression calls a mixin with a
    // class argument whose static type is still being resolved through a `typeof` heritage
    // type query back to the class being checked, the temporary structured type has no
    // construct signatures yet. Re-resolving it eagerly would hide the TS2345 that the
    // pinned checker reports for the cycle.
    private void CheckClassHeritageCircularTypeQueryArguments(ClassDeclarationSyntax declaration)
    {
        if (!_checkedHeritageCircularTypeQueryDeclarations.Add(declaration))
        {
            return;
        }

        var calls = new List<CallExpressionSyntax>();
        foreach (var clause in declaration.HeritageClauses)
        {
            if (clause.Token != SyntaxKind.ExtendsKeyword)
            {
                continue;
            }

            foreach (var heritage in clause.Types)
            {
                CollectHeritageCallExpressions(heritage.Expression, calls);
            }
        }

        if (calls.Count == 0)
        {
            return;
        }

        PrepareClassHeritageDeclarations();
        if (_classHeritageDeclarations is null ||
            !_classHeritageDeclarations.TryGetValue(declaration, out var declarationInfo))
        {
            return;
        }

        var namespacePath = _classDeclarationNamespacePaths.TryGetValue(declaration, out var recordedPath)
            ? recordedPath
            : declarationInfo.NamespacePath;
        var environment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
        var dependencies = GetClassHeritageTypeQueryDependencies();
        foreach (var call in calls)
        {
            if (!TryResolveHeritageCallSignature(
                    call,
                    namespacePath,
                    out var parameters,
                    out var typeParameters))
            {
                continue;
            }

            for (var argumentIndex = 0; argumentIndex < call.Arguments.Count; argumentIndex++)
            {
                var argument = call.Arguments[argumentIndex];
                if (argument is SpreadElementSyntax ||
                    UnwrapHeritageParentheses(argument) is not IdentifierExpressionSyntax argumentIdentifier ||
                    !TryResolveSourceClassDeclaration(argumentIdentifier.Value, namespacePath, out var referencedClass) ||
                    referencedClass is null ||
                    ReferenceEquals(referencedClass, declaration) ||
                    !DependsOnThroughTypeQuery(referencedClass, declaration, dependencies))
                {
                    continue;
                }

                if (!TryGetConstructorConstraintForArgument(
                        parameters,
                        typeParameters,
                        argumentIndex,
                        call,
                        environment,
                        namespacePath,
                        out var targetConstructor))
                {
                    continue;
                }

                var referencedName = referencedClass.Name?.Value ?? "default";
                var sourceType = CreateExplicitConstructorHeritageSourceType(
                        referencedClass,
                        namespacePath,
                        referencedName) ??
                    new ObjectType($"typeof {referencedName}", () => []);
                if (TypeRelations.TryCheckAssignable(sourceType, targetConstructor, out var failure))
                {
                    continue;
                }

                if (_diagnostics.Diagnostics.Any(diagnostic =>
                        diagnostic.Span == argument.Span && diagnostic.Code == 2345))
                {
                    continue;
                }

                var message = DiagnosticMessages.Format(
                    2345,
                    sourceType.DisplayName,
                    FormatConstructorTypeDisplayName(targetConstructor));
                if (failure.Chain.Count > 0)
                {
                    message += "\n" + string.Join("\n", failure.Chain);
                }

                Report(argument.Span, 2345, message);
            }
        }
    }

    private ObjectType? CreateExplicitConstructorHeritageSourceType(
        ClassDeclarationSyntax referencedClass,
        IReadOnlyList<string> namespacePath,
        string referencedName)
    {
        if (!referencedClass.Members.Any(static member => member is ConstructorDeclarationSyntax))
        {
            return null;
        }

        var classSymbol = ResolveClassSymbol(namespacePath, referencedClass);
        var instanceType = classSymbol?.Type ?? new ObjectType($"typeof {referencedName}", () => []);
        var environment = instanceType is ObjectType { TypeArguments: { } typeArguments }
            ? typeArguments
            : _resolver.CreateTypeArgumentMap(referencedClass.TypeParameters);
        var constructSignatures = ResolveClassConstructSignatures(
            referencedClass,
            instanceType,
            environment,
            referencedName);
        return constructSignatures.Count > 0
            ? new ObjectType(
                $"typeof {referencedName}",
                () => [],
                environment,
                constructSignatures: constructSignatures)
            : null;
    }

    private static void CollectHeritageCallExpressions(
        ExpressionSyntax expression,
        List<CallExpressionSyntax> calls)
    {
        switch (expression)
        {
            case CallExpressionSyntax call:
                calls.Add(call);
                CollectHeritageCallExpressions(call.Expression, calls);
                foreach (var argument in call.Arguments)
                {
                    CollectHeritageCallExpressions(argument, calls);
                }

                break;
            case ParenthesizedExpressionSyntax parenthesized:
                CollectHeritageCallExpressions(parenthesized.Expression, calls);
                break;
            case ConditionalExpressionSyntax conditional:
                CollectHeritageCallExpressions(conditional.Condition, calls);
                CollectHeritageCallExpressions(conditional.WhenTrue, calls);
                CollectHeritageCallExpressions(conditional.WhenFalse, calls);
                break;
            case BinaryExpressionSyntax binary:
                CollectHeritageCallExpressions(binary.Left, calls);
                CollectHeritageCallExpressions(binary.Right, calls);
                break;
            case AssignmentExpressionSyntax assignment:
                CollectHeritageCallExpressions(assignment.Left, calls);
                CollectHeritageCallExpressions(assignment.Right, calls);
                break;
            case PrefixUnaryExpressionSyntax prefix:
                CollectHeritageCallExpressions(prefix.Operand, calls);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                CollectHeritageCallExpressions(postfix.Operand, calls);
                break;
            case AsExpressionSyntax asExpression:
                CollectHeritageCallExpressions(asExpression.Expression, calls);
                break;
            case TypeAssertionExpressionSyntax typeAssertion:
                CollectHeritageCallExpressions(typeAssertion.Expression, calls);
                break;
            case NonNullExpressionSyntax nonNull:
                CollectHeritageCallExpressions(nonNull.Expression, calls);
                break;
            case InstantiationExpressionSyntax instantiation:
                CollectHeritageCallExpressions(instantiation.Expression, calls);
                break;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements)
                {
                    CollectHeritageCallExpressions(element, calls);
                }

                break;
            case SpreadElementSyntax spread:
                CollectHeritageCallExpressions(spread.Expression, calls);
                break;
        }
    }

    private static ExpressionSyntax UnwrapHeritageParentheses(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression;
    }

    private bool TryResolveHeritageCallSignature(
        CallExpressionSyntax call,
        IReadOnlyList<string> namespacePath,
        out IReadOnlyList<ParameterType> parameters,
        out IReadOnlyList<TypeParameterType> typeParameters)
    {
        parameters = [];
        typeParameters = [];
        if (UnwrapHeritageParentheses(call.Expression) is not IdentifierExpressionSyntax calleeIdentifier ||
            !TryLookupHeritageValue(calleeIdentifier.Value, namespacePath, out var calleeValue))
        {
            return false;
        }

        if (!calleeValue.IsTypeResolved)
        {
            ResolveValueSymbolType(calleeValue, topLevel: false);
        }

        switch (TypeRelations.Materialize(calleeValue.Type))
        {
            case FunctionType function:
                parameters = function.Parameters;
                typeParameters = function.TypeParameters;
                return true;
            case ObjectType { CallSignatures.Count: 1 } callable:
                parameters = callable.CallSignatures[0].Parameters;
                typeParameters = callable.CallSignatures[0].TypeParameters;
                return true;
            default:
                return false;
        }
    }

    private bool TryLookupHeritageValue(
        string name,
        IReadOnlyList<string> namespacePath,
        out ValueSymbol value)
    {
        for (var length = namespacePath.Count; length > 0; length--)
        {
            var scope = _resolver.FindNamespaceScope(namespacePath.Take(length).ToArray());
            if (scope is not null && scope.Values.TryGetValue(name, out value!))
            {
                return true;
            }
        }

        return _values.TryGetValue(name, out value!) ||
               TryLookupValueIncludingGlobals(name, out value!);
    }

    private bool TryResolveSourceClassDeclaration(
        string name,
        IReadOnlyList<string> namespacePath,
        out ClassDeclarationSyntax? declaration)
    {
        declaration = null;
        for (var length = namespacePath.Count; length > 0 && declaration is null; length--)
        {
            var scope = _resolver.FindNamespaceScope(namespacePath.Take(length).ToArray());
            if (scope is null)
            {
                continue;
            }

            if (scope.Types.TryGetValue(name, out var scopedType) && scopedType is ClassSymbol scopedClass)
            {
                declaration = scopedClass.Declaration;
                break;
            }

            if (scope.Values.TryGetValue(name, out var scopedValue))
            {
                declaration = GetClassDeclaration(scopedValue);
            }
        }

        if (declaration is null &&
            _types.TryGetValue(name, out var typeSymbol) &&
            typeSymbol is ClassSymbol classSymbol)
        {
            declaration = classSymbol.Declaration;
        }

        if (declaration is null &&
            _values.TryGetValue(name, out var valueSymbol))
        {
            declaration = GetClassDeclaration(valueSymbol);
        }

        return declaration is not null && ReferenceEquals(declaration.Source, _sourceFile.Source);
    }

    private bool TryGetConstructorConstraintForArgument(
        IReadOnlyList<ParameterType> parameters,
        IReadOnlyList<TypeParameterType> typeParameters,
        int argumentIndex,
        CallExpressionSyntax call,
        IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyList<string> namespacePath,
        out ConstructorType targetConstructor)
    {
        targetConstructor = null!;
        var parameter = argumentIndex < parameters.Count
            ? parameters[argumentIndex]
            : parameters.Count > 0 && parameters[^1].IsRest
                ? parameters[^1]
                : null;
        if (parameter is null)
        {
            return false;
        }

        var parameterType = parameter.Type;
        if (parameter.IsRest && TypeRelations.Materialize(parameterType) is ArrayType arrayType)
        {
            parameterType = arrayType.ElementType;
        }

        if (TypeRelations.Materialize(parameterType) is TypeParameterType parameterReference)
        {
            var constraint = parameterReference.ActualConstraint ?? parameterReference.Constraint;
            if (constraint is null)
            {
                return false;
            }

            var typeParameterIndex = -1;
            for (var i = 0; i < typeParameters.Count; i++)
            {
                if (ReferenceEquals(typeParameters[i].Identity, parameterReference.Identity))
                {
                    typeParameterIndex = i;
                    break;
                }
            }

            if (call.TypeArguments.Count > 0 && typeParameters.Count > 0)
            {
                if (typeParameterIndex >= 0 &&
                    typeParameterIndex < call.TypeArguments.Count &&
                    TypeRelations.Materialize(
                        _resolver.ResolveType(call.TypeArguments[typeParameterIndex], environment)).IsAny)
                {
                    // Provenance: internal/checker/checker.go checkTypeArguments/inferTypeArguments.
                    // The instantiated parameter type is any, so the constructor constraint does not reject the argument.
                    return false;
                }

                var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
                for (var i = 0; i < typeParameters.Count && i < call.TypeArguments.Count; i++)
                {
                    mapping[typeParameters[i].Identity] = _resolver.ResolveType(call.TypeArguments[i], environment);
                }

                constraint = TypeRelations.Substitute(constraint, mapping);
            }
            else if (typeParameterIndex >= 0 &&
                     HasAnyInferenceForTypeParameter(
                         parameters,
                         parameterReference.Identity,
                         call,
                         argumentIndex,
                         namespacePath))
            {
                // Provenance: internal/checker/checker.go inferTypeArguments and
                // internal/checker/inference.go common-supertype selection. An any candidate
                // widens the inferred constructor argument to any.
                return false;
            }

            parameterType = constraint;
        }

        if (TypeRelations.Materialize(parameterType) is not ConstructorType constructor)
        {
            return false;
        }

        targetConstructor = constructor;
        return true;
    }

    private bool HasAnyInferenceForTypeParameter(
        IReadOnlyList<ParameterType> parameters,
        object identity,
        CallExpressionSyntax call,
        int excludedArgumentIndex,
        IReadOnlyList<string> namespacePath)
    {
        for (var argumentIndex = 0; argumentIndex < call.Arguments.Count; argumentIndex++)
        {
            if (argumentIndex == excludedArgumentIndex || argumentIndex >= parameters.Count)
            {
                continue;
            }

            var parameter = parameters[argumentIndex];
            var parameterType = parameter.Type;
            if (parameter.IsRest && TypeRelations.Materialize(parameterType) is ArrayType arrayType)
            {
                parameterType = arrayType.ElementType;
            }

            if (TypeRelations.Materialize(parameterType) is not TypeParameterType candidate ||
                !ReferenceEquals(candidate.Identity, identity))
            {
                continue;
            }

            var argument = call.Arguments[argumentIndex];
            if (argument is SpreadElementSyntax ||
                UnwrapHeritageParentheses(argument) is not IdentifierExpressionSyntax identifier ||
                !TryLookupHeritageValue(identifier.Value, namespacePath, out var argumentValue))
            {
                continue;
            }

            if (!argumentValue.IsTypeResolved)
            {
                ResolveValueSymbolType(argumentValue, topLevel: false);
            }

            if (TypeRelations.Materialize(argumentValue.Type).IsAny)
            {
                return true;
            }
        }

        return false;
    }

    private static string FormatConstructorTypeDisplayName(ConstructorType constructor)
    {
        var typeParameterPrefix = constructor.TypeParameters.Count == 0
            ? string.Empty
            : $"<{string.Join(", ", constructor.TypeParameters.Select(static parameter => parameter.Name))}> ";
        var parameters = string.Join(
            ", ",
            constructor.Parameters.Select(static parameter =>
                $"{(parameter.IsRest ? "..." : string.Empty)}{parameter.Name}" +
                $"{(parameter.IsOptional && !parameter.IsRest ? "?" : string.Empty)}: {parameter.Type.DisplayName}"));
        var keyword = constructor.IsAbstract ? "abstract new" : "new";
        return $"{keyword} {typeParameterPrefix}({parameters}) => {constructor.InstanceType.DisplayName}";
    }

    private Dictionary<ClassDeclarationSyntax, HashSet<ClassDeclarationSyntax>> GetClassHeritageTypeQueryDependencies()
    {
        if (_classHeritageTypeQueryDependencies is not null)
        {
            return _classHeritageTypeQueryDependencies;
        }

        var dependencies = new Dictionary<ClassDeclarationSyntax, HashSet<ClassDeclarationSyntax>>(
            SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
        PrepareClassHeritageDeclarations();
        if (_classHeritageDeclarations is not null)
        {
            foreach (var pair in _classHeritageDeclarations)
            {
                var targets = new HashSet<ClassDeclarationSyntax>(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
                foreach (var clause in pair.Key.HeritageClauses)
                {
                    if (clause.Token != SyntaxKind.ExtendsKeyword)
                    {
                        continue;
                    }

                    foreach (var heritage in clause.Types)
                    {
                        foreach (var typeArgument in heritage.TypeArguments)
                        {
                            CollectTypeQueryClassReferences(
                                typeArgument,
                                pair.Value.NamespacePath,
                                targets);
                        }
                    }
                }

                if (targets.Count > 0)
                {
                    dependencies[pair.Key] = targets;
                }
            }
        }

        _classHeritageTypeQueryDependencies = dependencies;
        return dependencies;
    }

    private void CollectTypeQueryClassReferences(
        TypeSyntax type,
        IReadOnlyList<string> namespacePath,
        HashSet<ClassDeclarationSyntax> targets)
    {
        switch (type)
        {
            case TypeQuerySyntax query:
                if (query.ExpressionName is IdentifierNameSyntax queryName &&
                    TryResolveSourceClassDeclaration(queryName.Value, namespacePath, out var referencedClass) &&
                    referencedClass is not null)
                {
                    targets.Add(referencedClass);
                }

                foreach (var typeArgument in query.TypeArguments)
                {
                    CollectTypeQueryClassReferences(typeArgument, namespacePath, targets);
                }

                break;
            case TypeReferenceSyntax reference:
                foreach (var typeArgument in reference.TypeArguments)
                {
                    CollectTypeQueryClassReferences(typeArgument, namespacePath, targets);
                }

                break;
            case ArrayTypeSyntax array:
                CollectTypeQueryClassReferences(array.ElementType, namespacePath, targets);
                break;
            case TupleTypeSyntax tuple:
                foreach (var element in tuple.Elements)
                {
                    CollectTypeQueryClassReferences(element, namespacePath, targets);
                }

                break;
            case UnionTypeSyntax union:
                foreach (var member in union.Types)
                {
                    CollectTypeQueryClassReferences(member, namespacePath, targets);
                }

                break;
            case IntersectionTypeSyntax intersection:
                foreach (var member in intersection.Types)
                {
                    CollectTypeQueryClassReferences(member, namespacePath, targets);
                }

                break;
            case ParenthesizedTypeSyntax parenthesized:
                CollectTypeQueryClassReferences(parenthesized.Type, namespacePath, targets);
                break;
            case ConditionalTypeSyntax conditional:
                CollectTypeQueryClassReferences(conditional.CheckType, namespacePath, targets);
                CollectTypeQueryClassReferences(conditional.ExtendsType, namespacePath, targets);
                CollectTypeQueryClassReferences(conditional.TrueType, namespacePath, targets);
                CollectTypeQueryClassReferences(conditional.FalseType, namespacePath, targets);
                break;
            case InferTypeSyntax { Constraint: { } constraint }:
                CollectTypeQueryClassReferences(constraint, namespacePath, targets);
                break;
            case MappedTypeSyntax mapped:
                CollectTypeQueryClassReferences(mapped.Constraint, namespacePath, targets);
                if (mapped.NameType is not null)
                {
                    CollectTypeQueryClassReferences(mapped.NameType, namespacePath, targets);
                }

                if (mapped.Type is not null)
                {
                    CollectTypeQueryClassReferences(mapped.Type, namespacePath, targets);
                }

                break;
            case IndexedAccessTypeSyntax indexed:
                CollectTypeQueryClassReferences(indexed.ObjectType, namespacePath, targets);
                CollectTypeQueryClassReferences(indexed.IndexType, namespacePath, targets);
                break;
            case KeyOfTypeSyntax keyOf:
                CollectTypeQueryClassReferences(keyOf.Type, namespacePath, targets);
                break;
            case TypeOperatorSyntax typeOperator:
                CollectTypeQueryClassReferences(typeOperator.Type, namespacePath, targets);
                break;
            case FunctionTypeSyntax function:
                foreach (var parameter in function.Parameters)
                {
                    if (parameter.Type is not null)
                    {
                        CollectTypeQueryClassReferences(parameter.Type, namespacePath, targets);
                    }
                }

                if (function.ReturnType is not null)
                {
                    CollectTypeQueryClassReferences(function.ReturnType, namespacePath, targets);
                }

                break;
            case RestTypeSyntax rest:
                CollectTypeQueryClassReferences(rest.Type, namespacePath, targets);
                break;
            case OptionalTypeSyntax optional:
                CollectTypeQueryClassReferences(optional.Type, namespacePath, targets);
                break;
            case NamedTupleMemberSyntax named:
                CollectTypeQueryClassReferences(named.Type, namespacePath, targets);
                break;
            case ObjectTypeSyntax objectType:
                foreach (var member in objectType.Members)
                {
                    switch (member)
                    {
                        case PropertySignatureSyntax { Type: { } propertyType }:
                            CollectTypeQueryClassReferences(propertyType, namespacePath, targets);
                            break;
                        case MethodSignatureSyntax method:
                            foreach (var parameter in method.Parameters)
                            {
                                if (parameter.Type is not null)
                                {
                                    CollectTypeQueryClassReferences(parameter.Type, namespacePath, targets);
                                }
                            }

                            if (method.ReturnType is not null)
                            {
                                CollectTypeQueryClassReferences(method.ReturnType, namespacePath, targets);
                            }

                            break;
                        case CallSignatureSyntax call:
                            foreach (var parameter in call.Parameters)
                            {
                                if (parameter.Type is not null)
                                {
                                    CollectTypeQueryClassReferences(parameter.Type, namespacePath, targets);
                                }
                            }

                            if (call.ReturnType is not null)
                            {
                                CollectTypeQueryClassReferences(call.ReturnType, namespacePath, targets);
                            }

                            break;
                        case ConstructSignatureSyntax construct:
                            foreach (var parameter in construct.Parameters)
                            {
                                if (parameter.Type is not null)
                                {
                                    CollectTypeQueryClassReferences(parameter.Type, namespacePath, targets);
                                }
                            }

                            if (construct.ReturnType is not null)
                            {
                                CollectTypeQueryClassReferences(construct.ReturnType, namespacePath, targets);
                            }

                            break;
                        case IndexSignatureSyntax index:
                            CollectTypeQueryClassReferences(index.KeyType, namespacePath, targets);
                            CollectTypeQueryClassReferences(index.ValueType, namespacePath, targets);
                            break;
                    }
                }

                break;
        }
    }

    private static bool DependsOnThroughTypeQuery(
        ClassDeclarationSyntax start,
        ClassDeclarationSyntax target,
        IReadOnlyDictionary<ClassDeclarationSyntax, HashSet<ClassDeclarationSyntax>> dependencies)
    {
        var visited = new HashSet<ClassDeclarationSyntax>(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
        var stack = new Stack<ClassDeclarationSyntax>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!dependencies.TryGetValue(current, out var next)) continue;
            foreach (var candidate in next)
            {
                if (ReferenceEquals(candidate, target))
                {
                    return true;
                }

                if (visited.Add(candidate))
                {
                    stack.Push(candidate);
                }
            }
        }

        return false;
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
        var type = GetReadonlyIndexApparentType(rawBaseType);
        if (type is ObjectType objectType)
        {
            if (objectType.Properties.Any(property => property.Name == propertyName) ||
                propertyName == "prototype" && objectType.ConstructSignatures.Count > 0 ||
                (objectType.CallSignatures.Count > 0 || objectType.ConstructSignatures.Count > 0) &&
                    TryGetFunctionLikePropertyType(propertyName, out _) ||
                TryGetObjectPrototypePropertyType(propertyName, out _))
            {
                return false;
            }
        }

        var signatures = GetIndexSignaturesForReadonlyCheck(type);
        var signature = TypeRelations.FindApplicableIndexSignature(
            signatures,
            TypeOperations.StringLiteral(propertyName));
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
        var type = GetReadonlyIndexApparentType(rawBaseType);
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

                var signature = TypeRelations.FindApplicableIndexSignature(
                    objectType.IndexSignatures,
                    indexType);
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
                var unionSignatures = GetIndexSignaturesForReadonlyCheck(union);
                var signature = TypeRelations.FindApplicableIndexSignature(
                    unionSignatures,
                    TypeRelations.Materialize(rawIndexType));
                if (signature?.IsReadonly != true)
                {
                    return false;
                }

                ownerDisplayName = type.DisplayName;
                return true;
            }
            case IntersectionType intersection:
            {
                var intersectionSignatures = GetIndexSignaturesForReadonlyCheck(intersection);
                var signature = TypeRelations.FindApplicableIndexSignature(
                    intersectionSignatures,
                    TypeRelations.Materialize(rawIndexType));
                if (signature?.IsReadonly != true)
                {
                    return false;
                }

                ownerDisplayName = type.DisplayName;
                return true;
            }
            default:
                return false;
        }
    }

    private static IReadOnlyList<IndexSignatureType> GetIndexSignaturesForReadonlyCheck(
        TsType rawType,
        int depth = 0)
    {
        if (depth > 16)
        {
            return Array.Empty<IndexSignatureType>();
        }

        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case ObjectType objectType:
                return objectType.IndexSignatures;
            case ArrayType arrayType:
                return [new IndexSignatureType(PrimitiveType.Number, arrayType.ElementType, arrayType.IsReadonly)];
            case TupleType tupleType:
                return [new IndexSignatureType(PrimitiveType.Number, GetTupleIndexValueType(tupleType), tupleType.IsReadonly)];
            case UnionType union:
                return GetUnionIndexSignaturesForReadonlyCheck(union, depth);
            case IntersectionType intersection:
                return GetIntersectionIndexSignaturesForReadonlyCheck(intersection, depth);
            case TypeParameterType { Constraint: { } constraint }:
                return GetIndexSignaturesForReadonlyCheck(constraint, depth + 1);
            default:
                return Array.Empty<IndexSignatureType>();
        }
    }

    private static TsType GetTupleIndexValueType(TupleType tuple)
    {
        if (tuple.ElementTypes.Count > 0)
        {
            var lastIndex = tuple.ElementTypes.Count - 1;
            var lastElement = tuple.ElementTypes[lastIndex];
            if (tuple.IsRestElement(lastIndex) &&
                TryGetIterableElementType(lastElement, out var projectedRestElement))
            {
                return projectedRestElement;
            }
        }

        return PrimitiveType.Undefined;
    }

    private static IReadOnlyList<IndexSignatureType> GetUnionIndexSignaturesForReadonlyCheck(
        UnionType union,
        int depth)
    {
        var memberSignatures = new List<IReadOnlyList<IndexSignatureType>>(union.Types.Count);
        foreach (var rawMember in union.Types)
        {
            var member = TypeRelations.Materialize(rawMember);
            if (member is PrimitiveType { DisplayName: "null" or "undefined" } or ErrorType ||
                member.IsNever)
            {
                continue;
            }

            memberSignatures.Add(GetIndexSignaturesForReadonlyCheck(member, depth + 1));
        }

        if (memberSignatures.Count == 0 || memberSignatures[0].Count == 0)
        {
            return Array.Empty<IndexSignatureType>();
        }

        List<IndexSignatureType>? result = null;
        foreach (var sourceSignature in memberSignatures[0])
        {
            var matched = new IndexSignatureType?[memberSignatures.Count];
            matched[0] = sourceSignature;
            var presentInAll = true;
            for (var i = 1; i < memberSignatures.Count; i++)
            {
                var candidateIndex = FindEquivalentIndexSignatureIndex(
                    memberSignatures[i],
                    sourceSignature.KeyType);
                if (candidateIndex < 0)
                {
                    presentInAll = false;
                    break;
                }

                matched[i] = memberSignatures[i][candidateIndex];
            }

            if (!presentInAll)
            {
                continue;
            }

            var first = matched[0]!;
            var allSameValueType = true;
            var isReadonly = first.IsReadonly;
            for (var i = 1; i < matched.Length; i++)
            {
                var current = matched[i]!;
                allSameValueType &= ReferenceEquals(first.ValueType, current.ValueType);
                isReadonly |= current.IsReadonly;
            }

            TsType valueType;
            if (allSameValueType)
            {
                valueType = first.ValueType;
            }
            else
            {
                var valueTypes = new TsType[matched.Length];
                for (var i = 0; i < matched.Length; i++)
                {
                    valueTypes[i] = matched[i]!.ValueType;
                }

                valueType = UnionType.CreateFromResolvedTypes(valueTypes);
            }

            result ??= new List<IndexSignatureType>(memberSignatures[0].Count);
            result.Add(new IndexSignatureType(
                sourceSignature.KeyType,
                valueType,
                isReadonly,
                sourceSignature.ParameterName));
        }

        return result is not null ? result : Array.Empty<IndexSignatureType>();
    }

    private static IReadOnlyList<IndexSignatureType> GetIntersectionIndexSignaturesForReadonlyCheck(
        IntersectionType intersection,
        int depth)
    {
        var result = new List<IndexSignatureType>();
        foreach (var rawMember in intersection.Types)
        {
            var member = TypeRelations.Materialize(rawMember);
            if (member is ErrorType || member.IsNever)
            {
                continue;
            }

            foreach (var signature in GetIndexSignaturesForReadonlyCheck(member, depth + 1))
            {
                var existingIndex = FindEquivalentIndexSignatureIndex(result, signature.KeyType);
                if (existingIndex < 0)
                {
                    result.Add(signature);
                    continue;
                }

                var existing = result[existingIndex];
                var valueType = ReferenceEquals(existing.ValueType, signature.ValueType)
                    ? existing.ValueType
                    : IntersectionType.CreateNormalized([existing.ValueType, signature.ValueType]);
                result[existingIndex] = new IndexSignatureType(
                    existing.KeyType,
                    valueType,
                    existing.IsReadonly && signature.IsReadonly,
                    existing.ParameterName);
            }
        }

        return result;
    }

    private static TsType GetReadonlyIndexApparentType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        for (var i = 0; i < 16 && type is TypeParameterType { Constraint: { } constraint }; i++)
        {
            type = TypeRelations.Materialize(constraint);
        }

        return type;
    }

    private static int FindEquivalentIndexSignatureIndex(
        IReadOnlyList<IndexSignatureType> signatures,
        TsType keyType)
    {
        for (var i = 0; i < signatures.Count; i++)
        {
            if (TypeRelations.AreIdentical(signatures[i].KeyType, keyType))
            {
                return i;
            }
        }

        return -1;
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go class static index signatures are exposed on the
    // constructor/static side (typeof Class), not on the instance type.
    private IReadOnlyList<IndexSignatureType> ResolveClassStaticIndexSignatures(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment) =>
        _resolver.ResolveClassStaticIndexSignatures(declaration, environment);
}


