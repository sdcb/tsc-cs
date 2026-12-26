using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly record struct DestructuringAssignmentFlowUpdate(
        ValueSymbol? Symbol,
        FlowPath? Path,
        TsType Type);

    private FlowState? _destructuringDefaultFlowSnapshot;
    private bool _mergeDestructuringDefaultSnapshot;

    private TsType CheckDestructuringDefaultExpression(ExpressionSyntax expression)
    {
        if (_destructuringDefaultFlowSnapshot is null)
        {
            return CheckExpression(expression);
        }

        // Provenance: pinned typescript-go internal/checker/flow.go getTypeWithDefault.
        // Default expressions are part of the destructuring RHS and observe the flow state
        // from before this pattern's target assignments, including earlier targets.
        var currentFlow = _flow;
        var beforeDefaultFlow = _destructuringDefaultFlowSnapshot;
        _flow = beforeDefaultFlow.Clone();
        try
        {
            var type = CheckExpression(expression);
            MergeDefaultExpressionFlowEffects(currentFlow, beforeDefaultFlow, _flow);
            return type;
        }
        finally
        {
            _flow = currentFlow;
        }
    }

    private static void MergeDefaultExpressionFlowEffects(
        FlowState target,
        FlowState before,
        FlowState after)
    {
        foreach (var pair in after.Assigned)
        {
            if (!before.Assigned.TryGetValue(pair.Key, out var previous) || previous != pair.Value)
            {
                target.Assigned[pair.Key] = pair.Value;
            }
        }

        foreach (var pair in after.Narrowed)
        {
            if (!before.Narrowed.TryGetValue(pair.Key, out var previous) ||
                (!ReferenceEquals(previous, pair.Value) && !FlowTypesMatch(previous, pair.Value)))
            {
                target.Narrowed[pair.Key] = pair.Value;
            }
        }

        foreach (var pair in before.Narrowed)
        {
            if (!after.Narrowed.ContainsKey(pair.Key) &&
                target.Narrowed.TryGetValue(pair.Key, out var current) &&
                FlowTypesMatch(current, pair.Value))
            {
                target.Narrowed.Remove(pair.Key);
            }
        }

        foreach (var pair in after.Paths)
        {
            var beforeHas = before.Paths.TryGetValue(pair.Key, out var previous);
            var originChanged = before.Paths.IsAssigned(pair.Key) != after.Paths.IsAssigned(pair.Key);
            if (!beforeHas ||
                (!ReferenceEquals(previous, pair.Value) && !FlowTypesMatch(previous!, pair.Value)) ||
                originChanged)
            {
                target.Paths.SetWithOrigin(pair.Key, pair.Value, after.Paths.IsAssigned(pair.Key));
            }
        }

        foreach (var pair in before.Paths)
        {
            if (!after.Paths.ContainsKey(pair.Key) &&
                target.Paths.TryGetValue(pair.Key, out var current) &&
                FlowTypesMatch(current, pair.Value))
            {
                target.Paths.Remove(pair.Key);
            }
        }
    }

    private void ApplyDestructuringAssignmentFlowUpdate(
        FlowState state,
        DestructuringAssignmentFlowUpdate update)
    {
        if (update.Symbol is { } symbol)
        {
            state.Assigned[symbol] = true;
            SetFlowType(state, symbol, update.Type);
            ClearFlowPathsForSymbol(state, symbol);
        }
        else if (update.Path is { Root: not null } path)
        {
            ClearFlowPathAndDescendants(state, path, includeSelf: false);
            state.Paths[path] = update.Type;
        }
    }

    private void RecordAndApplyDestructuringAssignmentFlowUpdate(
        List<DestructuringAssignmentFlowUpdate>? flowUpdates,
        DestructuringAssignmentFlowUpdate update,
        bool isObjectRestTarget = false)
    {
        ApplyDestructuringAssignmentFlowUpdate(_flow, update);
        if (_mergeDestructuringDefaultSnapshot && _destructuringDefaultFlowSnapshot is { } snapshot)
        {
            MergeLoopHeaderTargetIntoDefaultSnapshot(snapshot, update);
        }

        if (flowUpdates is null)
        {
            return;
        }

        // Provenance: pinned typescript-go internal/checker/flow.go getAssignedType
        // has no SpreadAssignment case. Object rest assignment flow therefore falls
        // back to the reference's declared type instead of narrowing to the rest type.
        if (isObjectRestTarget)
        {
            update = update.Symbol is { } symbol
                ? new DestructuringAssignmentFlowUpdate(symbol, null, symbol.Type)
                : update.Path is { Root: not null } path
                    ? new DestructuringAssignmentFlowUpdate(null, path, GetDeclaredFlowPathType(path))
                    : update;
        }

        flowUpdates.Add(update);
    }

    private void MergeLoopHeaderTargetIntoDefaultSnapshot(
        FlowState snapshot,
        DestructuringAssignmentFlowUpdate update)
    {
        if (update.Symbol is { } symbol)
        {
            var existing = GetFlowTypeForState(snapshot, symbol);
            var combined = CombineDestructuringTypes(existing, update.Type);
            snapshot.Assigned[symbol] = true;
            if (FlowTypesMatch(combined, symbol.Type))
            {
                snapshot.Narrowed.Remove(symbol);
            }
            else
            {
                snapshot.Narrowed[symbol] = combined;
            }
        }
        else if (update.Path is { Root: not null } path)
        {
            var existing = snapshot.Paths.TryGetValue(path, out var current)
                ? current
                : GetDeclaredFlowPathType(path);
            snapshot.Paths.SetWithOrigin(path, CombineDestructuringTypes(existing, update.Type), assigned: false);
        }
    }

    private TsType CheckDestructuringAssignment(AssignmentExpressionSyntax assignment, TsType? contextualType)
    {
        var rightType = contextualType is null
            ? CheckExpression(assignment.Right)
            : CheckExpressionWithContextPropagated(assignment.Right, contextualType).Type;
        var previousDefaultFlow = _destructuringDefaultFlowSnapshot;
        var previousMergeSnapshot = _mergeDestructuringDefaultSnapshot;
        _destructuringDefaultFlowSnapshot = _flow.Clone();
        _mergeDestructuringDefaultSnapshot = false;
        try
        {
            CheckDestructuringAssignmentPattern(assignment.Left, rightType, assignment.Right);
        }
        finally
        {
            _destructuringDefaultFlowSnapshot = previousDefaultFlow;
            _mergeDestructuringDefaultSnapshot = previousMergeSnapshot;
        }

        return rightType;
    }

    private void CheckDestructuringAssignmentPattern(
        ExpressionSyntax pattern,
        TsType sourceType,
        ExpressionSyntax? sourceExpression,
        TextSpan? errorSpanOverride = null,
        int referenceErrorCode = 2364,
        int optionalReferenceErrorCode = 2779,
        int patternDepth = 0,
        List<DestructuringAssignmentFlowUpdate>? flowUpdates = null,
        bool isObjectRestTarget = false)
    {
        while (pattern is ParenthesizedExpressionSyntax parenthesized)
        {
            pattern = parenthesized.Expression;
        }

        if (pattern is BinaryExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } binaryDefault)
        {
            CheckDestructuringDefaultPattern(
                binaryDefault.Left,
                binaryDefault.Right,
                sourceType,
                sourceExpression,
                errorSpanOverride,
                referenceErrorCode,
                optionalReferenceErrorCode,
                patternDepth,
                flowUpdates,
                isObjectRestTarget);
            return;
        }

        if (pattern is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignmentDefault)
        {
            CheckDestructuringDefaultPattern(
                assignmentDefault.Left,
                assignmentDefault.Right,
                sourceType,
                sourceExpression,
                errorSpanOverride,
                referenceErrorCode,
                optionalReferenceErrorCode,
                patternDepth,
                flowUpdates,
                isObjectRestTarget);
            return;
        }

        switch (pattern)
        {
            case ArrayLiteralExpressionSyntax arrayPattern:
                CheckArrayDestructuringAssignment(
                    arrayPattern,
                    sourceType,
                    sourceExpression,
                    patternDepth + 1,
                    flowUpdates,
                    isObjectRestTarget);
                break;
            case ObjectLiteralExpressionSyntax objectPattern:
                CheckObjectDestructuringAssignment(
                    objectPattern,
                    sourceType,
                    sourceExpression,
                    patternDepth + 1,
                    flowUpdates,
                    isObjectRestTarget);
                break;
            case IdentifierExpressionSyntax identifier:
                BindDestructuringAssignmentIdentifier(
                    identifier.Value,
                    identifier.Span,
                    sourceType,
                    errorSpanOverride ?? identifier.Span,
                    flowUpdates: flowUpdates,
                    isObjectRestTarget: isObjectRestTarget);
                break;
            case PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax:
                if (!ValidateReferenceExpression(pattern, referenceErrorCode, optionalReferenceErrorCode))
                {
                    _ = CheckExpression(pattern);
                    return;
                }

                CheckDestructuringAssignmentTarget(
                    pattern,
                    sourceType,
                    sourceExpression,
                    errorSpanOverride,
                    flowUpdates,
                    isObjectRestTarget);
                break;
            default:
                if (!ValidateReferenceExpression(pattern, referenceErrorCode, optionalReferenceErrorCode))
                {
                    _ = CheckExpression(pattern);
                    return;
                }

                _ = CheckExpression(pattern);
                break;
        }
    }

    private void CheckDestructuringDefaultPattern(
        ExpressionSyntax left,
        ExpressionSyntax right,
        TsType sourceType,
        ExpressionSyntax? sourceExpression,
        TextSpan? errorSpanOverride,
        int referenceErrorCode,
        int optionalReferenceErrorCode,
        int patternDepth,
        List<DestructuringAssignmentFlowUpdate>? flowUpdates,
        bool isObjectRestTarget)
    {
        var defaultValueType = CheckDestructuringDefaultExpression(right);
        var isNestedDefault = patternDepth > 1;
        CheckDestructuringAssignmentPattern(
            left,
            defaultValueType,
            right,
            errorSpanOverride,
            referenceErrorCode,
            optionalReferenceErrorCode,
            patternDepth,
            flowUpdates,
            isNestedDefault ? false : isObjectRestTarget);
        var sourceBranchType = RemoveUndefinedFromDestructuringType(sourceType);
        if (!sourceBranchType.IsNever)
        {
            CheckDestructuringAssignmentPattern(
                left,
                sourceBranchType,
                sourceExpression,
                errorSpanOverride,
                referenceErrorCode,
                optionalReferenceErrorCode,
                patternDepth,
                isNestedDefault ? null : flowUpdates,
                isObjectRestTarget);
        }

        if (patternDepth == 1 &&
            TypeRelations.Materialize(defaultValueType) is not ErrorType &&
            TypeRelations.Materialize(sourceType) is not ErrorType)
        {
            // Provenance: pinned typescript-go internal/checker/flow.go
            // getTypeWithDefault returns getUnionType([getNonUndefinedType(t), defaultType]).
            // Flat destructuring defaults commit that combined assignment flow after the
            // independent per-branch diagnostics, instead of letting the source branch overwrite it.
            var combinedType = sourceBranchType.IsNever
                ? defaultValueType
                : CombineDestructuringTypes(sourceBranchType, defaultValueType);
            CommitDestructuringDefaultFlowType(left, combinedType, flowUpdates, isObjectRestTarget);
        }
    }

    private void CommitDestructuringDefaultFlowType(
        ExpressionSyntax target,
        TsType combinedType,
        List<DestructuringAssignmentFlowUpdate>? flowUpdates,
        bool isObjectRestTarget)
    {
        while (target is ParenthesizedExpressionSyntax parenthesized)
        {
            target = parenthesized.Expression;
        }

        if (target is IdentifierExpressionSyntax identifier)
        {
            if (!TryLookupValueIncludingGlobals(identifier.Value, out var symbol) ||
                symbol.DeclarationKind == SyntaxKind.ConstKeyword)
            {
                return;
            }

            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            var checkedType = WidenForAssignment(combinedType, symbol.Type);
            var isAssignable = TypeRelations.IsAssignableTo(checkedType, symbol.Type);
            RecordAndApplyDestructuringAssignmentFlowUpdate(
                flowUpdates,
                new DestructuringAssignmentFlowUpdate(
                    symbol,
                    null,
                    isAssignable ? checkedType : symbol.Type),
                isObjectRestTarget);
            return;
        }

        if (target is not (PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax))
        {
            return;
        }

        var resolved = ResolveAssignmentTarget(target);
        if (resolved.Type is null || resolved.Type is ErrorType || resolved.IsReadonlyProperty)
        {
            return;
        }

        var checkedTargetType = WidenForAssignment(combinedType, resolved.Type);
        var targetAssignable = TypeRelations.IsAssignableTo(checkedTargetType, resolved.Type);
        var flowType = targetAssignable ? checkedTargetType : resolved.Type;
        if (resolved.Symbol is { } targetSymbol)
        {
            RecordAndApplyDestructuringAssignmentFlowUpdate(
                flowUpdates,
                new DestructuringAssignmentFlowUpdate(targetSymbol, null, flowType),
                isObjectRestTarget);
        }
        else if (resolved.Path is { Root: not null } path)
        {
            RecordAndApplyDestructuringAssignmentFlowUpdate(
                flowUpdates,
                new DestructuringAssignmentFlowUpdate(null, path, flowType),
                isObjectRestTarget);
        }
    }

    private void CheckArrayDestructuringAssignment(
        ArrayLiteralExpressionSyntax pattern,
        TsType sourceType,
        ExpressionSyntax? sourceExpression,
        int patternDepth,
        List<DestructuringAssignmentFlowUpdate>? flowUpdates,
        bool isObjectRestTarget)
    {
        var materializedSource = TypeRelations.Materialize(sourceType);
        var isIterable = TryResolveDestructuringElementType(
            materializedSource,
            0,
            isRest: false,
            out _,
            out _,
            out _);
        if (!isIterable)
        {
            ReportDestructuringIterabilityError(materializedSource, pattern.Span);
        }

        for (var i = 0; i < pattern.Elements.Count; i++)
        {
            var element = pattern.Elements[i];
            if (element is OmittedExpressionSyntax)
            {
                continue;
            }

            if (element is SpreadElementSyntax spread)
            {
                if (i != pattern.Elements.Count - 1)
                {
                    Report(spread.Span, 2462, DiagnosticMessages.Format(2462));
                    continue;
                }

                var restExpression = UnwrapParentheses(spread.Expression);
                if (restExpression is BinaryExpressionSyntax
                    {
                        OperatorToken: SyntaxKind.EqualsToken,
                    } restBinaryDefault)
                {
                    // Provenance: pinned typescript-go internal/checker/grammarchecks.go
                    // checkGrammarForDisallowedTrailingComma's rest-initializer branch (TS1186).
                    Report(
                        GetAssignmentOperatorSpan(restBinaryDefault.Left, restBinaryDefault.Right),
                        1186,
                        DiagnosticMessages.Format(1186));
                    continue;
                }

                if (restExpression is AssignmentExpressionSyntax
                    {
                        OperatorToken: SyntaxKind.EqualsToken,
                    } restAssignmentDefault)
                {
                    Report(
                        GetAssignmentOperatorSpan(restAssignmentDefault.Left, restAssignmentDefault.Right),
                        1186,
                        DiagnosticMessages.Format(1186));
                    continue;
                }

                var restType = isIterable &&
                    TryResolveDestructuringElementType(
                        materializedSource,
                        i,
                        isRest: true,
                        out var resolvedRestType,
                        out _,
                        out _)
                    ? resolvedRestType
                    : PrimitiveType.Any;
                var restUpdates = flowUpdates is null
                    ? null
                    : new List<DestructuringAssignmentFlowUpdate>();
                CheckDestructuringAssignmentPattern(
                    spread.Expression,
                    restType,
                    sourceExpression,
                    patternDepth: patternDepth,
                    flowUpdates: restUpdates,
                    isObjectRestTarget: isObjectRestTarget);
                if (restUpdates is not null && flowUpdates is not null)
                {
                    if (!isObjectRestTarget)
                    {
                        var oracleRestFlowType = GetDestructuringArrayRestFlowType(
                            materializedSource,
                            restType);
                        if (!FlowTypesMatch(oracleRestFlowType, restType))
                        {
                            var restTarget = UnwrapParentheses(spread.Expression);
                            if (restTarget is IdentifierExpressionSyntax or
                                PropertyAccessExpressionSyntax or
                                ElementAccessExpressionSyntax)
                            {
                                foreach (var update in restUpdates)
                                {
                                    flowUpdates.Add(RetypeDestructuringAssignmentFlowUpdate(
                                        update,
                                        oracleRestFlowType));
                                }

                                continue;
                            }

                            var canReuseTupleSliceUpdates =
                                restTarget is ArrayLiteralExpressionSyntax &&
                                materializedSource is TupleType tupleSource &&
                                tupleSource.OptionalElements is null &&
                                tupleSource.RestElements is null &&
                                oracleRestFlowType is ArrayType arrayRestFlowType &&
                                tupleSource.ElementTypes.All(elementType =>
                                    FlowTypesMatch(elementType, arrayRestFlowType.ElementType));
                            if (!canReuseTupleSliceUpdates)
                            {
                                continue;
                            }
                        }
                    }

                    flowUpdates.AddRange(restUpdates);
                }

                continue;
            }

            TsType elementType;
            if (isIterable &&
                TryResolveDestructuringElementType(
                    materializedSource,
                    i,
                    isRest: false,
                    out var resolvedElementType,
                    out var tupleOutOfBounds,
                    out var tuple))
            {
                if (tupleOutOfBounds && tuple is not null)
                {
                    var hasDefault = UnwrapParentheses(element) is BinaryExpressionSyntax
                    {
                        OperatorToken: SyntaxKind.EqualsToken,
                    } or AssignmentExpressionSyntax
                    {
                        OperatorToken: SyntaxKind.EqualsToken,
                    };
                    if (!hasDefault)
                    {
                        ReportDestructuringTupleIndexError(tuple, i, element.Span);
                    }
                }

                elementType = resolvedElementType;
            }
            else
            {
                elementType = PrimitiveType.Any;
            }

            CheckDestructuringAssignmentPattern(
                element,
                elementType,
                sourceExpression,
                patternDepth: patternDepth,
                flowUpdates: flowUpdates,
                isObjectRestTarget: isObjectRestTarget);
        }
    }

    private void CheckObjectDestructuringAssignment(
        ObjectLiteralExpressionSyntax pattern,
        TsType sourceType,
        ExpressionSyntax? sourceExpression,
        int patternDepth,
        List<DestructuringAssignmentFlowUpdate>? flowUpdates,
        bool isObjectRestTarget)
    {
        var materializedSource = TypeRelations.Materialize(sourceType);
        if (pattern.Properties.Count == 0)
        {
            CheckObjectDestructuringNullishSource(pattern, materializedSource);
        }
        var nonRestKeys = new List<ObjectDestructuringKey>(pattern.Properties.Count);
        for (var propertyIndex = 0; propertyIndex < pattern.Properties.Count; propertyIndex++)
        {
            var property = pattern.Properties[propertyIndex];
            switch (property)
            {
                case PropertyAssignmentSyntax assignment:
                    var propertyKey = ResolveObjectDestructuringKey(assignment.Name);
                    nonRestKeys.Add(propertyKey);
                    if (propertyKey.PropertyName is { } assignedPropertyName)
                    {
                        CheckObjectDestructuringMemberAccessibility(
                            materializedSource,
                            assignedPropertyName,
                            assignment.Name,
                            propertyKey.ErrorSpan);
                    }
                    ReportMissingObjectDestructuringPropertyIfNeeded(
                        materializedSource,
                        propertyKey,
                        propertyKey.ErrorSpan);
                    var propertyType = ResolveObjectBindingElementTypeForKey(
                        materializedSource,
                        propertyKey,
                        reportErrors: true);
                    CheckDestructuringAssignmentPattern(
                        assignment.Initializer,
                        propertyType,
                        sourceExpression,
                        patternDepth: patternDepth,
                        flowUpdates: flowUpdates,
                        isObjectRestTarget: isObjectRestTarget);
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    var shorthandKey = ResolveObjectDestructuringKey(shorthand.Name);
                    nonRestKeys.Add(shorthandKey);
                    if (shorthandKey.PropertyName is { } shorthandPropertyName)
                    {
                        CheckObjectDestructuringMemberAccessibility(
                            materializedSource,
                            shorthandPropertyName,
                            shorthand.Name,
                            shorthandKey.ErrorSpan);
                    }
                    ReportMissingObjectDestructuringPropertyIfNeeded(
                        materializedSource,
                        shorthandKey,
                        shorthandKey.ErrorSpan);
                    var shorthandType = ResolveObjectBindingElementTypeForKey(
                        materializedSource,
                        shorthandKey,
                        reportErrors: true);
                    IReadOnlyList<TsType>? shorthandRelationBranches = null;
                    if (shorthand.Initializer is { } initializer)
                    {
                        var defaultType = CheckDestructuringDefaultExpression(initializer);
                        var sourceBranchType = RemoveUndefinedFromDestructuringType(shorthandType);
                        shorthandType = CombineDestructuringTypes(
                            sourceBranchType,
                            defaultType);
                        shorthandRelationBranches = [defaultType, sourceBranchType];
                    }

                    BindDestructuringAssignmentIdentifier(
                        shorthand.Name.Value,
                        shorthand.Name.Span,
                        shorthandType,
                        shorthand.Name.Span,
                        isShorthand: true,
                        relationBranchTypes: shorthandRelationBranches,
                        flowUpdates: flowUpdates,
                        isObjectRestTarget: isObjectRestTarget);
                    break;
                case SpreadAssignmentSyntax spread:
                    if (propertyIndex != pattern.Properties.Count - 1)
                    {
                        Report(spread.Span, 2462, DiagnosticMessages.Format(2462));
                    }

                    var restType = GetObjectRestType(materializedSource, nonRestKeys);
                    CheckDestructuringAssignmentPattern(
                        spread.Expression,
                        restType,
                        sourceExpression,
                        errorSpanOverride: spread.Expression.Span,
                        referenceErrorCode: 2701,
                        optionalReferenceErrorCode: 2778,
                        patternDepth: patternDepth,
                        flowUpdates: flowUpdates,
                        isObjectRestTarget: true);
                    break;
                case MethodDeclarationSyntax method:
                    // Provenance: pinned typescript-go internal/checker/checker.go
                    // checkDestructuringAssignment rejects method/accessor members in an
                    // assignment pattern as an expected property assignment (TS1136).
                    Report(method.Name.Span, 1136, DiagnosticMessages.Format(1136));
                    break;
                case GetAccessorDeclarationSyntax getter:
                    Report(getter.Name.Span, 1136, DiagnosticMessages.Format(1136));
                    break;
                case SetAccessorDeclarationSyntax setter:
                    Report(setter.Name.Span, 1136, DiagnosticMessages.Format(1136));
                    break;
            }
        }
    }

    private static TextSpan GetAssignmentOperatorSpan(ExpressionSyntax left, ExpressionSyntax right) =>
        new(
            TypeScriptCS.Emit.SourceMap.SourceMapRanges.SkipTrivia(
                left.Source,
                left.Span.End,
                right.Span.Start),
            1);

    private void CheckDestructuringAssignmentTarget(
        ExpressionSyntax target,
        TsType sourceType,
        ExpressionSyntax? sourceExpression,
        TextSpan? errorSpanOverride = null,
        List<DestructuringAssignmentFlowUpdate>? flowUpdates = null,
        bool isObjectRestTarget = false)
    {
        var resolved = ResolveAssignmentTarget(target);
        if (resolved.Type is null || resolved.Type is ErrorType)
        {
            return;
        }

        if (resolved.IsReadonlyProperty)
        {
            Report(
                resolved.ReadonlyNameSpan,
                2540,
                DiagnosticMessages.Format(2540, resolved.ReadonlyName!));
            if (resolved.Path is { Root: not null } readonlyPath)
            {
                ClearFlowPathAndDescendants(_flow, readonlyPath, includeSelf: true);
            }

            return;
        }

        var checkedType = WidenForAssignment(sourceType, resolved.Type);
        var isAssignable = TypeRelations.IsAssignableTo(checkedType, resolved.Type);
        var flowType = isAssignable ? checkedType : resolved.Type;
        if (resolved.Symbol is { } symbol)
        {
            RecordAndApplyDestructuringAssignmentFlowUpdate(
                flowUpdates,
                new DestructuringAssignmentFlowUpdate(symbol, null, flowType),
                isObjectRestTarget);
        }
        else if (resolved.Path is { Root: not null } path)
        {
            RecordAndApplyDestructuringAssignmentFlowUpdate(
                flowUpdates,
                new DestructuringAssignmentFlowUpdate(null, path, flowType),
                isObjectRestTarget);
        }

        if (!isAssignable)
        {
            var displayed = GetFreshLiteralRelationDisplayType(checkedType, resolved.Type, sourceExpression);
            ReportRelationFailure(displayed, resolved.Type, errorSpanOverride ?? target.Span, 2322);
        }
    }

    private void BindDestructuringAssignmentIdentifier(
        string name,
        TextSpan nameSpan,
        TsType sourceType,
        TextSpan errorSpan,
        bool isShorthand = false,
        IReadOnlyList<TsType>? relationBranchTypes = null,
        List<DestructuringAssignmentFlowUpdate>? flowUpdates = null,
        bool isObjectRestTarget = false)
    {
        if (!TryLookupValueIncludingGlobals(name, out var symbol))
        {
            if (isShorthand)
            {
                Report(nameSpan, 18004, DiagnosticMessages.Format(18004, name));
            }
            else
            {
                Report(nameSpan, 2304, DiagnosticMessages.Format(2304, name));
            }

            return;
        }

        if (!symbol.IsTypeResolved)
        {
            ResolveValueSymbolType(symbol, topLevel: false);
        }

        if (symbol.DeclarationKind == SyntaxKind.ConstKeyword)
        {
            Report(errorSpan, 2588, DiagnosticMessages.Format(2588, name));
            return;
        }

        var checkedType = WidenForAssignment(sourceType, symbol.Type);
        var isAssignable = TypeRelations.IsAssignableTo(checkedType, symbol.Type);
        // Provenance: pinned typescript-go flow.go getAssignmentReducedTypeWorker
        // returns the declared type for an erroneous assignment, leaving the binding
        // non-nullable after destructuring.
        RecordAndApplyDestructuringAssignmentFlowUpdate(
            flowUpdates,
            new DestructuringAssignmentFlowUpdate(
                symbol,
                null,
                isAssignable ? checkedType : symbol.Type),
            isObjectRestTarget);
        if (!isAssignable)
        {
            var failureType = checkedType;
            if (relationBranchTypes is not null)
            {
                foreach (var branchType in relationBranchTypes)
                {
                    var widenedBranch = WidenForAssignment(branchType, symbol.Type);
                    if (!TypeRelations.IsAssignableTo(widenedBranch, symbol.Type))
                    {
                        failureType = widenedBranch;
                        break;
                    }
                }
            }

            var displayed = GetFreshLiteralRelationDisplayType(failureType, symbol.Type, null);
            ReportRelationFailure(displayed, symbol.Type, errorSpan, 2322);
            return;
        }
    }

    private TsType GetDestructuringElementType(TsType rawSource, int index)
    {
        var source = TypeRelations.Materialize(rawSource);
        switch (source)
        {
            case ArrayType array:
                return TypeRelations.Materialize(array.ElementType);
            case TupleType tuple:
                if (index < tuple.ElementTypes.Count)
                {
                    var element = TypeRelations.Materialize(tuple.ElementTypes[index]);
                    if (tuple.IsOptionalElement(index) && StrictNullChecks)
                    {
                        return CombineDestructuringTypes(element, PrimitiveType.Undefined);
                    }

                    return element;
                }

                return tuple.ElementTypes.Count > 0
                    ? TypeRelations.Materialize(tuple.ElementTypes[^1])
                    : PrimitiveType.Undefined;
            case PrimitiveType { IsAny: true }:
                return PrimitiveType.Any;
            case PrimitiveType { DisplayName: "string" }:
                return PrimitiveType.String;
            case UnionType union:
                var members = new List<TsType>(union.Types.Count);
                foreach (var member in union.Types)
                {
                    var element = GetDestructuringElementType(member, index);
                    if (!element.IsNever && element is not PrimitiveType { DisplayName: "undefined" })
                    {
                        members.Add(element);
                    }
                }

                return members.Count == 0
                    ? PrimitiveType.Any
                    : CombineDestructuringTypes(members.ToArray());
            default:
                return PrimitiveType.Any;
        }
    }

    private TsType GetDestructuringPropertyType(TsType rawSource, string propertyName)
    {
        var source = TypeRelations.Materialize(rawSource);
        switch (source)
        {
            case PrimitiveType { IsAny: true }:
                return PrimitiveType.Any;
            case TypeParameterType { Constraint: { } constraint }:
                return GetDestructuringPropertyType(constraint, propertyName);
            case UnionType union:
                var members = new List<TsType>(union.Types.Count);
                foreach (var member in union.Types)
                {
                    if (member is PrimitiveType { DisplayName: "null" or "undefined" })
                    {
                        if (StrictNullChecks)
                        {
                            members.Add(PrimitiveType.Undefined);
                        }

                        continue;
                    }

                    var property = GetDestructuringPropertyType(member, propertyName);
                    if (!property.IsNever)
                    {
                        members.Add(property);
                    }
                }

                return members.Count == 0
                    ? PrimitiveType.Any
                    : CombineDestructuringTypes(members.ToArray());
            case ObjectType objectType:
                var declared = objectType.Properties.FirstOrDefault(
                    property => string.Equals(property.Name, propertyName, StringComparison.Ordinal));
                if (declared is not null)
                {
                    var propertyType = TypeRelations.Materialize(declared.Type);
                    return declared.IsOptional && StrictNullChecks
                        ? CombineDestructuringTypes(propertyType, PrimitiveType.Undefined)
                        : propertyType;
                }

                return objectType.GetIndexValueType(PrimitiveType.String) ??
                    objectType.IndexValueType ??
                    (StrictNullChecks ? PrimitiveType.Undefined : PrimitiveType.Any);
            default:
                return PrimitiveType.Any;
        }
    }

    private static TsType RemoveUndefinedFromDestructuringType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is PrimitiveType { DisplayName: "undefined" })
        {
            return PrimitiveType.Never;
        }

        if (type is not UnionType union)
        {
            return type;
        }

        var remaining = new List<TsType>(union.Types.Count);
        foreach (var member in union.Types)
        {
            var filtered = RemoveUndefinedFromDestructuringType(member);
            if (!filtered.IsNever)
            {
                remaining.Add(filtered);
            }
        }

        return remaining.Count switch
        {
            0 => PrimitiveType.Never,
            1 => remaining[0],
            _ => new UnionType(remaining),
        };
    }

    private static TsType CombineDestructuringTypes(params TsType[] types)
    {
        var members = new List<TsType>(types.Length);
        foreach (var rawType in types)
        {
            var type = TypeRelations.Materialize(rawType);
            if (type.IsNever)
            {
                continue;
            }

            if (type is UnionType union)
            {
                members.AddRange(union.Types);
            }
            else
            {
                members.Add(type);
            }
        }

        if (members.Count == 0)
        {
            return PrimitiveType.Never;
        }

        return members.Count == 1 ? members[0] : new UnionType(members);
    }

    private readonly HashSet<TextSpan> _reportedDestructuringIterabilityErrors = [];
    private readonly HashSet<(int Start, int Index)> _reportedTupleDestructuringErrors = [];

    private bool TryResolveDestructuringElementType(
        TsType rawSource,
        int index,
        bool isRest,
        out TsType elementType,
        out bool tupleOutOfBounds,
        out TupleType? tuple)
    {
        tupleOutOfBounds = false;
        tuple = null;
        var source = TypeRelations.Materialize(rawSource);
        if (source.IsAny || source is ErrorType)
        {
            elementType = PrimitiveType.Any;
            return true;
        }

        if (source is TypeParameterType { Constraint: not null } parameter)
        {
            return TryResolveDestructuringElementType(
                parameter.Constraint,
                index,
                isRest,
                out elementType,
                out tupleOutOfBounds,
                out tuple);
        }

        if (source is UnionType union)
        {
            var parts = new List<TsType>(union.Types.Count);
            foreach (var member in union.Types)
            {
                var materializedMember = TypeRelations.Materialize(member);
                if (!StrictNullChecks &&
                    materializedMember is PrimitiveType { DisplayName: "null" or "undefined" })
                {
                    continue;
                }

                if (!TryResolveDestructuringElementType(
                        materializedMember,
                        index,
                        isRest,
                        out var memberType,
                        out _,
                        out _))
                {
                    elementType = PrimitiveType.Any;
                    return false;
                }

                parts.Add(memberType);
            }

            elementType = parts.Count == 0
                ? PrimitiveType.Any
                : CombineDestructuringTypes(parts.ToArray());
            return true;
        }

        if (source is TupleType sourceTuple)
        {
            tuple = sourceTuple;
            if (isRest)
            {
                elementType = SliceTupleForDestructuring(sourceTuple, index);
                return true;
            }

            var restIndex = FindDestructuringTupleRestIndex(sourceTuple);
            if (restIndex >= 0 && index >= restIndex)
            {
                elementType = ProjectDestructuringRestElement(sourceTuple.ElementTypes[restIndex]);
                return true;
            }

            if (index >= 0 && index < sourceTuple.ElementTypes.Count)
            {
                elementType = sourceTuple.ElementTypes[index];
                if (sourceTuple.IsOptionalElement(index))
                {
                    elementType = CombineDestructuringTypes(elementType, PrimitiveType.Undefined);
                }

                return true;
            }

            tupleOutOfBounds = true;
            elementType = PrimitiveType.Undefined;
            return true;
        }

        if (source is ArrayType sourceArray)
        {
            elementType = isRest
                ? new ArrayType(sourceArray.ElementType)
                : AddDestructuringUncheckedUndefined(sourceArray.ElementType);
            return true;
        }

        if (source is PrimitiveType { DisplayName: "string" } ||
            source is LiteralType { BaseType.DisplayName: "string" })
        {
            elementType = isRest
                ? new ArrayType(PrimitiveType.String)
                : PrimitiveType.String;
            return true;
        }

        if (TryGetIterableElementType(source, out var iterableElementType))
        {
            elementType = isRest
                ? new ArrayType(iterableElementType)
                : AddDestructuringUncheckedUndefined(iterableElementType);
            return true;
        }

        elementType = PrimitiveType.Any;
        return false;
    }

    private TsType AddDestructuringUncheckedUndefined(TsType elementType)
    {
        if (!NoUncheckedIndexedAccess ||
            elementType.IsAny ||
            elementType is PrimitiveType { DisplayName: "unknown" or "undefined" } ||
            elementType is UnionType union &&
            union.Types.Any(static type => type is PrimitiveType { DisplayName: "undefined" }))
        {
            return elementType;
        }

        return CombineDestructuringTypes(elementType, PrimitiveType.Undefined);
    }

    private static int FindDestructuringTupleRestIndex(TupleType tuple)
    {
        for (var i = 0; i < tuple.ElementTypes.Count; i++)
        {
            if (tuple.IsRestElement(i))
            {
                return i;
            }
        }

        return -1;
    }

    private static TsType ProjectDestructuringRestElement(TsType rawRestType)
    {
        var restType = TypeRelations.Materialize(rawRestType);
        if (restType is TypeParameterType parameter &&
            (parameter.ActualConstraint ?? parameter.Constraint) is { } constraint)
        {
            return ProjectDestructuringRestElement(constraint);
        }

        if (restType is ArrayType array)
        {
            return array.ElementType;
        }

        if (restType is ObjectType { ArrayElementType: { } arrayElementType })
        {
            return arrayElementType;
        }

        if (restType is UnionType union)
        {
            var members = union.Types.Select(ProjectDestructuringRestElement).ToArray();
            return members.Length switch
            {
                0 => PrimitiveType.Never,
                1 => members[0],
                _ => new UnionType(members),
            };
        }

        if (restType is IntersectionType intersection)
        {
            var members = intersection.Types.Select(ProjectDestructuringRestElement).ToArray();
            return members.Length switch
            {
                0 => PrimitiveType.Unknown,
                1 => members[0],
                _ => new IntersectionType(members),
            };
        }

        if (restType is TupleType tuple)
        {
            var elements = new List<TsType>(tuple.ElementTypes.Count + 1);
            for (var i = 0; i < tuple.ElementTypes.Count; i++)
            {
                var element = tuple.ElementTypes[i];
                elements.Add(tuple.IsRestElement(i)
                    ? ProjectDestructuringRestElement(element)
                    : element);
                if (tuple.IsOptionalElement(i))
                {
                    elements.Add(PrimitiveType.Undefined);
                }
            }

            return elements.Count switch
            {
                0 => PrimitiveType.Undefined,
                1 => elements[0],
                _ => new UnionType(elements),
            };
        }

        return restType;
    }

    private TsType GetDestructuringArrayRestFlowType(TsType materializedSource, TsType fallbackRestType)
    {
        if (materializedSource is TupleType tuple)
        {
            return new ArrayType(GetForOfTupleElementType(tuple));
        }

        if (materializedSource is UnionType union &&
            union.Types.Any(static member => TypeRelations.Materialize(member) is TupleType))
        {
            var elementTypes = new List<TsType>(union.Types.Count);
            foreach (var member in union.Types)
            {
                var materialized = TypeRelations.Materialize(member);
                if (materialized is TupleType memberTuple)
                {
                    elementTypes.Add(GetForOfTupleElementType(memberTuple));
                }
                else if (TryGetIterableElementType(materialized, out var memberElementType))
                {
                    elementTypes.Add(memberElementType);
                }
                else
                {
                    return fallbackRestType;
                }
            }

            var elementType = elementTypes.Count switch
            {
                0 => PrimitiveType.Never,
                1 => elementTypes[0],
                _ => new UnionType(elementTypes),
            };
            return new ArrayType(elementType);
        }

        if (TryGetIterableElementType(materializedSource, out var iteratedElementType))
        {
            return new ArrayType(iteratedElementType);
        }

        return fallbackRestType;
    }

    private DestructuringAssignmentFlowUpdate RetypeDestructuringAssignmentFlowUpdate(
        DestructuringAssignmentFlowUpdate update,
        TsType sourceType)
    {
        if (update.Symbol is { } symbol)
        {
            var checkedType = WidenForAssignment(sourceType, symbol.Type);
            var isAssignable = TypeRelations.IsAssignableTo(checkedType, symbol.Type);
            return new DestructuringAssignmentFlowUpdate(
                symbol,
                null,
                isAssignable ? checkedType : symbol.Type);
        }

        if (update.Path is { Root: not null } path)
        {
            var declaredType = GetDeclaredFlowPathType(path);
            var checkedType = WidenForAssignment(sourceType, declaredType);
            var isAssignable = TypeRelations.IsAssignableTo(checkedType, declaredType);
            return new DestructuringAssignmentFlowUpdate(
                null,
                path,
                isAssignable ? checkedType : declaredType);
        }

        return update;
    }

    private static TsType SliceTupleForDestructuring(TupleType tuple, int start)
    {
        start = Math.Max(0, start);
        var restIndex = FindDestructuringTupleRestIndex(tuple);
        if (restIndex >= 0 && start >= restIndex)
        {
            return new ArrayType(ProjectDestructuringRestElement(tuple.ElementTypes[restIndex]));
        }

        if (start >= tuple.ElementTypes.Count)
        {
            return new TupleType([]);
        }

        var count = tuple.ElementTypes.Count - start;
        var elementTypes = tuple.ElementTypes.Skip(start).ToArray();
        var optionalElements = tuple.OptionalElements is null
            ? null
            : tuple.OptionalElements.Skip(start).Take(count).ToArray();
        var declaredElementTypes = tuple.DeclaredElementTypes is null
            ? null
            : tuple.DeclaredElementTypes.Skip(start).Take(count).ToArray();
        var restElements = tuple.RestElements is null
            ? null
            : tuple.RestElements.Skip(start).Take(count).ToArray();
        return new TupleType(
            elementTypes,
            tuple.IsReadonly,
            optionalElements,
            declaredElementTypes,
            restElements);
    }

    private void ReportDestructuringIterabilityError(TsType rawType, TextSpan span)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type.IsAny || type is ErrorType)
        {
            return;
        }

        if (_reportedDestructuringIterabilityErrors.Add(span))
        {
            Report(
                span,
                2488,
                DiagnosticMessages.Format(2488, FormatDestructuringIterabilityType(type)));
        }
    }

    private static string FormatDestructuringIterabilityType(TsType type)
    {
        if (type is not ObjectType { Properties.Count: > 0 } objectType)
        {
            return type.DisplayName;
        }

        var properties = new string[objectType.Properties.Count];
        for (var i = 0; i < properties.Length; i++)
        {
            var property = objectType.Properties[i];
            var propertyType = property.Name == "length" &&
                TypeRelations.Materialize(property.Type) is LiteralType { BaseType.DisplayName: "number" }
                    ? property.Type
                    : WidenType(property.Type);
            properties[i] = $"{property.Name}: {propertyType.DisplayName}";
        }

        return "{ " + string.Join("; ", properties) + "; }";
    }

    private void CheckObjectDestructuringNullishSource(
        ObjectLiteralExpressionSyntax pattern,
        TsType rawSource)
    {
        if (!StrictNullChecks)
        {
            return;
        }

        var source = TypeRelations.Materialize(rawSource);
        var hasNull = false;
        var hasUndefined = false;
        CollectNullish(source);
        if (hasNull && hasUndefined)
        {
            Report(pattern.Span, 2533, DiagnosticMessages.Format(2533));
        }
        else if (hasNull)
        {
            Report(pattern.Span, 2531, DiagnosticMessages.Format(2531));
        }
        else if (hasUndefined)
        {
            Report(pattern.Span, 2532, DiagnosticMessages.Format(2532));
        }

        void CollectNullish(TsType type)
        {
            type = TypeRelations.Materialize(type);
            switch (type)
            {
                case PrimitiveType { DisplayName: "null" }:
                    hasNull = true;
                    break;
                case PrimitiveType { DisplayName: "undefined" }:
                    hasUndefined = true;
                    break;
                case UnionType union:
                    foreach (var member in union.Types)
                    {
                        CollectNullish(member);
                    }

                    break;
                case TypeParameterType { Constraint: { } constraint }:
                    CollectNullish(constraint);
                    break;
            }
        }
    }

    private void ReportMissingObjectDestructuringPropertyIfNeeded(
        TsType rawSource,
        ObjectDestructuringKey key,
        TextSpan nameSpan)
    {
        if (TypeRelations.Materialize(key.Type) is UnionType keyUnion && key.PropertyName is null)
        {
            foreach (var member in keyUnion.Types)
            {
                if (TryGetStaticPropertyNameFromKeyType(member) is not { } unionName)
                {
                    continue;
                }

                if (!ObjectDestructuringSourceHasProperty(rawSource, unionName, out var unionContainingType))
                {
                    ReportMissingProperty(key.ErrorSpan, unionName, unionContainingType);
                    return;
                }
            }

            return;
        }

        if (key.PropertyName is not { } propertyName ||
            ObjectDestructuringSourceHasProperty(rawSource, propertyName, out var containingType))
        {
            return;
        }

        ReportMissingProperty(nameSpan, propertyName, containingType);
    }

    private bool ObjectDestructuringSourceHasProperty(
        TsType rawType,
        string propertyName,
        out TsType containingType)
    {
        var type = TypeRelations.Materialize(rawType);
        containingType = type;
        switch (type)
        {
            case PrimitiveType { IsAny: true } or ErrorType or MappedType or DeferredType:
                return true;
            case PrimitiveType { DisplayName: "unknown" }:
                return false;
            case PrimitiveType { DisplayName: "null" or "undefined" }:
                return true;
            case TypeParameterType { Constraint: { } constraint }:
                return ObjectDestructuringSourceHasProperty(constraint, propertyName, out containingType);
            case TypeParameterType:
                containingType = PrimitiveType.Unknown;
                return false;
            case UnionType union:
                foreach (var member in union.Types)
                {
                    var materialized = TypeRelations.Materialize(member);
                    if (materialized is PrimitiveType { DisplayName: "null" or "undefined" })
                    {
                        continue;
                    }

                    if (!ObjectDestructuringSourceHasProperty(materialized, propertyName, out _))
                    {
                        return false;
                    }
                }

                return true;
            case IntersectionType intersection:
                return intersection.Types.Any(member =>
                    ObjectDestructuringSourceHasProperty(member, propertyName, out _));
            case ObjectType objectType:
                if (objectType.GetProperty(propertyName) is not null ||
                    objectType.GetIndexValueType(PrimitiveType.String) is not null ||
                    objectType.IndexValueType is not null)
                {
                    return true;
                }

                containingType = objectType;
                return false;
            case ArrayType:
                if (propertyName == "length" ||
                    int.TryParse(
                        propertyName,
                        System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out _) ||
                    TryGetPropertyType(type, propertyName, out _))
                {
                    return true;
                }

                return false;
            case TupleType:
                if (propertyName == "length" ||
                    int.TryParse(
                        propertyName,
                        System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out _))
                {
                    return true;
                }

                return false;
            case FunctionType or ConstructorType:
                return TryGetPropertyType(type, propertyName, out _);
            case EnumType:
                if (TypeRelations.TryGetPrimitiveApparentType(PrimitiveType.Number, out var enumApparent))
                {
                    if (enumApparent.GetProperty(propertyName) is not null)
                    {
                        return true;
                    }

                    containingType = enumApparent;
                    return false;
                }

                return false;
            case PrimitiveType { DisplayName: "string" }:
                return IsNumericPropertyName(propertyName) ||
                    TypeRelations.TryGetPrimitiveApparentType(PrimitiveType.String, out var stringApparent) &&
                    stringApparent.GetProperty(propertyName) is not null;
            case PrimitiveType primitive when TypeRelations.TryGetPrimitiveApparentType(primitive, out var apparent):
                if (apparent.GetProperty(propertyName) is not null)
                {
                    return true;
                }

                containingType = apparent;
                return false;
            case LiteralType literal when TypeRelations.TryGetPrimitiveApparentType(literal.BaseType, out var literalApparent):
                if (literal.BaseType.DisplayName == "string" && IsNumericPropertyName(propertyName))
                {
                    return true;
                }

                if (literalApparent.GetProperty(propertyName) is not null)
                {
                    return true;
                }

                containingType = literalApparent;
                return false;
            default:
                return true;
        }
    }

    private void ReportDestructuringTupleIndexError(TupleType tuple, int index, TextSpan span)
    {
        if (_reportedTupleDestructuringErrors.Add((span.Start, index)))
        {
            Report(
                span,
                2493,
                DiagnosticMessages.Format(
                    2493,
                    tuple.DisplayName,
                    tuple.ElementTypes.Count,
                    index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
    }
}
