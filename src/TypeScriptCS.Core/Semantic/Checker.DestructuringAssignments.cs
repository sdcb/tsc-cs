using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private TsType CheckDestructuringAssignment(AssignmentExpressionSyntax assignment, TsType? contextualType)
    {
        var rightType = contextualType is null
            ? CheckExpression(assignment.Right)
            : CheckExpressionWithContextPropagated(assignment.Right, contextualType).Type;
        CheckDestructuringAssignmentPattern(assignment.Left, rightType, assignment.Right);
        return rightType;
    }

    private void CheckDestructuringAssignmentPattern(
        ExpressionSyntax pattern,
        TsType sourceType,
        ExpressionSyntax? sourceExpression,
        TextSpan? errorSpanOverride = null)
    {
        while (pattern is ParenthesizedExpressionSyntax parenthesized)
        {
            pattern = parenthesized.Expression;
        }

        switch (pattern)
        {
            case ArrayLiteralExpressionSyntax arrayPattern:
                CheckArrayDestructuringAssignment(arrayPattern, sourceType, sourceExpression);
                break;
            case ObjectLiteralExpressionSyntax objectPattern:
                CheckObjectDestructuringAssignment(objectPattern, sourceType, sourceExpression);
                break;
            case BinaryExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } defaultPattern:
                var defaultValueType = CheckExpression(defaultPattern.Right);
                var effectiveType = CombineDestructuringTypes(
                    RemoveUndefinedFromDestructuringType(sourceType),
                    defaultValueType);
                CheckDestructuringAssignmentPattern(defaultPattern.Left, effectiveType, defaultPattern.Right, errorSpanOverride);
                break;
            case IdentifierExpressionSyntax identifier:
                BindDestructuringAssignmentIdentifier(
                    identifier.Value,
                    identifier.Span,
                    sourceType,
                    errorSpanOverride ?? sourceExpression?.Span ?? identifier.Span);
                break;
            case PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax:
                CheckDestructuringAssignmentTarget(pattern, sourceType, sourceExpression, errorSpanOverride);
                break;
            default:
                _ = CheckExpression(pattern);
                break;
        }
    }

    private void CheckArrayDestructuringAssignment(
        ArrayLiteralExpressionSyntax pattern,
        TsType sourceType,
        ExpressionSyntax? sourceExpression)
    {
        var materializedSource = TypeRelations.Materialize(sourceType);
        for (var i = 0; i < pattern.Elements.Count; i++)
        {
            var element = pattern.Elements[i];
            if (element is OmittedExpressionSyntax)
            {
                continue;
            }

            if (element is SpreadElementSyntax spread)
            {
                CheckDestructuringAssignmentPattern(spread.Expression, materializedSource, sourceExpression);
                continue;
            }

            var elementType = GetDestructuringElementType(materializedSource, i);
            CheckDestructuringAssignmentPattern(element, elementType, sourceExpression);
        }
    }

    private void CheckObjectDestructuringAssignment(
        ObjectLiteralExpressionSyntax pattern,
        TsType sourceType,
        ExpressionSyntax? sourceExpression)
    {
        var materializedSource = TypeRelations.Materialize(sourceType);
        var nonRestKeys = new List<ObjectDestructuringKey>(pattern.Properties.Count);
        foreach (var property in pattern.Properties)
        {
            switch (property)
            {
                case PropertyAssignmentSyntax assignment:
                    var propertyKey = ResolveObjectDestructuringKey(assignment.Name);
                    nonRestKeys.Add(propertyKey);
                    var propertyType = ResolveObjectBindingElementTypeForKey(
                        materializedSource,
                        propertyKey,
                        reportErrors: true);
                    CheckDestructuringAssignmentPattern(
                        assignment.Initializer,
                        propertyType,
                        sourceExpression);
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    var shorthandKey = ResolveObjectDestructuringKey(shorthand.Name);
                    nonRestKeys.Add(shorthandKey);
                    var shorthandType = ResolveObjectBindingElementTypeForKey(
                        materializedSource,
                        shorthandKey,
                        reportErrors: true);
                    if (shorthand.Initializer is { } initializer)
                    {
                        var defaultType = CheckExpression(initializer);
                        shorthandType = CombineDestructuringTypes(
                            RemoveUndefinedFromDestructuringType(shorthandType),
                            defaultType);
                    }

                    BindDestructuringAssignmentIdentifier(
                        shorthand.Name.Value,
                        shorthand.Name.Span,
                        shorthandType,
                        sourceExpression?.Span ?? shorthand.Span);
                    break;
                case SpreadAssignmentSyntax spread:
                    var restType = GetObjectRestType(materializedSource, nonRestKeys);
                    CheckDestructuringAssignmentPattern(
                        spread.Expression,
                        restType,
                        sourceExpression,
                        errorSpanOverride: spread.Expression.Span);
                    break;
            }
        }
    }

    private void CheckDestructuringAssignmentTarget(
        ExpressionSyntax target,
        TsType sourceType,
        ExpressionSyntax? sourceExpression,
        TextSpan? errorSpanOverride = null)
    {
        var resolved = ResolveAssignmentTarget(target);
        if (resolved.Type is null || resolved.Type is ErrorType)
        {
            return;
        }

        var checkedType = WidenForAssignment(sourceType, resolved.Type);
        if (!TypeRelations.IsAssignableTo(checkedType, resolved.Type))
        {
            var displayed = GetFreshLiteralRelationDisplayType(checkedType, resolved.Type, sourceExpression);
            ReportRelationFailure(displayed, resolved.Type, errorSpanOverride ?? sourceExpression?.Span ?? target.Span, 2322);
            return;
        }

        if (resolved.Symbol is { } symbol)
        {
            _flow.Assigned[symbol] = true;
            SetFlowType(_flow, symbol, checkedType);
        }
        else if (resolved.Path is { Root: not null } path)
        {
            _flow.Paths[path] = checkedType;
        }
    }

    private void BindDestructuringAssignmentIdentifier(
        string name,
        TextSpan nameSpan,
        TsType sourceType,
        TextSpan errorSpan)
    {
        if (!TryLookupValueIncludingGlobals(name, out var symbol))
        {
            Report(nameSpan, 2304, DiagnosticMessages.Format(2304, name));
            return;
        }

        if (!symbol.IsTypeResolved)
        {
            ResolveValueSymbolType(symbol, topLevel: false);
        }

        var checkedType = WidenForAssignment(sourceType, symbol.Type);
        if (!TypeRelations.IsAssignableTo(checkedType, symbol.Type))
        {
            var displayed = GetFreshLiteralRelationDisplayType(checkedType, symbol.Type, null);
            ReportRelationFailure(displayed, symbol.Type, errorSpan, 2322);
            return;
        }

        _flow.Assigned[symbol] = true;
        SetFlowType(_flow, symbol, checkedType);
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
}
