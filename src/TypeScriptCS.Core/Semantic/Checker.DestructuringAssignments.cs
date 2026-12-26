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
        var effectiveContext = contextualType ??
            GetDestructuringAssignmentPatternContextualType(assignment.Left);
        var rightType = effectiveContext is null
            ? CheckExpression(assignment.Right)
            : CheckExpressionWithContextPropagated(
                assignment.Right,
                effectiveContext,
                reportContextualMismatches: false).Type;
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

    private TsType? GetDestructuringAssignmentPatternContextualType(
        ExpressionSyntax rawPattern,
        int depth = 0)
    {
        if (depth >= 64)
        {
            return null;
        }

        var pattern = UnwrapParentheses(rawPattern);
        if (pattern is ObjectLiteralExpressionSyntax objectPattern)
        {
            var properties = new List<TsProperty>(objectPattern.Properties.Count);
            var hasRest = false;
            foreach (var property in objectPattern.Properties)
            {
                switch (property)
                {
                    case SpreadAssignmentSyntax:
                        hasRest = true;
                        break;
                    case PropertyAssignmentSyntax assignment:
                    {
                        var key = ResolveObjectDestructuringKey(assignment.Name);
                        if (key.PropertyName is not { } propertyName)
                        {
                            break;
                        }

                        var value = UnwrapAssignmentPatternDefault(assignment.Initializer, out var hasDefault);
                        var propertyType = value is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax
                            ? GetDestructuringAssignmentPatternContextualType(value, depth + 1) ?? PrimitiveType.Any
                            : PrimitiveType.Any;
                        AddContextualPatternProperty(properties, propertyName, propertyType, isOptional: false);
                        break;
                    }
                    case ShorthandPropertyAssignmentSyntax shorthand:
                    {
                        var key = ResolveObjectDestructuringKey(shorthand.Name);
                        if (key.PropertyName is { } propertyName)
                        {
                            AddContextualPatternProperty(
                                properties,
                                propertyName,
                                PrimitiveType.Any,
                                isOptional: false);
                        }

                        break;
                    }
                }
            }

            return new ObjectType(
                null,
                propertyResolver: () => properties,
                indexValueType: hasRest ? PrimitiveType.Any : null);
        }

        if (pattern is not ArrayLiteralExpressionSyntax arrayPattern || arrayPattern.Elements.Count == 0)
        {
            return null;
        }

        var restIndex = arrayPattern.Elements[^1] is SpreadElementSyntax
            ? arrayPattern.Elements.Count - 1
            : -1;
        if (arrayPattern.Elements.Count == 1 && restIndex == 0)
        {
            return null;
        }

        var minLength = 0;
        for (var index = 0; index < arrayPattern.Elements.Count; index++)
        {
            if (index == restIndex || arrayPattern.Elements[index] is OmittedExpressionSyntax)
            {
                continue;
            }

            var elementTarget = arrayPattern.Elements[index] is SpreadElementSyntax spread
                ? UnwrapParentheses(spread.Expression)
                : arrayPattern.Elements[index];
            _ = UnwrapAssignmentPatternDefault(elementTarget, out var hasDefault);
            if (!hasDefault)
            {
                minLength = index + 1;
            }
        }

        var elementTypes = new List<TsType>(arrayPattern.Elements.Count);
        var declaredElementTypes = new List<TsType>(arrayPattern.Elements.Count);
        var optionalElements = new List<bool>(arrayPattern.Elements.Count);
        var restElements = new List<bool>(arrayPattern.Elements.Count);
        var hasOptional = false;
        var hasRestElement = false;
        for (var index = 0; index < arrayPattern.Elements.Count; index++)
        {
            var rawElement = arrayPattern.Elements[index];
            var isRest = index == restIndex;
            var targetElement = rawElement is SpreadElementSyntax spread
                ? UnwrapParentheses(spread.Expression)
                : rawElement;
            TsType elementType;
            bool hasDefault;
            if (isRest)
            {
                elementType = new ArrayType(PrimitiveType.Any);
                hasRestElement = true;
                hasDefault = false;
            }
            else if (rawElement is OmittedExpressionSyntax)
            {
                elementType = PrimitiveType.Any;
                hasDefault = false;
            }
            else
            {
                var target = UnwrapAssignmentPatternDefault(targetElement, out hasDefault);
                elementType = target is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax
                    ? GetDestructuringAssignmentPatternContextualType(target, depth + 1) ?? PrimitiveType.Any
                    : PrimitiveType.Any;
            }

            var isOptional = !isRest && (hasDefault || index >= minLength);
            hasOptional |= isOptional;
            elementTypes.Add(elementType);
            declaredElementTypes.Add(elementType);
            optionalElements.Add(isOptional);
            restElements.Add(isRest);
        }

        return new TupleType(
            elementTypes,
            isReadonly: false,
            optionalElements: hasOptional ? optionalElements : null,
            declaredElementTypes: declaredElementTypes,
            restElements: hasRestElement ? restElements : null);
    }

    private static void AddContextualPatternProperty(
        List<TsProperty> properties,
        string name,
        TsType type,
        bool isOptional)
    {
        var property = new TsProperty(name, type, IsOptional: isOptional, IsReadonly: false);
        var existingIndex = properties.FindIndex(candidate =>
            string.Equals(candidate.Name, name, StringComparison.Ordinal));
        if (existingIndex >= 0)
        {
            properties[existingIndex] = property;
        }
        else
        {
            properties.Add(property);
        }
    }

    private static ExpressionSyntax UnwrapAssignmentPatternDefault(
        ExpressionSyntax expression,
        out bool hasDefault)
    {
        hasDefault = false;
        expression = UnwrapParentheses(expression);
        if (expression is BinaryExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } binary)
        {
            hasDefault = true;
            return UnwrapParentheses(binary.Left);
        }

        if (expression is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment)
        {
            hasDefault = true;
            return UnwrapParentheses(assignment.Left);
        }

        return expression;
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
                    CheckDestructuringAssignmentPattern(
                        spread.Expression,
                        PrimitiveType.Any,
                        sourceExpression,
                        patternDepth: patternDepth,
                        flowUpdates: flowUpdates,
                        isObjectRestTarget: isObjectRestTarget);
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

                if (FindTrailingCommaSpan(pattern, spread.Expression.Span) is { } trailingCommaSpan)
                {
                    Report(trailingCommaSpan, 1013, DiagnosticMessages.Format(1013));
                }

                var restType = isIterable &&
                    TryResolveDestructuringElementType(
                        materializedSource,
                        i,
                        isRest: true,
                        out var resolvedRestType,
                        out _,
                        out _,
                        out _,
                        requireDirectTupleForRest: true)
                    ? resolvedRestType
                    : PrimitiveType.Any;
                if (materializedSource.IsAny)
                {
                    // Provenance: pinned typescript-go internal/checker/checker.go
                    // checkArrayLiteralAssignment creates an array of the iterated element type
                    // for an array rest assignment, even when the source type is any.
                    restType = new ArrayType(PrimitiveType.Any);
                }
                var restUpdates = new List<DestructuringAssignmentFlowUpdate>();
                CheckDestructuringAssignmentPattern(
                    spread.Expression,
                    restType,
                    sourceExpression,
                    patternDepth: patternDepth,
                    flowUpdates: restUpdates,
                    isObjectRestTarget: isObjectRestTarget);
                var shouldAppendRestUpdates = true;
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
                                var retyped = RetypeDestructuringAssignmentFlowUpdate(
                                    update,
                                    oracleRestFlowType);
                                if (flowUpdates is not null)
                                {
                                    flowUpdates.Add(retyped);
                                }
                                else
                                {
                                    ApplyDestructuringAssignmentFlowUpdate(_flow, retyped);
                                }
                            }

                            shouldAppendRestUpdates = false;
                        }
                        else
                        {
                            var canReuseTupleSliceUpdates =
                                restTarget is ArrayLiteralExpressionSyntax &&
                                materializedSource is TupleType tupleSource &&
                                tupleSource.OptionalElements is null &&
                                tupleSource.RestElements is null &&
                                oracleRestFlowType is ArrayType arrayRestFlowType &&
                                tupleSource.ElementTypes.All(elementType =>
                                    FlowTypesMatch(elementType, arrayRestFlowType.ElementType));
                            shouldAppendRestUpdates = canReuseTupleSliceUpdates;
                        }
                    }
                }

                if (shouldAppendRestUpdates && flowUpdates is not null)
                {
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
                    out var tuple,
                    out var unionTupleOutOfBounds))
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
                    if (tupleOutOfBounds && tuple is not null)
                    {
                        ReportDestructuringTupleIndexError(tuple, i, element.Span);
                    }
                    else if (unionTupleOutOfBounds is not null)
                    {
                        ReportDestructuringUnionTupleIndexError(unionTupleOutOfBounds, i, element.Span);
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
                        reportErrors: true,
                        diagnosticSpan: pattern.Span);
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
                        reportErrors: true,
                        diagnosticSpan: pattern.Span);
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
                    else if (FindTrailingCommaSpan(pattern, spread.Expression.Span) is { } trailingCommaSpan)
                    {
                        Report(trailingCommaSpan, 1013, DiagnosticMessages.Format(1013));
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

    private static TextSpan? FindTrailingCommaSpan(ExpressionSyntax container, TextSpan lastItemSpan)
    {
        var bytes = container.Source.Bytes;
        var position = Math.Clamp(lastItemSpan.End, 0, bytes.Length);
        var end = Math.Clamp(container.Span.End, position, bytes.Length);
        while (position < end)
        {
            var value = bytes[position];
            if (value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
            {
                position++;
                continue;
            }

            if (value == (byte)'/' && position + 1 < end)
            {
                var next = bytes[position + 1];
                if (next == (byte)'/')
                {
                    position += 2;
                    while (position < end && bytes[position] is not ((byte)'\r' or (byte)'\n'))
                    {
                        position++;
                    }

                    continue;
                }

                if (next == (byte)'*')
                {
                    position += 2;
                    while (position + 1 < end &&
                           !(bytes[position] == (byte)'*' && bytes[position + 1] == (byte)'/'))
                    {
                        position++;
                    }

                    position = Math.Min(position + 2, end);
                    continue;
                }
            }

            if (value == (byte)',')
            {
                return new TextSpan(position, 1);
            }

            break;
        }

        return null;
    }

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

    private TsType GetDestructuringElementType(TsType rawSource, int index) =>
        TryResolveDestructuringElementType(
            rawSource,
            index,
            isRest: false,
            out var elementType,
            out _,
            out _,
            out _)
            ? elementType
            : PrimitiveType.Any;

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
    private static readonly ObjectType EmptyObjectDiagnosticType = new(null, static () => []);

    private bool TryResolveDestructuringElementType(
        TsType rawSource,
        int index,
        bool isRest,
        out TsType elementType,
        out bool tupleOutOfBounds,
        out TupleType? tuple,
        out UnionType? unionTupleOutOfBounds,
        bool requireDirectTupleForRest = false)
    {
        tupleOutOfBounds = false;
        tuple = null;
        unionTupleOutOfBounds = null;
        var source = TypeRelations.Materialize(rawSource);
        if (source.IsAny || source is ErrorType)
        {
            elementType = PrimitiveType.Any;
            return true;
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // checkArrayLiteralDestructuringElementAssignment gates rest slicing on
        // everyType(sourceType, isTupleType). A top-level constrained type parameter is
        // not itself a tuple, even when its constraint is one.
        var restrictRestToDirectTuples = isRest && requireDirectTupleForRest;
        if (!restrictRestToDirectTuples && source is TypeParameterType { Constraint: not null } parameter)
        {
            return TryResolveDestructuringElementType(
                parameter.Constraint,
                index,
                isRest,
                out elementType,
                out tupleOutOfBounds,
                out tuple,
                out unionTupleOutOfBounds);
        }

        var tupleMembers = new List<TupleType>();
        if ((!restrictRestToDirectTuples || IsDestructuringDirectTupleRestSource(source)) &&
            TryCollectDestructuringTupleMembers(
                source,
                tupleMembers,
                allowIntersection: !isRest,
                out var tupleRequiresFixedPrefix))
        {
            if (isRest)
            {
                var slices = new TsType[tupleMembers.Count];
                for (var i = 0; i < tupleMembers.Count; i++)
                {
                    slices[i] = SliceTupleForDestructuring(tupleMembers[i], index);
                }

                elementType = CombineDestructuringTypes(slices);
                return true;
            }

            if (tupleRequiresFixedPrefix)
            {
                // Provenance: pinned typescript-go internal/checker/flow.go
                // getTypeOfDestructuredArrayElement only finds fixed tuple numeric properties
                // on an intersection; everyType(intersection, isTupleType) is false, so rest
                // and out-of-range positions fall back to the iterated element type.
                var fixedParts = new TsType[tupleMembers.Count];
                for (var i = 0; i < tupleMembers.Count; i++)
                {
                    if (index < 0 || index >= GetDestructuringTupleFixedLength(tupleMembers[i]))
                    {
                        if (!TryGetDestructuringIteratedElementType(source, out var intersectionIteratedElementType))
                        {
                            elementType = PrimitiveType.Any;
                            return false;
                        }

                        elementType = AddDestructuringUncheckedUndefined(intersectionIteratedElementType);
                        return true;
                    }

                    fixedParts[i] = GetDestructuringTupleElementType(tupleMembers[i], index);
                }

                elementType = CombineDestructuringTypes(fixedParts);
                return true;
            }

            var hasFixedNumericProperty = false;
            for (var i = 0; i < tupleMembers.Count; i++)
            {
                if (index >= 0 && index < GetDestructuringTupleFixedLength(tupleMembers[i]))
                {
                    hasFixedNumericProperty = true;
                    break;
                }
            }

            if (tupleMembers.Count > 1 && hasFixedNumericProperty)
            {
                // Provenance: pinned typescript-go internal/checker/checker.go
                // createUnionOrIntersectionProperty creates a non-partial numeric property
                // from fixed tuple elements plus each remaining tuple's rest type.
                var propertyParts = new TsType[tupleMembers.Count];
                for (var i = 0; i < tupleMembers.Count; i++)
                {
                    var member = tupleMembers[i];
                    propertyParts[i] = index >= 0 && index < GetDestructuringTupleFixedLength(member)
                        ? GetDestructuringTupleElementType(member, index)
                        : FindDestructuringTupleRestIndex(member) >= 0
                            ? GetDestructuringTupleRestType(member)
                            : PrimitiveType.Undefined;
                }

                elementType = CombineDestructuringTypes(propertyParts);
                return true;
            }

            var projected = new TsType[tupleMembers.Count];
            var anyOutOfBounds = false;
            var anyVariable = false;
            var maxFixedArity = 0;
            for (var i = 0; i < tupleMembers.Count; i++)
            {
                var member = tupleMembers[i];
                if (FindDestructuringTupleRestIndex(member) >= 0)
                {
                    anyVariable = true;
                }
                else
                {
                    maxFixedArity = Math.Max(maxFixedArity, member.ElementTypes.Count);
                }

                projected[i] = ProjectDestructuringTupleElement(member, index, out var memberOutOfBounds);
                anyOutOfBounds |= memberOutOfBounds;
            }

            elementType = CombineDestructuringTypes(projected);
            if (tupleMembers.Count == 1)
            {
                tuple = tupleMembers[0];
                tupleOutOfBounds = anyOutOfBounds;
            }
            else if (!anyVariable && index >= maxFixedArity)
            {
                // Provenance: pinned typescript-go internal/checker/checker.go
                // getPropertyTypeForIndexType reports TS2339 when no member of a union
                // of fixed tuples has the requested numeric property.
                unionTupleOutOfBounds = source as UnionType;
            }

            return true;
        }

        if (!isRest &&
            source is UnionType arrayLikeUnion &&
            arrayLikeUnion.Types.All(static member => IsDestructuringArrayLikeSource(member)))
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // getPropertyTypeForIndexType and createUnionOrIntersectionProperty keep
            // per-member numeric projections for array-like unions. When no constituent
            // declares the numeric property, the union's numeric index signature is used.
            var members = new TsType[arrayLikeUnion.Types.Count];
            for (var i = 0; i < members.Length; i++)
            {
                members[i] = UnwrapDestructuringArrayLikeSource(arrayLikeUnion.Types[i]);
            }

            var hasFixedNumericProperty = false;
            for (var i = 0; i < members.Length; i++)
            {
                if (members[i] is TupleType memberTuple &&
                    index >= 0 &&
                    index < GetDestructuringTupleFixedLength(memberTuple))
                {
                    hasFixedNumericProperty = true;
                    break;
                }
            }

            var parts = new List<TsType>(members.Length);
            foreach (var member in members)
            {
                if (member is TupleType memberTuple)
                {
                    if (index >= 0 && index < GetDestructuringTupleFixedLength(memberTuple))
                    {
                        parts.Add(GetDestructuringTupleElementType(memberTuple, index));
                    }
                    else if (hasFixedNumericProperty)
                    {
                        parts.Add(FindDestructuringTupleRestIndex(memberTuple) >= 0
                            ? GetDestructuringTupleRestType(memberTuple)
                            : PrimitiveType.Undefined);
                    }
                    else
                    {
                        parts.Add(GetForOfTupleElementType(memberTuple));
                    }
                }
                else if (member is ArrayType array)
                {
                    parts.Add(array.ElementType);
                }
            }

            elementType = CombineDestructuringTypes(parts.ToArray());
            if (!hasFixedNumericProperty)
            {
                elementType = AddDestructuringUncheckedUndefined(elementType);
            }

            return true;
        }

        if (!TryGetDestructuringIteratedElementType(source, out var iteratedElementType))
        {
            elementType = PrimitiveType.Any;
            return false;
        }

        elementType = isRest
            ? new ArrayType(iteratedElementType)
            : AddDestructuringUncheckedUndefined(iteratedElementType);
        return true;
    }

    private static bool IsDestructuringArrayLikeSource(TsType rawSource)
    {
        return UnwrapDestructuringArrayLikeSource(rawSource) switch
        {
            ArrayType or TupleType => true,
            _ => false,
        };
    }

    private static TsType UnwrapDestructuringArrayLikeSource(TsType rawSource)
    {
        var source = TypeRelations.Materialize(rawSource);
        return source is TypeParameterType { Constraint: not null } parameter
            ? UnwrapDestructuringArrayLikeSource(parameter.Constraint)
            : source;
    }

    private static int GetDestructuringTupleFixedLength(TupleType tuple)
    {
        var restIndex = FindDestructuringTupleRestIndex(tuple);
        return restIndex >= 0 ? restIndex : tuple.ElementTypes.Count;
    }

    private static bool IsDestructuringDirectTupleRestSource(TsType rawSource)
    {
        var source = TypeRelations.Materialize(rawSource);
        return source switch
        {
            TupleType => true,
            UnionType union => union.Types.Count > 0 &&
                union.Types.All(static member => TypeRelations.Materialize(member) is TupleType),
            _ => false,
        };
    }

    private bool TryCollectDestructuringTupleMembers(
        TsType rawSource,
        List<TupleType> tuples,
        bool allowIntersection,
        out bool requiresFixedPrefix)
    {
        requiresFixedPrefix = false;
        var source = TypeRelations.Materialize(rawSource);
        if (source is TypeParameterType { Constraint: not null } parameter)
        {
            return TryCollectDestructuringTupleMembers(
                parameter.Constraint,
                tuples,
                allowIntersection,
                out requiresFixedPrefix);
        }

        if (source is TupleType tuple)
        {
            tuples.Add(tuple);
            return true;
        }

        if (allowIntersection && source is IntersectionType intersection)
        {
            var tupleBearingGroups = 0;
            var intersectionMembers = new List<TupleType>();
            foreach (var intersectionMember in intersection.Types)
            {
                var materialized = TypeRelations.Materialize(intersectionMember);
                if (materialized is not (TupleType or UnionType or TypeParameterType))
                {
                    continue;
                }

                var candidateMembers = new List<TupleType>();
                if (!TryCollectDestructuringTupleMembers(
                        intersectionMember,
                        candidateMembers,
                        allowIntersection: false,
                        out _))
                {
                    if (materialized is TupleType or UnionType)
                    {
                        return false;
                    }

                    continue;
                }

                if (candidateMembers.Count == 0)
                {
                    continue;
                }

                tupleBearingGroups++;
                intersectionMembers.AddRange(candidateMembers);
            }

            if (tupleBearingGroups != 1 || intersectionMembers.Count == 0)
            {
                return false;
            }

            tuples.AddRange(intersectionMembers);
            requiresFixedPrefix = true;
            return true;
        }

        if (source is not UnionType union)
        {
            return false;
        }

        var members = new List<TupleType>(union.Types.Count);
        var anyRequiresFixedPrefix = false;
        foreach (var unionMember in union.Types)
        {
            var member = TypeRelations.Materialize(unionMember);
            if (!StrictNullChecks &&
                member is PrimitiveType { DisplayName: "null" or "undefined" })
            {
                continue;
            }

            if (!TryCollectDestructuringTupleMembers(
                    member,
                    members,
                    allowIntersection,
                    out var memberRequiresFixedPrefix))
            {
                return false;
            }

            anyRequiresFixedPrefix |= memberRequiresFixedPrefix;
        }

        tuples.AddRange(members);
        requiresFixedPrefix = anyRequiresFixedPrefix;
        return members.Count > 0;
    }

    private bool TryGetDestructuringIteratedElementType(TsType rawSource, out TsType elementType)
    {
        var source = TypeRelations.Materialize(rawSource);
        if (source.IsAny || source is ErrorType)
        {
            elementType = PrimitiveType.Any;
            return true;
        }

        if (source is TypeParameterType { Constraint: not null } parameter)
        {
            return TryGetDestructuringIteratedElementType(parameter.Constraint, out elementType);
        }

        if (source is TupleType tuple)
        {
            elementType = GetForOfTupleElementType(tuple);
            return true;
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

                if (!TryGetDestructuringIteratedElementType(materializedMember, out var memberType))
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

        return TryGetIterableElementType(source, out elementType);
    }

    private TsType ProjectDestructuringTupleElement(TupleType tuple, int index, out bool outOfBounds)
    {
        outOfBounds = false;
        var restIndex = FindDestructuringTupleRestIndex(tuple);
        if (restIndex >= 0)
        {
            if (index >= 0 && index < restIndex)
            {
                return GetDestructuringTupleElementType(tuple, index);
            }

            // Provenance: pinned typescript-go internal/checker/checker.go
            // getTupleElementTypeOutOfStartCount projects every position at or after the
            // first variable element from the tuple's rest type.
            var restType = GetDestructuringTupleRestType(tuple);
            if (NoUncheckedIndexedAccess && index >= GetDestructuringTupleTotalFixedElementCount(tuple))
            {
                return CombineDestructuringTypes(restType, PrimitiveType.Undefined);
            }

            return restType;
        }

        if (index >= 0 && index < tuple.ElementTypes.Count)
        {
            return GetDestructuringTupleElementType(tuple, index);
        }

        outOfBounds = true;
        return PrimitiveType.Undefined;
    }

    private static TsType GetDestructuringTupleElementType(TupleType tuple, int index)
    {
        var element = tuple.ElementTypes[index];
        return tuple.IsOptionalElement(index)
            ? CombineDestructuringTypes(element, PrimitiveType.Undefined)
            : element;
    }

    private static TsType GetDestructuringTupleRestType(TupleType tuple)
    {
        var restIndex = FindDestructuringTupleRestIndex(tuple);
        if (restIndex < 0)
        {
            return PrimitiveType.Never;
        }

        var parts = new List<TsType>(tuple.ElementTypes.Count - restIndex);
        for (var i = restIndex; i < tuple.ElementTypes.Count; i++)
        {
            parts.Add(tuple.IsRestElement(i)
                ? ProjectDestructuringRestElement(tuple.ElementTypes[i])
                : GetDestructuringTupleElementType(tuple, i));
        }

        return CombineDestructuringTypes(parts.ToArray());
    }

    private static int GetDestructuringTupleTotalFixedElementCount(TupleType tuple)
    {
        var restIndex = FindDestructuringTupleRestIndex(tuple);
        if (restIndex < 0)
        {
            return tuple.ElementTypes.Count;
        }

        var trailingFixed = 0;
        for (var i = tuple.ElementTypes.Count - 1; i >= restIndex; i--)
        {
            if (tuple.IsRestElement(i))
            {
                break;
            }

            trailingFixed++;
        }

        return restIndex + trailingFixed;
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
        var arity = tuple.ElementTypes.Count;
        var restIndex = FindDestructuringTupleRestIndex(tuple);
        var fixedLength = restIndex >= 0 ? restIndex : arity;
        if (start > fixedLength)
        {
            // Provenance: pinned typescript-go internal/checker/relater.go sliceTupleType
            // returns the tuple's rest array once the slice starts beyond its fixed prefix.
            return restIndex >= 0
                ? new ArrayType(GetDestructuringTupleRestType(tuple))
                : new TupleType([]);
        }

        if (start >= arity)
        {
            return new TupleType([]);
        }

        var count = arity - start;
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
            isReadonly: false,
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
                if (IsNumericPropertyName(propertyName) ||
                    TypeRelations.TryGetPrimitiveApparentType(PrimitiveType.String, out var stringApparent) &&
                    stringApparent.GetProperty(propertyName) is not null)
                {
                    return true;
                }

                if (TypeRelations.TryGetPrimitiveApparentType(PrimitiveType.String, out var missingStringApparent))
                {
                    containingType = missingStringApparent;
                }

                return false;
            case PrimitiveType { DisplayName: "object" }:
                containingType = EmptyObjectDiagnosticType;
                return false;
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

    private void ReportDestructuringUnionTupleIndexError(UnionType tupleUnion, int index, TextSpan span)
    {
        if (_reportedTupleDestructuringErrors.Add((span.Start, index)))
        {
            Report(
                span,
                2339,
                DiagnosticMessages.Format(
                    2339,
                    index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    tupleUnion.DisplayName));
        }
    }
}
