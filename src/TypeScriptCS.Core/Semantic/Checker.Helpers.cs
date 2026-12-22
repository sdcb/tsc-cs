using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly record struct ContextCheckResult(TsType Type, bool HadError);

    private bool TryLookupLocalValue(string name, out ValueSymbol symbol)
    {
        foreach (var scope in _localScopes)
        {
            if (scope.TryGetValue(name, out symbol!))
            {
                return true;
            }
        }

        symbol = null!;
        return false;
    }

    private ValueSymbol? LookupLocalValue(string name) => TryLookupLocalValue(name, out var symbol) ? symbol : null;

    private void InitializeTopLevelFlow()
    {
        _flow = new FlowState();
        foreach (var symbol in _values.Values)
        {
            var assigned = symbol.VariableDeclaration is not { } declaration ||
                declaration.Initializer is not null ||
                (symbol.Modifiers & SyntaxModifiers.Declare) != 0;
            _flow.Assigned[symbol] = assigned;
        }
    }

    private static bool ShouldPreserveLiteral(TsType? context)
    {
        context = context is null ? null : TypeRelations.Materialize(context);
        return context switch
        {
            null => false,
            LiteralType => true,
            UnionType union => union.Types.Count > 0 && union.Types.All(static member => member is LiteralType),
            TypeParameterType or DeferredType => true,
            _ => false,
        };
    }

    internal static TsType WidenType(TsType type)
    {
        type = TypeRelations.Materialize(type);
        switch (type)
        {
            case LiteralType literal:
                return literal.BaseType;
            case ArrayType array:
                return new ArrayType(WidenType(array.ElementType), array.IsReadonly);
            case TupleType tuple:
                return new TupleType(tuple.ElementTypes.Select(WidenType).ToArray(), tuple.IsReadonly);
            case UnionType union:
                return new UnionType(union.Types.Select(WidenType));
            case ObjectType { Name: null, AliasDisplayName: null } obj:
                return new ObjectType(
                    null,
                    () => obj.Properties.Select(property => property with { Type = WidenType(property.Type) }).ToArray(),
                    indexValueType: obj.IndexValueType is null ? null : WidenType(obj.IndexValueType),
                    constructSignatures: obj.ConstructSignatures,
                    callSignatures: obj.CallSignatures,
                    indexSignatures: obj.IndexSignatures.Select(signature => new IndexSignatureType(signature.KeyType, WidenType(signature.ValueType))).ToArray());
            default:
                return type;
        }
    }

    private static TsType WidenForAssignment(TsType source, TsType target)
    {
        source = TypeRelations.Materialize(source);
        target = TypeRelations.Materialize(target);
        if (target is ObjectType && TypeRelations.IsAssignableTo(source, target))
        {
            return target;
        }

        if (source is LiteralType literal)
        {
            return ShouldPreserveLiteral(target) ? source : literal.BaseType;
        }

        if (source is UnionType union)
        {
            return new UnionType(union.Types.Select(member => WidenForAssignment(member, target)));
        }

        return source;
    }

    private void ReportRelationFailure(TsType source, TsType target, TextSpan span, int fallbackCode, bool usePreferredCode = true)
    {
        if (TypeRelations.TryCheckAssignable(source, target, out var failure))
        {
            return;
        }

        var code = usePreferredCode ? failure.PreferredCode ?? fallbackCode : fallbackCode;
        if (fallbackCode == 1360)
        {
            var message = DiagnosticMessages.Format(1360, source.DisplayName, target.DisplayName);
            if (failure.Chain.Count > 0)
            {
                message += "\n" + string.Join("\n", failure.Chain);
            }

            Report(span, 1360, message);
            return;
        }

        Report(span, code, failure.Format());
    }

    private static string FormatRelationFailure(RelationFailure failure) => failure.Format();

    private TsType CheckExpressionWithContext(ExpressionSyntax expression, TsType? context)
    {
        return CheckExpressionWithContextResult(expression, context).Type;
    }

    private ContextCheckResult CheckExpressionWithContextResult(ExpressionSyntax expression, TsType? context)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (context is not null)
        {
            var materializedContext = TypeRelations.Materialize(context);
            if (expression is ObjectLiteralExpressionSyntax literal && materializedContext is ObjectType objectContext)
            {
                var result = CheckObjectLiteralWithContext(literal, objectContext);
                return new ContextCheckResult(result.Type, result.HadError);
            }

            if (expression is ArrayLiteralExpressionSyntax arrayLiteral && materializedContext is ArrayType arrayContext)
            {
                var elementTypes = new List<TsType>();
                var hadError = false;
                foreach (var element in arrayLiteral.Elements)
                {
                    var elementResult = CheckExpressionWithContextResult(element, arrayContext.ElementType);
                    elementTypes.Add(elementResult.Type);
                    if (!elementResult.HadError && !TypeRelations.IsAssignableTo(elementResult.Type, arrayContext.ElementType))
                    {
                        ReportRelationFailure(elementResult.Type, arrayContext.ElementType, element.Span, 2322);
                        hadError = true;
                    }
                    else if (elementResult.HadError)
                    {
                        hadError = true;
                    }
                }

                TsType elementType = elementTypes.Count == 0 ? PrimitiveType.Any : new UnionType(elementTypes);
                return new ContextCheckResult(new ArrayType(elementType, arrayContext.IsReadonly), hadError);
            }
        }

        return new ContextCheckResult(CheckExpression(expression), false);
    }

    private ContextCheckResult CheckObjectLiteralWithContext(ObjectLiteralExpressionSyntax literal, ObjectType? context)
    {
        var properties = new List<TsProperty>();
        var propertySpans = new Dictionary<string, TextSpan>(StringComparer.Ordinal);
        var hadError = false;

        void SetProperty(TsProperty property)
        {
            var index = properties.FindIndex(existing => existing.Name == property.Name);
            if (index >= 0)
            {
                properties[index] = property;
            }
            else
            {
                properties.Add(property);
            }
        }

        bool WillBeOverwritten(int index, string name)
        {
            for (var later = index + 1; later < literal.Properties.Count; later++)
            {
                if (literal.Properties[later] is SpreadAssignmentSyntax spread &&
                    GetSpreadLiteralPropertyNames(spread.Expression).Contains(name, StringComparer.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        void CheckProperty(int index, string name, ExpressionSyntax valueExpression, TextSpan nameSpan)
        {
            var targetProperty = context?.Properties.FirstOrDefault(property => property.Name == name);
            var targetType = targetProperty?.Type ?? context?.GetIndexValueType(PrimitiveType.String) ?? context?.IndexValueType;
            var valueResult = targetType is not null && context is not null
                ? CheckExpressionWithContextResult(valueExpression, targetType)
                : new ContextCheckResult(CheckExpression(valueExpression), false);
            var effectiveValueType = targetType is not null && !ShouldPreserveLiteral(targetType)
                ? WidenType(valueResult.Type)
                : valueResult.Type;
            var overwritten = WillBeOverwritten(index, name);

            if (overwritten)
            {
                if (valueResult.HadError)
                {
                    hadError = true;
                }
            }
            else if (targetProperty is not null)
            {
                if (valueResult.HadError)
                {
                    hadError = true;
                }
                else if (!TypeRelations.IsAssignableTo(effectiveValueType, targetProperty.Type))
                {
                    ReportRelationFailure(effectiveValueType, targetProperty.Type, nameSpan, 2322);
                    hadError = true;
                }
            }
            else if (targetType is not null)
            {
                if (valueResult.HadError)
                {
                    hadError = true;
                }
                else if (!TypeRelations.IsAssignableTo(effectiveValueType, targetType))
                {
                    ReportRelationFailure(effectiveValueType, targetType, nameSpan, 2322);
                    hadError = true;
                }
            }
            else if (context is not null)
            {
                Report(nameSpan, 2353, DiagnosticMessages.Format(2353, name, context.DisplayName));
                hadError = true;
            }

            SetProperty(new TsProperty(name, effectiveValueType, false, false));
            propertySpans[name] = nameSpan;
        }

        for (var elementIndex = 0; elementIndex < literal.Properties.Count; elementIndex++)
        {
            var element = literal.Properties[elementIndex];
            switch (element)
            {
                case PropertyAssignmentSyntax property:
                    CheckProperty(elementIndex, GetPropertyName(property.Name), property.Initializer, property.Name.Span);
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    var shorthandType = ResolveIdentifierForProperty(shorthand.Name);
                    var targetProperty = context?.Properties.FirstOrDefault(property => property.Name == shorthand.Name.Value);
                    var targetType = targetProperty?.Type ?? context?.GetIndexValueType(PrimitiveType.String) ?? context?.IndexValueType;
                    var effectiveShorthandType = targetType is not null && !ShouldPreserveLiteral(targetType)
                        ? WidenType(shorthandType)
                        : shorthandType;
                    var shorthandOverwritten = WillBeOverwritten(elementIndex, shorthand.Name.Value);
                    if (shorthandOverwritten)
                    {
                    }
                    else if (targetProperty is not null)
                    {
                        if (!TypeRelations.IsAssignableTo(effectiveShorthandType, targetProperty.Type))
                        {
                            ReportRelationFailure(effectiveShorthandType, targetProperty.Type, shorthand.Name.Span, 2322);
                            hadError = true;
                        }
                    }
                    else if (targetType is not null)
                    {
                        if (!TypeRelations.IsAssignableTo(effectiveShorthandType, targetType))
                        {
                            ReportRelationFailure(effectiveShorthandType, targetType, shorthand.Name.Span, 2322);
                            hadError = true;
                        }
                    }
                    else if (context is not null)
                    {
                        Report(shorthand.Name.Span, 2353, DiagnosticMessages.Format(2353, shorthand.Name.Value, context.DisplayName));
                        hadError = true;
                    }

                    SetProperty(new TsProperty(shorthand.Name.Value, effectiveShorthandType, false, false));
                    propertySpans[shorthand.Name.Value] = shorthand.Name.Span;
                    break;
                case GetAccessorDeclarationSyntax getter:
                    var getterName = GetPropertyName(getter.Name);
                    var getterType = getter.ReturnType is null
                        ? PrimitiveType.Any
                        : _resolver.ResolveType(getter.ReturnType, CurrentTypeEnvironment);
                    SetProperty(new TsProperty(getterName, getterType, false, true));
                    propertySpans[getterName] = getter.Name.Span;
                    break;
                case SetAccessorDeclarationSyntax setter:
                    var setterName = GetPropertyName(setter.Name);
                    if (!properties.Any(existing => existing.Name == setterName))
                    {
                        SetProperty(new TsProperty(setterName, PrimitiveType.Undefined, false, false));
                    }

                    propertySpans[setterName] = setter.Name.Span;
                    break;
                case SpreadAssignmentSyntax spread:
                    var spreadType = TypeRelations.Materialize(CheckExpression(spread.Expression));
                    if (spreadType is ObjectType spreadObject)
                    {
                        foreach (var spreadProperty in spreadObject.Properties)
                        {
                            if (propertySpans.TryGetValue(spreadProperty.Name, out var existingSpan))
                            {
                                Report(existingSpan, 2783, DiagnosticMessages.Format(2783, spreadProperty.Name));
                                hadError = true;
                            }

                            SetProperty(spreadProperty);
                            propertySpans[spreadProperty.Name] = existingSpan;
                        }
                    }

                    break;
            }
        }

        var resultType = new ObjectType(null, () => properties);
        return new ContextCheckResult(resultType, hadError);
    }

    private static IReadOnlyList<string> GetSpreadLiteralPropertyNames(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is not ObjectLiteralExpressionSyntax literal)
        {
            return [];
        }

        var names = new List<string>();
        foreach (var element in literal.Properties)
        {
            switch (element)
            {
                case PropertyAssignmentSyntax property:
                    names.Add(GetPropertyName(property.Name));
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    names.Add(shorthand.Name.Value);
                    break;
                case GetAccessorDeclarationSyntax getter:
                    names.Add(GetPropertyName(getter.Name));
                    break;
                case SetAccessorDeclarationSyntax setter:
                    names.Add(GetPropertyName(setter.Name));
                    break;
            }
        }

        return names;
    }

    private TsType ResolveIdentifierForProperty(IdentifierNameSyntax name)
    {
        if (TryLookupValueIncludingGlobals(name.Value, out var symbol))
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            return GetFlowType(symbol);
        }

        Report(name.Span, 2304, DiagnosticMessages.Format(2304, name.Value));
        return ErrorType.Instance;
    }

    private static string GetPropertyName(NameSyntax name) => name switch
    {
        ComputedPropertyNameSyntax computed when computed.Expression is LiteralExpressionSyntax literal => Unquote(literal.Text ?? string.Empty),
        _ => Unquote(name.Value),
    };
}
