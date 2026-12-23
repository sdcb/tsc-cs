using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly record struct ContextCheckResult(TsType Type, bool HadError);

    // Mirrors getFeatureMap in the pinned typescript-go checker (internal/checker/utilities.go).
    // The map lets missing-property diagnostics suggest the target library that introduced a
    // builtin member (TS2550) instead of falling back to plain TS2339.
    private static readonly IReadOnlyDictionary<string, (string Lib, string[] Props)[]> PropertyFeatureMap =
        new Dictionary<string, (string Lib, string[] Props)[]>(StringComparer.Ordinal)
        {
            ["Array"] =
            [
                ("es2015", ["find", "findIndex", "fill", "copyWithin", "entries", "keys", "values"]),
                ("es2016", ["includes"]),
                ("es2019", ["flat", "flatMap"]),
                ("es2022", ["at"]),
                ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"]),
            ],
            ["Iterator"] = [("es2015", [])],
            ["AsyncIterator"] = [("es2015", [])],
            ["ArrayBuffer"] =
            [
                ("es2024", ["maxByteLength", "resizable", "resize", "detached", "transfer", "transferToFixedLength"]),
            ],
            ["Atomics"] =
            [
                ("es2017", ["add", "and", "compareExchange", "exchange", "isLockFree", "load", "or", "store", "sub", "wait", "notify", "xor"]),
                ("es2024", ["waitAsync"]),
            ],
            ["SharedArrayBuffer"] =
            [
                ("es2017", ["byteLength", "slice"]),
                ("es2024", ["growable", "maxByteLength", "grow"]),
            ],
            ["AsyncIterable"] = [("es2018", [])],
            ["AsyncIterableIterator"] = [("es2018", [])],
            ["AsyncGenerator"] = [("es2018", [])],
            ["AsyncGeneratorFunction"] = [("es2018", [])],
            ["RegExp"] =
            [
                ("es2015", ["flags", "sticky", "unicode"]),
                ("es2018", ["dotAll"]),
                ("es2024", ["unicodeSets"]),
            ],
            ["RegExpConstructor"] = [("es2025", ["escape"])],
            ["Reflect"] =
            [
                ("es2015", ["apply", "construct", "defineProperty", "deleteProperty", "get", "getOwnPropertyDescriptor", "getPrototypeOf", "has", "isExtensible", "ownKeys", "preventExtensions", "set", "setPrototypeOf"]),
            ],
            ["ArrayConstructor"] =
            [
                ("es2015", ["from", "of"]),
                ("esnext", ["fromAsync"]),
            ],
            ["ObjectConstructor"] =
            [
                ("es2015", ["assign", "getOwnPropertySymbols", "keys", "is", "setPrototypeOf"]),
                ("es2017", ["values", "entries", "getOwnPropertyDescriptors"]),
                ("es2019", ["fromEntries"]),
                ("es2022", ["hasOwn"]),
                ("es2024", ["groupBy"]),
            ],
            ["NumberConstructor"] = [("es2015", ["isFinite", "isInteger", "isNaN", "isSafeInteger", "parseFloat", "parseInt"])],
            ["Math"] =
            [
                ("es2015", ["clz32", "imul", "sign", "log10", "log2", "log1p", "expm1", "cosh", "sinh", "tanh", "acosh", "asinh", "atanh", "hypot", "trunc", "fround", "cbrt"]),
                ("es2025", ["f16round"]),
            ],
            ["Map"] =
            [
                ("es2015", ["entries", "keys", "values"]),
                ("esnext", ["getOrInsert", "getOrInsertComputed"]),
            ],
            ["MapConstructor"] = [("es2024", ["groupBy"])],
            ["Set"] =
            [
                ("es2015", ["entries", "keys", "values"]),
                ("es2025", ["union", "intersection", "difference", "symmetricDifference", "isSubsetOf", "isSupersetOf", "isDisjointFrom"]),
            ],
            ["PromiseConstructor"] =
            [
                ("es2015", ["all", "race", "reject", "resolve"]),
                ("es2020", ["allSettled"]),
                ("es2021", ["any"]),
                ("es2024", ["withResolvers"]),
                ("es2025", ["try"]),
            ],
            ["Symbol"] =
            [
                ("es2015", ["for", "keyFor"]),
                ("es2019", ["description"]),
            ],
            ["WeakMap"] =
            [
                ("es2015", []),
                ("esnext", ["getOrInsert", "getOrInsertComputed"]),
            ],
            ["WeakSet"] = [("es2015", [])],
            ["String"] =
            [
                ("es2015", ["codePointAt", "includes", "endsWith", "normalize", "repeat", "startsWith", "anchor", "big", "blink", "bold", "fixed", "fontcolor", "fontsize", "italics", "link", "small", "strike", "sub", "sup"]),
                ("es2017", ["padStart", "padEnd"]),
                ("es2019", ["trimStart", "trimEnd", "trimLeft", "trimRight"]),
                ("es2020", ["matchAll"]),
                ("es2021", ["replaceAll"]),
                ("es2022", ["at"]),
                ("es2024", ["isWellFormed", "toWellFormed"]),
            ],
            ["StringConstructor"] = [("es2015", ["fromCodePoint", "raw"])],
            ["DateTimeFormat"] = [("es2017", ["formatToParts"])],
            ["Promise"] =
            [
                ("es2015", []),
                ("es2018", ["finally"]),
            ],
            ["RegExpMatchArray"] = [("es2018", ["groups"])],
            ["RegExpExecArray"] = [("es2018", ["groups"])],
            ["Intl"] =
            [
                ("es2018", ["PluralRules"]),
                ("es2020", ["RelativeTimeFormat", "Locale", "DisplayNames"]),
                ("es2021", ["ListFormat", "DateTimeFormat"]),
                ("es2022", ["Segmenter"]),
                ("es2025", ["DurationFormat"]),
            ],
            ["NumberFormat"] = [("es2018", ["formatToParts"])],
            ["SymbolConstructor"] =
            [
                ("es2020", ["matchAll"]),
                ("esnext", ["metadata", "dispose", "asyncDispose"]),
            ],
            ["DataView"] =
            [
                ("es2020", ["setBigInt64", "setBigUint64", "getBigInt64", "getBigUint64"]),
                ("es2025", ["setFloat16", "getFloat16"]),
            ],
            ["BigInt"] = [("es2020", [])],
            ["RelativeTimeFormat"] = [("es2020", ["format", "formatToParts", "resolvedOptions"])],
            ["Int8Array"] = [("es2022", ["at"]), ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"])],
            ["Uint8Array"] = [("es2022", ["at"]), ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"])],
            ["Uint8ClampedArray"] = [("es2022", ["at"]), ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"])],
            ["Int16Array"] = [("es2022", ["at"]), ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"])],
            ["Uint16Array"] = [("es2022", ["at"]), ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"])],
            ["Int32Array"] = [("es2022", ["at"]), ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"])],
            ["Uint32Array"] = [("es2022", ["at"]), ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"])],
            ["Float16Array"] = [("es2025", [])],
            ["Float32Array"] = [("es2022", ["at"]), ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"])],
            ["Float64Array"] = [("es2022", ["at"]), ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"])],
            ["BigInt64Array"] = [("es2020", []), ("es2022", ["at"]), ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"])],
            ["BigUint64Array"] = [("es2020", []), ("es2022", ["at"]), ("es2023", ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"])],
            ["Error"] = [("es2022", ["cause"])],
            ["ErrorConstructor"] = [("esnext", ["isError"])],
            ["Uint8ArrayConstructor"] = [("esnext", ["fromBase64", "fromHex"])],
            ["DisposableStack"] = [("esnext", [])],
            ["AsyncDisposableStack"] = [("esnext", [])],
            ["Date"] = [("esnext", ["toTemporalInstant"])],
        };

    private void ReportMissingProperty(TextSpan nameSpan, string propertyName, TsType containingType)
    {
        var suggestedLib = GetSuggestedLibForNonExistentProperty(containingType, propertyName);
        if (suggestedLib is not null)
        {
            Report(nameSpan, 2550, DiagnosticMessages.Format(2550, propertyName, containingType.DisplayName, suggestedLib));
            return;
        }

        Report(nameSpan, 2339, DiagnosticMessages.Format(2339, propertyName, containingType.DisplayName));
    }

    private static string? GetSuggestedLibForNonExistentProperty(TsType containingType, string propertyName)
    {
        var typeName = GetFeatureMapTypeName(containingType);
        if (typeName is null || !PropertyFeatureMap.TryGetValue(typeName, out var entries))
        {
            return null;
        }

        foreach (var entry in entries)
        {
            if (entry.Props.Contains(propertyName, StringComparer.Ordinal))
            {
                return entry.Lib;
            }
        }

        return null;
    }

    private static string? GetFeatureMapTypeName(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case ArrayType or TupleType:
                return "Array";
            case ObjectType obj:
                var name = obj.Name ?? obj.AliasDisplayName;
                if (name is null)
                {
                    return null;
                }

                var baseName = BaseGenericName(name);
                return baseName == "ReadonlyArray" ? "Array" : baseName;
            case LiteralType literal:
                return GetFeatureMapTypeName(literal.BaseType);
            case PrimitiveType { DisplayName: "string" }:
                return "String";
            case PrimitiveType { DisplayName: "number" }:
                return "Number";
            case PrimitiveType { DisplayName: "boolean" }:
                return "Boolean";
            case PrimitiveType { DisplayName: "bigint" }:
                return "BigInt";
            case PrimitiveType { DisplayName: "symbol" }:
                return "Symbol";
            case TypeParameterType { Constraint: not null } parameter:
                return GetFeatureMapTypeName(parameter.Constraint);
            case IntersectionType intersection:
                foreach (var member in intersection.Types)
                {
                    if (GetFeatureMapTypeName(member) is { } memberName && PropertyFeatureMap.ContainsKey(memberName))
                    {
                        return memberName;
                    }
                }

                return null;
            default:
                return null;
        }
    }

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
                return new TupleType(
                    tuple.ElementTypes.Select(WidenType).ToArray(),
                    tuple.IsReadonly,
                    tuple.OptionalElements,
                    tuple.DeclaredElementTypes?.Select(WidenType).ToArray());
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

            if (expression is ArrowFunctionSyntax arrow && materializedContext is FunctionType functionContext)
            {
                var arrowType = CheckArrow(arrow, functionContext);
                return new ContextCheckResult(arrowType, false);
            }

            if (expression is CallExpressionSyntax call)
            {
                var callType = CheckCall(call, materializedContext);
                return new ContextCheckResult(callType, false);
            }

            if (expression is ArrayLiteralExpressionSyntax tupleLiteral && materializedContext is TupleType tupleContext)
            {
                var elementTypes = new List<TsType>();
                var hadError = false;
                for (var i = 0; i < tupleLiteral.Elements.Count; i++)
                {
                    var element = tupleLiteral.Elements[i];
                    TsType? elementContext = i < tupleContext.ElementTypes.Count
                        ? GetContextualTupleElementType(tupleContext, i)
                        : null;
                    var elementResult = CheckExpressionWithContextResult(element, elementContext);
                    elementTypes.Add(elementResult.Type);
                    if (elementResult.HadError)
                    {
                        hadError = true;
                    }
                    else if (elementContext is not null && !TypeRelations.IsAssignableTo(elementResult.Type, elementContext))
                    {
                        ReportRelationFailure(elementResult.Type, elementContext, element.Span, 2322);
                        hadError = true;
                    }
                }

                return new ContextCheckResult(new TupleType(elementTypes, tupleContext.IsReadonly), hadError);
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

    private TsType GetContextualPropertyType(TsProperty property)
    {
        if (property.IsOptional && StrictNullChecks && !ExactOptionalPropertyTypes)
        {
            return new UnionType([property.Type, PrimitiveType.Undefined]);
        }

        return property.Type;
    }

    private TsType GetAssignablePropertyType(TsProperty property)
    {
        if (property.IsOptional && !ExactOptionalPropertyTypes)
        {
            return new UnionType([property.Type, PrimitiveType.Undefined]);
        }

        return property.Type;
    }

    private TsType GetContextualTupleElementType(TupleType tuple, int index)
    {
        var declaredType = tuple.DeclaredElementTypes is { } declared && index < declared.Count
            ? declared[index]
            : tuple.ElementTypes[index];
        if (!tuple.IsOptionalElement(index))
        {
            return tuple.ElementTypes[index];
        }

        return ExactOptionalPropertyTypes || !StrictNullChecks
            ? declaredType
            : new UnionType([declaredType, PrimitiveType.Undefined]);
    }

    private static bool ContainsUnresolvedTypeParameter(TsType rawType)
    {
        return ContainsUnresolvedTypeParameter(rawType, new HashSet<TsType>(ReferenceEqualityComparer.Instance));
    }

    private static bool ContainsUnresolvedTypeParameter(TsType rawType, HashSet<TsType> active)
    {
        var type = TypeRelations.Materialize(rawType);
        if (!active.Add(type))
        {
            return false;
        }

        try
        {
            return type switch
            {
                TypeParameterType => true,
                ArrayType array => ContainsUnresolvedTypeParameter(array.ElementType, active),
                TupleType tuple => tuple.ElementTypes.Any(element => ContainsUnresolvedTypeParameter(element, active)),
                UnionType union => union.Types.Any(member => ContainsUnresolvedTypeParameter(member, active)),
                IntersectionType intersection => intersection.Types.Any(member => ContainsUnresolvedTypeParameter(member, active)),
                FunctionType function => ContainsUnresolvedTypeParameter(function.ReturnType, active) ||
                    function.Parameters.Any(parameter => ContainsUnresolvedTypeParameter(parameter.Type, active)),
                ConstructorType constructor => ContainsUnresolvedTypeParameter(constructor.InstanceType, active) ||
                    constructor.Parameters.Any(parameter => ContainsUnresolvedTypeParameter(parameter.Type, active)),
                ObjectType obj => obj.Properties.Any(property => ContainsUnresolvedTypeParameter(property.Type, active)) ||
                    obj.IndexSignatures.Any(signature => ContainsUnresolvedTypeParameter(signature.ValueType, active)),
                DeferredType => true,
                _ => false,
            };
        }
        finally
        {
            active.Remove(type);
        }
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
            var targetType = targetProperty is not null
                ? GetContextualPropertyType(targetProperty)
                : context?.GetIndexValueType(PrimitiveType.String) ?? context?.IndexValueType;
            var validationType = targetProperty is not null
                ? GetAssignablePropertyType(targetProperty)
                : targetType;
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
                else if (validationType is not null && !TypeRelations.IsAssignableTo(effectiveValueType, validationType))
                {
                    ReportRelationFailure(effectiveValueType, validationType!, nameSpan, 2322);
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
                    var targetType = targetProperty is not null
                        ? GetContextualPropertyType(targetProperty)
                        : context?.GetIndexValueType(PrimitiveType.String) ?? context?.IndexValueType;
                    var validationType = targetProperty is not null
                        ? GetAssignablePropertyType(targetProperty)
                        : targetType;
                    var effectiveShorthandType = targetType is not null && !ShouldPreserveLiteral(targetType)
                        ? WidenType(shorthandType)
                        : shorthandType;
                    var shorthandOverwritten = WillBeOverwritten(elementIndex, shorthand.Name.Value);
                    if (shorthandOverwritten)
                    {
                    }
                    else if (targetProperty is not null)
                    {
                        if (validationType is not null && !TypeRelations.IsAssignableTo(effectiveShorthandType, validationType))
                        {
                            ReportRelationFailure(effectiveShorthandType, validationType!, shorthand.Name.Span, 2322);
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
