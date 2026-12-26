using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Project;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly record struct ContextCheckResult(
        TsType Type,
        bool HadError,
        bool IsCertifiedAssignableToContext = false);
    private readonly record struct ObjectDestructuringKey(
        TsType Type,
        string? PropertyName,
        TextSpan ErrorSpan,
        bool IsUniqueSymbol = false);
    private HashSet<InterfaceSymbol>? _mergedGlobalScriptInterfaces;
    private int _objectSpreadContextDepth;
    private readonly HashSet<ComputedPropertyNameSyntax> _reportedInvalidObjectComputedPropertyNames =
        new(SyntaxIdentityComparer<ComputedPropertyNameSyntax>.Instance);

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
        var containingDisplayName = GetPropertyLookupDisplayName(containingType);
        if (TypeRelations.Materialize(containingType) is ReducedIntersectionNeverType reduced)
        {
            var message = DiagnosticMessages.Format(2339, propertyName, PrimitiveType.Never.DisplayName) +
                "\n  " + DiagnosticMessages.Format(
                    18031,
                    reduced.Intersection.DisplayName,
                    reduced.ConflictingPropertyName);
            Report(nameSpan, 2339, message);
            return;
        }

        var suggestedLib = GetSuggestedLibForNonExistentProperty(containingType, propertyName);
        if (suggestedLib is not null)
        {
            Report(nameSpan, 2550, DiagnosticMessages.Format(2550, propertyName, containingDisplayName, suggestedLib));
            return;
        }

        Report(nameSpan, 2339, DiagnosticMessages.Format(2339, propertyName, containingDisplayName));
    }

    private static string GetPropertyLookupDisplayName(TsType containingType)
    {
        var materialized = TypeRelations.Materialize(containingType);
        if (materialized is TypeParameterType parameter &&
            ReferenceEquals(parameter.Identity, TypeResolver.ThisTypeIdentity) &&
            parameter.Constraint is { } constraint)
        {
            return TypeRelations.Materialize(constraint).DisplayName;
        }

        return materialized.DisplayName;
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

    private static string? GetSuggestedLibForNonExistentName(string name) =>
        PropertyFeatureMap.TryGetValue(name, out var entries) && entries.Length > 0
            ? entries[0].Lib
            : null;

    private static bool IsES2015OrLaterConstructorName(string name) =>
        name is "Promise" or "Symbol" or "Map" or "WeakMap" or "Set" or "WeakSet";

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
        MergeGlobalScriptInterfaceAugmentations();
        _flow = new FlowState();
        foreach (var symbol in _values.Values)
        {
            var assigned = symbol.VariableDeclaration is not { } declaration ||
                declaration.Initializer is not null ||
                declaration.HasExclamation ||
                (symbol.Modifiers & SyntaxModifiers.Declare) != 0;
            _flow.Assigned[symbol] = assigned;
        }

        ActivateFlowChecker();
        CheckClassAccessorBodies();
    }

    // Provenance: pinned typescript-go internal/checker/checker.go mergeSymbol/declareSymbol.
    // A script's top-level `interface` declarations live in the global symbol table and merge
    // with same-named library interfaces (for example a script `interface Number` merges with
    // lib.es5's `Number` and the `NumberConstructor.prototype` instance type). Register the
    // script symbol with the bundled library loader and fold the library declarations into the
    // script symbol so both the script's own references and library types that resolve the
    // global interface observe the combined member set.
    private void MergeGlobalScriptInterfaceAugmentations()
    {
        if (!IsGlobalScriptModule || _types.Count == 0)
        {
            return;
        }

        List<InterfaceSymbol>? scriptInterfaces = null;
        foreach (var pair in _types)
        {
            if (pair.Value is InterfaceSymbol symbol)
            {
                (scriptInterfaces ??= []).Add(symbol);
            }
        }

        if (scriptInterfaces is null)
        {
            return;
        }

        foreach (var scriptInterface in scriptInterfaces)
        {
            TryMergeGlobalScriptInterface(scriptInterface);
        }
    }

    internal bool IsGlobalScriptModule =>
        _libraries is not null &&
        _module is { IsDeclarationFile: false } module &&
        !module.Syntax.IsExternalModule;

    // Called from TypeResolver when a script type reference names a top-level interface so the
    // merge is in place before dependent annotations or library constructor types are resolved.
    internal void TryMergeGlobalScriptInterface(InterfaceSymbol symbol)
    {
        if (_libraries is null || !IsGlobalScriptModule)
        {
            return;
        }

        var processed = _mergedGlobalScriptInterfaces ??= new HashSet<InterfaceSymbol>(ReferenceEqualityComparer.Instance);
        if (!processed.Add(symbol))
        {
            return;
        }

        if (!_libraries.TryGetType(symbol.Name, out var libraryType) ||
            libraryType is not InterfaceSymbol libraryInterface ||
            ReferenceEquals(libraryInterface, symbol) ||
            !AreInterfaceTypeParametersMergeCompatible(libraryInterface, symbol))
        {
            return;
        }

        foreach (var (declaration, resolver) in libraryInterface.AllDeclarations)
        {
            symbol.AddMergedDeclaration(declaration, resolver);
        }

        _libraries.AddProgramType(symbol);
        _ = _libraries.TryGetType(symbol.Name, out _);
    }

    private static bool AreInterfaceTypeParametersMergeCompatible(
        InterfaceSymbol canonical,
        InterfaceSymbol candidate)
    {
        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
        // internal/checker/checker.go areTypeParametersIdentical accepts an augmentation
        // whose arity lies between the canonical declaration's required and maximum arity.
        var parameters = canonical.EffectiveTypeParameters;
        var maximum = parameters.Count;
        var minimum = 0;
        for (var i = 0; i < parameters.Count; i++)
        {
            if (parameters[i].Default is null)
            {
                minimum = i + 1;
            }
        }

        foreach (var (declaration, _) in candidate.AllDeclarations)
        {
            var count = declaration.TypeParameters.Count;
            if (count < minimum || count > maximum)
            {
                return false;
            }
        }

        return true;
    }

    private static bool ShouldPreserveLiteral(TsType? context)
    {
        context = context is null ? null : TypeRelations.Materialize(context);
        return context switch
        {
            null => false,
            LiteralType => true,
            UnionType union => ShouldPreserveLiteralInUnion(union),
            TypeParameterType or DeferredType or KeyOfType or IndexedAccessType => true,
            PrimitiveType { DisplayName: "unknown" } => true,
            PrimitiveType { DisplayName: "null" or "undefined" or "never" } => true,
            _ => false,
        };
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // getWidenedLiteralLikeTypeForContextualType / isLiteralOfContextualType. A fresh
    // literal keeps its literal display only when the contextual type offers a literal
    // slot of the same primitive kind; otherwise it widens before reporting a mismatch.
    private static TsType GetContextualReturnDisplayType(TsType rawSource, TsType rawTarget)
    {
        var source = TypeRelations.Materialize(rawSource);
        if (source is LiteralType { IsFresh: true } literal &&
            !IsLiteralOfContextualType(literal, rawTarget))
        {
            return literal.BaseType;
        }

        return source;
    }

    private static bool IsLiteralOfContextualType(TsType candidate, TsType rawContext)
    {
        var context = TypeRelations.Materialize(rawContext);
        return context switch
        {
            UnionType union => union.Types.Any(member => IsLiteralOfContextualType(candidate, member)),
            IntersectionType intersection => intersection.Types.Any(member => IsLiteralOfContextualType(candidate, member)),
            TypeParameterType { ActualConstraint: { } constraint } => IsLiteralOfContextualType(candidate, constraint),
            LiteralType contextualLiteral => candidate is LiteralType sourceLiteral &&
                ReferenceEquals(sourceLiteral.BaseType, contextualLiteral.BaseType),
            _ => false,
        };
    }

    private static bool ShouldPreserveLiteralInMutableLocation(TsType? context)
    {
        // Provenance: pinned typescript-go isLiteralOfContextualType returns false for
        // unknown. Contextual array/tuple checking reaches this case when an unresolved
        // constructor type parameter is provisionally instantiated as unknown (for example
        // Set's `readonly T[]` and Map's `readonly (readonly [K, V])[]`). Fresh literal
        // elements in those mutable positions must widen to their base primitive types.
        return TypeRelations.Materialize(context ?? PrimitiveType.Unknown) is not PrimitiveType { DisplayName: "unknown" } &&
            ShouldPreserveLiteral(context);
    }

    private static bool ShouldPreserveLiteralInUnion(UnionType union)
    {
        var hasPreservable = false;
        foreach (var member in union.Types)
        {
            if (member is PrimitiveType { DisplayName: "null" or "undefined" })
            {
                continue;
            }

            if (member is ObjectType or IntersectionType or FunctionType or ConstructorType or ArrayType or TupleType)
            {
                // A union such as StringValidation = "email" | ... | { includes: string }
                // still gives a contextual literal slot to a string literal; structural
                // object constituents do not force that fresh literal to widen.
                continue;
            }

            if (member is PrimitiveType)
            {
                // A contextual union such as `boolean | "true" | "false"` still offers a
                // literal slot for matching fresh string literals even though it also carries
                // the wider primitive constituent.
                continue;
            }

            if (!ShouldPreserveLiteral(member))
            {
                return false;
            }

            hasPreservable = true;
        }

        return hasPreservable;
    }

    // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go
    // checkAndAggregateReturnExpressionTypes, getReturnTypeFromBody, and getWidenedType.
    // Return expressions are collected before any widening. A single unit return widens
    // unless the contextual return supplies a matching literal context, while a union of
    // return paths preserves its fresh literal members. Composite values still widen.
    private TsType FinalizeInferredReturnType(
        ReturnTypeCollector collector,
        bool hasReachableEnd,
        TsType? contextualReturnType,
        bool isAsync,
        bool inferNeverForUnreachableEnd)
    {
        var hasReturnWithNoExpression = hasReachableEnd || collector.HasBareReturn;
        TsType inferredReturnType;
        if (collector.Types.Count == 0)
        {
            if (!hasReturnWithNoExpression && inferNeverForUnreachableEnd)
            {
                inferredReturnType = PrimitiveType.Never;
            }
            else if (hasReturnWithNoExpression && ContextualReturnAllowsUndefined(contextualReturnType))
            {
                inferredReturnType = PrimitiveType.Undefined;
            }
            else
            {
                inferredReturnType = PrimitiveType.Void;
            }
        }
        else
        {
            var preservedReturnTypes = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < collector.Expressions.Count && i < collector.Types.Count; i++)
            {
                if (IsConstAssertionExpression(collector.Expressions[i]))
                {
                    preservedReturnTypes.Add(collector.Types[i]);
                    preservedReturnTypes.Add(TypeRelations.Materialize(collector.Types[i]));
                }
            }

            var returnTypes = collector.Types;
            if (StrictNullChecks && hasReturnWithNoExpression)
            {
                returnTypes = [.. returnTypes, PrimitiveType.Undefined];
            }

            var combinedReturnType = returnTypes.Count == 1
                ? returnTypes[0]
                : new UnionType(returnTypes);
            inferredReturnType = WidenInferredReturnValueType(combinedReturnType, contextualReturnType, preservedReturnTypes);
        }

        return isAsync ? WrapPromiseType(inferredReturnType) : inferredReturnType;
    }

    private static bool ContextualReturnAllowsUndefined(TsType? rawType)
    {
        if (rawType is null)
        {
            return false;
        }

        return TypeRelations.Materialize(rawType) switch
        {
            PrimitiveType { DisplayName: "undefined" } => true,
            UnionType union => union.Types.Any(ContextualReturnAllowsUndefined),
            _ => false,
        };
    }

    private static TsType WidenInferredReturnValueType(
        TsType rawType,
        TsType? contextualReturnType,
        HashSet<TsType>? preservedReturnTypes = null)
    {
        var type = TypeRelations.Materialize(rawType);
        if (preservedReturnTypes is not null && preservedReturnTypes.Contains(type))
        {
            return type;
        }

        switch (type)
        {
            case LiteralType literal:
                return literal.IsFresh && !ShouldPreserveInferredReturnLiteral(literal, contextualReturnType)
                    ? literal.BaseType
                    : literal;
            case UnionType union:
                if (union.Types.Count == 1)
                {
                    return WidenInferredReturnValueType(union.Types[0], contextualReturnType, preservedReturnTypes);
                }

                return WidenInferredReturnUnion(union, contextualReturnType, preservedReturnTypes);
            case IntersectionType intersection:
                return WidenInferredReturnIntersection(intersection, contextualReturnType, preservedReturnTypes);
            default:
                return contextualReturnType is not null && CanContextualizeInferredReturnComposite(contextualReturnType)
                    ? type
                    : WidenType(type);
        }
    }

    private static TsType WidenInferredReturnUnion(
        UnionType union,
        TsType? contextualReturnType,
        HashSet<TsType>? preservedReturnTypes)
    {
        if (union.Types.Count == 0)
        {
            return PrimitiveType.Never;
        }

        var hasStringPrimitive = false;
        var hasNumberPrimitive = false;
        var hasBigIntPrimitive = false;
        var hasBooleanPrimitive = false;
        var hasTrueLiteral = false;
        var hasFalseLiteral = false;
        foreach (var rawMember in union.Types)
        {
            var member = TypeRelations.Materialize(rawMember);
            switch (member)
            {
                case PrimitiveType primitive:
                    hasStringPrimitive |= primitive.DisplayName == "string";
                    hasNumberPrimitive |= primitive.DisplayName == "number";
                    hasBigIntPrimitive |= primitive.DisplayName == "bigint";
                    hasBooleanPrimitive |= primitive.DisplayName == "boolean";
                    break;
                case LiteralType literal when literal.BaseType.DisplayName == "boolean":
                    hasTrueLiteral |= literal.DisplayName == "true";
                    hasFalseLiteral |= literal.DisplayName == "false";
                    break;
            }
        }

        var collapseBooleanLiterals = hasBooleanPrimitive || hasTrueLiteral && hasFalseLiteral;
        var widenedMembers = new List<TsType>(union.Types.Count);
        var changed = false;
        var addedBoolean = false;
        foreach (var rawMember in union.Types)
        {
            var member = TypeRelations.Materialize(rawMember);
            if (member is LiteralType literal)
            {
                if (literal.BaseType.DisplayName == "boolean" && collapseBooleanLiterals)
                {
                    changed = true;
                    if (!addedBoolean)
                    {
                        widenedMembers.Add(PrimitiveType.Boolean);
                        addedBoolean = true;
                    }

                    continue;
                }

                var matchingPrimitive =
                    literal.BaseType.DisplayName == "string" && hasStringPrimitive ||
                    literal.BaseType.DisplayName == "number" && hasNumberPrimitive ||
                    literal.BaseType.DisplayName == "bigint" && hasBigIntPrimitive;
                if (matchingPrimitive)
                {
                    changed = true;
                    continue;
                }

                widenedMembers.Add(rawMember);
                continue;
            }

            var widened = WidenInferredReturnValueType(member, contextualReturnType, preservedReturnTypes);
            changed |= !ReferenceEquals(widened, member);
            widenedMembers.Add(widened);
        }

        if (!changed)
        {
            return union;
        }

        return widenedMembers.Count == 0
            ? PrimitiveType.Never
            : CreateCollapsedUnion(widenedMembers);
    }

    private static TsType WidenInferredReturnIntersection(
        IntersectionType intersection,
        TsType? contextualReturnType,
        HashSet<TsType>? preservedReturnTypes)
    {
        var members = intersection.Types
            .Select(member => TypeRelations.Materialize(member) is LiteralType
                ? member
                : WidenInferredReturnValueType(member, contextualReturnType, preservedReturnTypes))
            .ToArray();
        if (members.Length == intersection.Types.Count)
        {
            var unchanged = true;
            for (var i = 0; i < members.Length; i++)
            {
                unchanged &= ReferenceEquals(members[i], intersection.Types[i]);
            }

            if (unchanged)
            {
                return intersection;
            }
        }

        var widened = IntersectionType.CreateNormalized(members);
        if (widened is IntersectionType widenedIntersection)
        {
            widenedIntersection.AliasDisplayName = intersection.AliasDisplayName;
        }

        return widened;
    }

    private static bool CanContextualizeInferredReturnComposite(TsType rawContext) =>
        TypeRelations.Materialize(rawContext) switch
        {
            ObjectType or ArrayType or TupleType or IntersectionType => true,
            UnionType union => union.Types.Any(CanContextualizeInferredReturnComposite),
            _ => false,
        };

    private static bool ShouldPreserveInferredReturnLiteral(LiteralType literal, TsType? rawContext)
    {
        if (rawContext is null)
        {
            return false;
        }

        var context = TypeRelations.Materialize(rawContext);
        return context switch
        {
            LiteralType contextualLiteral => contextualLiteral.BaseType.DisplayName == literal.BaseType.DisplayName,
            UnionType union => union.Types.Any(member => ShouldPreserveInferredReturnLiteral(literal, member)),
            _ => IsEnumLiteralContext(context, literal) || ShouldPreserveLiteral(context),
        };
    }

    private static bool IsConstAssertionExpression(ExpressionSyntax? expression)
    {
        while (true)
        {
            while (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
            }

            if (expression is AsExpressionSyntax { Kind: SyntaxKind.SatisfiesExpression } satisfies)
            {
                expression = satisfies.Expression;
                continue;
            }

            break;
        }

        return expression is AsExpressionSyntax assertion && IsConstAssertion(assertion);
    }

    private static bool CanPropagateConstContext(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression is ObjectLiteralExpressionSyntax or
            ArrayLiteralExpressionSyntax or
            ConditionalExpressionSyntax;
    }

    private static TextSpan GetRelationElaborationElementSpan(ExpressionSyntax element)
    {
        while (element is ParenthesizedExpressionSyntax parenthesized)
        {
            element = parenthesized.Expression;
        }

        return element is BinaryExpressionSyntax { OperatorToken: SyntaxKind.CommaToken } comma &&
            comma.Right.Span.End >= comma.Left.Span.Start
            ? new TextSpan(
                comma.Left.Span.Start,
                comma.Right.Span.End - comma.Left.Span.Start)
            : element.Span;
    }

    internal static TsType WidenType(TsType type)
    {
        type = TypeRelations.Materialize(type);
        return RequiresWidening(type)
            ? WidenType(type, active: null, new WideningContext())
            : type;
    }

    private static TsType WidenType(
        TsType type,
        HashSet<TsType>? active,
        WideningContext context)
    {
        type = TypeRelations.Materialize(type);
        if (type is ObjectType { Name: null, AliasDisplayName: null } cachedSource &&
            context.TryGetObject(cachedSource, out var cachedObject))
        {
            return cachedObject;
        }

        if (active is not null && !active.Add(type))
        {
            return type;
        }

        try
        {
            switch (type)
            {
                case LiteralType literal:
                    return literal.IsFresh ? literal.BaseType : literal;
                case ArrayType array:
                    active ??= new HashSet<TsType>(ReferenceEqualityComparer.Instance) { type };
                    return new ArrayType(WidenType(array.ElementType, active, context), array.IsReadonly);
                case TupleType tuple:
                    active ??= new HashSet<TsType>(ReferenceEqualityComparer.Instance) { type };
                    return new TupleType(
                        tuple.ElementTypes.Select(element => WidenType(element, active, context)).ToArray(),
                        tuple.IsReadonly,
                        tuple.OptionalElements,
                        tuple.DeclaredElementTypes?.Select(element => WidenType(element, active, context)).ToArray(),
                        tuple.RestElements);
                case UnionType union:
                    if (!union.Types.Any(RequiresWidening))
                    {
                        return union;
                    }

                    active ??= new HashSet<TsType>(ReferenceEqualityComparer.Instance) { type };
                    var widenedMembers = union.Types
                        .Select(member => WidenType(member, active, context))
                        .ToArray();
                    // Provenance: pinned typescript-go internal/checker/checker.go
                    // getWidenedTypeWithContext / getWidenedTypeOfObjectLiteral. A union
                    // supplies its object-literal siblings as a WideningContext, adding
                    // missing sibling properties as optional undefined members. The widened
                    // objects are anonymous types and no longer ObjectFlagsObjectLiteral.
                    var unionContextProperties = CollectObjectLiteralUnionContextProperties(union);
                    if (unionContextProperties.Count != 0 ||
                        union.Types.Any(static member =>
                            TypeRelations.Materialize(member) is ObjectType { OriginatesFromObjectLiteral: true }))
                    {
                        for (var i = 0; i < widenedMembers.Length; i++)
                        {
                            if (TypeRelations.Materialize(union.Types[i]) is not ObjectType { OriginatesFromObjectLiteral: true })
                            {
                                continue;
                            }

                            widenedMembers[i] = AddMissingFreshObjectLiteralProperties(
                                widenedMembers[i],
                                unionContextProperties,
                                clearObjectLiteralOrigin: true);
                        }
                    }

                    return CreateCollapsedUnion(widenedMembers);
                case ObjectType { Name: null, AliasDisplayName: null } obj:
                    active ??= new HashSet<TsType>(ReferenceEqualityComparer.Instance) { type };
                    var ancestors = active.ToArray();
                    var widenedObject = new ObjectType(
                        null,
                        () => WidenObjectProperties(obj, ancestors, context),
                        constructSignatures: obj.ConstructSignatures,
                        callSignatures: obj.CallSignatures,
                        indexSignatureResolver: () => WidenObjectIndexSignatures(obj, ancestors, context))
                    {
                        IsFreshLiteral = obj.IsFreshLiteral,
                        ContainsSpread = obj.ContainsSpread,
                        IsMaterializedMappedType = obj.IsMaterializedMappedType,
                        IsClassConstructorValue = obj.IsClassConstructorValue,
                    };
                    if (!context.TryAddObject(obj, widenedObject, out cachedObject))
                    {
                        return cachedObject;
                    }

                    widenedObject.IndexValueType = obj.IndexValueType is null
                        ? null
                        : WidenObjectPropertyType(obj.IndexValueType, active, context);
                    return widenedObject;
                default:
                    return type;
            }
        }
        finally
        {
            if (active is not null)
            {
                active.Remove(type);
            }
        }
    }

    private sealed class WideningContext
    {
        private readonly object _sync = new();
        private readonly Dictionary<TsType, TsType> _widenedObjects =
            new(ReferenceEqualityComparer.Instance);

        public bool TryGetObject(TsType original, out TsType widened)
        {
            lock (_sync)
            {
                return _widenedObjects.TryGetValue(original, out widened!);
            }
        }

        public bool TryAddObject(TsType original, TsType widened, out TsType existing)
        {
            lock (_sync)
            {
                if (_widenedObjects.TryGetValue(original, out existing!))
                {
                    return false;
                }

                _widenedObjects.Add(original, widened);
                existing = widened;
                return true;
            }
        }
    }

    private static List<TsProperty> CollectObjectLiteralUnionContextProperties(UnionType union)
    {
        var properties = new List<TsProperty>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        Collect(union, properties, names, depth: 0);
        return properties;

        static void Collect(
            TsType rawType,
            List<TsProperty> properties,
            HashSet<string> names,
            int depth)
        {
            if (depth > 16)
            {
                return;
            }

            switch (TypeRelations.Materialize(rawType))
            {
                case ObjectType { OriginatesFromObjectLiteral: true, ContainsSpread: false } obj:
                    foreach (var property in obj.Properties)
                    {
                        if (names.Add(property.Name))
                        {
                            properties.Add(property);
                        }
                    }

                    break;
                case UnionType nested:
                    foreach (var member in nested.Types)
                    {
                        Collect(member, properties, names, depth + 1);
                    }

                    break;
            }
        }
    }

    private static IReadOnlyList<TsProperty> WidenObjectProperties(
        ObjectType obj,
        TsType[] ancestors,
        WideningContext context)
    {
        var active = new HashSet<TsType>(ancestors, ReferenceEqualityComparer.Instance);
        return obj.Properties.Select(property => property with
        {
            Type = WidenObjectPropertyType(property.Type, active, context),
        }).ToArray();
    }

    private static IReadOnlyList<IndexSignatureType> WidenObjectIndexSignatures(
        ObjectType obj,
        TsType[] ancestors,
        WideningContext context)
    {
        var active = new HashSet<TsType>(ancestors, ReferenceEqualityComparer.Instance);
        return obj.IndexSignatures.Select(signature =>
            new IndexSignatureType(
                signature.KeyType,
                WidenObjectPropertyType(signature.ValueType, active, context),
                signature.IsReadonly,
                signature.ParameterName)).ToArray();
    }

    // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go
    // getWidenedLiteralLikeTypeForContextualType / getWidenedLiteralType. Mutable
    // literal locations widen fresh literal-like values at this node only; object,
    // array and tuple types are widened by their own element/property checks and
    // must not be recursively flattened here.
    private static TsType WidenMutableLiteralType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            LiteralType => WidenType(type),
            UnionType union => CreateCollapsedUnion(union.Types.Select(WidenMutableLiteralType)),
            _ => type,
        };
    }

    // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go
    // getRegularTypeOfLiteralType / checkExpressionForMutableLocation. Object
    // properties asserted `as const` retain their literal values as regular
    // (non-fresh) types so later mutable widening does not turn them into their
    // primitive base types.
    private static TsType GetRegularTypeOfLiteralType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            LiteralType { IsFresh: true } literal =>
                new LiteralType(new ExpressionSyntaxValue(literal.Value), literal.BaseType),
            UnionType union => RegularizeLiteralUnion(union),
            _ => type,
        };
    }

    private static TsType RegularizeLiteralUnion(UnionType union)
    {
        var members = union.Types.Select(GetRegularTypeOfLiteralType).ToArray();
        var changed = false;
        for (var i = 0; i < members.Length; i++)
        {
            changed |= !ReferenceEquals(members[i], union.Types[i]);
        }

        if (!changed)
        {
            return union;
        }

        var rebuilt = CreateCollapsedUnion(members);
        if (rebuilt is UnionType rebuiltUnion)
        {
            rebuiltUnion.AliasDisplayName = union.AliasDisplayName;
        }

        return rebuilt;
    }

    // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go
    // getWidenedLiteralTypeForInitializer / getWidenedTypeOfObjectLiteral. A
    // top-level const object initializer widens fresh mutable properties (including
    // nested object literals) while `as const` and asserted/freshness-preserved
    // members keep their literal types.
    private TsType WidenInferredVariableType(
        ExpressionSyntax? initializer,
        TsType initializerType,
        bool isConst)
    {
        SyncTypeRelationStrictness();
        if (!isConst)
        {
            return WidenType(initializerType);
        }

        if (initializer is null || UnwrapParentheses(initializer) is not ObjectLiteralExpressionSyntax)
        {
            if (TypeRelations.Materialize(initializerType) is UnionType union &&
                union.Types.Any(static member =>
                    TypeRelations.Materialize(member) is ObjectType { OriginatesFromObjectLiteral: true }))
            {
                var contextProperties = CollectObjectLiteralUnionContextProperties(union);
                var members = union.Types
                    .Select(member => TypeRelations.Materialize(member) is ObjectType { OriginatesFromObjectLiteral: true }
                        ? AddMissingFreshObjectLiteralProperties(
                            member,
                            contextProperties,
                            clearObjectLiteralOrigin: true)
                        : member)
                    .ToArray();
                var rebuilt = CreateCollapsedUnion(members);
                if (rebuilt is UnionType rebuiltUnion)
                {
                    rebuiltUnion.AliasDisplayName = union.AliasDisplayName;
                }

                return rebuilt;
            }

            return initializerType;
        }

        return GetFreshLiteralRelationDisplayType(initializerType, rawTarget: null, initializer);
    }

    private static bool IsEmptyArrayLiteral(ExpressionSyntax? expression) =>
        expression is ArrayLiteralExpressionSyntax { Elements.Count: 0 };

    private bool IsTopLevelVariableDeclaration(VariableDeclarationSyntax declaration)
    {
        foreach (var statement in _sourceFile.Statements)
        {
            if (statement is not VariableStatementSyntax variableStatement)
            {
                continue;
            }

            foreach (var candidate in variableStatement.DeclarationList.Declarations)
            {
                if (ReferenceEquals(candidate, declaration))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // getTypeForVariableLikeDeclaration selects autoArrayType for non-ambient, non-exported,
    // unannotated identifier bindings initialized by an empty array literal under noImplicitAny.
    private bool CanUseEvolvingArrayType(
        ValueSymbol symbol,
        VariableDeclarationSyntax declaration,
        SyntaxModifiers modifiers)
    {
        if (!Strict ||
            declaration.Type is not null ||
            declaration.Name is not IdentifierNameSyntax ||
            !IsEmptyArrayLiteral(declaration.Initializer))
        {
            return false;
        }

        if (((symbol.Modifiers | modifiers) &
             (SyntaxModifiers.Export | SyntaxModifiers.Declare)) != 0)
        {
            return false;
        }

        return _module?.IsDeclarationFile != true &&
            !_sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase);
    }

    private static TsType WidenObjectPropertyType(
        TsType type,
        HashSet<TsType>? active,
        WideningContext context)
    {
        // A union obtained from a declared property type has only regular literal members;
        // WidenType preserves it instead of collapsing `"valid" | "dirty"` to `string`.
        return WidenType(TypeRelations.Materialize(type), active, context);
    }

    private static bool RequiresWidening(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            LiteralType literal => literal.IsFresh,
            ArrayType or TupleType => true,
            ObjectType { Name: null, AliasDisplayName: null } => true,
            UnionType union => union.Types.Any(RequiresWidening),
            _ => false,
        };
    }

    private static TsType WidenForAssignment(TsType source, TsType target, bool reduceToDeclared = false) =>
        WidenForAssignment(source, target, reduceToDeclared, active: null);

    private static TsType WidenForAssignment(
        TsType source,
        TsType target,
        bool reduceToDeclared,
        HashSet<(TsType Source, TsType Target)>? active)
    {
        source = TypeRelations.Materialize(source);
        target = TypeRelations.Materialize(target);
        if (active is not null && !active.Add((source, target)))
        {
            return source;
        }

        try
        {
            if (target.IsAny)
            {
                // Preserve the widened assigned type for evolving-any targets; SetFlowType
                // discards it for explicit any bindings and property paths stay any.
                return source.IsAny || source is ErrorType
                    ? target
                    : new AnyTargetAssignmentValue(WidenType(source));
            }

            // Provenance: pinned typescript-go internal/checker/flow.go getAssignmentReducedType.
            // Assignment only narrows a declared union type to the assigned constituent; for every
            // other declared type the flow type after a successful assignment remains the declared
            // type. Returning the declared type also keeps object/mapped/type-parameter bindings
            // from being retargeted to the right-hand side of an earlier assignment.
            if ((target is ObjectType || reduceToDeclared && target is not UnionType) &&
                TypeRelations.IsAssignableTo(source, target))
            {
                return target;
            }

            if (source is ArrayType sourceArray && target is ArrayType targetArray)
            {
                active ??= new HashSet<(TsType Source, TsType Target)> { (source, target) };
                return new ArrayType(
                    WidenForAssignment(sourceArray.ElementType, targetArray.ElementType, reduceToDeclared, active),
                    sourceArray.IsReadonly);
            }

            if (source is LiteralType literal)
            {
                return !literal.IsFresh || ShouldPreserveLiteral(target) || IsEnumLiteralContext(target, literal)
                    ? source
                    : literal.BaseType;
            }

            if (source is UnionType union)
            {
                active ??= new HashSet<(TsType Source, TsType Target)> { (source, target) };
                // A union mixing boolean literals with non-literal members (for example
                // number | false or false | D1) is not a literal-only source type in the pinned
                // checker: the outer diagnostic keeps false and only the nested relation error
                // generalizes the failing boolean literal to boolean.
                if (!ShouldPreserveLiteral(target) &&
                    union.Types.Any(static member => TypeRelations.Materialize(member) is LiteralType { BaseType.DisplayName: "boolean" }) &&
                    !union.Types.All(static member => TypeRelations.Materialize(member) is LiteralType or PrimitiveType { DisplayName: "null" or "undefined" }))
                {
                    return CreateCollapsedUnion(union.Types.Select(member =>
                        TypeRelations.Materialize(member) is LiteralType { BaseType.DisplayName: "boolean" }
                            ? member
                            : WidenForAssignment(member, target, reduceToDeclared, active)));
                }

                return CreateCollapsedUnion(union.Types.Select(member => WidenForAssignment(member, target, reduceToDeclared, active)));
            }

            return source;
        }
        finally
        {
            if (active is not null)
            {
                active.Remove((source, target));
            }
        }
    }

    private static TsType CreateCollapsedUnion(IEnumerable<TsType> members)
    {
        var union = new UnionType(members.Select(CanonicalizeReducedNever));
        return union.Types.Count == 1 ? union.Types[0] : union;
    }

    private static bool IsEnumLiteralContext(TsType? context, LiteralType source)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go isLiteralOfContextualType
        // and getWidenedLiteralLikeTypeForContextualType. A numeric enum with known member
        // values is a union of enum literal types, so numeric literals stay literal and only
        // declared member values (or a non-literal number) satisfy the enum relation.
        context = context is null ? null : TypeRelations.Materialize(context);
        return context switch
        {
            UnionType union => union.Types.Any(member => IsEnumLiteralContext(member, source)),
            EnumType { IsNumeric: true, HasUnknownValues: false } =>
                source.BaseType == PrimitiveType.Number,
            _ => false,
        };
    }

    private static bool TryNormalizeGenericVariadicTupleRestTypes(
        TsType rawSource,
        TsType rawTarget,
        out TsType normalizedSource,
        out TsType normalizedTarget)
    {
        var active = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        var sourceChanged = TryNormalizeGenericVariadicTupleRestType(
            rawSource,
            active,
            out normalizedSource,
            depth: 0);
        var targetChanged = TryNormalizeGenericVariadicTupleRestType(
            rawTarget,
            active,
            out normalizedTarget,
            depth: 0);
        return sourceChanged || targetChanged;
    }

    private static bool TryNormalizeGenericVariadicTupleRestType(
        TsType rawType,
        HashSet<TsType> active,
        out TsType normalized,
        int depth)
    {
        normalized = rawType;
        if (depth > 24)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        if (type is not (UnionType or IntersectionType or ArrayType or TupleType or ObjectType))
        {
            return false;
        }

        if (!active.Add(type))
        {
            return false;
        }

        try
        {
            switch (type)
            {
                case UnionType union:
                {
                    var changed = false;
                    var members = new TsType[union.Types.Count];
                    for (var i = 0; i < members.Length; i++)
                    {
                        members[i] = union.Types[i];
                        changed |= TryNormalizeGenericVariadicTupleRestType(
                            union.Types[i],
                            active,
                            out members[i],
                            depth + 1);
                    }

                    if (!changed)
                    {
                        return false;
                    }

                    var normalizedUnion = UnionType.CreateFromResolvedTypes(members);
                    normalizedUnion.AliasDisplayName = union.AliasDisplayName;
                    normalized = normalizedUnion;
                    return true;
                }
                case IntersectionType intersection:
                {
                    var changed = false;
                    var members = new TsType[intersection.Types.Count];
                    for (var i = 0; i < members.Length; i++)
                    {
                        members[i] = intersection.Types[i];
                        changed |= TryNormalizeGenericVariadicTupleRestType(
                            intersection.Types[i],
                            active,
                            out members[i],
                            depth + 1);
                    }

                    if (!changed)
                    {
                        return false;
                    }

                    var normalizedIntersection = IntersectionType.CreateNormalized(members);
                    if (normalizedIntersection is IntersectionType rebuiltIntersection)
                    {
                        rebuiltIntersection.AliasDisplayName = intersection.AliasDisplayName;
                    }

                    normalized = normalizedIntersection;
                    return true;
                }
                case ArrayType array:
                {
                    if (!TryNormalizeGenericVariadicTupleRestType(
                            array.ElementType,
                            active,
                            out var elementType,
                            depth + 1))
                    {
                        return false;
                    }

                    normalized = new ArrayType(elementType, array.IsReadonly);
                    return true;
                }
                case TupleType tuple:
                    return TryNormalizeGenericVariadicTupleRestType(
                        tuple,
                        active,
                        out normalized,
                        depth);
                case ObjectType obj:
                    return TryNormalizeGenericVariadicObjectType(
                        obj,
                        active,
                        out normalized,
                        depth);
                default:
                    return false;
            }
        }
        finally
        {
            active.Remove(type);
        }
    }

    private static bool TryNormalizeGenericVariadicTupleRestType(
        TupleType tuple,
        HashSet<TsType> active,
        out TsType normalized,
        int depth)
    {
        normalized = tuple;
        var elements = new List<TsType>(tuple.ElementTypes.Count);
        var optionalElements = new List<bool>(tuple.ElementTypes.Count);
        var declaredElements = new List<TsType>(tuple.ElementTypes.Count);
        var restElements = new List<bool>(tuple.ElementTypes.Count);
        var hasOptional = false;
        var hasRest = false;
        var changed = false;

        for (var i = 0; i < tuple.ElementTypes.Count; i++)
        {
            var rawElement = tuple.ElementTypes[i];
            var materializedElement = TypeRelations.Materialize(rawElement);
            var isOptional = tuple.IsOptionalElement(i);
            var isRest = tuple.IsRestElement(i);

            if (isRest &&
                materializedElement is TypeParameterType parameter &&
                GetGenericVariadicTupleRestConstraint(parameter) is { } constraint)
            {
                if (constraint is ArrayType arrayConstraint)
                {
                    var arrayType = arrayConstraint;
                    TryNormalizeGenericVariadicTupleRestType(
                        arrayConstraint,
                        active,
                        out var normalizedConstraint,
                        depth + 1);
                    if (normalizedConstraint is ArrayType normalizedArray)
                    {
                        arrayType = normalizedArray;
                    }

                    if (tuple.IsReadonly && tuple.ElementTypes.Count == 1)
                    {
                        // A readonly single-variadic tuple `readonly [...T]` relates to
                        // arrays exactly like its readonly array constraint, including the
                        // readonly-to-mutable rejection enforced by ArrayType relations.
                        normalized = new ArrayType(arrayType.ElementType, isReadonly: true);
                        return true;
                    }

                    elements.Add(arrayType);
                    optionalElements.Add(false);
                    declaredElements.Add(arrayType);
                    restElements.Add(true);
                    hasRest = true;
                    changed = true;
                    continue;
                }

                if (constraint is TupleType tupleConstraint)
                {
                    TryNormalizeGenericVariadicTupleRestType(
                        tupleConstraint,
                        active,
                        out var normalizedConstraint,
                        depth + 1);
                    if (normalizedConstraint is TupleType expanded)
                    {
                        for (var j = 0; j < expanded.ElementTypes.Count; j++)
                        {
                            var expandedOptional = expanded.IsOptionalElement(j);
                            var expandedRest = expanded.IsRestElement(j);
                            elements.Add(expanded.ElementTypes[j]);
                            optionalElements.Add(expandedOptional);
                            declaredElements.Add(
                                expanded.DeclaredElementTypes?[j] ?? expanded.ElementTypes[j]);
                            restElements.Add(expandedRest);
                            hasOptional |= expandedOptional;
                            hasRest |= expandedRest;
                        }

                        changed = true;
                        continue;
                    }
                }
            }

            var element = rawElement;
            changed |= TryNormalizeGenericVariadicTupleRestType(
                rawElement,
                active,
                out element,
                depth + 1);
            elements.Add(element);
            optionalElements.Add(isOptional);
            hasOptional |= isOptional;
            restElements.Add(isRest);
            hasRest |= isRest;

            if (tuple.DeclaredElementTypes is { } rawDeclaredElements)
            {
                var declared = rawDeclaredElements[i];
                changed |= TryNormalizeGenericVariadicTupleRestType(
                    rawDeclaredElements[i],
                    active,
                    out declared,
                    depth + 1);
                declaredElements.Add(declared);
            }
            else
            {
                declaredElements.Add(element);
            }
        }

        if (!changed)
        {
            return false;
        }

        var normalizedTuple = new TupleType(
            elements.ToArray(),
            tuple.IsReadonly,
            hasOptional ? optionalElements.ToArray() : null,
            hasOptional ? declaredElements.ToArray() : null,
            hasRest ? restElements.ToArray() : null)
        {
            AliasDisplayName = tuple.AliasDisplayName,
        };
        normalized = normalizedTuple;
        return true;
    }

    private static TsType? GetGenericVariadicTupleRestConstraint(TypeParameterType parameter)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        TsType? constraint = parameter;
        for (var depth = 0; depth < 16; depth++)
        {
            if (constraint is not TypeParameterType current)
            {
                return constraint is ArrayType or TupleType ? constraint : null;
            }

            if (!seen.Add(current.Identity))
            {
                return null;
            }

            constraint = current.ActualConstraint ?? current.Constraint;
            if (constraint is null)
            {
                return null;
            }

            constraint = TypeRelations.Materialize(constraint);
        }

        return null;
    }

    private static bool TryNormalizeGenericVariadicObjectType(
        ObjectType obj,
        HashSet<TsType> active,
        out TsType normalized,
        int depth)
    {
        normalized = obj;
        if (obj.Name is not null ||
            obj.AliasDisplayName is not null ||
            obj.MappedIntersectionSource is not null ||
            obj.SourceMappedType is not null ||
            obj.IsUnresolvedMappedProxy ||
            obj.IsContextualMappedObject ||
            obj.IndexValueResolver is not null ||
            obj.IsArrayDerived ||
            obj.CallSignatures.Count != 0 ||
            obj.ConstructSignatures.Count != 0)
        {
            return false;
        }

        var changed = false;
        var properties = obj.Properties;
        var normalizedProperties = new TsProperty[properties.Count];
        for (var i = 0; i < normalizedProperties.Length; i++)
        {
            var property = properties[i];
            TsType propertyType;
            if (TryNormalizeGenericVariadicTupleRestType(
                    property.Type,
                    active,
                    out propertyType,
                    depth + 1))
            {
                changed = true;
                normalizedProperties[i] = property with { Type = propertyType };
            }
            else
            {
                normalizedProperties[i] = property;
            }
        }

        var indexSignatures = obj.IndexSignatures;
        var normalizedIndexSignatures = new IndexSignatureType[indexSignatures.Count];
        for (var i = 0; i < normalizedIndexSignatures.Length; i++)
        {
            var signature = indexSignatures[i];
            TsType keyType;
            TsType valueType;
            var keyChanged = TryNormalizeGenericVariadicTupleRestType(
                signature.KeyType,
                active,
                out keyType,
                depth + 1);
            var valueChanged = TryNormalizeGenericVariadicTupleRestType(
                signature.ValueType,
                active,
                out valueType,
                depth + 1);
            if (keyChanged || valueChanged)
            {
                changed = true;
                normalizedIndexSignatures[i] = new IndexSignatureType(
                    keyType,
                    valueType,
                    signature.IsReadonly,
                    signature.ParameterName);
            }
            else
            {
                normalizedIndexSignatures[i] = signature;
            }
        }

        var indexValueType = obj.IndexValueType;
        if (indexValueType is not null &&
            TryNormalizeGenericVariadicTupleRestType(
                indexValueType,
                active,
                out var normalizedIndexValue,
                depth + 1))
        {
            changed = true;
            indexValueType = normalizedIndexValue;
        }

        if (!changed)
        {
            return false;
        }

        var rebuilt = new ObjectType(
            obj.Name,
            () => normalizedProperties,
            obj.TypeArguments,
            indexValueType,
            aliasDisplayName: obj.AliasDisplayName,
            indexSignatures: normalizedIndexSignatures)
        {
            GenericSymbol = obj.GenericSymbol,
            GenericArguments = obj.GenericArguments,
            IsFreshLiteral = obj.IsFreshLiteral,
            OriginatesFromObjectLiteral = obj.OriginatesFromObjectLiteral,
            ContainsSpread = obj.ContainsSpread,
            IsMaterializedMappedType = obj.IsMaterializedMappedType,
            IsSyntheticOverloadHolder = obj.IsSyntheticOverloadHolder,
            IsClassConstructorValue = obj.IsClassConstructorValue,
        };
        normalized = rebuilt;
        return true;
    }

    private void SyncTypeRelationStrictness()
    {
        // Provenance: pinned typescript-go internal/checker/checker.go newChecker: strictFunctionTypes
        // is GetStrictOptionValue(StrictFunctionTypes) and defaults to the strict setting.
        // CompilerOptions does not expose a separate strictFunctionTypes switch yet, so the effective
        // strict setting is the closest configured value.
        TypeRelations.SetStrictFunctionTypes(Options?.EffectiveStrict ?? false);
    }

    private void ReportRelationFailure(TsType source, TsType target, TextSpan span, int fallbackCode, bool usePreferredCode = true)
    {
        if (TypeRelations.TryCheckAssignable(source, target, out var failure))
        {
            return;
        }

        failure = GeneralizeBooleanLiteralRelationFailure(source, target, failure);
        failure = GeneralizeEnumLiteralRelationFailure(source, target, failure);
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

    // Provenance: pinned typescript-go internal/checker/relater.go isRelatedToEx fast path
    // narrows a definitely non-nullable source against a T | undefined / T | null | undefined
    // target to the single non-nullable constituent before reporting errors. C# inference and
    // relation failures already observe that narrowed target; call-argument diagnostics
    // reconstruct their head message from the declared parameter type and need the same view.
    private static TsType GetArgumentDiagnosticTargetType(TsType source, TsType target)
    {
        var materializedTarget = TypeRelations.Materialize(target);
        if (materializedTarget is not UnionType union ||
            (TypeFlagsClassifier.GetFlags(source) & TypeFlags.DefinitelyNonNullable) == 0)
        {
            return materializedTarget;
        }

        TsType? candidate = null;
        var nonNullishCount = 0;
        var nullableCount = 0;
        var totalCount = 0;
        var pending = new Stack<TsType>();
        var active = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        for (var i = union.Types.Count - 1; i >= 0; i--)
        {
            pending.Push(union.Types[i]);
        }

        while (pending.Count > 0)
        {
            var materializedMember = TypeRelations.Materialize(pending.Pop());
            if (!active.Add(materializedMember))
            {
                return materializedTarget;
            }

            if (materializedMember is UnionType nestedUnion)
            {
                for (var i = nestedUnion.Types.Count - 1; i >= 0; i--)
                {
                    pending.Push(nestedUnion.Types[i]);
                }

                continue;
            }

            totalCount++;
            if (materializedMember is PrimitiveType { DisplayName: "null" or "undefined" })
            {
                nullableCount++;
                continue;
            }

            candidate = materializedMember;
            if (++nonNullishCount > 1)
            {
                return materializedTarget;
            }
        }

        return totalCount is 2 or 3 &&
            nonNullishCount == 1 &&
            nullableCount == totalCount - 1
            ? candidate!
            : materializedTarget;
    }

    // Provenance: pinned typescript-go internal/checker/relater.go
    // typeCouldHaveTopLevelSingletonTypes. Literal source display is widened only when the
    // target cannot accept top-level singleton types (notably primitive boolean).
    private static bool CouldHaveTopLevelSingletonTypes(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            PrimitiveType { DisplayName: "boolean" } => false,
            LiteralType or EnumType or TemplateLiteralType => true,
            PrimitiveType { DisplayName: "null" or "undefined" } => true,
            UnionType union => union.Types.Any(CouldHaveTopLevelSingletonTypes),
            IntersectionType intersection => intersection.Types.Any(CouldHaveTopLevelSingletonTypes),
            TypeParameterType { Constraint: { } constraint } => CouldHaveTopLevelSingletonTypes(constraint),
            _ => false,
        };
    }

    private static string FormatRelationFailure(RelationFailure failure) => failure.Format();

    private TsType CheckExpressionWithContext(ExpressionSyntax expression, TsType? context)
    {
        return CheckExpressionWithContextResult(expression, context).Type;
    }

    private ContextCheckResult CheckExpressionWithContextResult(
        ExpressionSyntax expression,
        TsType? context,
        bool reportContextualMismatches = true,
        bool reportContextualReturnMismatch = false,
        bool inConstContext = false)
    {
        SyncTypeRelationStrictness();
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (context is not null)
        {
            var materializedContext = TypeRelations.Materialize(context);
            if (expression is ObjectLiteralExpressionSyntax literal &&
                TryGetContextualObjectType(
                    materializedContext,
                    out var objectContext,
                    out var collapsedUnionContext,
                    literal))
            {
                var result = CheckObjectLiteralWithContext(
                    literal,
                    objectContext,
                    reportMemberErrors: reportContextualMismatches,
                    reportDirectExcessErrors: reportContextualMismatches,
                    inConstContext: inConstContext);
                if (_objectSpreadContextDepth == 0 &&
                    !collapsedUnionContext &&
                    literal.Properties.Count == 0 &&
                    objectContext.CallSignatures.Count == 0 &&
                    objectContext.ConstructSignatures.Count == 0 &&
                    objectContext.Properties.All(static property => property.IsOptional))
                {
                    // Keep the existing nullish-fallback behavior for all-optional contextual
                    // objects. A collapsed union contributes synthetic optional properties (for
                    // example PromiseLike.then in an async return context), which an empty object
                    // literal does not contain, so it must keep its own `{}` type. Spread operands
                    // likewise treat `{}` as an empty contribution rather than the enclosing target.
                    return new ContextCheckResult(objectContext, result.HadError);
                }

                return new ContextCheckResult(
                    result.Type,
                    result.HadError,
                    result.IsCertifiedAssignableToContext);
            }

            var contextualFunction = expression is ArrowFunctionSyntax arrowExpression
                ? FindContextualFunctionType(materializedContext, arrowExpression.Parameters, arrowExpression.TypeParameters.Count)
                : expression is FunctionExpressionSyntax functionExpressionContext
                    ? FindContextualFunctionType(
                        materializedContext,
                        functionExpressionContext.Declaration.Parameters,
                        functionExpressionContext.Declaration.TypeParameters.Count)
                    : FindContextualFunctionType(materializedContext);
            if (expression is ArrowFunctionSyntax arrow && contextualFunction is not null)
            {
                var arrowType = CheckArrow(
                    arrow,
                    WithoutLeadingThisParameter(contextualFunction),
                    reportContextualReturnMismatch: reportContextualReturnMismatch);
                arrowType = AdoptContextualTypeParameters(arrowType, contextualFunction, arrow.TypeParameters.Count);
                return new ContextCheckResult(arrowType, false);
            }

            if (expression is FunctionExpressionSyntax functionExpression && contextualFunction is not null)
            {
                var hasOwnThisParameter = functionExpression.Declaration.Parameters.Count > 0 &&
                    functionExpression.Declaration.Parameters[0].Name is IdentifierNameSyntax { Value: "this" };
                var effectiveContext = hasOwnThisParameter
                    ? contextualFunction
                    : WithoutLeadingThisParameter(contextualFunction);
                var functionType = CheckFunctionExpression(functionExpression, effectiveContext);
                functionType = AdoptContextualTypeParameters(functionType, contextualFunction, functionExpression.Declaration.TypeParameters.Count);
                return new ContextCheckResult(functionType, false);
            }

            if (expression is CallExpressionSyntax call)
            {
                var callType = CheckCall(call, materializedContext);
                return new ContextCheckResult(callType, false);
            }

            if (expression is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment)
            {
                var assignmentType = CheckExpression(assignment, materializedContext, inConstContext);
                if (!TypeRelations.IsAssignableTo(assignmentType, materializedContext))
                {
                    var elaborated = reportContextualMismatches &&
                        TryElaborateRelationFailure(assignment.Right, assignmentType, materializedContext);
                    return new ContextCheckResult(assignmentType, elaborated);
                }

                var excessError = ReportFreshObjectLiteralExcessProperties(
                    assignmentType,
                    materializedContext,
                    assignment);
                return new ContextCheckResult(assignmentType, excessError);
            }

            if (expression is TemplateExpressionSyntax templateExpression)
            {
                return new ContextCheckResult(CheckTemplateExpression(templateExpression, materializedContext), false);
            }

            if (expression is ConditionalExpressionSyntax conditional)
            {
                CheckExpression(conditional.Condition);
                var afterCondition = _flow.Clone();
                _flow = NarrowStateForCondition(afterCondition, conditional.Condition, true);
                var whenTrue = CheckExpressionWithContextResult(
                    conditional.WhenTrue,
                    materializedContext,
                    reportContextualMismatches: false,
                    inConstContext: inConstContext);
                var trueExit = _flow.Clone();
                _flow = NarrowStateForCondition(afterCondition, conditional.Condition, false);
                var whenFalse = CheckExpressionWithContextResult(
                    conditional.WhenFalse,
                    materializedContext,
                    reportContextualMismatches: false,
                    inConstContext: inConstContext);
                var falseExit = _flow.Clone();
                _flow = MergeStates([trueExit, falseExit]) ?? new FlowState { IsUnreachable = true };
                return new ContextCheckResult(
                    new UnionType([whenTrue.Type, whenFalse.Type]),
                    whenTrue.HadError || whenFalse.HadError);
            }

            if (expression is BinaryExpressionSyntax logicalBinary &&
                logicalBinary.OperatorToken is
                    SyntaxKind.AmpersandAmpersandToken or
                    SyntaxKind.BarBarToken or
                    SyntaxKind.QuestionQuestionToken)
            {
                return new ContextCheckResult(CheckBinary(logicalBinary, materializedContext), false);
            }

            if (expression is BinaryExpressionSyntax commaBinary &&
                commaBinary.OperatorToken == SyntaxKind.CommaToken)
            {
                var commaType = CheckExpression(commaBinary, materializedContext, inConstContext);
                var commaAssignable = TypeRelations.IsAssignableTo(commaType, materializedContext);
                var commaErrorReported = !commaAssignable &&
                    reportContextualMismatches &&
                    TryElaborateRelationFailure(commaBinary.Right, commaType, materializedContext);

                return new ContextCheckResult(
                    commaType,
                    commaErrorReported);
            }

            if (expression is ArrayLiteralExpressionSyntax derivedArrayLiteral &&
                materializedContext is ObjectType arrayDerivedContext &&
                arrayDerivedContext.ArrayElementType is { } derivedElementContext &&
                CanContextualizeArrayLiteralForDerivedObject(derivedArrayLiteral, arrayDerivedContext))
            {
                var elementTypes = new List<TsType>();
                var hadError = false;
                var elementArrayContext = new ArrayType(derivedElementContext);
                foreach (var element in derivedArrayLiteral.Elements)
                {
                    if (element is SpreadElementSyntax spread)
                    {
                        var spreadResult = CheckExpressionWithContextResult(
                            spread.Expression,
                            elementArrayContext,
                            reportContextualMismatches,
                            inConstContext: inConstContext);
                        elementTypes.Add(spreadResult.Type);
                        if (!spreadResult.HadError && !TypeRelations.IsAssignableTo(spreadResult.Type, elementArrayContext))
                        {
                            if (reportContextualMismatches)
                            {
                                ReportRelationFailure(spreadResult.Type, elementArrayContext, spread.Expression.Span, 2322);
                                hadError = true;
                            }
                        }
                        else if (spreadResult.HadError)
                        {
                            hadError = true;
                        }

                        continue;
                    }

                    var elementResult = CheckExpressionWithContextResult(
                        element,
                        derivedElementContext,
                        reportContextualMismatches,
                        inConstContext: inConstContext);
                    elementTypes.Add(elementResult.Type);
                    if (!elementResult.HadError && !TypeRelations.IsAssignableTo(elementResult.Type, derivedElementContext))
                    {
                        if (reportContextualMismatches)
                        {
                            ReportRelationFailure(
                                GetFreshLiteralRelationDisplayType(
                                    elementResult.Type,
                                    derivedElementContext,
                                    element),
                                derivedElementContext,
                                GetRelationElaborationElementSpan(element),
                                2322);
                            hadError = true;
                        }
                    }
                    else if (elementResult.HadError)
                    {
                        hadError = true;
                    }
                }

                return new ContextCheckResult(arrayDerivedContext, hadError);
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
                    var elementResult = CheckExpressionWithContextResult(
                        element,
                        elementContext,
                        reportContextualMismatches,
                        inConstContext: inConstContext);
                    // Match the mutable-location widening applied by the contextual array
                    // branch above (pinned getWidenedLiteralLikeTypeForContextualType).
                    var contextualElementType = inConstContext
                        ? elementResult.Type
                        : !ShouldPreserveLiteralInMutableLocation(elementContext)
                        ? WidenMutableLiteralType(elementResult.Type)
                        : elementResult.Type;
                    elementTypes.Add(contextualElementType);
                    if (elementResult.HadError)
                    {
                        hadError = true;
                    }
                    else if (elementContext is not null && !TypeRelations.IsAssignableTo(elementResult.Type, elementContext))
                    {
                        if (reportContextualMismatches)
                        {
                            ReportRelationFailure(
                                contextualElementType,
                                elementContext,
                                GetRelationElaborationElementSpan(element),
                                2322);
                            hadError = true;
                        }
                    }
                }

                return new ContextCheckResult(
                    new TupleType(elementTypes, tupleContext.IsReadonly),
                    hadError);
            }

            if (expression is ArrayLiteralExpressionSyntax tupleUnionLiteral &&
                materializedContext is UnionType &&
                IsTupleContextualType(materializedContext, 0))
            {
                return CheckContextualTupleUnionArrayLiteral(
                    tupleUnionLiteral,
                    materializedContext,
                    reportContextualMismatches,
                    inConstContext);
            }

            if (expression is ArrayLiteralExpressionSyntax arrayLiteral &&
                TryGetContextualArrayType(materializedContext, out var arrayContext))
            {
                var elementTypes = new List<TsType>();
                var hadError = false;
                foreach (var element in arrayLiteral.Elements)
                {
                    if (element is OmittedExpressionSyntax)
                    {
                        elementTypes.Add(PrimitiveType.Undefined);
                        continue;
                    }

                    var elementResult = CheckExpressionWithContextResult(
                        element,
                        arrayContext.ElementType,
                        reportContextualMismatches,
                        inConstContext: inConstContext);
                    // Elaborated element diagnostics use the mutable-location type (a fresh
                    // literal widens to its base primitive) as in the pinned checker.
                    var contextualElementType = inConstContext
                        ? elementResult.Type
                        : !ShouldPreserveLiteralInMutableLocation(arrayContext.ElementType)
                        ? WidenMutableLiteralType(elementResult.Type)
                        : elementResult.Type;
                    elementTypes.Add(contextualElementType);
                    if (!elementResult.HadError && !TypeRelations.IsAssignableTo(elementResult.Type, arrayContext.ElementType))
                    {
                        if (reportContextualMismatches)
                        {
                            ReportRelationFailure(
                                contextualElementType,
                                arrayContext.ElementType,
                                GetRelationElaborationElementSpan(element),
                                2322);
                            hadError = true;
                        }
                    }
                    else if (elementResult.HadError)
                    {
                        hadError = true;
                    }
                }

                TsType elementType = elementTypes.Count == 0 ? arrayContext.ElementType : new UnionType(elementTypes);
                if (inConstContext)
                {
                    return new ContextCheckResult(
                        new TupleType(elementTypes, arrayContext.IsReadonly),
                        hadError);
                }

                return new ContextCheckResult(
                    new ArrayType(elementType, arrayContext.IsReadonly),
                    hadError);
            }
        }

        return new ContextCheckResult(CheckExpression(expression, context, inConstContext), false);
    }

    private sealed class ContextualTupleDraft
    {
        public List<TsType> Elements { get; } = [];

        public List<bool> Optional { get; } = [];

        public int RestIndex { get; private set; } = -1;

        public ContextualTupleDraft Clone()
        {
            var clone = new ContextualTupleDraft();
            clone.Elements.AddRange(Elements);
            clone.Optional.AddRange(Optional);
            clone.RestIndex = RestIndex;
            return clone;
        }

        public void AppendRequired(TsType type) => Append(type, isOptional: false);

        public void AppendOptional(TsType type) => Append(type, isOptional: true);

        public void AppendRest(TsType elementType)
        {
            if (TryMergeRest(elementType))
            {
                return;
            }

            var rest = new ArrayType(elementType);
            Elements.Add(rest);
            Optional.Add(false);
            RestIndex = Elements.Count - 1;
        }

        public void AppendTuple(ContextualTupleDraft other)
        {
            for (var i = 0; i < other.Elements.Count; i++)
            {
                if (i == other.RestIndex && other.Elements[i] is ArrayType otherRest)
                {
                    AppendRest(otherRest.ElementType);
                }
                else if (other.Optional[i])
                {
                    AppendOptional(other.Elements[i]);
                }
                else
                {
                    AppendRequired(other.Elements[i]);
                }
            }
        }

        public TupleType ToTupleType(bool isReadonly)
        {
            // Provenance: pinned internal/checker/checker.go TupleNormalizer.normalize
            // turns optional elements before the last required element into required elements.
            var lastRequired = -1;
            for (var i = 0; i < Elements.Count; i++)
            {
                if (i != RestIndex && !Optional[i])
                {
                    lastRequired = i;
                }
            }

            for (var i = 0; i < lastRequired; i++)
            {
                if (Optional[i])
                {
                    Optional[i] = false;
                }
            }

            var hasOptional = Optional.Any(static optional => optional);
            return new TupleType(
                Elements.ToArray(),
                isReadonly,
                hasOptional ? Optional.ToArray() : null,
                null);
        }

        private void Append(TsType type, bool isOptional)
        {
            if (TryMergeRest(type))
            {
                return;
            }

            Elements.Add(type);
            Optional.Add(isOptional);
        }

        private bool TryMergeRest(TsType type)
        {
            if (RestIndex < 0 || Elements[RestIndex] is not ArrayType rest)
            {
                return false;
            }

            Elements[RestIndex] = new ArrayType(new UnionType([rest.ElementType, type]));
            Optional[RestIndex] = false;
            return true;
        }
    }

    // Provenance: pinned internal/checker/checker.go checkArrayLiteral and
    // createNormalizedTupleTypeEx. In a tuple-like contextual type, array literal spreads
    // are variadic tuple elements. Union spreads distribute across their array-like members
    // (`[...(X | Y)]` becomes `[...X] | [...Y]`) and array-like tuple members are flattened
    // into the surrounding tuple before assignability is checked.
    private ContextCheckResult CheckContextualTupleUnionArrayLiteral(
        ArrayLiteralExpressionSyntax literal,
        TsType materializedContext,
        bool reportContextualMismatches,
        bool inConstContext = false)
    {
        var firstSpreadIndex = -1;
        var lastSpreadIndex = -1;
        for (var i = 0; i < literal.Elements.Count; i++)
        {
            if (literal.Elements[i] is SpreadElementSyntax)
            {
                firstSpreadIndex = firstSpreadIndex < 0 ? i : firstSpreadIndex;
                lastSpreadIndex = i;
            }
        }

        var drafts = new List<ContextualTupleDraft> { new() };
        var hadError = false;
        for (var i = 0; i < literal.Elements.Count; i++)
        {
            var element = literal.Elements[i];
            if (element is SpreadElementSyntax spread)
            {
                // Upstream checks the spread operand without passing the surrounding tuple
                // element context, then normalizes its array-like/tuple type as variadic.
                var spreadType = TypeRelations.Materialize(CheckExpression(spread.Expression));
                var expansions = ExpandContextualTupleSpread(spreadType);
                if ((long)drafts.Count * expansions.Count >= 100_000)
                {
                    if (reportContextualMismatches)
                    {
                        Report(literal.Span, 2590, DiagnosticMessages.Format(2590));
                    }

                    hadError = true;
                    continue;
                }

                var combined = new List<ContextualTupleDraft>(drafts.Count * expansions.Count);
                foreach (var draft in drafts)
                {
                    foreach (var expansion in expansions)
                    {
                        var next = draft.Clone();
                        next.AppendTuple(expansion);
                        combined.Add(next);
                    }
                }

                drafts = combined;
                continue;
            }

            var elementContext = GetContextualTupleUnionElementType(
                materializedContext,
                i,
                literal.Elements.Count,
                firstSpreadIndex,
                lastSpreadIndex);
            var elementResult = CheckExpressionWithContextResult(
                element,
                elementContext,
                reportContextualMismatches,
                inConstContext: inConstContext);
            var elementType = elementResult.Type;
            if (!inConstContext && elementType is LiteralType && !ShouldPreserveLiteral(elementContext))
            {
                elementType = WidenType(elementType);
            }

            if (elementResult.HadError)
            {
                hadError = true;
            }
            else if (elementContext is not null && !TypeRelations.IsAssignableTo(elementResult.Type, elementContext))
            {
                if (reportContextualMismatches)
                {
                    ReportRelationFailure(
                        GetFreshLiteralRelationDisplayType(elementResult.Type, elementContext, element),
                        elementContext,
                        GetRelationElaborationElementSpan(element),
                        2322);
                    hadError = true;
                }
            }

            foreach (var draft in drafts)
            {
                draft.AppendRequired(elementType);
            }
        }

        var isReadonly = IsContextualTupleReadonly(materializedContext);
        var candidates = drafts
            .Select(draft => (TsType)draft.ToTupleType(isReadonly))
            .ToList();
        TsType resultType = candidates.Count == 1
            ? candidates[0]
            : new UnionType(candidates);
        return new ContextCheckResult(resultType, hadError);
    }

    private List<ContextualTupleDraft> ExpandContextualTupleSpread(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case TupleType tuple:
            {
                var draft = new ContextualTupleDraft();
                var hasOptional = tuple.OptionalElements is not null && tuple.OptionalElements.Any(static optional => optional);
                for (var i = 0; i < tuple.ElementTypes.Count; i++)
                {
                    var isRest = i == tuple.ElementTypes.Count - 1 && tuple.ElementTypes[i] is ArrayType;
                    if (isRest)
                    {
                        draft.AppendRest(((ArrayType)tuple.ElementTypes[i]).ElementType);
                    }
                    else if (hasOptional && tuple.IsOptionalElement(i))
                    {
                        draft.AppendOptional(tuple.ElementTypes[i]);
                    }
                    else
                    {
                        draft.AppendRequired(tuple.ElementTypes[i]);
                    }
                }

                return [draft];
            }
            case ArrayType array:
            {
                var draft = new ContextualTupleDraft();
                draft.AppendRest(array.ElementType);
                return [draft];
            }
            case ObjectType { ArrayElementType: { } elementType }:
            {
                var draft = new ContextualTupleDraft();
                draft.AppendRest(elementType);
                return [draft];
            }
            case UnionType union when union.Types.Count > 0 &&
                union.Types.All(static member => IsContextualTupleSpreadArrayLike(member)):
            {
                var expanded = new List<ContextualTupleDraft>();
                foreach (var member in union.Types)
                {
                    expanded.AddRange(ExpandContextualTupleSpread(member));
                }

                return expanded;
            }
            default:
            {
                var elementType = TryGetIterableElementType(type, out var iterableElement)
                    ? iterableElement
                    : type;
                var draft = new ContextualTupleDraft();
                draft.AppendRest(elementType);
                return [draft];
            }
        }
    }

    private static bool IsContextualTupleSpreadArrayLike(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ArrayType or TupleType => true,
            ObjectType { ArrayElementType: not null } => true,
            UnionType union when union.Types.Count > 0 =>
                union.Types.All(static member => IsContextualTupleSpreadArrayLike(member)),
            IntersectionType intersection when intersection.Types.Count > 0 =>
                intersection.Types.Any(static member => IsContextualTupleSpreadArrayLike(member)),
            _ => false,
        };
    }

    private TsType? GetContextualTupleUnionElementType(
        TsType rawContext,
        int index,
        int length,
        int firstSpreadIndex,
        int lastSpreadIndex)
    {
        var parts = new List<TsType>();
        var active = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        Collect(rawContext);
        if (parts.Count == 0)
        {
            return null;
        }

        return parts.Count == 1 ? parts[0] : UnionType.CreateFromResolvedTypes(parts.ToArray());

        void Collect(TsType rawType)
        {
            var type = TypeRelations.Materialize(rawType);
            if (!active.Add(type))
            {
                return;
            }

            try
            {
                switch (type)
                {
                    case UnionType union:
                        foreach (var member in union.Types)
                        {
                            Collect(member);
                        }

                        return;
                    case IntersectionType intersection:
                        foreach (var member in intersection.Types)
                        {
                            Collect(member);
                        }

                        return;
                    case TupleType tuple:
                    {
                        if ((firstSpreadIndex < 0 || index < firstSpreadIndex) &&
                            index < tuple.ElementTypes.Count)
                        {
                            parts.Add(GetContextualTupleElementType(tuple, index));
                            return;
                        }

                        if (index > lastSpreadIndex && lastSpreadIndex >= 0 && length >= 0)
                        {
                            var offset = length - index;
                            var fixedEndLength = 0;
                            for (var i = tuple.ElementTypes.Count - 1; i >= 0 && tuple.ElementTypes[i] is not ArrayType; i--)
                            {
                                fixedEndLength++;
                            }

                            if (offset > 0 && offset <= fixedEndLength)
                            {
                                parts.Add(GetContextualTupleElementType(tuple, tuple.ElementTypes.Count - offset));
                                return;
                            }
                        }

                        if (tuple.ElementTypes.Count > 0 && tuple.ElementTypes[^1] is ArrayType rest)
                        {
                            parts.Add(rest.ElementType);
                            return;
                        }

                        foreach (var elementType in tuple.ElementTypes)
                        {
                            parts.Add(elementType);
                        }

                        return;
                    }
                    case ArrayType array:
                        parts.Add(array.ElementType);
                        return;
                    case ObjectType { ArrayElementType: { } elementType }:
                        parts.Add(elementType);
                        return;
                }
            }
            finally
            {
                active.Remove(type);
            }
        }
    }

    private static bool IsContextualTupleReadonly(TsType rawContext)
    {
        var sawReadonly = false;
        var allReadonly = true;
        Collect(rawContext);
        return sawReadonly && allReadonly;

        void Collect(TsType rawType)
        {
            var type = TypeRelations.Materialize(rawType);
            switch (type)
            {
                case UnionType union:
                    foreach (var member in union.Types)
                    {
                        Collect(member);
                    }

                    return;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        Collect(member);
                    }

                    return;
                case TupleType tuple:
                    sawReadonly = true;
                    allReadonly &= tuple.IsReadonly;
                    return;
                case ArrayType array:
                    sawReadonly = true;
                    allReadonly &= array.IsReadonly;
                    return;
            }
        }
    }

    private ContextCheckResult CheckReturnExpressionAgainstType(ExpressionSyntax expression, TsType returnType)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is ConditionalExpressionSyntax conditional)
        {
            CheckExpression(conditional.Condition);
            var afterCondition = _flow.Clone();
            _flow = NarrowStateForCondition(afterCondition, conditional.Condition, true);
            var whenTrue = CheckReturnExpressionAgainstType(conditional.WhenTrue, returnType);
            var trueExit = _flow.Clone();
            _flow = NarrowStateForCondition(afterCondition, conditional.Condition, false);
            var whenFalse = CheckReturnExpressionAgainstType(conditional.WhenFalse, returnType);
            var falseExit = _flow.Clone();
            _flow = MergeStates([trueExit, falseExit]) ?? new FlowState { IsUnreachable = true };
            var resultType = ContainsAnyType(whenTrue.Type) || ContainsAnyType(whenFalse.Type)
                ? PrimitiveType.Any
                : CreateCollapsedUnion([whenTrue.Type, whenFalse.Type]);
            return new ContextCheckResult(resultType, whenTrue.HadError || whenFalse.HadError);
        }

        var result = CheckExpressionWithContextPropagated(expression, returnType, reportContextualMismatches: true);
        if (!result.HadError && !TypeRelations.IsAssignableTo(result.Type, returnType))
        {
            if (!TryElaborateRelationFailure(expression, result.Type, returnType))
            {
                ReportRelationFailure(WidenType(result.Type), returnType, expression.Span, 2322);
            }

            return new ContextCheckResult(result.Type, true);
        }

        return result;
    }

    private static FunctionType AdoptContextualTypeParameters(
        FunctionType result,
        FunctionType contextual,
        int declaredTypeParameterCount)
    {
        if (declaredTypeParameterCount != 0 ||
            result.TypeParameters.Count != 0 ||
            contextual.TypeParameters.Count == 0)
        {
            return result;
        }

        return new FunctionType(
            result.Parameters,
            result.ReturnType,
            result.Name,
            typeParameterNames: contextual.TypeParameters.Select(static parameter => parameter.Name).ToArray(),
            typeParameters: contextual.TypeParameters,
            typePredicate: result.TypePredicate);
    }

    private static FunctionType WithoutLeadingThisParameter(FunctionType contextual)
    {
        if (contextual.Parameters.Count == 0 || contextual.Parameters[0].Name != "this")
        {
            return contextual;
        }

        return new FunctionType(
            contextual.Parameters.Skip(1).ToArray(),
            contextual.ReturnType,
            contextual.Name,
            typeParameters: contextual.TypeParameters,
            typePredicate: contextual.TypePredicate);
    }

    private bool CanContextualizeArrayLiteralForDerivedObject(ArrayLiteralExpressionSyntax literal, ObjectType context)
    {
        if (context.ArrayElementType is not { } elementType ||
            context.CallSignatures.Count > 0 ||
            context.ConstructSignatures.Count > 0)
        {
            return false;
        }

        var fixedPrefixCount = 0;
        var sawSpread = false;
        foreach (var element in literal.Elements)
        {
            if (element is SpreadElementSyntax)
            {
                sawSpread = true;
            }
            else if (!sawSpread)
            {
                fixedPrefixCount++;
            }
        }

        if (fixedPrefixCount == 0 && !sawSpread)
        {
            return false;
        }

        var isReadonly = context.Properties.FirstOrDefault(static property => property.Name == "length")?.IsReadonly == true;
        foreach (var property in context.Properties)
        {
            if (property.IsOptional || property.Name == "length")
            {
                continue;
            }

            if (int.TryParse(
                    property.Name,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var index))
            {
                if (index < fixedPrefixCount)
                {
                    continue;
                }

                return false;
            }

            if (!IsStandardArrayMember(isReadonly, elementType, property.Name))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsStandardArrayMember(bool isReadonly, TsType elementType, string propertyName)
    {
        var arrayName = isReadonly ? "ReadonlyArray" : "Array";
        if (TryGetArrayInterfaceProperty(arrayName, elementType, propertyName))
        {
            return true;
        }

        return isReadonly && TryGetArrayInterfaceProperty("Array", elementType, propertyName);
    }

    private bool TryGetArrayInterfaceProperty(string arrayName, TsType elementType, string propertyName)
    {
        TypeSymbol? symbol = null;
        if (_types.TryGetValue(arrayName, out var localArray))
        {
            symbol = localArray;
        }
        else if (_libraries is not null && _libraries.TryGetType(arrayName, out var libraryArray))
        {
            symbol = libraryArray;
        }

        if (symbol is not InterfaceSymbol arrayInterface)
        {
            return false;
        }

        var instantiated = arrayInterface.EffectiveTypeParameters.Count == 0
            ? arrayInterface.Type
            : arrayInterface.Instantiate([elementType]);
        return instantiated is ObjectType arrayObject &&
            arrayObject.Properties.Any(property => property.Name == propertyName);
    }

    private static FunctionType? FindContextualFunctionType(TsType rawContext)
    {
        var materializedContext = TypeRelations.Materialize(rawContext);
        if (materializedContext is TypeParameterType { Constraint: { } constraint })
        {
            materializedContext = TypeRelations.Materialize(constraint);
        }

        if (materializedContext is FunctionType function)
        {
            return function;
        }

        var signature = FindContextualSignature(materializedContext, isNew: false);
        return signature is { } found
            ? new FunctionType(found.Parameters, found.ReturnType, typeParameters: found.TypeParameters)
            : null;
    }

    private FunctionType? FindContextualFunctionType(
        TsType rawContext,
        IReadOnlyList<ParameterSyntax> parameters,
        int declaredTypeParameterCount)
    {
        FunctionType? Expand(FunctionType? signature) =>
            signature is null ? null : ExpandContextualRestParameters(signature, parameters);
        var materializedContext = TypeRelations.Materialize(rawContext);
        if (materializedContext is TypeParameterType { Constraint: { } constraint })
        {
            materializedContext = TypeRelations.Materialize(constraint);
        }

        if (materializedContext is not (UnionType or IntersectionType or ObjectType { CallSignatures.Count: > 1 }) ||
            declaredTypeParameterCount == 0 && parameters.All(static parameter => parameter.Type is not null))
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // getContextualCallSignature filters every call signature by isAritySmaller, including
            // the single-signature path, before contextual parameter types are assigned.
            var signature = Expand(FindContextualFunctionType(materializedContext));
            return signature is not null && !IsAritySmaller(signature, parameters)
                ? signature
                : null;
        }

        if (materializedContext is UnionType contextualUnion)
        {
            return Expand(FindArityFilteredUnionContextualSignature(contextualUnion, parameters));
        }

        var candidates = new List<(FunctionType Signature, ObjectType? Owner)>();
        CollectContextualCallSignatures(
            materializedContext,
            candidates,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            depth: 0);
        if (candidates.Count == 0)
        {
            return Expand(FindContextualFunctionType(materializedContext));
        }

        var applicable = candidates
            .Where(candidate => !IsAritySmaller(candidate.Signature, parameters))
            .ToArray();
        if (applicable.Length == 0)
        {
            return null;
        }

        if (declaredTypeParameterCount > 0)
        {
            var matchingTypeParameters = applicable
                .Where(candidate => candidate.Signature.TypeParameters.Count == declaredTypeParameterCount)
                .ToArray();
            if (matchingTypeParameters.Length == 1)
            {
                return Expand(WithContextualObjectParameters(matchingTypeParameters[0]));
            }

            if (matchingTypeParameters.Length > 1)
            {
                applicable = matchingTypeParameters;
            }
        }

        if (applicable.Length == 1)
        {
            return Expand(WithContextualObjectParameters(applicable[0]));
        }

        if (!NoImplicitAny)
        {
            return null;
        }

        FunctionType? combined = null;
        foreach (var candidate in applicable)
        {
            if (combined is null)
            {
                combined = candidate.Signature;
                continue;
            }

            if (!CompareTypeParametersIdentical(combined.TypeParameters, candidate.Signature.TypeParameters))
            {
                return null;
            }

            combined = CombineUnionOrIntersectionMemberSignatures(combined, candidate.Signature, isUnion: false);
        }

        return Expand(combined);
    }

    private FunctionType? FindArityFilteredUnionContextualSignature(
        UnionType union,
        IReadOnlyList<ParameterSyntax> parameters)
    {
        var collected = new List<FunctionType>();
        foreach (var member in union.Types)
        {
            var memberCandidates = new List<(FunctionType Signature, ObjectType? Owner)>();
            CollectContextualCallSignatures(
                member,
                memberCandidates,
                new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                depth: 0);
            var applicable = memberCandidates
                .Where(candidate => !IsAritySmaller(candidate.Signature, parameters))
                .ToArray();
            if (applicable.Length == 0)
            {
                continue;
            }

            FunctionType? memberSignature = null;
            if (applicable.Length == 1)
            {
                memberSignature = WithContextualObjectParameters(applicable[0]);
            }
            else if (NoImplicitAny)
            {
                foreach (var candidate in applicable)
                {
                    var signature = WithContextualObjectParameters(candidate);
                    if (memberSignature is null)
                    {
                        memberSignature = signature;
                        continue;
                    }

                    if (!CompareTypeParametersIdentical(
                            memberSignature.TypeParameters,
                            signature.TypeParameters))
                    {
                        memberSignature = null;
                        break;
                    }

                    memberSignature = CombineUnionOrIntersectionMemberSignatures(
                        memberSignature,
                        signature,
                        isUnion: false);
                }
            }

            if (memberSignature is null)
            {
                continue;
            }

            if (collected.Count > 0 &&
                (!ParametersEquivalent(collected[0].Parameters, memberSignature.Parameters) ||
                 !CompareTypeParametersIdentical(collected[0].TypeParameters, memberSignature.TypeParameters)))
            {
                return null;
            }

            collected.Add(memberSignature);
        }

        return collected.Count == 0 ? null : collected[0];
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go getContextuallyTypedParameterType and
    // internal/checker/relater.go tryGetTypeAtPosition / getRestTypeAtPosition.
    // Arrow and function expression parameter checking resolves each unannotated parameter by
    // positional lookup into the contextual signature. Expand a trailing rest parameter to the
    // positions consumed by the target so a parameter after the explicit prefix receives the
    // rest element type (for example any from ...args: any[]) instead of the rest array type.
    private static FunctionType ExpandContextualRestParameters(
        FunctionType signature,
        IReadOnlyList<ParameterSyntax> parameters)
    {
        if (signature.Parameters.Count == 0 || !signature.Parameters[^1].IsRest)
        {
            return signature;
        }

        var runtimeParameters = TypeResolver.GetRuntimeParameters(parameters);
        var nonRestCount = signature.Parameters.Count - 1;
        if (runtimeParameters.Count <= nonRestCount)
        {
            return signature;
        }

        var restParameter = signature.Parameters[^1];
        var restType = TypeRelations.Materialize(restParameter.Type);
        var targetCount = runtimeParameters.Count;
        if (restType is TupleType tupleWithoutTrailingRest &&
            FindTupleRestIndex(tupleWithoutTrailingRest) < 0 &&
            targetCount > GetSignatureParameterCount(signature))
        {
            // The contextual tuple does not cover this many positions; preserve the original
            // signature so the existing arity and implicit-any diagnostics are unchanged.
            return signature;
        }

        if (targetCount == signature.Parameters.Count && runtimeParameters[^1].IsRest)
        {
            // Same arity with a rest parameter in the target position is already resolved by
            // CheckArrow / ResolveFunctionSignature from the contextual rest parameter itself.
            return signature;
        }

        var expanded = new List<ParameterType>(targetCount + 1);
        for (var i = 0; i < nonRestCount; i++)
        {
            expanded.Add(signature.Parameters[i]);
        }

        for (var i = nonRestCount; i < targetCount; i++)
        {
            if (runtimeParameters[i].IsRest)
            {
                expanded.Add(new ParameterType(
                    restParameter.Name,
                    GetContextualRestTypeAtPosition(signature, i, restParameter),
                    isOptional: false,
                    isRest: true));
            }
            else
            {
                expanded.Add(new ParameterType(
                    restParameter.Name,
                    TryGetSignatureParameterTypeAtPosition(signature, i) ?? PrimitiveType.Any,
                    isOptional: false,
                    isRest: false));
            }
        }

        if (!runtimeParameters[^1].IsRest)
        {
            // Keep a trailing rest parameter so HasEffectiveRestParameter still treats this
            // contextual signature as variadic for arity checks.
            expanded.Add(restParameter);
        }

        return new FunctionType(
            expanded,
            signature.ReturnType,
            signature.Name,
            typeParameterNames: signature.TypeParameterNames,
            typeParameters: signature.TypeParameters,
            typePredicate: signature.TypePredicate,
            aliasDisplayName: signature.AliasDisplayName);
    }

    private static TsType GetContextualRestTypeAtPosition(
        FunctionType signature,
        int position,
        ParameterType restParameter)
    {
        var nonRestCount = signature.Parameters.Count - 1;
        var restOffset = position - nonRestCount;
        if (restOffset <= 0)
        {
            return restParameter.Type;
        }

        var restType = TypeRelations.Materialize(restParameter.Type);
        if (restType is not TupleType tuple)
        {
            return restParameter.Type;
        }

        var restIndex = FindTupleRestIndex(tuple);
        if (restIndex >= 0 && restOffset >= restIndex)
        {
            return tuple.ElementTypes[restIndex] is ArrayType variableRest
                ? new ArrayType(variableRest.ElementType, variableRest.IsReadonly)
                : new ArrayType(PrimitiveType.Any);
        }

        if (restOffset >= tuple.ElementTypes.Count)
        {
            return new TupleType([]);
        }

        var remaining = tuple.ElementTypes.Skip(restOffset).ToArray();
        if (remaining.Length == 1 &&
            tuple.IsRestElement(restOffset) &&
            remaining[0] is ArrayType restElement)
        {
            return restElement;
        }

        return new TupleType(
            remaining,
            tuple.IsReadonly,
            tuple.OptionalElements is null ? null : tuple.OptionalElements.Skip(restOffset).ToArray(),
            tuple.DeclaredElementTypes is null ? null : tuple.DeclaredElementTypes.Skip(restOffset).ToArray(),
            tuple.RestElements is null ? null : tuple.RestElements.Skip(restOffset).ToArray());
    }

    // Provenance: pinned typescript-go internal/checker/relater.go getRestTypeAtPosition and
    // internal/checker/checker.go getContextuallyTypedParameterType. A contextually typed rest
    // parameter receives the tuple of the contextual signature's remaining parameters (with
    // required/optional markers), or its effective rest array when the contextual signature is
    // already variadic.
    private static ParameterType CreateContextualRestParameter(
        FunctionType signature,
        int position,
        string name)
    {
        var parameterCount = GetSignatureParameterCount(signature);
        var minArgumentCount = GetSignatureMinArgumentCount(signature);
        if (HasEffectiveRestParameter(signature) && position >= parameterCount - 1)
        {
            if (position == parameterCount - 1)
            {
                return new ParameterType(name, signature.Parameters[^1].Type, isOptional: false, isRest: true);
            }

            var restElementType = TryGetSignatureParameterTypeAtPosition(signature, position) ?? PrimitiveType.Any;
            return new ParameterType(name, new ArrayType(restElementType), isOptional: false, isRest: true);
        }

        var length = parameterCount - position;
        if (length <= 0)
        {
            return new ParameterType(name, new TupleType([]), isOptional: false, isRest: true);
        }

        var elementTypes = new TsType[length];
        var optionalElements = new bool[length];
        var hasOptional = false;
        for (var i = 0; i < length; i++)
        {
            elementTypes[i] = TryGetSignatureParameterTypeAtPosition(signature, position + i) ?? PrimitiveType.Any;
            optionalElements[i] = position + i >= minArgumentCount;
            hasOptional |= optionalElements[i];
        }

        return new ParameterType(
            name,
            new TupleType(elementTypes, optionalElements: hasOptional ? optionalElements : null),
            isOptional: false,
            isRest: true);
    }

    // Provenance: ported from internal/checker/checker.go at the pinned typescript-go
    // commit 89d5d5b2849a0db0957065889ca58536fa6d2e4a. Object-literal methods historically
    // only consulted the single-signature FindContextualSignature path; overloaded callable
    // properties and callable intersections need getContextualCallSignature's arity filter and
    // getIntersectedSignatures's constraint-aware signature combination.
    private FunctionType? FindContextualMethodFunctionType(TsType rawContext, MethodDeclarationSyntax method)
    {
        var materializedContext = TypeRelations.Materialize(rawContext);
        if (materializedContext is TypeParameterType { Constraint: { } constraint })
        {
            materializedContext = TypeRelations.Materialize(constraint);
        }

        // Preserve existing single-signature and union contextual rules verbatim. Only overloaded
        // callable objects and intersections take the upstream overload-selection path.
        if (materializedContext is not (IntersectionType or ObjectType { CallSignatures.Count: > 1 }))
        {
            return FindContextualFunctionType(
                materializedContext,
                method.Parameters,
                method.TypeParameters.Count);
        }

        var candidates = new List<(FunctionType Signature, ObjectType? Owner)>();
        CollectContextualCallSignatures(
            materializedContext,
            candidates,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            depth: 0);
        if (candidates.Count == 0)
        {
            return FindContextualFunctionType(
                materializedContext,
                method.Parameters,
                method.TypeParameters.Count);
        }

        var applicable = candidates
            .Where(candidate => !IsAritySmaller(candidate.Signature, method))
            .ToArray();
        if (applicable.Length == 0)
        {
            return null;
        }

        if (applicable.Length == 1)
        {
            return WithContextualObjectParameters(applicable[0]);
        }

        // Provenance: pinned typescript-go internal/checker/checker.go getIntersectedSignatures:
        // combining an overload set is gated by noImplicitAny, independent of strict.
        if (!NoImplicitAny)
        {
            return null;
        }

        FunctionType? combined = null;
        foreach (var candidate in applicable)
        {
            if (combined is null)
            {
                combined = candidate.Signature;
                continue;
            }

            if (!CompareTypeParametersIdentical(combined.TypeParameters, candidate.Signature.TypeParameters))
            {
                return null;
            }

            combined = CombineUnionOrIntersectionMemberSignatures(combined, candidate.Signature, isUnion: false);
        }

        return combined;
    }

    private static void CollectContextualCallSignatures(
        TsType rawType,
        List<(FunctionType Signature, ObjectType? Owner)> signatures,
        HashSet<TsType> active,
        int depth)
    {
        if (depth > 16)
        {
            return;
        }

        var type = TypeRelations.Materialize(rawType);
        if (type is TypeParameterType { Constraint: { } constraint })
        {
            type = TypeRelations.Materialize(constraint);
        }

        switch (type)
        {
            case FunctionType function:
                signatures.Add((function, null));
                break;
            case ObjectType obj:
                foreach (var signature in obj.CallSignatures)
                {
                    signatures.Add((signature, obj));
                }

                break;
            case IntersectionType intersection:
                if (!active.Add(intersection))
                {
                    return;
                }

                try
                {
                    foreach (var member in intersection.Types)
                    {
                        CollectContextualCallSignatures(member, signatures, active, depth + 1);
                    }
                }
                finally
                {
                    active.Remove(intersection);
                }

                break;
        }
    }

    private static FunctionType WithContextualObjectParameters((FunctionType Signature, ObjectType? Owner) candidate)
    {
        if (candidate.Owner is not { } owner)
        {
            return candidate.Signature;
        }

        var parameters = GetContextualObjectParameters(owner, candidate.Signature.Parameters);
        if (ReferenceEquals(parameters, candidate.Signature.Parameters))
        {
            return candidate.Signature;
        }

        return new FunctionType(
            parameters,
            candidate.Signature.ReturnType,
            candidate.Signature.Name,
            typeParameterNames: candidate.Signature.TypeParameterNames,
            typeParameters: candidate.Signature.TypeParameters,
            typePredicate: candidate.Signature.TypePredicate,
            aliasDisplayName: candidate.Signature.AliasDisplayName);
    }

    private static bool IsAritySmaller(FunctionType signature, MethodDeclarationSyntax method)
        => IsAritySmaller(signature, method.Parameters);

    private static bool IsAritySmaller(FunctionType signature, IReadOnlyList<ParameterSyntax> parameters)
    {
        var targetParameterCount = 0;
        while (targetParameterCount < parameters.Count)
        {
            var parameter = parameters[targetParameterCount];
            if (parameter.Initializer is not null || parameter.IsOptional || parameter.IsRest)
            {
                break;
            }

            targetParameterCount++;
        }

        if (parameters.Count > 0 &&
            parameters[0].Name is IdentifierNameSyntax { Value: "this" })
        {
            targetParameterCount--;
        }

        return !HasEffectiveRestParameter(signature) &&
            GetSignatureParameterCount(signature) < targetParameterCount;
    }

    private static bool HasEffectiveRestParameter(FunctionType signature)
    {
        if (signature.Parameters.Count == 0 || !signature.Parameters[^1].IsRest)
        {
            return false;
        }

        return TypeRelations.Materialize(signature.Parameters[^1].Type) is not TupleType tuple ||
            FindTupleRestIndex(tuple) >= 0;
    }

    private static int FindTupleRestIndex(TupleType tuple)
    {
        for (var i = 0; i < tuple.ElementTypes.Count; i++)
        {
            if (tuple.ElementTypes[i] is ArrayType)
            {
                return i;
            }
        }

        return -1;
    }

    private static int GetSignatureParameterCount(FunctionType signature)
    {
        var count = signature.Parameters.Count;
        if (count > 0 &&
            signature.Parameters[^1] is { IsRest: true } rest &&
            TypeRelations.Materialize(rest.Type) is TupleType tuple)
        {
            var restIndex = FindTupleRestIndex(tuple);
            return restIndex >= 0
                ? count + restIndex
                : count + tuple.ElementTypes.Count - 1;
        }

        return count;
    }

    private static int GetSignatureMinArgumentCount(FunctionType signature)
    {
        if (signature.Parameters.Count == 0)
        {
            return 0;
        }

        var hasRest = signature.Parameters[^1].IsRest;
        var nonRestCount = signature.Parameters.Count - (hasRest ? 1 : 0);
        var minimum = 0;
        for (var i = 0; i < nonRestCount; i++)
        {
            if (!signature.Parameters[i].IsOptional)
            {
                minimum++;
            }
        }

        if (hasRest && TypeRelations.Materialize(signature.Parameters[^1].Type) is TupleType tuple)
        {
            var restIndex = FindTupleRestIndex(tuple);
            var requiredLimit = restIndex >= 0 ? restIndex : tuple.ElementTypes.Count;
            for (var i = 0; i < requiredLimit; i++)
            {
                if (tuple.IsOptionalElement(i))
                {
                    break;
                }

                minimum++;
            }
        }

        return minimum;
    }

    private static TsType? TryGetSignatureParameterTypeAtPosition(FunctionType signature, int position)
    {
        var parameters = signature.Parameters;
        if (position < 0 || parameters.Count == 0)
        {
            return null;
        }

        var hasRest = parameters[^1].IsRest;
        var nonRestCount = parameters.Count - (hasRest ? 1 : 0);
        if (position < nonRestCount)
        {
            return parameters[position].Type;
        }

        if (!hasRest)
        {
            return null;
        }

        var restType = TypeRelations.Materialize(parameters[^1].Type);
        var restPosition = position - nonRestCount;
        if (restType is TupleType tuple)
        {
            if (restPosition < tuple.ElementTypes.Count)
            {
                var element = tuple.ElementTypes[restPosition];
                return element is ArrayType restElement
                    ? restElement.ElementType
                    : element;
            }

            var restIndex = FindTupleRestIndex(tuple);
            return restIndex >= 0 && tuple.ElementTypes[restIndex] is ArrayType variableRest
                ? variableRest.ElementType
                : null;
        }

        return restType is ArrayType array ? array.ElementType : null;
    }

    private static string GetSignatureParameterNameAtPosition(FunctionType signature, int position)
    {
        var parameters = signature.Parameters;
        if (position < 0 || parameters.Count == 0)
        {
            return string.Empty;
        }

        var hasRest = parameters[^1].IsRest;
        var nonRestCount = parameters.Count - (hasRest ? 1 : 0);
        if (position < nonRestCount)
        {
            return parameters[position].Name;
        }

        return hasRest ? parameters[^1].Name : string.Empty;
    }

    private static bool CompareTypeParametersIdentical(
        IReadOnlyList<TypeParameterType> sourceParameters,
        IReadOnlyList<TypeParameterType> targetParameters)
    {
        if (sourceParameters.Count != targetParameters.Count)
        {
            return false;
        }

        if (sourceParameters.Count == 0)
        {
            return true;
        }

        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < targetParameters.Count; i++)
        {
            mapping[targetParameters[i].Identity] = sourceParameters[i];
        }

        for (var i = 0; i < sourceParameters.Count; i++)
        {
            var source = sourceParameters[i];
            var target = targetParameters[i];
            if (ReferenceEquals(source, target))
            {
                continue;
            }

            var sourceConstraint = TypeRelations.Materialize(source.ActualConstraint ?? PrimitiveType.Unknown);
            var targetConstraint = TypeRelations.Materialize(TypeRelations.Substitute(
                target.ActualConstraint ?? PrimitiveType.Unknown,
                mapping));
            if (!TypeRelations.AreIdentical(sourceConstraint, targetConstraint))
            {
                return false;
            }
        }

        return true;
    }

    private static FunctionType CombineUnionOrIntersectionMemberSignatures(
        FunctionType left,
        FunctionType right,
        bool isUnion)
    {
        var typeParameters = left.TypeParameters.Count > 0
            ? left.TypeParameters
            : right.TypeParameters;
        Dictionary<object, TsType>? rightMapping = null;
        if (left.TypeParameters.Count > 0 && right.TypeParameters.Count > 0)
        {
            rightMapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
            var sharedCount = Math.Min(left.TypeParameters.Count, right.TypeParameters.Count);
            for (var i = 0; i < sharedCount; i++)
            {
                rightMapping[right.TypeParameters[i].Identity] = left.TypeParameters[i];
            }
        }

        var parameters = CombineUnionOrIntersectionParameters(left, right, rightMapping, isUnion);
        var leftReturnType = TypeRelations.Materialize(left.ReturnType);
        var rightReturnType = MapContextualType(right.ReturnType, rightMapping);
        var returnType = isUnion
            ? CreateContextualUnionType([leftReturnType, rightReturnType])
            : CreateContextualIntersectionType([leftReturnType, rightReturnType]);

        TypePredicateInfo? typePredicate = null;
        if (left.TypePredicate is { } leftPredicate &&
            right.TypePredicate is { } rightPredicate &&
            leftPredicate.ParameterName == rightPredicate.ParameterName)
        {
            var leftAssertedType = TypeRelations.Materialize(leftPredicate.AssertedType);
            var rightAssertedType = MapContextualType(rightPredicate.AssertedType, rightMapping);
            var assertedType = isUnion
                ? CreateContextualUnionType([leftAssertedType, rightAssertedType])
                : CreateContextualIntersectionType([leftAssertedType, rightAssertedType]);
            typePredicate = leftPredicate with { AssertedType = assertedType };
        }

        return new FunctionType(
            parameters,
            returnType,
            typeParameters: typeParameters,
            typePredicate: typePredicate);
    }

    private static IReadOnlyList<ParameterType> CombineUnionOrIntersectionParameters(
        FunctionType left,
        FunctionType right,
        IReadOnlyDictionary<object, TsType>? rightMapping,
        bool isUnion)
    {
        var leftCount = GetSignatureParameterCount(left);
        var rightCount = GetSignatureParameterCount(right);
        int longestCount;
        FunctionType longest;
        FunctionType shorter;
        if (leftCount >= rightCount)
        {
            longestCount = leftCount;
            longest = left;
            shorter = right;
        }
        else
        {
            longestCount = rightCount;
            longest = right;
            shorter = left;
        }

        var eitherHasEffectiveRest = HasEffectiveRestParameter(left) || HasEffectiveRestParameter(right);
        var needsExtraRestElement = eitherHasEffectiveRest && !HasEffectiveRestParameter(longest);
        var parameters = new List<ParameterType>(longestCount + (needsExtraRestElement ? 1 : 0));
        var longestMinimum = GetSignatureMinArgumentCount(longest);
        var shorterMinimum = GetSignatureMinArgumentCount(shorter);
        for (var i = 0; i < longestCount; i++)
        {
            var longestParameterType = TryGetSignatureParameterTypeAtPosition(longest, i) ?? PrimitiveType.Any;
            if (ReferenceEquals(longest, right))
            {
                longestParameterType = MapContextualType(longestParameterType, rightMapping);
            }

            var shorterParameterType = TryGetSignatureParameterTypeAtPosition(shorter, i) ?? PrimitiveType.Unknown;
            if (ReferenceEquals(shorter, right))
            {
                shorterParameterType = MapContextualType(shorterParameterType, rightMapping);
            }

            // Parameters are contravariant: intersections of callable signatures union their
            // parameter types, while unions of signatures intersect them.
            var combinedParameterType = isUnion
                ? CreateContextualIntersectionType([longestParameterType, shorterParameterType])
                : CreateContextualUnionType([longestParameterType, shorterParameterType]);
            var isRestParameter = eitherHasEffectiveRest &&
                !needsExtraRestElement &&
                i == longestCount - 1;
            var isOptional = i >= longestMinimum && i >= shorterMinimum;
            var leftName = i < leftCount ? GetSignatureParameterNameAtPosition(left, i) : string.Empty;
            var rightName = i < rightCount ? GetSignatureParameterNameAtPosition(right, i) : string.Empty;
            var parameterName = leftName == rightName
                ? leftName
                : leftName.Length == 0
                    ? rightName
                    : rightName.Length == 0
                        ? leftName
                        : string.Empty;
            if (parameterName.Length == 0)
            {
                parameterName = $"arg{i}";
            }

            parameters.Add(isRestParameter
                ? new ParameterType(parameterName, new ArrayType(combinedParameterType), isOptional: false, isRest: true)
                : new ParameterType(parameterName, combinedParameterType, isOptional, isRest: false));
        }

        if (needsExtraRestElement)
        {
            var restElementType = TryGetSignatureParameterTypeAtPosition(shorter, longestCount) ?? PrimitiveType.Any;
            if (ReferenceEquals(shorter, right))
            {
                restElementType = MapContextualType(restElementType, rightMapping);
            }

            parameters.Add(new ParameterType("args", new ArrayType(restElementType), isOptional: false, isRest: true));
        }

        return parameters;
    }

    private static TsType MapContextualType(TsType rawType, IReadOnlyDictionary<object, TsType>? mapping)
    {
        var type = mapping is null ? rawType : TypeRelations.Substitute(rawType, mapping);
        return TypeRelations.Materialize(type);
    }

    private static TsType CreateContextualUnionType(IEnumerable<TsType> rawTypes)
    {
        var types = rawTypes.Select(TypeRelations.Materialize).ToArray();
        if (types.Any(static type => type.IsAny))
        {
            return PrimitiveType.Any;
        }

        if (types.Any(static type => type is PrimitiveType { DisplayName: "unknown" }))
        {
            return PrimitiveType.Unknown;
        }

        var nonNever = types.Where(static type => !type.IsNever).ToArray();
        if (nonNever.Length == 0)
        {
            return PrimitiveType.Never;
        }

        var hasString = nonNever.Any(static type => type is PrimitiveType { DisplayName: "string" });
        var hasNumber = nonNever.Any(static type => type is PrimitiveType { DisplayName: "number" });
        var hasBigInt = nonNever.Any(static type => type is PrimitiveType { DisplayName: "bigint" });
        var hasVoid = nonNever.Any(static type => type is PrimitiveType { DisplayName: "void" });
        nonNever = nonNever
            .Where(type => !(type is LiteralType { BaseType.DisplayName: "string" } && hasString ||
                type is LiteralType { BaseType.DisplayName: "number" } && hasNumber ||
                type is LiteralType { BaseType.DisplayName: "bigint" } && hasBigInt ||
                type is PrimitiveType { DisplayName: "undefined" } && hasVoid))
            .ToArray();
        if (nonNever.Length == 0)
        {
            return PrimitiveType.Never;
        }

        var union = new UnionType(nonNever);
        return union.Types.Count switch
        {
            0 => PrimitiveType.Never,
            1 => union.Types[0],
            _ => union,
        };
    }

    private static TsType CreateContextualIntersectionType(IEnumerable<TsType> rawTypes)
    {
        var flattened = new List<TsType>();
        foreach (var rawType in rawTypes)
        {
            var type = TypeRelations.Materialize(rawType);
            if (type is ErrorType)
            {
                return ErrorType.Instance;
            }

            if (type.IsAny)
            {
                return PrimitiveType.Any;
            }

            if (type.IsNever)
            {
                return PrimitiveType.Never;
            }

            if (type is PrimitiveType { DisplayName: "unknown" })
            {
                continue;
            }

            if (type is IntersectionType nestedIntersection)
            {
                foreach (var member in nestedIntersection.Types)
                {
                    var materialized = TypeRelations.Materialize(member);
                    if (materialized is ErrorType)
                    {
                        return ErrorType.Instance;
                    }

                    if (materialized.IsAny)
                    {
                        return PrimitiveType.Any;
                    }

                    if (materialized.IsNever)
                    {
                        return PrimitiveType.Never;
                    }

                    if (materialized is not PrimitiveType { DisplayName: "unknown" })
                    {
                        flattened.Add(materialized);
                    }
                }
            }
            else
            {
                flattened.Add(type);
            }
        }

        if (flattened.Count == 0)
        {
            return PrimitiveType.Unknown;
        }

        var intersection = new IntersectionType(flattened);
        var types = intersection.Types;
        if (types.Count <= 1)
        {
            return types.Count == 0 ? PrimitiveType.Unknown : types[0];
        }

        var hasStringLiteral = types.Any(static type => type is LiteralType { BaseType.DisplayName: "string" });
        var hasNumberLiteral = types.Any(static type => type is LiteralType { BaseType.DisplayName: "number" });
        var hasBigIntLiteral = types.Any(static type => type is LiteralType { BaseType.DisplayName: "bigint" });
        var hasUndefined = types.Any(static type => type is PrimitiveType { DisplayName: "undefined" });
        static bool IsRedundantSupertype(
            TsType type,
            bool stringLiteral,
            bool numberLiteral,
            bool bigIntLiteral,
            bool undefined) =>
            type is PrimitiveType { DisplayName: "string" } && stringLiteral ||
            type is PrimitiveType { DisplayName: "number" } && numberLiteral ||
            type is PrimitiveType { DisplayName: "bigint" } && bigIntLiteral ||
            type is PrimitiveType { DisplayName: "void" } && undefined;

        var reduced = types
            .Where(type => !IsRedundantSupertype(type, hasStringLiteral, hasNumberLiteral, hasBigIntLiteral, hasUndefined))
            .ToArray();
        return reduced.Length switch
        {
            0 => PrimitiveType.Unknown,
            1 => reduced[0],
            _ => new IntersectionType(reduced),
        };
    }

    private FlowState NarrowStateForCondition(FlowState state, ExpressionSyntax condition, bool whenTrue)
    {
        var narrowed = NarrowState(state, condition, whenTrue);
        if (ConditionContainsTypeofCondition(condition))
        {
            var epoch = _flowMutationEpoch;
            var lastNarrowEpoch = _lastNarrowStateEpoch;
            var corrected = state.Clone();
            if (ApplyIntrinsicFunctionNarrowing(corrected, condition, whenTrue))
            {
                CopyFlowStateMaps(corrected, narrowed);
            }

            _flowMutationEpoch = epoch;
            _lastNarrowStateEpoch = lastNarrowEpoch;
        }

        NarrowRootWhenFinalDiscriminantBranchIsImpossible(narrowed, condition, whenTrue);
        NarrowUnknownTypeofCondition(narrowed, condition, whenTrue);
        NarrowTupleLengthCondition(narrowed, condition, whenTrue);
        if (!narrowed.IsUnreachable)
        {
            ReportBenignSuppressedConditionReads(state, condition);
        }

        return narrowed;
    }

    private bool ConditionContainsTypeofCondition(ExpressionSyntax condition)
    {
        var pending = new Stack<ExpressionSyntax>();
        pending.Push(condition);
        var visitedAliases = new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            while (current is ParenthesizedExpressionSyntax parenthesized)
            {
                current = parenthesized.Expression;
            }

            if (current is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated)
            {
                pending.Push(negated.Operand);
                continue;
            }

            if (current is IdentifierExpressionSyntax identifier &&
                TryLookupValueIncludingGlobals(identifier.Value, out var aliasSymbol) &&
                _narrowingConditionAliases.TryGetValue(aliasSymbol, out var aliasedCondition) &&
                visitedAliases.Add(aliasSymbol))
            {
                pending.Push(aliasedCondition);
                continue;
            }

            if (current is not BinaryExpressionSyntax binary)
            {
                continue;
            }

            if (binary.OperatorToken is SyntaxKind.AmpersandAmpersandToken or SyntaxKind.BarBarToken)
            {
                pending.Push(binary.Right);
                pending.Push(binary.Left);
                continue;
            }

            if (ContainsTypeofExpression(binary.Left) || ContainsTypeofExpression(binary.Right))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsTypeofExpression(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.TypeOfKeyword };
    }

    private bool ApplyIntrinsicFunctionNarrowing(
        FlowState state,
        ExpressionSyntax condition,
        bool whenTrue)
    {
        while (condition is ParenthesizedExpressionSyntax parenthesized)
        {
            condition = parenthesized.Expression;
        }

        if (condition is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated)
        {
            return ApplyIntrinsicFunctionNarrowing(state, negated.Operand, !whenTrue);
        }

        if (condition is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var aliasSymbol) &&
            _narrowingConditionAliases.TryGetValue(aliasSymbol, out var aliasedCondition))
        {
            if (!_activeNarrowingConditionAliases.Add(aliasSymbol))
            {
                return false;
            }

            try
            {
                return ApplyIntrinsicFunctionNarrowing(state, aliasedCondition, whenTrue);
            }
            finally
            {
                _activeNarrowingConditionAliases.Remove(aliasSymbol);
            }
        }

        if (condition is not BinaryExpressionSyntax binary)
        {
            ApplyNarrowing(state, condition, whenTrue);
            return false;
        }

        if (binary.OperatorToken == SyntaxKind.AmpersandAmpersandToken)
        {
            MarkExecutedAssignments(state, binary, whenTrue);
            if (whenTrue)
            {
                var applied = false;
                foreach (var logicalOperand in CollectLogicalOperands(binary, SyntaxKind.AmpersandAmpersandToken))
                {
                    applied |= ApplyIntrinsicFunctionNarrowing(state, logicalOperand, true);
                }

                return applied;
            }

            var operands = CollectLogicalOperands(binary, SyntaxKind.AmpersandAmpersandToken);
            var prefix = state.Clone();
            var alternatives = new List<FlowState>(operands.Count);
            var anyApplied = false;
            for (var i = 0; i < operands.Count; i++)
            {
                var alternative = prefix.Clone();
                anyApplied |= ApplyIntrinsicFunctionNarrowing(alternative, operands[i], false);
                alternatives.Add(alternative);
                if (i + 1 < operands.Count)
                {
                    anyApplied |= ApplyIntrinsicFunctionNarrowing(prefix, operands[i], true);
                }
            }

            MergeLogicalAlternatives(state, alternatives);
            return anyApplied;
        }

        if (binary.OperatorToken == SyntaxKind.BarBarToken)
        {
            MarkExecutedAssignments(state, binary, whenTrue);
            if (!whenTrue)
            {
                var applied = false;
                foreach (var logicalOperand in CollectLogicalOperands(binary, SyntaxKind.BarBarToken))
                {
                    applied |= ApplyIntrinsicFunctionNarrowing(state, logicalOperand, false);
                }

                return applied;
            }

            var operands = CollectLogicalOperands(binary, SyntaxKind.BarBarToken);
            var prefix = state.Clone();
            var alternatives = new List<FlowState>(operands.Count);
            var anyApplied = false;
            for (var i = 0; i < operands.Count; i++)
            {
                if (IsFalseLiteral(operands[i]))
                {
                    continue;
                }

                var alternative = prefix.Clone();
                anyApplied |= ApplyIntrinsicFunctionNarrowing(alternative, operands[i], true);
                alternatives.Add(alternative);
                if (i + 1 < operands.Count)
                {
                    anyApplied |= ApplyIntrinsicFunctionNarrowing(prefix, operands[i], false);
                }
            }

            MergeLogicalAlternatives(state, alternatives);
            return anyApplied;
        }

        var isEquality = binary.OperatorToken is SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.EqualsEqualsToken;
        var isInequality = binary.OperatorToken is SyntaxKind.ExclamationEqualsEqualsToken or SyntaxKind.ExclamationEqualsToken;
        if ((!isEquality && !isInequality) ||
            !TryGetIntrinsicFunctionTypeofOperand(state, binary, out var operand, out var kind) ||
            !TryGetStructuralFlowPath(operand, out var path) || path.Root is null)
        {
            ApplyNarrowing(state, condition, whenTrue);
            return false;
        }

        MarkExecutedAssignments(state, binary, whenTrue);
        ApplyNarrowingToPath(
            state,
            operand,
            (type, keep) => NarrowTypeForTypeofWithIntrinsicFunction(type, kind, keep),
            whenTrue == isEquality);
        return true;
    }

    private bool TryGetIntrinsicFunctionTypeofOperand(
        FlowState state,
        BinaryExpressionSyntax binary,
        out ExpressionSyntax operand,
        out string kind)
    {
        operand = null!;
        kind = string.Empty;
        if (!(TryUnwrapTypeof(binary.Left, out operand) && TryGetTypeofLiteral(binary.Right, out kind)) &&
            !(TryUnwrapTypeof(binary.Right, out operand) && TryGetTypeofLiteral(binary.Left, out kind)))
        {
            return false;
        }

        if (!TryGetStructuralFlowPath(operand, out var path) || path.Root is null)
        {
            return false;
        }

        var rootType = GetFlowType(state, path.Root);
        var currentType = path.Property is null
            ? rootType
            : GetPropertyPathTypeForNarrowing(rootType, path.Property, out _);
        return ContainsIntrinsicFunctionType(currentType);
    }

    private void MergeLogicalAlternativeStatesWithoutEpoch(
        FlowState target,
        FlowState first,
        FlowState second)
    {
        target.IsUnreachable = first.IsUnreachable;
        target.JumpKind = first.JumpKind;
        target.Owner = this;
        target.Assigned.Clear();
        foreach (var pair in first.Assigned)
        {
            target.Assigned[pair.Key] = pair.Value;
        }

        target.Narrowed.Clear();
        foreach (var pair in first.Narrowed)
        {
            target.Narrowed[pair.Key] = pair.Value;
        }

        target.Paths.Clear();
        foreach (var pair in first.Paths)
        {
            target.Paths[pair.Key] = pair.Value;
        }

        target.Conditions.Clear();
        target.Conditions.AddRange(first.Conditions);
        MergeFlowStateMaps(target, second);
    }

    private void CopyFlowStateMaps(FlowState source, FlowState destination)
    {
        destination.Assigned.Clear();
        foreach (var pair in source.Assigned)
        {
            destination.Assigned[pair.Key] = pair.Value;
        }

        destination.Narrowed.Clear();
        foreach (var pair in source.Narrowed)
        {
            destination.Narrowed[pair.Key] = pair.Value;
        }

        destination.Paths.Clear();
        foreach (var pair in source.Paths)
        {
            destination.Paths[pair.Key] = pair.Value;
        }
    }

    private bool IsIntrinsicFunctionType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is not ObjectType functionObject ||
            (functionObject.Name != "Function" && functionObject.AliasDisplayName != "Function"))
        {
            return false;
        }

        if (_libraries is null || !_libraries.TryGetType("Function", out var librarySymbol))
        {
            return false;
        }

        if (ReferenceEquals(type, TypeRelations.Materialize(librarySymbol.Type)))
        {
            return true;
        }

        return ReferenceEquals(functionObject.GenericSymbol, librarySymbol);
    }

    private bool ContainsIntrinsicFunctionType(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        if (IsIntrinsicFunctionType(type))
        {
            return true;
        }

        return type switch
        {
            UnionType union => union.Types.Any(member => ContainsIntrinsicFunctionType(member, depth + 1)),
            TypeParameterType { Constraint: { } constraint } =>
                ContainsIntrinsicFunctionType(constraint, depth + 1),
            _ => false,
        };
    }

    private TsType NarrowTypeForTypeofWithIntrinsicFunction(TsType rawType, string kind, bool keep)
    {
        var type = TypeRelations.Materialize(rawType);
        if (IsIntrinsicFunctionType(type))
        {
            var matches = string.Equals(kind, "function", StringComparison.Ordinal);
            if (keep)
            {
                return matches ? type : PrimitiveType.Never;
            }

            return matches ? PrimitiveType.Never : type;
        }

        if (type is UnionType union)
        {
            var kept = new List<TsType>(union.Types.Count);
            foreach (var member in union.Types)
            {
                var narrowedMember = NarrowTypeForTypeofWithIntrinsicFunction(member, kind, keep);
                if (!narrowedMember.IsNever)
                {
                    kept.Add(narrowedMember);
                }
            }

            return kept.Count switch
            {
                0 => PrimitiveType.Never,
                1 => kept[0],
                _ => new UnionType(kept),
            };
        }

        if (type is TypeParameterType parameter && parameter.Constraint is not null)
        {
            var narrowedConstraint = NarrowTypeForTypeofWithIntrinsicFunction(parameter.Constraint, kind, keep);
            return narrowedConstraint.IsNever
                ? narrowedConstraint
                : parameter.Narrow(narrowedConstraint);
        }

        return NarrowTypeForTypeof(type, kind, keep);
    }

    private void NarrowRootWhenFinalDiscriminantBranchIsImpossible(
        FlowState state,
        ExpressionSyntax condition,
        bool whenTrue)
    {
        condition = UnwrapParentheses(condition);
        if (condition is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated)
        {
            NarrowRootWhenFinalDiscriminantBranchIsImpossible(state, negated.Operand, !whenTrue);
            return;
        }

        if (whenTrue || condition is not BinaryExpressionSyntax binary)
        {
            return;
        }

        var isEquality = binary.OperatorToken is SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.EqualsEqualsToken;
        if (!isEquality)
        {
            return;
        }

        FlowPath path;
        if ((!(TryEvalComparisonValue(binary.Left, out _) && TryGetStructuralFlowPath(binary.Right, out path)) &&
             !(TryEvalComparisonValue(binary.Right, out _) && TryGetStructuralFlowPath(binary.Left, out path))) ||
            path.Root is null ||
            path.Property is null)
        {
            return;
        }

        if (state.Paths.TryGetValue(path, out var narrowedPath) &&
            TypeRelations.Materialize(narrowedPath).IsNever)
        {
            SetFlowType(state, path.Root, PrimitiveType.Never);
        }
    }

    private static bool IsUnknownFlowType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type is PrimitiveType { DisplayName: "unknown" } ||
            type is UnionType { Types.Count: 1 } union && IsUnknownFlowType(union.Types[0]);
    }

    private void NarrowUnknownTypeofCondition(FlowState state, ExpressionSyntax condition, bool whenTrue)
    {
        if (!ConditionContainsTypeofCondition(condition))
        {
            return;
        }

        while (condition is ParenthesizedExpressionSyntax parenthesized)
        {
            condition = parenthesized.Expression;
        }

        if (condition is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated)
        {
            NarrowUnknownTypeofCondition(state, negated.Operand, !whenTrue);
            return;
        }

        if (condition is BinaryExpressionSyntax binary)
        {
            if (binary.OperatorToken == SyntaxKind.AmpersandAmpersandToken)
            {
                if (whenTrue)
                {
                    NarrowUnknownTypeofCondition(state, binary.Left, true);
                    NarrowUnknownTypeofCondition(state, binary.Right, true);
                }

                return;
            }

            if (binary.OperatorToken == SyntaxKind.BarBarToken)
            {
                if (!whenTrue)
                {
                    NarrowUnknownTypeofCondition(state, binary.Left, false);
                    NarrowUnknownTypeofCondition(state, binary.Right, false);
                }

                return;
            }

            var isEquality = binary.OperatorToken is SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.EqualsEqualsToken;
            var isInequality = binary.OperatorToken is SyntaxKind.ExclamationEqualsEqualsToken or SyntaxKind.ExclamationEqualsToken;
            if ((!isEquality && !isInequality) || whenTrue != isEquality)
            {
                return;
            }

            ExpressionSyntax operand;
            string kind;
            if (TryUnwrapTypeof(binary.Left, out operand) && TryGetTypeofLiteral(binary.Right, out kind) ||
                TryUnwrapTypeof(binary.Right, out operand) && TryGetTypeofLiteral(binary.Left, out kind))
            {
                if (TryGetStructuralFlowPath(operand, out var path) && path.Root is not null)
                {
                    var narrowedPrimitive = kind switch
                    {
                        "string" => PrimitiveType.String,
                        "number" => PrimitiveType.Number,
                        "boolean" => PrimitiveType.Boolean,
                        "bigint" => PrimitiveType.BigInt,
                        "symbol" => PrimitiveType.Symbol,
                        "undefined" => PrimitiveType.Undefined,
                        "function" => NarrowTypeForTypeof(PrimitiveType.Unknown, "function", true),
                        "object" => PrimitiveType.Object,
                        _ => null,
                    };
                    if (narrowedPrimitive is not null)
                    {
                        if (path.Property is null)
                        {
                            if (IsUnknownFlowType(GetFlowType(state, path.Root)))
                            {
                                state.Narrowed[path.Root] = narrowedPrimitive;
                            }
                        }
                        else
                        {
                            var rootType = state.Narrowed.TryGetValue(path.Root, out var narrowedRoot)
                                ? narrowedRoot
                                : path.Root.Type;
                            var currentType = state.Paths.TryGetValue(path, out var narrowedPath)
                                ? narrowedPath
                                : GetPropertyPathTypeForNarrowing(rootType, path.Property, out _);
                            if (IsUnknownFlowType(currentType))
                            {
                                state.Paths[path] = narrowedPrimitive;
                            }
                        }
                    }
                }
            }
        }
    }

    private bool ConditionContainsTupleLengthComparison(ExpressionSyntax condition)
    {
        var pending = new Stack<ExpressionSyntax>();
        pending.Push(condition);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            while (current is ParenthesizedExpressionSyntax parenthesized)
            {
                current = parenthesized.Expression;
            }

            if (current is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated)
            {
                pending.Push(negated.Operand);
                continue;
            }

            if (current is not BinaryExpressionSyntax binary)
            {
                continue;
            }

            if (binary.OperatorToken is SyntaxKind.AmpersandAmpersandToken or SyntaxKind.BarBarToken)
            {
                pending.Push(binary.Right);
                pending.Push(binary.Left);
                continue;
            }

            var isComparison = binary.OperatorToken is SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.EqualsEqualsToken or
                SyntaxKind.ExclamationEqualsEqualsToken or SyntaxKind.ExclamationEqualsToken;
            if (isComparison &&
                (TryGetTupleLengthReceiver(binary.Left, out _) || TryGetTupleLengthReceiver(binary.Right, out _)))
            {
                return true;
            }
        }

        return false;
    }

    private void NarrowTupleLengthCondition(FlowState state, ExpressionSyntax condition, bool whenTrue)
    {
        if (!ConditionContainsTupleLengthComparison(condition))
        {
            return;
        }

        while (condition is ParenthesizedExpressionSyntax parenthesized)
        {
            condition = parenthesized.Expression;
        }

        if (condition is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated)
        {
            NarrowTupleLengthCondition(state, negated.Operand, !whenTrue);
            return;
        }

        if (condition is not BinaryExpressionSyntax binary)
        {
            return;
        }

        if (binary.OperatorToken == SyntaxKind.AmpersandAmpersandToken)
        {
            if (whenTrue)
            {
                NarrowTupleLengthCondition(state, binary.Left, true);
                NarrowTupleLengthCondition(state, binary.Right, true);
            }

            return;
        }

        if (binary.OperatorToken == SyntaxKind.BarBarToken)
        {
            if (!whenTrue)
            {
                NarrowTupleLengthCondition(state, binary.Left, false);
                NarrowTupleLengthCondition(state, binary.Right, false);
            }

            return;
        }

        var isEquality = binary.OperatorToken is SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.EqualsEqualsToken;
        var isInequality = binary.OperatorToken is SyntaxKind.ExclamationEqualsEqualsToken or SyntaxKind.ExclamationEqualsToken;
        if (!isEquality && !isInequality)
        {
            return;
        }

        ExpressionSyntax receiver;
        TsType literal;
        if (TryGetTupleLengthReceiver(binary.Left, out receiver) && TryEvalComparisonValue(binary.Right, out literal) ||
            TryGetTupleLengthReceiver(binary.Right, out receiver) && TryEvalComparisonValue(binary.Left, out literal))
        {
            if (!TryGetLiteralLength(literal, out var targetLength) ||
                !TryGetFlowExpressionType(state, receiver, out var receiverType) ||
                !TryGetTupleLengthRange(receiverType, out var minLength, out var maxLength) ||
                !TryGetStructuralFlowPath(receiver, out var receiverPath) ||
                receiverPath.Root is null)
            {
                return;
            }

            var equalsLiteral = whenTrue == isEquality;
            var remaining = new List<int>();
            for (var length = minLength; length <= maxLength; length++)
            {
                if (length != targetLength)
                {
                    remaining.Add(length);
                }
            }

            var lengthPath = new FlowPath(
                receiverPath.Root,
                AppendFlowPathProperty(receiverPath.Property, "length"));
            if (equalsLiteral)
            {
                state.Paths[lengthPath] = targetLength >= minLength && targetLength <= maxLength
                    ? NumericLiteralType(targetLength)
                    : PrimitiveType.Never;
            }
            else
            {
                state.Paths[lengthPath] = remaining.Count == 0
                    ? PrimitiveType.Never
                    : remaining.Count == 1
                        ? NumericLiteralType(remaining[0])
                        : new UnionType(remaining.Select(NumericLiteralType));
            }
        }
    }

    private bool TryGetTupleLengthReceiver(ExpressionSyntax expression, out ExpressionSyntax receiver)
    {
        expression = UnwrapParentheses(expression);
        if (expression is PropertyAccessExpressionSyntax { Name.Value: "length" } access)
        {
            receiver = access.Expression;
            return true;
        }

        if (expression is ElementAccessExpressionSyntax element &&
            TryEvalPropertyKey(element.ArgumentExpression, out var propertyName) &&
            propertyName == "length")
        {
            receiver = element.Expression;
            return true;
        }

        receiver = null!;
        return false;
    }

    private static bool TryGetLiteralLength(TsType rawType, out int length)
    {
        length = 0;
        var type = TypeRelations.Materialize(rawType);
        return type is LiteralType { BaseType.DisplayName: "number" } literal &&
            int.TryParse(
                TypeOperations.Unquote(literal.Value),
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out length);
    }

    private static bool TryGetTupleLengthRange(TsType rawType, out int minLength, out int maxLength)
    {
        var type = TypeRelations.Materialize(rawType);
        while (type is TypeParameterType { Constraint: not null } constrained)
        {
            type = TypeRelations.Materialize(constrained.Constraint);
        }

        if (type is not TupleType tuple || tuple.ElementTypes.Any(static element => element is ArrayType))
        {
            minLength = 0;
            maxLength = -1;
            return false;
        }

        maxLength = tuple.ElementTypes.Count;
        minLength = maxLength;
        for (var i = 0; i < tuple.ElementTypes.Count; i++)
        {
            if (tuple.IsOptionalElement(i))
            {
                minLength = i;
                break;
            }
        }

        return true;
    }

    private TsType GetApparentTypeOfTypeParameter(TypeParameterType parameter)
    {
        // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go getApparentType.
        // A type parameter with no non-circular base constraint appears as unknown, which is
        // the empty object type when strictNullChecks is disabled.
        var active = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var current = parameter;
        while (current is TypeParameterType constrained)
        {
            if (!active.Add(constrained.Identity) || constrained.Constraint is null)
            {
                return Strict ? PrimitiveType.Unknown : new ObjectType(null);
            }

            var next = TypeRelations.Materialize(constrained.Constraint);
            if (next is not TypeParameterType nextParameter)
            {
                return GetApparentTypeOfConstraint(next);
            }

            current = nextParameter;
        }

        return GetApparentTypeOfConstraint(current);
    }

    private TsType GetApparentTypeOfConstraint(TsType rawType)
    {
        // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go getApparentType.
        // Primitive-like constraints expose their global wrapper interfaces, while `object` and
        // non-strict `unknown` expose the empty object type.
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            PrimitiveType { DisplayName: "string" } or LiteralType { BaseType.DisplayName: "string" } =>
                GetGlobalApparentType("String"),
            PrimitiveType { DisplayName: "number" } or LiteralType { BaseType.DisplayName: "number" } =>
                GetGlobalApparentType("Number"),
            PrimitiveType { DisplayName: "boolean" } or LiteralType { BaseType.DisplayName: "boolean" } =>
                GetGlobalApparentType("Boolean"),
            PrimitiveType { DisplayName: "bigint" } =>
                GetGlobalApparentType("BigInt"),
            PrimitiveType { DisplayName: "symbol" } =>
                GetGlobalApparentType("Symbol"),
            PrimitiveType { DisplayName: "object" } => new ObjectType(null),
            PrimitiveType { DisplayName: "unknown" } when !Strict => new ObjectType(null),
            _ => type,
        };
    }

    private TsType GetGlobalApparentType(string name)
    {
        if (_libraries is not null && _libraries.TryGetType(name, out var librarySymbol))
        {
            return TypeRelations.Materialize(librarySymbol.Type);
        }

        if (_types.TryGetValue(name, out var localSymbol))
        {
            return TypeRelations.Materialize(localSymbol.Type);
        }

        return new ObjectType(name);
    }

    private static LiteralType NumericLiteralType(int value) =>
        new(new ExpressionSyntaxValue(value.ToString(System.Globalization.CultureInfo.InvariantCulture)), PrimitiveType.Number);

    private TsType GetContextualPropertyType(TsProperty property)
    {
        if (property.IsOptional && StrictNullChecks && !ExactOptionalPropertyTypes)
        {
            return new UnionType([property.Type, PrimitiveType.Undefined]);
        }

        return property.Type;
    }

    private bool TryGetContextualObjectType(
        TsType rawContext,
        out ObjectType objectContext,
        ObjectLiteralExpressionSyntax? literal = null) =>
        TryGetContextualObjectType(rawContext, out objectContext, out _, literal);

    private static bool TryGetContextualThisType(
        TsType rawType,
        out TsType thisType,
        int depth = 0)
    {
        thisType = null!;
        if (depth > 16)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        if (type is ObjectType
            {
                GenericSymbol: InterfaceSymbol { Name: "ThisType" },
                GenericArguments: { Count: > 0 } arguments,
            })
        {
            thisType = arguments[0];
            return true;
        }

        if (type is IntersectionType intersection)
        {
            foreach (var member in intersection.Types)
            {
                if (TryGetContextualThisType(member, out thisType, depth + 1))
                {
                    return true;
                }
            }
        }

        if (type is UnionType union)
        {
            var members = new List<TsType>();
            foreach (var member in union.Types)
            {
                if (TryGetContextualThisType(member, out var memberThisType, depth + 1) &&
                    !members.Any(existing => ReferenceEquals(existing, memberThisType) ||
                        AreKnownIdentical(existing, memberThisType)))
                {
                    members.Add(memberThisType);
                }
            }

            if (members.Count == 1)
            {
                thisType = members[0];
                return true;
            }

            if (members.Count > 1)
            {
                thisType = new UnionType(members);
                return true;
            }
        }

        return false;
    }

    private TsType? GetRegisteredContextualThisType(ExpressionSyntax expression) =>
        _contextualObjectThisTypes.TryGetValue(expression, out var thisType) ? thisType : null;

    private bool TryGetContextualObjectType(
        TsType rawContext,
        out ObjectType objectContext,
        out bool collapsedUnionContext,
        ObjectLiteralExpressionSyntax? literal = null)
    {
        collapsedUnionContext = false;
        var context = TypeRelations.Materialize(rawContext);
        if (context is ObjectType directObject)
        {
            objectContext = directObject;
            return true;
        }

        if (context is MappedType mapped && literal is not null &&
            TryGetContextualMappedObjectType(mapped, literal, out objectContext))
        {
            return true;
        }

        if (context is TypeParameterType { Constraint: { } constraint })
        {
            return TryGetContextualObjectType(constraint, out objectContext, out collapsedUnionContext, literal);
        }

        if (context is not UnionType union)
        {
            objectContext = null!;
            return false;
        }

        var candidates = new List<TsType>();
        var active = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        CollectContextObjectCandidates(union, candidates, active, 0);
        if (candidates.Count == 0)
        {
            objectContext = null!;
            return false;
        }

        if (candidates.Count == 1)
        {
            return TryBuildContextObjectFromCandidate(candidates[0], candidates[0].DisplayName, out objectContext);
        }

        var reduced = literal is null
            ? candidates
            : ReduceContextCandidatesByDiscriminants(literal, candidates);
        var wasReduced = reduced.Count < candidates.Count;
        if (reduced.Count == 1)
        {
            return TryBuildContextObjectFromCandidate(reduced[0], reduced[0].DisplayName, out objectContext);
        }

        var displayName = wasReduced ? GetReducedContextUnionDisplayName(reduced) : union.AliasDisplayName;
        objectContext = CreateCollapsedContextObject(reduced, displayName);
        collapsedUnionContext = true;
        return true;

        void CollectContextObjectCandidates(TsType rawType, List<TsType> result, HashSet<TsType> seen, int depth)
        {
            var type = TypeRelations.Materialize(rawType);
            if (depth > 32 || !seen.Add(type))
            {
                return;
            }

            try
            {
                if (type is ObjectType)
                {
                    result.Add(type);
                    return;
                }

                if (type is IntersectionType intersection)
                {
                    if (IsExcessPropertyCheckTargetType(intersection))
                    {
                        result.Add(intersection);
                    }

                    return;
                }

                if (type is TypeParameterType { Constraint: { } constraint })
                {
                    CollectContextObjectCandidates(constraint, result, seen, depth + 1);
                    return;
                }

                if (type is UnionType nested)
                {
                    foreach (var member in nested.Types)
                    {
                        CollectContextObjectCandidates(member, result, seen, depth + 1);
                    }
                }
            }
            finally
            {
                seen.Remove(type);
            }
        }
    }

    private static bool IsExcessPropertyCheckTargetType(TsType rawType, int depth = 0)
    {
        if (depth > 32)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ObjectType => true,
            IntersectionType intersection => intersection.Types.All(member =>
                IsExcessPropertyCheckTargetType(member, depth + 1)),
            TypeParameterType { Constraint: { } constraint } =>
                IsExcessPropertyCheckTargetType(constraint, depth + 1),
            _ => false,
        };
    }

    private static bool TryBuildContextObjectFromCandidate(
        TsType candidate,
        string? displayName,
        out ObjectType objectContext)
    {
        if (TypeRelations.Materialize(candidate) is ObjectType directObject)
        {
            objectContext = directObject;
            return true;
        }

        if (!TryCollectContextFields(candidate, out var properties, out var indexTypes))
        {
            objectContext = null!;
            return false;
        }

        objectContext = new ObjectType(
            null,
            () => properties,
            indexValueType: indexTypes.Count == 0 ? null : CreateCollapsedUnion(indexTypes))
        {
            AliasDisplayName = displayName,
        };
        return true;
    }

    private static ObjectType CreateCollapsedContextObject(
        IReadOnlyList<TsType> candidates,
        string? displayName)
    {
        var candidateProperties = new List<IReadOnlyList<TsProperty>>(candidates.Count);
        var indexTypes = new List<TsType>();
        foreach (var candidate in candidates)
        {
            if (TryCollectContextFields(candidate, out var properties, out var candidateIndexTypes))
            {
                candidateProperties.Add(properties);
                indexTypes.AddRange(candidateIndexTypes);
            }
        }

        var propertyNames = new List<string>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var properties in candidateProperties)
        {
            foreach (var property in properties)
            {
                if (seenNames.Add(property.Name))
                {
                    propertyNames.Add(property.Name);
                }
            }
        }

        var mergedProperties = new List<TsProperty>(propertyNames.Count);
        foreach (var name in propertyNames)
        {
            var contributions = candidateProperties
                .Select(properties => properties.FirstOrDefault(property => property.Name == name))
                .Where(static property => property is not null)
                .Select(static property => property!)
                .ToArray();
            if (contributions.Length == 0)
            {
                continue;
            }

            mergedProperties.Add(new TsProperty(
                name,
                CreateCollapsedUnion(contributions.Select(static property => property.Type)),
                contributions.Length < candidateProperties.Count || contributions.Any(static property => property.IsOptional),
                contributions.All(static property => property.IsReadonly)));
        }

        return new ObjectType(
            null,
            () => mergedProperties,
            indexValueType: indexTypes.Count == 0 ? null : CreateCollapsedUnion(indexTypes))
        {
            AliasDisplayName = displayName,
        };
    }

    private static bool TryCollectContextFields(
        TsType rawType,
        out List<TsProperty> properties,
        out List<TsType> indexTypes,
        int depth = 0)
    {
        properties = [];
        indexTypes = [];
        if (depth > 32)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case ObjectType obj:
                properties.AddRange(obj.Properties);
                if ((obj.GetIndexValueType(PrimitiveType.String) ?? obj.IndexValueType) is { } indexValueType)
                {
                    indexTypes.Add(indexValueType);
                }

                return true;
            case IntersectionType intersection:
                var byName = new Dictionary<string, TsProperty>(StringComparer.Ordinal);
                var nameOrder = new List<string>();
                foreach (var member in intersection.Types)
                {
                    if (!TryCollectContextFields(member, out var memberProperties, out var memberIndexTypes, depth + 1))
                    {
                        return false;
                    }

                    indexTypes.AddRange(memberIndexTypes);
                    foreach (var property in memberProperties)
                    {
                        if (byName.TryGetValue(property.Name, out var existing))
                        {
                            byName[property.Name] = existing with
                            {
                                Type = IntersectionType.CreateNormalized([existing.Type, property.Type]),
                                IsOptional = existing.IsOptional && property.IsOptional,
                                IsReadonly = existing.IsReadonly && property.IsReadonly,
                            };
                        }
                        else
                        {
                            byName[property.Name] = property;
                            nameOrder.Add(property.Name);
                        }
                    }
                }

                foreach (var name in nameOrder)
                {
                    properties.Add(byName[name]);
                }

                return true;
            case TypeParameterType { Constraint: { } constraint }:
                return TryCollectContextFields(constraint, out properties, out indexTypes, depth + 1);
            default:
                return false;
        }
    }

    private List<TsType> ReduceContextCandidatesByDiscriminants(
        ObjectLiteralExpressionSyntax literal,
        IReadOnlyList<TsType> candidates)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // discriminateContextualTypeByObjectMembers / discriminateTypeByDiscriminableItems
        // and internal/checker/relater.go findMatchingDiscriminantType. Object literal
        // discriminant properties progressively eliminate non-matching union constituents,
        // while retaining all remaining constituents when a discriminant has no match.
        var discriminators = new List<(string Name, TsType SourceType)>();
        foreach (var element in literal.Properties)
        {
            if (element is not PropertyAssignmentSyntax property ||
                property.Name is ComputedPropertyNameSyntax ||
                !TryGetLiteralDiscriminantType(property.Initializer, out var sourceType))
            {
                continue;
            }

            var name = GetPropertyName(property.Name);
            if (IsUnionDiscriminantProperty(candidates, name))
            {
                discriminators.Add((name, sourceType));
            }
        }

        return ReduceContextCandidatesByDiscriminants(candidates, discriminators);
    }

    private List<TsType> ReduceContextCandidatesByDiscriminants(
        IReadOnlyList<TsType> candidates,
        IReadOnlyList<(string Name, TsType SourceType)> discriminators)
    {
        if (discriminators.Count == 0)
        {
            return candidates.ToList();
        }

        const byte includeTrue = 2;
        const byte includeMaybe = 1;
        const byte includeFalse = 0;
        var include = new byte[candidates.Count];
        Array.Fill(include, includeTrue);
        foreach (var (name, sourceType) in discriminators)
        {
            var matched = false;
            for (var i = 0; i < candidates.Count; i++)
            {
                if (include[i] == includeFalse)
                {
                    continue;
                }

                var targetType = GetPropertyTypeForNarrowing(candidates[i], name, out var hasTargetProperty);
                if (!hasTargetProperty)
                {
                    continue;
                }

                if (SourceDiscriminantMatchesTarget(sourceType, targetType))
                {
                    matched = true;
                }
                else
                {
                    include[i] = includeMaybe;
                }
            }

            for (var i = 0; i < candidates.Count; i++)
            {
                if (include[i] == includeMaybe)
                {
                    include[i] = matched ? includeFalse : includeTrue;
                }
            }
        }

        if (!include.Contains(includeFalse))
        {
            return candidates.ToList();
        }

        var kept = new List<TsType>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            if (include[i] == includeTrue)
            {
                kept.Add(candidates[i]);
            }
        }

        return kept.Count == 0 ? candidates.ToList() : kept;
    }

    private static bool TryGetLiteralDiscriminantType(ExpressionSyntax expression, out TsType type)
    {
        var current = UnwrapParentheses(expression);
        if (current is LiteralExpressionSyntax literal)
        {
            type = ResolveLiteral(literal);
            return literal.Kind is
                SyntaxKind.StringLiteralExpression or
                SyntaxKind.NumericLiteralExpression or
                SyntaxKind.BigIntLiteralExpression or
                SyntaxKind.TrueLiteralExpression or
                SyntaxKind.FalseLiteralExpression or
                SyntaxKind.NullLiteralExpression or
                SyntaxKind.NoSubstitutionTemplateLiteral;
        }

        if (current is IdentifierExpressionSyntax { Value: "undefined" })
        {
            type = PrimitiveType.Undefined;
            return true;
        }

        type = PrimitiveType.Any;
        return false;
    }

    private static bool SourceDiscriminantMatchesTarget(TsType rawSource, TsType rawTarget)
    {
        foreach (var sourceMember in FlattenUnionMembers(rawSource))
        {
            if (TypeRelations.IsAssignableTo(sourceMember, rawTarget))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUnionDiscriminantProperty(IReadOnlyList<TsType> candidates, string name)
    {
        var propertyTypes = new List<TsType>();
        foreach (var candidate in candidates)
        {
            if (TryGetDeclaredPropertyTypeForDiscriminant(candidate, name, out var propertyType))
            {
                propertyTypes.Add(propertyType);
            }
        }

        if (propertyTypes.Count < 2)
        {
            return false;
        }

        var first = propertyTypes[0];
        var nonUniform = false;
        var hasLiteral = IsDiscriminantLiteralType(first);
        for (var i = 1; i < propertyTypes.Count; i++)
        {
            var current = propertyTypes[i];
            if (!AreSameDiscriminantType(first, current))
            {
                nonUniform = true;
            }

            hasLiteral |= IsDiscriminantLiteralType(current);
        }

        return nonUniform &&
            hasLiteral &&
            !propertyTypes.Any(ContainsUnresolvedTypeParameter);
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/jsx.go discriminateContextualTypeByJSXAttributes. When props are a union,
    // direct JSX attributes act like object-literal discriminants before contextual property
    // lookup. Optional union properties omitted from the JSX attributes contribute undefined.
    private TsType DiscriminateJsxContextualProps(JsxAttributesSyntax attributes, TsType rawProps)
    {
        var props = TypeRelations.Materialize(rawProps);
        if (props is not UnionType union || union.Types.Count < 2)
        {
            return props;
        }

        var candidates = union.Types;
        var discriminators = new List<(string Name, TsType SourceType)>();
        var directlySpecified = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in attributes.Properties)
        {
            if (element is not JsxAttributeSyntax attribute)
            {
                continue;
            }

            var name = attribute.Name.Value;
            directlySpecified.Add(name);
            if (IsUnionDiscriminantProperty(candidates, name) &&
                TryGetJsxAttributeDiscriminantType(attribute, out var sourceType))
            {
                discriminators.Add((name, sourceType));
            }
        }

        var propertyNames = new List<string>();
        var seenPropertyNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            CollectDeclaredJsxPropertyNames(candidate, propertyNames, seenPropertyNames, 0);
        }

        foreach (var name in propertyNames)
        {
            if (directlySpecified.Contains(name) ||
                !IsUnionDiscriminantProperty(candidates, name) ||
                !IsOptionalUnionProperty(candidates, name))
            {
                continue;
            }

            discriminators.Add((name, PrimitiveType.Undefined));
        }

        if (discriminators.Count == 0)
        {
            return props;
        }

        var reduced = ReduceContextCandidatesByDiscriminants(candidates, discriminators);
        if (reduced.Count == candidates.Count)
        {
            return props;
        }

        if (reduced.Count == 1)
        {
            return reduced[0];
        }

        return new UnionType(reduced) { AliasDisplayName = union.AliasDisplayName };
    }

    private static bool TryGetJsxAttributeDiscriminantType(JsxAttributeSyntax attribute, out TsType type)
    {
        if (attribute.Initializer is null)
        {
            type = new LiteralType(new ExpressionSyntaxValue("true"), PrimitiveType.Boolean);
            return true;
        }

        if (attribute.Initializer is JsxExpressionSyntax expression)
        {
            if (expression.Expression is null)
            {
                type = PrimitiveType.Any;
                return false;
            }

            return TryGetLiteralDiscriminantType(expression.Expression, out type);
        }

        return TryGetLiteralDiscriminantType(attribute.Initializer, out type);
    }

    private static void CollectDeclaredJsxPropertyNames(
        TsType rawType,
        List<string> names,
        HashSet<string> seen,
        int depth)
    {
        if (depth > 32)
        {
            return;
        }

        switch (TypeRelations.Materialize(rawType))
        {
            case ObjectType obj:
                foreach (var property in obj.Properties)
                {
                    if (seen.Add(property.Name))
                    {
                        names.Add(property.Name);
                    }
                }

                break;
            case IntersectionType intersection:
                foreach (var member in intersection.Types)
                {
                    CollectDeclaredJsxPropertyNames(member, names, seen, depth + 1);
                }

                break;
            case TypeParameterType { Constraint: { } constraint }:
                CollectDeclaredJsxPropertyNames(constraint, names, seen, depth + 1);
                break;
        }
    }

    private static bool IsOptionalUnionProperty(IReadOnlyList<TsType> candidates, string name)
    {
        foreach (var candidate in candidates)
        {
            if (!TryGetDeclaredJsxPropertyOptionality(candidate, name, out var isOptional, 0) || isOptional)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetDeclaredJsxPropertyOptionality(
        TsType rawType,
        string name,
        out bool isOptional,
        int depth)
    {
        isOptional = false;
        if (depth > 32)
        {
            return false;
        }

        switch (TypeRelations.Materialize(rawType))
        {
            case ObjectType obj:
                var property = obj.Properties.FirstOrDefault(candidate => candidate.Name == name);
                if (property is null)
                {
                    return false;
                }

                isOptional = property.IsOptional;
                return true;
            case IntersectionType intersection:
                var found = false;
                isOptional = true;
                foreach (var member in intersection.Types)
                {
                    if (TryGetDeclaredJsxPropertyOptionality(member, name, out var memberOptional, depth + 1))
                    {
                        found = true;
                        isOptional &= memberOptional;
                    }
                }

                return found;
            case TypeParameterType { Constraint: { } constraint }:
                return TryGetDeclaredJsxPropertyOptionality(constraint, name, out isOptional, depth + 1);
            default:
                return false;
        }
    }

    private static bool TryGetDeclaredPropertyTypeForDiscriminant(
        TsType rawType,
        string name,
        out TsType propertyType,
        int depth = 0)
    {
        if (depth > 32)
        {
            propertyType = PrimitiveType.Undefined;
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case ObjectType obj:
                var property = obj.Properties.FirstOrDefault(candidate => candidate.Name == name);
                if (property is not null)
                {
                    propertyType = property.Type;
                    return true;
                }

                break;
            case IntersectionType intersection:
                var parts = new List<TsType>();
                foreach (var member in intersection.Types)
                {
                    if (TryGetDeclaredPropertyTypeForDiscriminant(member, name, out var memberType, depth + 1))
                    {
                        parts.Add(memberType);
                    }
                }

                if (parts.Count > 0)
                {
                    propertyType = parts.Count == 1
                        ? parts[0]
                        : IntersectionType.CreateNormalized(parts);
                    return true;
                }

                break;
            case TypeParameterType { Constraint: { } constraint }:
                return TryGetDeclaredPropertyTypeForDiscriminant(constraint, name, out propertyType, depth + 1);
        }

        propertyType = PrimitiveType.Undefined;
        return false;
    }

    private static bool AreSameDiscriminantType(TsType left, TsType right) =>
        ReferenceEquals(left, right) ||
        left is not DeferredType && right is not DeferredType && TypeRelations.AreIdentical(left, right);

    private static bool IsDiscriminantLiteralType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        var flags = TypeFlagsClassifier.GetFlags(type);
        if ((flags & TypeFlags.Boolean) != 0)
        {
            return true;
        }

        if (type is UnionType union)
        {
            return (flags & TypeFlags.EnumLiteral) != 0 ||
                union.Types.Count > 0 && union.Types.All(static member => TypeFlagsClassifier.IsUnit(member));
        }

        return TypeFlagsClassifier.IsUnit(type);
    }

    private static string GetReducedContextUnionDisplayName(IReadOnlyList<TsType> reduced)
    {
        if (reduced.Count == 1)
        {
            return reduced[0].DisplayName;
        }

        // Pinned CompareTypes orders named types (including aliased intersections) by name
        // ahead of anonymous objects and unaliased intersections.
        var ordered = reduced
            .Select(static (type, index) => (Type: type, Index: index))
            .OrderBy(static item => GetContextUnionGroup(item.Type))
            .ThenBy(static item => GetContextUnionTypeName(item.Type) ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(static item => item.Index)
            .Select(static item => item.Type)
            .ToArray();
        return string.Join(" | ", ordered.Select(static member =>
            member is IntersectionType { AliasDisplayName: null }
                ? $"({member.DisplayName})"
                : member.DisplayName));
    }

    private static int GetContextUnionGroup(TsType type) => type switch
    {
        ObjectType { Name: not null } => 0,
        ObjectType { AliasDisplayName: not null } => 0,
        IntersectionType { AliasDisplayName: not null } => 0,
        ObjectType => 1,
        IntersectionType => 2,
        _ => 3,
    };

    private static string? GetContextUnionTypeName(TsType type) => type switch
    {
        ObjectType { Name: not null } obj => obj.Name,
        ObjectType { AliasDisplayName: not null } obj => obj.AliasDisplayName,
        IntersectionType { AliasDisplayName: not null } intersection => intersection.AliasDisplayName,
        _ => null,
    };

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go getTypeOfPropertyOfContextualTypeEx and
    // getIndexedMappedTypeSubstitutedTypeOfContextualType. A generic homomorphic mapped type
    // whose source is still an unfixed inference variable (for example ComputedOf<C> for
    // type ComputedOf<T> = { [K in keyof T]: () => T[K] }) has no materialized property table
    // yet, but upstream still yields a contextual type for each object literal property by
    // substituting the mapped parameter with the literal key and instantiating the unfixed
    // source parameter with its constraint (or unknown), the default produced by
    // inference.getInferredType when no candidates exist.
    private static bool TryGetContextualMappedObjectType(
        MappedType mapped,
        ObjectLiteralExpressionSyntax literal,
        out ObjectType objectContext)
    {
        objectContext = null!;
        if (mapped.ValueType is null)
        {
            return false;
        }

        var homomorphicSource = mapped.HomomorphicSource ??
            (mapped.Constraint is KeyOfType { Target: var keyOfTarget } ? keyOfTarget : null);
        if (homomorphicSource is null ||
            TypeRelations.Materialize(homomorphicSource) is not TypeParameterType materializedSource)
        {
            return false;
        }

        var sourceParameter = mapped.HomomorphicSourceParameter ?? materializedSource;

        var sourceInstantiation = sourceParameter.Constraint is { } declaredConstraint
            ? TypeRelations.Materialize(declaredConstraint)
            : PrimitiveType.Unknown;
        var properties = new List<TsProperty>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in literal.Properties)
        {
            var propertyName = element switch
            {
                PropertyAssignmentSyntax property => property.Name,
                ShorthandPropertyAssignmentSyntax shorthand => shorthand.Name,
                MethodDeclarationSyntax method => method.Name,
                _ => null,
            };
            if (propertyName is null)
            {
                continue;
            }

            var name = GetPropertyName(propertyName);
            if (!seen.Add(name))
            {
                continue;
            }

            var keyType = TypeOperations.StringLiteral(name);
            if (sourceInstantiation is not (TypeParameterType or DeferredType) &&
                sourceInstantiation is not PrimitiveType { DisplayName: "unknown" })
            {
                var keySet = TypeOperations.ResolveKeyOf(new KeyOfType(sourceInstantiation));
                if (keySet is null || !TypeRelations.IsAssignableTo(keyType, keySet))
                {
                    continue;
                }
            }

            var templateMapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance)
            {
                [mapped.Parameter.Identity] = keyType,
                [sourceParameter.Identity] = sourceInstantiation,
            };
            var propertyType = RewriteContextualMappedTemplate(
                TypeRelations.Substitute(mapped.ValueType, templateMapping),
                0);
            properties.Add(new TsProperty(
                name,
                propertyType,
                mapped.IsOptional && !mapped.RemoveOptional,
                mapped.IsReadonly && !mapped.RemoveReadonly));
        }

        objectContext = new ObjectType(null, () => properties)
        {
            IsContextualMappedObject = true,
        };
        return true;
    }

    private static TsType RewriteContextualMappedTemplate(TsType rawType, int depth)
    {
        if (depth > 16)
        {
            return rawType;
        }

        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case IndexedAccessType indexed when MaterializesToUnknown(indexed.ObjectType):
                return PrimitiveType.Unknown;
            case IntersectionAwareIndexedAccess intersectionIndexed when MaterializesToUnknown(intersectionIndexed.ObjectType):
                return PrimitiveType.Unknown;
            case FunctionType function:
                return new FunctionType(
                    function.Parameters.Select(parameter => parameter with
                    {
                        Type = RewriteContextualMappedTemplate(parameter.Type, depth + 1),
                    }).ToArray(),
                    RewriteContextualMappedTemplate(function.ReturnType, depth + 1),
                    function.Name,
                    typeParameterNames: function.TypeParameterNames,
                    typeParameters: function.TypeParameters,
                    typePredicate: function.TypePredicate is null
                        ? null
                        : function.TypePredicate with
                        {
                            AssertedType = RewriteContextualMappedTemplate(function.TypePredicate.AssertedType, depth + 1),
                        },
                    aliasDisplayName: function.AliasDisplayName);
            case ArrayType array:
                return new ArrayType(RewriteContextualMappedTemplate(array.ElementType, depth + 1), array.IsReadonly);
            case TupleType tuple:
                return new TupleType(
                    tuple.ElementTypes.Select(element => RewriteContextualMappedTemplate(element, depth + 1)).ToArray(),
                    tuple.IsReadonly,
                    tuple.OptionalElements,
                    tuple.DeclaredElementTypes?.Select(element => RewriteContextualMappedTemplate(element, depth + 1)).ToArray(),
                    tuple.RestElements);
            case UnionType union:
                return new UnionType(union.Types.Select(member => RewriteContextualMappedTemplate(member, depth + 1)).ToArray());
            case IntersectionType intersection:
                return IntersectionType.CreateNormalized(intersection.Types
                    .Select(member => RewriteContextualMappedTemplate(member, depth + 1))
                    .ToArray());
            case ObjectType { Name: null } obj:
            {
                var rewrittenProperties = obj.Properties
                    .Select(property => property with
                    {
                        Type = RewriteContextualMappedTemplate(property.Type, depth + 1),
                    })
                    .ToArray();
                return new ObjectType(
                    obj.Name,
                    () => rewrittenProperties,
                    obj.TypeArguments,
                    obj.IndexValueType is null ? null : RewriteContextualMappedTemplate(obj.IndexValueType, depth + 1),
                    obj.ConstructSignatures,
                    obj.CallSignatures,
                    obj.ArrayElementType,
                    obj.IsArrayDerived,
                    obj.AliasDisplayName,
                    obj.IndexSignatures)
                {
                    IsClassConstructorValue = obj.IsClassConstructorValue,
                };
            }
            default:
                return type;
        }
    }

    private static bool MaterializesToUnknown(TsType rawType) =>
        TypeRelations.Materialize(rawType) is PrimitiveType { DisplayName: "unknown" };

    private static bool TryGetContextualArrayType(TsType rawContext, out ArrayType arrayContext)
    {
        var initial = TypeRelations.Materialize(rawContext);
        if (initial is ArrayType directArray)
        {
            arrayContext = directArray;
            return true;
        }

        if (initial is not (UnionType or TypeParameterType { Constraint: not null }))
        {
            arrayContext = null!;
            return false;
        }

        var active = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        var candidateCount = 0;
        ArrayType? onlyCandidate = null;
        Collect(initial);
        if (candidateCount == 1)
        {
            arrayContext = onlyCandidate!;
            return true;
        }

        arrayContext = null!;
        return false;

        void Collect(TsType type)
        {
            if (!active.Add(type))
            {
                return;
            }

            try
            {
                switch (type)
                {
                    case ArrayType array:
                        candidateCount++;
                        onlyCandidate ??= array;
                        return;
                    case TypeParameterType { Constraint: { } constraint }:
                        Collect(TypeRelations.Materialize(constraint));
                        return;
                    case UnionType union:
                        foreach (var member in union.Types)
                        {
                            Collect(TypeRelations.Materialize(member));
                        }

                        return;
                }
            }
            finally
            {
                active.Remove(type);
            }
        }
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
        if (tuple.IsRestElement(index) &&
            TypeRelations.Materialize(tuple.ElementTypes[index]) is ArrayType restArray)
        {
            return restArray.ElementType;
        }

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
        var type = TypeRelations.Materialize(rawType);
        var cached = type.ContainsUnresolvedTypeParameterCache;
        if (cached != 0)
        {
            return cached == 2;
        }

        var search = new ContainsUnresolvedTypeParameterSearch();
        var result = ContainsUnresolvedTypeParameterCached(
            rawType,
            search,
            depth: 0,
            out var cachePositive);
        if (!result)
        {
            if (!search.CannotCache)
            {
                var visited = search.VisitedOrder;
                for (var i = 0; i < visited.Count; i++)
                {
                    visited[i].ContainsUnresolvedTypeParameterCache = 1;
                }
            }

            return false;
        }

        if (cachePositive)
        {
            type.ContainsUnresolvedTypeParameterCache = 2;
        }

        return true;
    }

    private static bool ContainsAnyType(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        return type.IsAny ||
            type is UnionType union && union.Types.Any(member => ContainsAnyType(member, depth + 1));
    }

    private static bool ContainsUnresolvedTypeParameter(TsType rawType, HashSet<object>? identities)
    {
        return ContainsUnresolvedTypeParameter(rawType, identities, new HashSet<TsType>(ReferenceEqualityComparer.Instance));
    }

    private sealed class ContainsUnresolvedTypeParameterSearch
    {
        public HashSet<TsType> Visited { get; } = new(TypeRelations.TypeIdentityComparer.Instance);

        public List<TsType> VisitedOrder { get; } = [];

        // Provisional/dynamic object members, unresolved deferred types, and the recursion
        // bound make the result context-sensitive or time-sensitive, so only complete
        // non-provisional traversals may populate the cross-query cache.
        public bool CannotCache { get; set; }
    }

    private static bool ContainsUnresolvedTypeParameterCached(
        TsType rawType,
        ContainsUnresolvedTypeParameterSearch search,
        int depth,
        out bool cachePositive)
    {
        cachePositive = false;
        if (depth > 96)
        {
            search.CannotCache = true;
            return true;
        }

        var type = TypeRelations.Materialize(rawType);
        var cached = type.ContainsUnresolvedTypeParameterCache;
        if (cached != 0)
        {
            cachePositive = cached == 2;
            return cachePositive;
        }

        if (!search.Visited.Add(type))
        {
            return false;
        }

        search.VisitedOrder.Add(type);
        switch (type)
        {
            case TypeParameterType:
                type.ContainsUnresolvedTypeParameterCache = 2;
                cachePositive = true;
                return true;
            case DeferredType:
                // Materialization may succeed at a different recursion/step budget later.
                search.CannotCache = true;
                return true;
            case ArrayType array:
                return FinishContainsUnresolvedTypeParameter(
                    type,
                    ContainsUnresolvedTypeParameterCached(array.ElementType, search, depth + 1, out var arrayCachePositive),
                    arrayCachePositive,
                    out cachePositive);
            case TupleType tuple:
                for (var i = 0; i < tuple.ElementTypes.Count; i++)
                {
                    if (ContainsUnresolvedTypeParameterCached(tuple.ElementTypes[i], search, depth + 1, out var elementCachePositive))
                    {
                        return FinishContainsUnresolvedTypeParameter(type, true, elementCachePositive, out cachePositive);
                    }
                }

                return false;
            case UnionType union:
                for (var i = 0; i < union.Types.Count; i++)
                {
                    if (ContainsUnresolvedTypeParameterCached(union.Types[i], search, depth + 1, out var memberCachePositive))
                    {
                        return FinishContainsUnresolvedTypeParameter(type, true, memberCachePositive, out cachePositive);
                    }
                }

                return false;
            case IntersectionType intersection:
                for (var i = 0; i < intersection.Types.Count; i++)
                {
                    if (ContainsUnresolvedTypeParameterCached(intersection.Types[i], search, depth + 1, out var memberCachePositive))
                    {
                        return FinishContainsUnresolvedTypeParameter(type, true, memberCachePositive, out cachePositive);
                    }
                }

                return false;
            case FunctionType function:
                if (ContainsUnresolvedTypeParameterCached(function.ReturnType, search, depth + 1, out var returnCachePositive))
                {
                    return FinishContainsUnresolvedTypeParameter(type, true, returnCachePositive, out cachePositive);
                }

                for (var i = 0; i < function.Parameters.Count; i++)
                {
                    if (ContainsUnresolvedTypeParameterCached(function.Parameters[i].Type, search, depth + 1, out var parameterCachePositive))
                    {
                        return FinishContainsUnresolvedTypeParameter(type, true, parameterCachePositive, out cachePositive);
                    }
                }

                return false;
            case ConstructorType constructor:
                if (ContainsUnresolvedTypeParameterCached(constructor.InstanceType, search, depth + 1, out var instanceCachePositive))
                {
                    return FinishContainsUnresolvedTypeParameter(type, true, instanceCachePositive, out cachePositive);
                }

                for (var i = 0; i < constructor.Parameters.Count; i++)
                {
                    if (ContainsUnresolvedTypeParameterCached(constructor.Parameters[i].Type, search, depth + 1, out var parameterCachePositive))
                    {
                        return FinishContainsUnresolvedTypeParameter(type, true, parameterCachePositive, out cachePositive);
                    }
                }

                return false;
            case ObjectType obj:
                return FinishContainsUnresolvedTypeParameter(
                    type,
                    ContainsUnresolvedTypeParameterInObjectCached(obj, search, depth + 1, out var objectCachePositive),
                    objectCachePositive,
                    out cachePositive);
            default:
                return false;
        }
    }

    private static bool FinishContainsUnresolvedTypeParameter(
        TsType type,
        bool result,
        bool childCachePositive,
        out bool cachePositive)
    {
        cachePositive = result && childCachePositive;
        if (cachePositive)
        {
            type.ContainsUnresolvedTypeParameterCache = 2;
        }

        return result;
    }

    private static bool ContainsUnresolvedTypeParameterInObjectCached(
        ObjectType obj,
        ContainsUnresolvedTypeParameterSearch search,
        int depth,
        out bool cachePositive)
    {
        cachePositive = false;
        if (obj.GenericArguments is { Count: > 0 } genericArguments)
        {
            for (var i = 0; i < genericArguments.Count; i++)
            {
                if (ContainsUnresolvedTypeParameterCached(genericArguments[i], search, depth, out var argumentCachePositive))
                {
                    return FinishContainsUnresolvedTypeParameter(obj, true, argumentCachePositive, out cachePositive);
                }
            }
        }

        if (obj.TypeArguments is { Count: > 0 } typeArguments)
        {
            foreach (var argument in typeArguments.Values)
            {
                if (ContainsUnresolvedTypeParameterCached(argument, search, depth, out var argumentCachePositive))
                {
                    return FinishContainsUnresolvedTypeParameter(obj, true, argumentCachePositive, out cachePositive);
                }
            }
        }

        if (obj.ArrayElementType is { } arrayElement &&
            ContainsUnresolvedTypeParameterCached(arrayElement, search, depth, out var arrayCachePositive))
        {
            return FinishContainsUnresolvedTypeParameter(obj, true, arrayCachePositive, out cachePositive);
        }

        if (obj.HasDynamicPropertyLookup)
        {
            search.CannotCache = true;
        }

        var properties = obj.Properties;
        if (ReferenceEquals(properties, ProvisionalTypeList<TsProperty>.Instance))
        {
            search.CannotCache = true;
        }
        else
        {
            for (var i = 0; i < properties.Count; i++)
            {
                if (ContainsUnresolvedTypeParameterCached(properties[i].Type, search, depth, out var propertyCachePositive))
                {
                    return FinishContainsUnresolvedTypeParameter(obj, true, propertyCachePositive, out cachePositive);
                }
            }
        }

        var indexSignatures = obj.IndexSignatures;
        if (ReferenceEquals(indexSignatures, ProvisionalTypeList<IndexSignatureType>.Instance))
        {
            search.CannotCache = true;
        }
        else
        {
            for (var i = 0; i < indexSignatures.Count; i++)
            {
                if (ContainsUnresolvedTypeParameterCached(indexSignatures[i].ValueType, search, depth, out var indexCachePositive))
                {
                    return FinishContainsUnresolvedTypeParameter(obj, true, indexCachePositive, out cachePositive);
                }
            }
        }

        if (obj.IndexValueType is { } indexValue &&
            ContainsUnresolvedTypeParameterCached(indexValue, search, depth, out var indexValueCachePositive))
        {
            return FinishContainsUnresolvedTypeParameter(obj, true, indexValueCachePositive, out cachePositive);
        }

        var callSignatures = obj.CallSignatures;
        if (ReferenceEquals(callSignatures, ProvisionalTypeList<FunctionType>.Instance))
        {
            search.CannotCache = true;
        }
        else
        {
            for (var i = 0; i < callSignatures.Count; i++)
            {
                var callSignature = callSignatures[i];
                if (ContainsUnresolvedTypeParameterCached(callSignature.ReturnType, search, depth, out var callCachePositive))
                {
                    return FinishContainsUnresolvedTypeParameter(obj, true, callCachePositive, out cachePositive);
                }

                for (var j = 0; j < callSignature.Parameters.Count; j++)
                {
                    if (ContainsUnresolvedTypeParameterCached(callSignature.Parameters[j].Type, search, depth, out callCachePositive))
                    {
                        return FinishContainsUnresolvedTypeParameter(obj, true, callCachePositive, out cachePositive);
                    }
                }

                if (callSignature.TypePredicate is { } predicate &&
                    ContainsUnresolvedTypeParameterCached(predicate.AssertedType, search, depth, out callCachePositive))
                {
                    return FinishContainsUnresolvedTypeParameter(obj, true, callCachePositive, out cachePositive);
                }
            }
        }

        var constructSignatures = obj.ConstructSignatures;
        if (ReferenceEquals(constructSignatures, ProvisionalTypeList<ConstructorType>.Instance))
        {
            search.CannotCache = true;
        }
        else
        {
            for (var i = 0; i < constructSignatures.Count; i++)
            {
                var constructSignature = constructSignatures[i];
                if (ContainsUnresolvedTypeParameterCached(constructSignature.InstanceType, search, depth, out var constructCachePositive))
                {
                    return FinishContainsUnresolvedTypeParameter(obj, true, constructCachePositive, out cachePositive);
                }

                for (var j = 0; j < constructSignature.Parameters.Count; j++)
                {
                    if (ContainsUnresolvedTypeParameterCached(constructSignature.Parameters[j].Type, search, depth, out constructCachePositive))
                    {
                        return FinishContainsUnresolvedTypeParameter(obj, true, constructCachePositive, out cachePositive);
                    }
                }
            }
        }

        return false;
    }

    private static bool ContainsUnresolvedTypeParameter(TsType rawType, HashSet<object>? identities, HashSet<TsType> active, int depth = 0)
    {
        if (depth > 96)
        {
            // Lazily materialized recursive object types can create fresh wrapper instances
            // on each property access, defeating the reference-identity cycle set. Bound the
            // traversal conservatively so contextual generic inference cannot overflow the
            // native stack; callers fall back to uncontextualized checking.
            return true;
        }

        var type = TypeRelations.Materialize(rawType);
        if (!active.Add(type))
        {
            return false;
        }

        try
        {
            return type switch
            {
                TypeParameterType parameter => identities is null || identities.Contains(parameter.Identity),
                ArrayType array => ContainsUnresolvedTypeParameter(array.ElementType, identities, active, depth + 1),
                TupleType tuple => tuple.ElementTypes.Any(element => ContainsUnresolvedTypeParameter(element, identities, active, depth + 1)),
                UnionType union => union.Types.Any(member => ContainsUnresolvedTypeParameter(member, identities, active, depth + 1)),
                IntersectionType intersection => intersection.Types.Any(member => ContainsUnresolvedTypeParameter(member, identities, active, depth + 1)),
                FunctionType function => ContainsUnresolvedTypeParameter(function.ReturnType, identities, active, depth + 1) ||
                    function.Parameters.Any(parameter => ContainsUnresolvedTypeParameter(parameter.Type, identities, active, depth + 1)),
                ConstructorType constructor => ContainsUnresolvedTypeParameter(constructor.InstanceType, identities, active, depth + 1) ||
                    constructor.Parameters.Any(parameter => ContainsUnresolvedTypeParameter(parameter.Type, identities, active, depth + 1)),
                ObjectType obj => ContainsUnresolvedTypeParameterInObject(obj, identities, active, depth + 1),
                DeferredType => true,
                _ => false,
            };
        }
        finally
        {
            active.Remove(type);
        }
    }

    private static bool ContainsUnresolvedTypeParameterInObject(
        ObjectType obj,
        HashSet<object>? identities,
        HashSet<TsType> active,
        int depth)
    {
        if (obj.GenericArguments is { Count: > 0 } genericArguments &&
            genericArguments.Any(argument => ContainsUnresolvedTypeParameter(argument, identities, active, depth)))
        {
            return true;
        }

        if (obj.TypeArguments is { Count: > 0 } typeArguments &&
            typeArguments.Values.Any(argument => ContainsUnresolvedTypeParameter(argument, identities, active, depth)))
        {
            return true;
        }

        if (obj.ArrayElementType is { } arrayElement &&
            ContainsUnresolvedTypeParameter(arrayElement, identities, active, depth))
        {
            return true;
        }

        if (obj.Properties.Any(property =>
                ContainsUnresolvedTypeParameter(property.Type, identities, active, depth)))
        {
            return true;
        }

        if (obj.IndexSignatures.Any(signature =>
                ContainsUnresolvedTypeParameter(signature.ValueType, identities, active, depth)))
        {
            return true;
        }

        if (obj.IndexValueType is { } indexValue &&
            ContainsUnresolvedTypeParameter(indexValue, identities, active, depth))
        {
            return true;
        }

        foreach (var callSignature in obj.CallSignatures)
        {
            if (ContainsUnresolvedTypeParameter(callSignature.ReturnType, identities, active, depth) ||
                callSignature.Parameters.Any(parameter =>
                    ContainsUnresolvedTypeParameter(parameter.Type, identities, active, depth)) ||
                callSignature.TypePredicate is { } predicate &&
                ContainsUnresolvedTypeParameter(predicate.AssertedType, identities, active, depth))
            {
                return true;
            }
        }

        foreach (var constructSignature in obj.ConstructSignatures)
        {
            if (ContainsUnresolvedTypeParameter(constructSignature.InstanceType, identities, active, depth) ||
                constructSignature.Parameters.Any(parameter =>
                    ContainsUnresolvedTypeParameter(parameter.Type, identities, active, depth)))
            {
                return true;
            }
        }

        return false;
    }

    private ContextCheckResult CheckObjectLiteralWithContext(
        ObjectLiteralExpressionSyntax literal,
        ObjectType? context,
        bool reportMemberErrors = true,
        bool inConstContext = false,
        bool reportSpreadOverwriteErrors = true,
        bool reportDirectExcessErrors = true,
        TsType? contextualThisType = null)
    {
        SyncTypeRelationStrictness();
        var hasDuplicatePropertyNames = ReportObjectLiteralDuplicatePropertyNames(literal);
        Dictionary<string, List<(int Index, TextSpan Span)>>? duplicateOccurrences = null;
        if (hasDuplicatePropertyNames)
        {
            duplicateOccurrences = new Dictionary<string, List<(int Index, TextSpan Span)>>(StringComparer.Ordinal);
            for (var duplicateIndex = 0; duplicateIndex < literal.Properties.Count; duplicateIndex++)
            {
                NameSyntax? duplicateName = literal.Properties[duplicateIndex] switch
                {
                    PropertyAssignmentSyntax duplicateProperty => duplicateProperty.Name,
                    ShorthandPropertyAssignmentSyntax duplicateShorthand => duplicateShorthand.Name,
                    _ => null,
                };
                if (duplicateName is null ||
                    !TryGetObjectLiteralGrammarPropertyName(duplicateName, out var duplicateKey))
                {
                    continue;
                }

                if (!duplicateOccurrences.TryGetValue(duplicateKey, out var occurrences))
                {
                    occurrences = [];
                    duplicateOccurrences.Add(duplicateKey, occurrences);
                }

                occurrences.Add((duplicateIndex, duplicateName.Span));
            }
        }

        var properties = new List<TsProperty>(literal.Properties.Count);
        contextualThisType ??= GetRegisteredContextualThisType(literal) ??
            context ??
            new ObjectType(null, () => properties);
        Dictionary<string, TextSpan>? propertySpans = null;
        Dictionary<string, TextSpan>? directExcessSpans = null;
        List<TsType>? dynamicStringValues = null;
        List<TsType>? dynamicNumberValues = null;
        List<TsType>? dynamicSymbolValues = null;
        HashSet<string>? symbolPropertyNames = null;
        Dictionary<string, int>? propertyIndices = null;
        const int LinearPropertySearchLimit = 8;
        var hasComputedStringProperty = false;
        var hasComputedNumberProperty = false;
        var hasComputedSymbolProperty = false;
        List<TsType>? spreadUnionMembers = null;
        List<TsType>? genericSpreadTypes = null;
        Dictionary<SpreadAssignmentSyntax, TsType>? spreadTypes = null;
        Dictionary<SpreadAssignmentSyntax, List<TsProperty>?>? spreadProperties = null;
        var hasSpreadAny = false;
        var hadError = false;
        var hasSuppressedMemberError = false;

        // Track a narrow proof that the whole literal is assignable to the direct object
        // context. Every condition is lowered below when syntax, target shape, or a suppressed
        // property relation result makes the proof inapplicable; ordinary fallback remains the
        // whole-object relation path.
        var canCertifyContextAssignable =
            !hasDuplicatePropertyNames &&
            !inConstContext &&
            context is not null &&
            literal.Properties.Count > 0 &&
            HasDirectObjectLiteralCertificateElements(literal) &&
            literal.Properties.Count == context.Properties.Count &&
            IsObjectLiteralContextCertificateTarget(context);

        // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go
        // checkObjectLiteral / getSpreadType. Any spread makes the whole literal type
        // 'any' (suppressing contextual relation diagnostics), and pure object
        // intersections contribute their merged properties. Spread expressions are
        // evaluated once up front so the any-spread result is known before property
        // diagnostics are emitted.
        var hasSpread = literal.Properties.Any(static element => element is SpreadAssignmentSyntax);
        if (hasSpread)
        {
            propertySpans = new Dictionary<string, TextSpan>(StringComparer.Ordinal);
            spreadTypes = new Dictionary<SpreadAssignmentSyntax, TsType>(SyntaxIdentityComparer<SpreadAssignmentSyntax>.Instance);
            spreadProperties = new Dictionary<SpreadAssignmentSyntax, List<TsProperty>?>(SyntaxIdentityComparer<SpreadAssignmentSyntax>.Instance);
            foreach (var element in literal.Properties)
            {
                if (element is not SpreadAssignmentSyntax spread)
                {
                    continue;
                }

                var spreadType = TypeRelations.Materialize(CheckObjectSpreadExpression(spread.Expression));
                spreadTypes[spread] = spreadType;
                if (spreadType.IsAny)
                {
                    hasSpreadAny = true;
                    spreadProperties[spread] = null;
                }
                else if (!IsValidObjectSpreadType(spreadType))
                {
                    // Provenance: pinned typescript-go internal/checker/checker.go
                    // checkObjectLiteral / isValidSpreadType. Invalid spreads report TS2698
                    // on the spread assignment and contribute an error type.
                    Report(spread.Span, 2698, DiagnosticMessages.Format(2698));
                    hadError = true;
                    hasSpreadAny = true;
                    spreadProperties[spread] = null;
                }
                else
                {
                    spreadProperties[spread] = TryCollectPureObjectSpreadProperties(spreadType, out var collected)
                        ? collected
                        : null;
                }
            }
        }

        var effectiveReportMemberErrors = reportMemberErrors && !hasSpreadAny;
        var effectiveReportDirectExcessErrors = reportDirectExcessErrors && !hasSpreadAny;

        int FindPropertyIndex(string name)
        {
            if (propertyIndices is not null)
            {
                return propertyIndices.TryGetValue(name, out var index) ? index : -1;
            }

            return properties.FindIndex(existing => existing.Name == name);
        }

        void AddProperty(TsProperty property)
        {
            properties.Add(property);
            if (propertyIndices is not null)
            {
                propertyIndices.Add(property.Name, properties.Count - 1);
                return;
            }

            if (properties.Count <= LinearPropertySearchLimit)
            {
                return;
            }

            propertyIndices = new Dictionary<string, int>(properties.Count, StringComparer.Ordinal);
            for (var index = 0; index < properties.Count; index++)
            {
                propertyIndices.Add(properties[index].Name, index);
            }
        }

        void SetProperty(TsProperty property)
        {
            var index = FindPropertyIndex(property.Name);
            if (index >= 0)
            {
                properties[index] = property;
            }
            else
            {
                AddProperty(property);
            }
        }

        void MergeSpreadProperty(TsProperty property)
        {
            var index = FindPropertyIndex(property.Name);
            if (index < 0)
            {
                AddProperty(property);
                return;
            }

            var existing = properties[index];
            properties[index] = property with
            {
                Type = property.IsOptional
                    ? new UnionType([existing.Type, property.Type])
                    : property.Type,
                IsOptional = existing.IsOptional && property.IsOptional,
                IsReadonly = existing.IsReadonly && property.IsReadonly,
            };
        }

        bool WillBeOverwritten(int index, string name)
        {
            if (!hasSpread)
            {
                return false;
            }

            for (var later = index + 1; later < literal.Properties.Count; later++)
            {
                if (literal.Properties[later] is not SpreadAssignmentSyntax spread)
                {
                    continue;
                }

                if (spreadProperties is not null &&
                    spreadProperties.TryGetValue(spread, out var spreadProps) &&
                    spreadProps is not null)
                {
                    if (spreadProps.Any(property => property.Name == name && !property.IsOptional))
                    {
                        return true;
                    }

                    continue;
                }

                if (GetSpreadLiteralPropertyNames(spread.Expression).Contains(name, StringComparer.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        void CheckProperty(
            int index,
            NameSyntax propertyName,
            ExpressionSyntax valueExpression,
            TextSpan nameSpan,
            ObjectLiteralResolvedKey resolvedKey,
            string? duplicateKey)
        {
            var name = resolvedKey.Name;
            List<(int Index, TextSpan Span)>? duplicateSpans = null;
            var deferredDuplicate = false;
            if (duplicateKey is not null &&
                duplicateOccurrences is not null &&
                duplicateOccurrences.TryGetValue(duplicateKey, out var occurrences) &&
                occurrences.Count > 1)
            {
                if (occurrences[^1].Index == index)
                {
                    duplicateSpans = occurrences;
                }
                else
                {
                    deferredDuplicate = true;
                }
            }

            if (resolvedKey.IndexKind is not null)
            {
                canCertifyContextAssignable = false;
            }

            var targetProperty = resolvedKey.IndexKind is null
                ? context?.Properties.FirstOrDefault(property => property.Name == name)
                : null;
            if (targetProperty is null)
            {
                canCertifyContextAssignable = false;
            }

            var targetType = targetProperty is not null
                ? GetContextualPropertyType(targetProperty)
                : context is null
                    ? null
                    : resolvedKey.IndexKind is null
                        ? GetContextualIndexValueType(context, propertyName)
                        : GetContextualComputedIndexType(context, resolvedKey.IndexKind);
            var validationType = targetProperty is not null
                ? GetAssignablePropertyType(targetProperty)
                : targetType;
            ContextCheckResult valueResult;
            if (valueExpression is ClassExpressionSyntax classExpression)
            {
                valueResult = new ContextCheckResult(
                    _resolver.ResolveClassExpressionConstructor(classExpression, CurrentTypeEnvironment, name),
                    false);
            }
            else if (inConstContext && UnwrapParentheses(valueExpression) is ObjectLiteralExpressionSyntax nestedObject)
            {
                var nestedContext = targetType is not null &&
                    context is not null &&
                    TryGetContextualObjectType(targetType, out var nestedObjectContext)
                        ? nestedObjectContext
                        : null;
                valueResult = CheckObjectLiteralWithContext(
                    nestedObject,
                    nestedContext,
                    effectiveReportMemberErrors,
                    inConstContext: true,
                    reportSpreadOverwriteErrors: reportSpreadOverwriteErrors,
                    reportDirectExcessErrors: effectiveReportDirectExcessErrors,
                    contextualThisType: contextualThisType);
            }
            else
            {
                if (contextualThisType is not null &&
                    UnwrapParentheses(valueExpression) is ObjectLiteralExpressionSyntax nestedThisLiteral &&
                    !_contextualObjectThisTypes.ContainsKey(nestedThisLiteral))
                {
                    _contextualObjectThisTypes[nestedThisLiteral] = contextualThisType;
                }

                valueResult = targetType is not null && context is not null
                    ? CheckExpressionWithContextResult(
                        valueExpression,
                        targetType,
                        effectiveReportMemberErrors,
                        inConstContext: inConstContext && CanPropagateConstContext(valueExpression))
                    : new ContextCheckResult(
                        CheckExpression(
                            valueExpression,
                            contextualType: null,
                            inConstContext: inConstContext),
                        false);
            }
            var effectiveValueType = inConstContext
                ? GetRegularTypeOfLiteralType(valueResult.Type)
                : targetType is not null &&
                    valueExpression is not (ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax)
                    ? (ShouldPreserveLiteral(targetType)
                        ? GetRegularTypeOfLiteralType(valueResult.Type)
                        : WidenType(valueResult.Type))
                    : valueResult.Type;
            if (!inConstContext && targetType is null && resolvedKey.IsComputed)
            {
                effectiveValueType = WidenType(effectiveValueType);
            }

            var overwritten = WillBeOverwritten(index, name);

            if (overwritten || deferredDuplicate)
            {
                canCertifyContextAssignable = false;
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
                    canCertifyContextAssignable = false;
                }
                else if (validationType is null)
                {
                    canCertifyContextAssignable = false;
                }
                else if (HaveSameGenericInstantiation(effectiveValueType, validationType))
                {
                    // Preserve the target's canonical representation when both types are
                    // known identical. Distinct alias instantiations can carry different
                    // deferred/structural shells even though they denote the same type; keeping
                    // the source shell here makes the enclosing object relation fail on an
                    // otherwise identical property.
                    effectiveValueType = validationType;
                }
                else if (!TypeRelations.IsAssignableToPropertyValue(effectiveValueType, targetProperty, validationType))
                {
                    // Suppressed member errors still make the whole-object proof unavailable.
                    canCertifyContextAssignable = false;
                    if (effectiveReportMemberErrors)
                    {
                        var displayedValueType = GetFreshLiteralRelationDisplayType(
                            effectiveValueType,
                            validationType,
                            valueExpression);
                        if (duplicateSpans is not null)
                        {
                            foreach (var occurrence in duplicateSpans)
                            {
                                ReportRelationFailure(
                                    displayedValueType,
                                    validationType!,
                                    occurrence.Span,
                                    2322);
                            }
                        }
                        else
                        {
                            ReportRelationFailure(displayedValueType, validationType!, nameSpan, 2322);
                        }

                        hadError = true;
                        // The property mismatch was already reported at the property; continuing
                        // with the contextual type matches upstream elaboration, which suppresses
                        // a second outer argument/assignment diagnostic for the same property.
                        effectiveValueType = validationType!;
                    }
                    else
                    {
                        hasSuppressedMemberError = true;
                    }
                }
            }
            else if (targetType is not null)
            {
                canCertifyContextAssignable = false;
                if (valueResult.HadError)
                {
                    hadError = true;
                }
                else if (HaveSameGenericInstantiation(effectiveValueType, targetType))
                {
                    effectiveValueType = targetType;
                }
                else if (!TypeRelations.IsAssignableTo(effectiveValueType, targetType))
                {
                    if (effectiveReportMemberErrors)
                    {
                        var displayedValueType = GetFreshLiteralRelationDisplayType(
                            effectiveValueType,
                            targetType,
                            valueExpression);
                        if (duplicateSpans is not null)
                        {
                            foreach (var occurrence in duplicateSpans)
                            {
                                ReportRelationFailure(
                                    displayedValueType,
                                    targetType,
                                    occurrence.Span,
                                    2322);
                            }
                        }
                        else
                        {
                            ReportRelationFailure(displayedValueType, targetType, nameSpan, 2322);
                        }

                        hadError = true;
                    }
                    else
                    {
                        hasSuppressedMemberError = true;
                    }
                }
            }
            else if (context is not null)
            {
                canCertifyContextAssignable = false;
                if (effectiveReportDirectExcessErrors && !SuppressComputedExcessPropertyReport(propertyName))
                {
                    (directExcessSpans ??= new Dictionary<string, TextSpan>(StringComparer.Ordinal)).TryAdd(
                        name,
                        duplicateSpans is not null ? duplicateSpans[0].Span : nameSpan);
                }
            }

            if (resolvedKey.IndexKind is null)
            {
                SetProperty(new TsProperty(
                    name,
                    effectiveValueType,
                    false,
                    inConstContext,
                    NameSpan: nameSpan,
                    IsObjectLiteralDirectProperty: true));
                if (propertySpans is not null)
                {
                    propertySpans.TryAdd(name, nameSpan);
                }

                if (resolvedKey.IsSymbolKey)
                {
                    (symbolPropertyNames ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
                }
            }
            else
            {
                switch (resolvedKey.IndexKind)
                {
                    case "number":
                        hasComputedNumberProperty = true;
                        (dynamicNumberValues ??= []).Add(effectiveValueType);
                        break;
                    case "symbol":
                        hasComputedSymbolProperty = true;
                        (dynamicSymbolValues ??= []).Add(effectiveValueType);
                        break;
                    default:
                        hasComputedStringProperty = true;
                        (dynamicStringValues ??= []).Add(effectiveValueType);
                        break;
                }
            }
        }

        TsType UnionOrSingle(List<TsType> types) => types.Count switch
        {
            0 => PrimitiveType.Undefined,
            1 => types[0],
            _ => new UnionType(types),
        };

        IReadOnlyList<IndexSignatureType>? BuildObjectLiteralIndexSignatures(IReadOnlyList<TsProperty> objectProperties)
        {
            if (!hasComputedStringProperty && !hasComputedNumberProperty && !hasComputedSymbolProperty)
            {
                return null;
            }

            var signatures = new List<IndexSignatureType>(3);
            if (hasComputedStringProperty)
            {
                var values = new List<TsType>();
                foreach (var property in objectProperties)
                {
                    if (symbolPropertyNames?.Contains(property.Name) != true)
                    {
                        values.Add(property.Type);
                    }
                }

                if (dynamicStringValues is not null)
                {
                    values.AddRange(dynamicStringValues);
                }

                if (dynamicNumberValues is not null)
                {
                    values.AddRange(dynamicNumberValues);
                }

                signatures.Add(new IndexSignatureType(PrimitiveType.String, UnionOrSingle(values)));
            }

            if (hasComputedNumberProperty)
            {
                var values = new List<TsType>();
                foreach (var property in objectProperties)
                {
                    if (IsNumericPropertyName(property.Name))
                    {
                        values.Add(property.Type);
                    }
                }

                if (dynamicNumberValues is not null)
                {
                    values.AddRange(dynamicNumberValues);
                }

                signatures.Add(new IndexSignatureType(PrimitiveType.Number, UnionOrSingle(values)));
            }

            if (hasComputedSymbolProperty)
            {
                var values = new List<TsType>();
                foreach (var property in objectProperties)
                {
                    if (symbolPropertyNames?.Contains(property.Name) == true)
                    {
                        values.Add(property.Type);
                    }
                }

                if (dynamicSymbolValues is not null)
                {
                    values.AddRange(dynamicSymbolValues);
                }

                signatures.Add(new IndexSignatureType(PrimitiveType.Symbol, UnionOrSingle(values)));
            }

            return signatures;
        }

        for (var elementIndex = 0; elementIndex < literal.Properties.Count; elementIndex++)
        {
            var element = literal.Properties[elementIndex];
            switch (element)
            {
                case PropertyAssignmentSyntax property:
                    CheckComputedPropertyName(property.Name);
                    if (property.Name is ComputedPropertyNameSyntax)
                    {
                        canCertifyContextAssignable = false;
                    }

                    string? propertyDuplicateKey = null;
                    if (hasDuplicatePropertyNames &&
                        !TryGetObjectLiteralGrammarPropertyName(property.Name, out propertyDuplicateKey))
                    {
                        propertyDuplicateKey = null;
                    }

                    CheckProperty(
                        elementIndex,
                        property.Name,
                        property.Initializer,
                        property.Name.Span,
                        ResolveObjectLiteralKey(property.Name),
                        propertyDuplicateKey);
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    var shorthandType = ResolveIdentifierForProperty(shorthand.Name);
                    var targetProperty = context?.Properties.FirstOrDefault(property => property.Name == shorthand.Name.Value);
                    if (targetProperty is null)
                    {
                        canCertifyContextAssignable = false;
                    }

                    var targetType = targetProperty is not null
                        ? GetContextualPropertyType(targetProperty)
                        : context?.GetIndexValueType(PrimitiveType.String) ?? context?.IndexValueType;
                    var validationType = targetProperty is not null
                        ? GetAssignablePropertyType(targetProperty)
                        : targetType;
                    var effectiveShorthandType = inConstContext
                        ? GetRegularTypeOfLiteralType(shorthandType)
                        : targetType is not null && ShouldPreserveLiteral(targetType)
                            ? shorthandType
                        : targetType is not null
                            ? WidenType(shorthandType)
                            : shorthandType;
                    var shorthandOverwritten = WillBeOverwritten(elementIndex, shorthand.Name.Value);
                    List<(int Index, TextSpan Span)>? shorthandDuplicateSpans = null;
                    var shorthandDeferredDuplicate = false;
                    if (hasDuplicatePropertyNames &&
                        duplicateOccurrences is not null &&
                        TryGetObjectLiteralGrammarPropertyName(shorthand.Name, out var shorthandDuplicateKey) &&
                        duplicateOccurrences.TryGetValue(shorthandDuplicateKey, out var shorthandOccurrences) &&
                        shorthandOccurrences.Count > 1)
                    {
                        if (shorthandOccurrences[^1].Index == elementIndex)
                        {
                            shorthandDuplicateSpans = shorthandOccurrences;
                        }
                        else
                        {
                            shorthandDeferredDuplicate = true;
                        }
                    }

                    if (shorthandOverwritten || shorthandDeferredDuplicate)
                    {
                        canCertifyContextAssignable = false;
                    }
                    else if (targetProperty is not null)
                    {
                        if (validationType is null)
                        {
                            canCertifyContextAssignable = false;
                        }
                        else if (HaveSameGenericInstantiation(effectiveShorthandType, validationType))
                        {
                            effectiveShorthandType = validationType;
                        }
                        else if (!TypeRelations.IsAssignableToPropertyValue(effectiveShorthandType, targetProperty, validationType))
                        {
                            canCertifyContextAssignable = false;
                            if (effectiveReportMemberErrors)
                            {
                                if (shorthandDuplicateSpans is not null)
                                {
                                    foreach (var occurrence in shorthandDuplicateSpans)
                                    {
                                        ReportRelationFailure(
                                            effectiveShorthandType,
                                            validationType!,
                                            occurrence.Span,
                                            2322);
                                    }
                                }
                                else
                                {
                                    ReportRelationFailure(
                                        effectiveShorthandType,
                                        validationType!,
                                        shorthand.Name.Span,
                                        2322);
                                }

                                hadError = true;
                                effectiveShorthandType = validationType!;
                            }
                            else
                            {
                                hasSuppressedMemberError = true;
                            }
                        }
                    }
                    else if (targetType is not null)
                    {
                        canCertifyContextAssignable = false;
                        if (HaveSameGenericInstantiation(effectiveShorthandType, targetType))
                        {
                            effectiveShorthandType = targetType;
                        }
                        else if (!TypeRelations.IsAssignableTo(effectiveShorthandType, targetType))
                        {
                            if (effectiveReportMemberErrors)
                            {
                                if (shorthandDuplicateSpans is not null)
                                {
                                    foreach (var occurrence in shorthandDuplicateSpans)
                                    {
                                        ReportRelationFailure(
                                            effectiveShorthandType,
                                            targetType,
                                            occurrence.Span,
                                            2322);
                                    }
                                }
                                else
                                {
                                    ReportRelationFailure(
                                        effectiveShorthandType,
                                        targetType,
                                        shorthand.Name.Span,
                                        2322);
                                }

                                hadError = true;
                            }
                            else
                            {
                                hasSuppressedMemberError = true;
                            }
                        }
                    }
                    else if (context is not null)
                    {
                        canCertifyContextAssignable = false;
                        if (effectiveReportDirectExcessErrors)
                        {
                            (directExcessSpans ??= new Dictionary<string, TextSpan>(StringComparer.Ordinal))
                                .TryAdd(
                                    shorthand.Name.Value,
                                    shorthandDuplicateSpans is not null
                                        ? shorthandDuplicateSpans[0].Span
                                        : shorthand.Name.Span);
                        }
                    }

                    SetProperty(new TsProperty(
                        shorthand.Name.Value,
                        effectiveShorthandType,
                        false,
                        inConstContext,
                        NameSpan: shorthand.Name.Span,
                        IsObjectLiteralDirectProperty: true));
                    if (propertySpans is not null)
                    {
                        propertySpans.TryAdd(shorthand.Name.Value, shorthand.Name.Span);
                    }

                    break;
                case MethodDeclarationSyntax method:
                    {
                        canCertifyContextAssignable = false;
                        CheckComputedPropertyName(method.Name);
                        var methodName = GetPropertyName(method.Name);
                        var contextualMethodProperty = context?.Properties.FirstOrDefault(property => property.Name == methodName);
                        var contextualMethodType = contextualMethodProperty is not null
                            ? FindContextualMethodFunctionType(contextualMethodProperty.Type, method)
                            : null;
                        if (contextualMethodType is not null && context is not null)
                        {
                            // The object literal's contextual interface is the receiver for
                            // polymorphic `this` in a method signature such as `use(): this`.
                            contextualMethodType = (FunctionType)TypeRelations.SubstituteThis(
                                contextualMethodType,
                                context);
                        }
                        var methodEnvironment = _resolver.CreateTypeArgumentMap(method.TypeParameters, CurrentTypeEnvironment);
                        var runtimeMethodParameters = TypeResolver.GetRuntimeParameters(method.Parameters);
                        var methodValueBindings = TypeResolver.CreateTypeQueryBindings();
                        var methodParameters = new ParameterType[runtimeMethodParameters.Count];
                        for (var i = 0; i < runtimeMethodParameters.Count; i++)
                        {
                            var contextualParameter = contextualMethodType is not null && i < contextualMethodType.Parameters.Count
                                ? contextualMethodType.Parameters[i]
                                : null;
                            methodParameters[i] = _resolver.ResolveParameterWithTypeQueryBindings(
                                runtimeMethodParameters[i],
                                methodEnvironment,
                                methodValueBindings,
                                reportUnusedRenames: method.Body is null,
                                contextualParameter,
                                inheritContextualModifiersWhenAnnotated: true);
                        }
                        TypePredicateInfo? methodTypePredicate = null;
                        TsType? explicitReturnType = null;
                        if (method.ReturnType is TypePredicateSyntax typePredicate)
                        {
                            methodTypePredicate = TypePredicateInfo.FromSyntax(
                                typePredicate,
                                typePredicate.Type is null
                                    ? null
                                    : _resolver.ResolveTypeWithTypeQueryBindings(typePredicate.Type, methodEnvironment, methodValueBindings));
                            explicitReturnType = typePredicate.IsAsserts ? PrimitiveType.Void : PrimitiveType.Boolean;
                        }
                        else if (method.ReturnType is not null)
                        {
                            explicitReturnType = _resolver.ResolveTypeWithTypeQueryBindings(
                                method.ReturnType,
                                methodEnvironment,
                                methodValueBindings);
                        }

                        var methodReturnType = CheckObjectLiteralMethodBody(
                            method,
                            contextualMethodType,
                            runtimeMethodParameters,
                            methodParameters,
                            methodEnvironment,
                            explicitReturnType,
                            contextualThisType);
                        var methodTypeParameters = TypeResolver.GetTypeParameters(methodEnvironment, method.TypeParameters);
                        var methodFunctionType = new FunctionType(
                            methodParameters,
                            methodReturnType,
                            typeParameters: methodTypeParameters,
                            typePredicate: methodTypePredicate);
                        AttachNonNullReturnMetadata(methodFunctionType, method.ReturnType, methodTypeParameters);
                        AttachNestedNonNullReturnMetadata(methodReturnType, method.ReturnType);

                        if (!WillBeOverwritten(elementIndex, methodName))
                        {
                            if (contextualMethodProperty is not null)
                            {
                                var contextualValidationType = GetAssignablePropertyType(contextualMethodProperty);
                                if (context is not null)
                                {
                                    contextualValidationType = TypeRelations.SubstituteThis(
                                        contextualValidationType,
                                        context);
                                }
                                if (!TypeRelations.IsAssignableTo(methodFunctionType, contextualValidationType))
                                {
                                    if (effectiveReportMemberErrors)
                                    {
                                        ReportRelationFailure(methodFunctionType, contextualValidationType, method.Name.Span, 2322);
                                        hadError = true;
                                    }
                                    else
                                    {
                                        hasSuppressedMemberError = true;
                                    }
                                }
                            }
                            else
                            {
                                var contextualTargetType = context?.GetIndexValueType(PrimitiveType.String) ?? context?.IndexValueType;
                                if (contextualTargetType is not null)
                                {
                                    if (!TypeRelations.IsAssignableTo(methodFunctionType, contextualTargetType))
                                    {
                                        if (effectiveReportMemberErrors)
                                        {
                                            ReportRelationFailure(methodFunctionType, contextualTargetType, method.Name.Span, 2322);
                                            hadError = true;
                                        }
                                        else
                                        {
                                            hasSuppressedMemberError = true;
                                        }
                                    }
                                }
                                else if (context is not null && effectiveReportDirectExcessErrors)
                                {
                                    (directExcessSpans ??= new Dictionary<string, TextSpan>(StringComparer.Ordinal))
                                        .TryAdd(methodName, method.Name.Span);
                                }
                            }
                        }

                        SetProperty(new TsProperty(
                            methodName,
                            methodFunctionType,
                            method.IsOptional,
                            inConstContext,
                            NameSpan: method.Name.Span,
                            IsObjectLiteralDirectProperty: true,
                            IsMethod: true));
                        if (propertySpans is not null)
                        {
                            propertySpans.TryAdd(methodName, method.Name.Span);
                        }

                        break;
                    }
                case GetAccessorDeclarationSyntax getter:
                    canCertifyContextAssignable = false;
                    CheckComputedPropertyName(getter.Name);
                    var getterName = GetPropertyName(getter.Name);
                    var shouldCheckGetter = _checkedObjectLiteralGetters.Add(getter);
                    if (shouldCheckGetter)
                    {
                        CheckObjectLiteralGetterDiagnostics(getter);
                    }

                    var getterType = getter.ReturnType is null
                        ? PrimitiveType.Any
                        : _resolver.ResolveType(getter.ReturnType, CurrentTypeEnvironment);
                    if (shouldCheckGetter && getter.Body is not null)
                    {
                        CheckObjectLiteralAccessorBody(
                            getter.Name,
                            getter.Modifiers,
                            getter.Span,
                            getter.Parameters,
                            getter.ReturnType,
                            getter.Body,
                            contextualThisType,
                            isSetter: false,
                            out var checkedGetter);
                        if (checkedGetter is not null)
                        {
                            getterType = checkedGetter.ReturnType;
                        }
                    }
                    SetProperty(new TsProperty(
                        getterName,
                        getterType,
                        false,
                        true,
                        NameSpan: getter.Name.Span,
                        IsObjectLiteralDirectProperty: true));
                    if (propertySpans is not null)
                    {
                        propertySpans.TryAdd(getterName, getter.Name.Span);
                    }

                    break;
                case SetAccessorDeclarationSyntax setter:
                    canCertifyContextAssignable = false;
                    CheckComputedPropertyName(setter.Name);
                    var setterName = GetPropertyName(setter.Name);
                    var hasPairedGetter = literal.Properties
                        .OfType<GetAccessorDeclarationSyntax>()
                        .Any(getter => GetPropertyName(getter.Name) == setterName);
                    if (!hasPairedGetter &&
                        NoImplicitAny &&
                        (setter.Parameters.Count == 0 || setter.Parameters[0].Type is null))
                    {
                        Report(setter.Name.Span, 7032, DiagnosticMessages.Format(7032, setterName));
                    }
                    if (setter.Body is not null && _checkedObjectLiteralSetters.Add(setter))
                    {
                        CheckObjectLiteralAccessorBody(
                            setter.Name,
                            setter.Modifiers,
                            setter.Span,
                            setter.Parameters,
                            setter.ReturnType,
                            setter.Body,
                            contextualThisType,
                            isSetter: true,
                            out _);
                    }
                    if (!properties.Any(existing => existing.Name == setterName))
                    {
                        SetProperty(new TsProperty(
                            setterName,
                            PrimitiveType.Undefined,
                            false,
                            false,
                            NameSpan: setter.Name.Span,
                            IsObjectLiteralDirectProperty: true));
                    }

                    if (propertySpans is not null)
                    {
                        propertySpans.TryAdd(setterName, setter.Name.Span);
                    }

                    break;
                case SpreadAssignmentSyntax spread:
                    canCertifyContextAssignable = false;
                    var spreadType = spreadTypes is not null && spreadTypes.TryGetValue(spread, out var precomputedSpreadType)
                        ? precomputedSpreadType
                        : TypeRelations.Materialize(CheckObjectSpreadExpression(spread.Expression));
                    if (spreadProperties is not null &&
                        spreadProperties.TryGetValue(spread, out var spreadProps) &&
                        spreadProps is not null)
                    {
                        foreach (var spreadProperty in spreadProps)
                        {
                            // TS2783 applies only when a spread overwrites an explicit property written
                            // earlier in the literal. Spread-over-spread is intentional and must not
                            // manufacture an error with an empty/default source span.
                            if (propertySpans is not null &&
                                propertySpans.Remove(spreadProperty.Name, out var existingSpan) &&
                                !spreadProperty.IsOptional &&
                                reportSpreadOverwriteErrors)
                            {
                                Report(existingSpan, 2783, DiagnosticMessages.Format(2783, spreadProperty.Name));
                            }

                            directExcessSpans?.Remove(spreadProperty.Name);
                            MergeSpreadProperty(spreadProperty with { IsObjectLiteralDirectProperty = false });
                        }
                    }
                    // Provenance: pinned typescript-go internal/checker/checker.go
                    // getSpreadType distributes a union operand over every object or
                    // intersection constituent, whether or not it has a discriminant.
                    else if (!hasSpreadAny &&
                        spreadType is UnionType spreadUnion &&
                        spreadUnion.Types.All(static member =>
                            TypeRelations.Materialize(member) is ObjectType or IntersectionType))
                    {
                        spreadUnionMembers ??= [];
                        spreadUnionMembers.AddRange(spreadUnion.Types);
                    }
                    else if (!hasSpreadAny &&
                             IsGenericObjectSpreadSource(spreadType))
                    {
                        // Provenance: pinned internal/checker/checker.go getSpreadType keeps
                        // generic object operands in an intersection instead of flattening them
                        // into concrete properties that may be unavailable while mapped members
                        // are still deferred.
                        genericSpreadTypes ??= [];
                        genericSpreadTypes.Add(spreadType);
                    }

                    break;
            }
        }

        if (hasSpreadAny)
        {
            return new ContextCheckResult(PrimitiveType.Any, hadError);
        }

        TsType resultType;
        if (spreadUnionMembers is null)
        {
            resultType = new ObjectType(
                null,
                () => properties,
                indexSignatures: BuildObjectLiteralIndexSignatures(properties))
            {
                IsFreshLiteral = true,
                OriginatesFromObjectLiteral = true,
                ContainsSpread = hasSpread,
            };
        }
        else
        {
            var explicitProperties = properties.ToArray();
            var variants = new List<TsType>(spreadUnionMembers.Count);
            foreach (var member in spreadUnionMembers)
            {
                var variantProperties = new List<TsProperty>();
                CollectObjectSpreadProperties(member, variantProperties);
                foreach (var explicitProperty in explicitProperties)
                {
                    var existing = variantProperties.FindIndex(candidate => candidate.Name == explicitProperty.Name);
                    if (existing >= 0)
                    {
                        variantProperties[existing] = explicitProperty;
                    }
                    else
                    {
                        variantProperties.Add(explicitProperty);
                    }
                }

                variants.Add(new ObjectType(
                    null,
                    () => variantProperties,
                    indexSignatures: BuildObjectLiteralIndexSignatures(variantProperties))
                {
                    IsFreshLiteral = true,
                    OriginatesFromObjectLiteral = true,
                    ContainsSpread = hasSpread,
                });
            }

            resultType = variants.Count == 0
                ? new ObjectType(
                    null,
                    () => properties,
                    indexSignatures: BuildObjectLiteralIndexSignatures(properties))
                {
                    IsFreshLiteral = true,
                    OriginatesFromObjectLiteral = true,
                    ContainsSpread = hasSpread,
                }
                : variants.Count == 1
                    ? variants[0]
                    : new UnionType(variants);
        }

        if (genericSpreadTypes is not null)
        {
            resultType = properties.Count == 0 &&
                spreadUnionMembers is null &&
                genericSpreadTypes.Count == 1
                ? genericSpreadTypes[0]
                : new IntersectionType([resultType, .. genericSpreadTypes]);
        }

        // Provenance: pinned typescript-go 89d5d5b internal/checker/relater.go
        // hasExcessProperties / shouldCheckAsExcessProperty. Only explicit literal
        // properties that survive later spreads are checked as excess, and the first
        // excess property is reported unless a known-property mismatch already failed.
        if (context is not null &&
            effectiveReportDirectExcessErrors &&
            !hadError &&
            !hasSuppressedMemberError &&
            !IsEmptyExcessPropertyTarget(context) &&
            directExcessSpans is not null &&
            directExcessSpans.Count > 0)
        {
            foreach (var property in properties)
            {
                if (directExcessSpans.TryGetValue(property.Name, out var excessSpan))
                {
                    // Provenance: pinned typescript-go reportExcessPropertyError uses the
                    // declaration-name text (quotes/brackets preserved), not the normalized key.
                    var excessName = _sourceFile.Source.ToString(excessSpan);
                    Report(
                        excessSpan,
                        2353,
                        DiagnosticMessages.Format(
                            2353,
                            excessName.Length == 0 ? property.Name : excessName,
                            context.DisplayName));
                    hadError = true;
                    break;
                }
            }
        }

        var isCertifiedAssignableToContext =
            canCertifyContextAssignable &&
            context is not null &&
            !hadError &&
            properties.Count == context.Properties.Count &&
            resultType is ObjectType { IsFreshLiteral: true } &&
            spreadUnionMembers is null &&
            genericSpreadTypes is null;
        return new ContextCheckResult(resultType, hadError, isCertifiedAssignableToContext);
    }

    // Provenance: pinned typescript-go internal/checker/relater.go hasExcessProperties and
    // internal/checker/checker.go isEmptyObjectType. Ordinary object literal excess-property
    // checks are skipped for empty object/interface/mapped/utility targets and for the global
    // Object supertype. Generic mapped proxies remain targets for excess checks.
    private static bool IsEmptyExcessPropertyTarget(ObjectType target)
    {
        if (target.IsContextualMappedObject ||
            target.IsUnresolvedMappedProxy ||
            target.MappedIntersectionSource is not null)
        {
            return false;
        }

        if (target.Name == "Object" &&
            (target.GenericSymbol is null ||
             target.GenericSymbol is InterfaceSymbol { Resolver.PreferLibraryTypes: true }))
        {
            return true;
        }

        return target.Properties.Count == 0 &&
            target.IndexSignatures.Count == 0 &&
            target.CallSignatures.Count == 0 &&
            target.ConstructSignatures.Count == 0 &&
            target.IndexValueType is null &&
            target.ArrayElementType is null &&
            !target.IsArrayDerived;
    }

    private static bool HasDirectObjectLiteralCertificateElements(ObjectLiteralExpressionSyntax literal)
    {
        for (var index = 0; index < literal.Properties.Count; index++)
        {
            switch (literal.Properties[index])
            {
                case PropertyAssignmentSyntax { Name: not ComputedPropertyNameSyntax }:
                case ShorthandPropertyAssignmentSyntax { Initializer: null, HasEqualsToken: false }:
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    private static bool IsObjectLiteralContextCertificateTarget(ObjectType context)
    {
        if (context.IsFreshLiteral ||
            context.IsSyntheticOverloadHolder ||
            context.IsMaterializedMappedType ||
            context.IsUnresolvedMappedProxy ||
            context.IsContextualMappedObject ||
            context.SourceMappedType is not null ||
            context.MappedIntersectionSource is not null ||
            context.ArrayElementType is not null ||
            context.IsArrayDerived ||
            context.IndexValueType is not null ||
            context.AliasDisplayName is not null ||
            context.InstantiationIdentity is not null ||
            context.GenericArguments is { Count: > 0 } ||
            context.TypeArguments is { Count: > 0 })
        {
            return false;
        }

        if (context.GenericSymbol is InterfaceSymbol interfaceSymbol)
        {
            foreach (var declaration in interfaceSymbol.AllDeclarations)
            {
                if (declaration.Declaration.TypeParameters.Count > 0)
                {
                    return false;
                }
            }
        }
        else if (context.GenericSymbol is not null || context.Name is not null)
        {
            // Named non-interface objects (classes, namespaces, and static constructors)
            // carry nominal or callable-member semantics beyond this direct proof. Anonymous
            // object types and aliases of them retain a null Name and remain eligible.
            return false;
        }

        if (context.IndexSignatures.Count != 0 ||
            context.CallSignatures.Count != 0 ||
            context.ConstructSignatures.Count != 0)
        {
            return false;
        }

        foreach (var property in context.Properties)
        {
            if (!IsObjectLiteralContextCertificatePropertyType(property.Type))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsObjectLiteralContextCertificatePropertyType(TsType rawType, int depth = 0)
    {
        if (depth > 16 || rawType.InstantiationIdentity is not null)
        {
            return false;
        }

        // Work from the target property's resolved representation without materializing
        // deferred, mapped, conditional, or generic wrapper identities. The whole-object
        // relation binds `this` through the same raw property type, so restricting this shape
        // also rules out receiver-dependent property targets.
        return rawType switch
        {
            PrimitiveType or LiteralType or EnumType or OpaqueType => true,
            ArrayType array => IsObjectLiteralContextCertificatePropertyType(array.ElementType, depth + 1),
            TupleType tuple => tuple.ElementTypes.All(element =>
                IsObjectLiteralContextCertificatePropertyType(element, depth + 1)),
            UnionType union => union.Types.Count > 0 && union.Types.All(member =>
                IsObjectLiteralContextCertificatePropertyType(member, depth + 1)),
            _ => false,
        };
    }

    private static bool IsCertifiedObjectLiteralMatch(ObjectLiteralExpressionSyntax literal, ObjectType context)
    {
        var propertyCount = context.Properties.Count;
        if (propertyCount == 0 || propertyCount > 64 ||
            literal.Properties.Count != propertyCount ||
            !IsObjectLiteralContextCertificateTarget(context))
        {
            return false;
        }

        ulong seen = 0;
        foreach (var element in literal.Properties)
        {
            if (element is not PropertyAssignmentSyntax
                {
                    Name: IdentifierNameSyntax identifier,
                } assignment)
            {
                return false;
            }

            var targetIndex = -1;
            for (var i = 0; i < propertyCount; i++)
            {
                if (IdentifierNameEquals(identifier, context.Properties[i].Name))
                {
                    targetIndex = i;
                    break;
                }
            }

            var bit = targetIndex >= 0 ? 1UL << targetIndex : 0;
            if (targetIndex < 0 || (seen & bit) != 0 ||
                !IsCertifiedLiteralValue(assignment.Initializer, context.Properties[targetIndex].Type, 0))
            {
                return false;
            }

            seen |= bit;
        }

        return seen == (propertyCount == 64 ? ulong.MaxValue : (1UL << propertyCount) - 1);
    }

    private static bool IdentifierNameEquals(IdentifierNameSyntax identifier, string expected)
    {
        var span = identifier.Span;
        if (span.Length != expected.Length)
        {
            return false;
        }

        var bytes = identifier.Source.Slice(span);
        for (var i = 0; i < bytes.Length; i++)
        {
            var value = bytes[i];
            if (value == (byte)'\\' || value >= 0x80)
            {
                return string.Equals(identifier.Value, expected, StringComparison.Ordinal);
            }

            if (value != expected[i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsCertifiedLiteralValue(ExpressionSyntax expression, TsType rawType, int depth)
    {
        if (depth > 16)
        {
            return false;
        }

        return rawType switch
        {
            PrimitiveType { DisplayName: "string" } =>
                expression is LiteralExpressionSyntax
                {
                    Kind: SyntaxKind.StringLiteralExpression,
                },
            PrimitiveType { DisplayName: "number" } => expression is
                LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } or
                PrefixUnaryExpressionSyntax
                {
                    OperatorToken: SyntaxKind.PlusToken or SyntaxKind.MinusToken,
                    Operand: LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression },
                },
            PrimitiveType { DisplayName: "boolean" } => expression is LiteralExpressionSyntax
            {
                Kind: SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression,
            },
            ArrayType array when expression is ArrayLiteralExpressionSyntax literal =>
                AreCertifiedLiteralValues(literal.Elements, array.ElementType, depth + 1),
            _ => false,
        };
    }

    private static bool AreCertifiedLiteralValues(
        IReadOnlyList<ExpressionSyntax> elements,
        TsType elementType,
        int depth)
    {
        for (var i = 0; i < elements.Count; i++)
        {
            if (!IsCertifiedLiteralValue(elements[i], elementType, depth))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryCollectPureObjectSpreadProperties(TsType rawType, out List<TsProperty> properties)
    {
        var collected = new List<TsProperty>();
        if (!TryCollect(rawType, collected))
        {
            if (!TryCollectOptionalObjectUnion(rawType, out properties))
            {
                properties = [];
                return false;
            }

            return true;
        }

        properties = collected;
        return true;

        static bool TryCollectOptionalObjectUnion(TsType raw, out List<TsProperty> optionalProperties)
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // tryMergeUnionOfObjectTypeAndEmptyObject. Spreading an object-or-nullish union
            // drops empty constituents and makes the surviving object's properties optional.
            optionalProperties = [];
            if (TypeRelations.Materialize(raw) is not UnionType union)
            {
                return false;
            }

            TsType? spreadObject = null;
            foreach (var rawMember in union.Types)
            {
                var member = TypeRelations.Materialize(rawMember);
                if (member is PrimitiveType { DisplayName: "null" or "undefined" } ||
                    IsEmptyObjectType(member))
                {
                    continue;
                }

                if (member is not (ObjectType or IntersectionType) || spreadObject is not null)
                {
                    return false;
                }

                spreadObject = member;
            }

            if (spreadObject is null)
            {
                return false;
            }

            CollectObjectSpreadProperties(spreadObject, optionalProperties);
            for (var i = 0; i < optionalProperties.Count; i++)
            {
                optionalProperties[i] = optionalProperties[i] with { IsOptional = true };
            }

            return true;
        }

        static bool IsEmptyObjectType(TsType type) =>
            type is ObjectType
            {
                Name: null,
                IndexValueType: null,
                ArrayElementType: null,
                IsArrayDerived: false,
            } obj &&
            obj.Properties.Count == 0 &&
            obj.IndexSignatures.Count == 0 &&
            obj.CallSignatures.Count == 0 &&
            obj.ConstructSignatures.Count == 0;

        static bool TryCollect(TsType raw, List<TsProperty> target)
        {
            switch (TypeRelations.Materialize(raw))
            {
                case ObjectType { MappedIntersectionSource: not null }:
                case ObjectType { SourceMappedType: not null }:
                    return false;
                case ObjectType obj:
                    target.AddRange(obj.Properties.Where(IsSpreadableProperty));
                    return true;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        if (!TryCollect(member, target))
                        {
                            return false;
                        }
                    }

                    return true;
                default:
                    return false;
            }
        }
    }

    private TsType CheckObjectSpreadExpression(ExpressionSyntax expression)
    {
        _objectSpreadContextDepth++;
        try
        {
            return CheckExpression(expression);
        }
        finally
        {
            _objectSpreadContextDepth--;
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go isValidSpreadType.
    // Map type parameters to their base constraints, drop definitely-falsy union
    // constituents, then require any/object/non-primitive/instantiable-non-primitive or
    // a union/intersection whose remaining constituents are all valid spread types.
    private static bool IsValidObjectSpreadType(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        if (type is ErrorType || type.IsAny)
        {
            return true;
        }

        if (type is TypeParameterType parameter)
        {
            return parameter.Constraint is null ||
                IsValidObjectSpreadType(parameter.Constraint, depth + 1);
        }

        if (IsDefinitelyFalsySpreadConstituent(type))
        {
            return false;
        }

        if (type is UnionType union)
        {
            var sawConstituent = false;
            foreach (var member in union.Types)
            {
                if (IsDefinitelyFalsySpreadConstituent(TypeRelations.Materialize(member)))
                {
                    continue;
                }

                sawConstituent = true;
                if (!IsValidObjectSpreadType(member, depth + 1))
                {
                    return false;
                }
            }

            return sawConstituent;
        }

        if (type is IntersectionType intersection)
        {
            return intersection.Types.Count > 0 &&
                intersection.Types.All(member => IsValidObjectSpreadType(member, depth + 1));
        }

        var flags = TypeFlagsClassifier.GetFlags(type);
        return (flags & (
            TypeFlags.Any |
            TypeFlags.NonPrimitive |
            TypeFlags.Object |
            TypeFlags.InstantiableNonPrimitive)) != TypeFlags.None;
    }

    private static bool IsDefinitelyFalsySpreadConstituent(TsType type) => type switch
    {
        PrimitiveType { DisplayName: "null" or "undefined" or "void" } => true,
        LiteralType literal when literal.BaseType.DisplayName == "boolean" =>
            literal.Value == "false",
        LiteralType literal when literal.BaseType.DisplayName == "string" =>
            TypeOperations.Unquote(literal.Value).Length == 0,
        LiteralType literal when literal.BaseType.DisplayName == "number" =>
            double.TryParse(
                literal.Value,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var number) && number == 0,
        LiteralType literal when literal.BaseType.DisplayName == "bigint" =>
            TypeOperations.Unquote(literal.Value).TrimEnd('n') == "0",
        _ => false,
    };

    private static bool IsGenericObjectSpreadSource(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        return TypeRelations.Materialize(rawType) switch
        {
            TypeParameterType => true,
            MappedType => true,
            ObjectType { MappedIntersectionSource: not null } => true,
            ObjectType { SourceMappedType: not null } => true,
            IntersectionType intersection => intersection.Types.Any(member =>
                IsGenericObjectSpreadSource(member, depth + 1)),
            UnionType union => union.Types.Count > 0 &&
                union.Types.All(member => IsSpreadableObjectOrGenericSource(member, depth + 1)) &&
                union.Types.Any(member => IsGenericObjectSpreadSource(member, depth + 1)),
            _ => false,
        };

        static bool IsSpreadableObjectOrGenericSource(TsType member, int depth) =>
            TypeRelations.Materialize(member) switch
            {
                TypeParameterType or MappedType or ObjectType or IntersectionType => true,
                UnionType nested when depth <= 16 => nested.Types.Count > 0 &&
                    nested.Types.All(nestedMember => IsSpreadableObjectOrGenericSource(nestedMember, depth + 1)),
                _ => false,
            };
    }

    private void CheckObjectLiteralAccessorBody(
        NameSyntax name,
        SyntaxModifiers modifiers,
        TextSpan span,
        IReadOnlyList<ParameterSyntax> parameters,
        TypeSyntax? returnType,
        BlockSyntax body,
        TsType contextualThisType,
        bool isSetter,
        out FunctionType? checkedFunction)
    {
        var accessorName = name is IdentifierNameSyntax identifierName
            ? identifierName
            : new IdentifierNameSyntax(body.Source, name.Span);
        var function = new FunctionDeclarationSyntax(
            body.Source,
            span,
            modifiers,
            isGenerator: false,
            accessorName,
            [],
            parameters,
            returnType,
            body);
        checkedFunction = CheckFunctionDeclaration(
            function,
            CurrentTypeEnvironment,
            contextualType: null,
            thisType: contextualThisType,
            isMethod: true,
            allowThisType: true,
            allowThisTypeInBody: true,
            isSetter: isSetter);
    }

    // Provenance: ported from pinned typescript-go 89d5d5b internal/checker/checker.go
    // checkFunctionExpressionOrObjectLiteralMethod, contextuallyCheckFunctionExpressionOrObjectLiteralMethod,
    // getReturnTypeFromBody, and checkAllCodePathsInNonVoidFunctionReturnOrThrow. Object-literal
    // method bodies previously bound parameters and scanned only direct top-level return statements,
    // which skipped local declarations, control flow, nested functions, and annotated-return bodies.
    // Route them through the same block/flow/scope machinery as function declarations and arrows
    // while retaining contextual return typing, async return wrapping, and destructuring defaults.
    private TsType CheckObjectLiteralMethodBody(
        MethodDeclarationSyntax method,
        FunctionType? contextualMethodType,
        IReadOnlyList<ParameterSyntax> runtimeMethodParameters,
        IReadOnlyList<ParameterType> methodParameters,
        IReadOnlyDictionary<string, TsType> methodEnvironment,
        TsType? explicitReturnType,
        TsType? contextualThisType)
    {
        ReportDuplicateParameterNames(runtimeMethodParameters);
        if (method.Body is null)
        {
            return explicitReturnType ?? contextualMethodType?.ReturnType ?? PrimitiveType.Any;
        }

        ReportImplicitAnyParameters(
            method.Parameters,
            contextualMethodType,
            allowImplicitAnyDefaultInitializers: true,
            isObjectLiteralMethod: true);

        var isAsync = (method.Modifiers & SyntaxModifiers.Async) != 0 && !method.IsGenerator;
        var isGenerator = method.IsGenerator;
        var contextualReturnType = explicitReturnType is null ? contextualMethodType?.ReturnType : null;
        var declaredReturnType = explicitReturnType ?? contextualReturnType;
        var bodyReturnType = isAsync && declaredReturnType is not null
            ? UnwrapAwaitType(declaredReturnType)
            : declaredReturnType ?? PrimitiveType.Any;
        var asyncReturnType = isAsync && declaredReturnType is not null && IsPromiseReturnType(declaredReturnType)
            ? declaredReturnType
            : null;
        if (explicitReturnType is not null && isAsync && asyncReturnType is null)
        {
            Report(method.ReturnType!.Span, 1064, DiagnosticMessages.Format(1064, explicitReturnType.DisplayName));
        }

        // Mirrors CheckArrow's contextual collection: an unannotated method still infers its
        // return type from body returns, while contextual checking suppresses member mismatches
        // that are reported at the method property once the resulting signature is compared.
        var collectInferredReturns = explicitReturnType is null &&
            (contextualReturnType is null || !isAsync || contextualReturnType is not { IsAny: true });

        var explicitThisParameter = method.Parameters.Count > runtimeMethodParameters.Count &&
            method.Parameters[0].Name is IdentifierNameSyntax { Value: "this" }
            ? method.Parameters[0]
            : null;
        var explicitThisType = explicitThisParameter is not null
            ? explicitThisParameter.Type is not null
                ? _resolver.ResolveType(explicitThisParameter.Type, methodEnvironment)
                : PrimitiveType.Any
            : null;
        if (contextualThisType is not null && ContainsUnresolvedTypeParameter(contextualThisType))
        {
            // Generic call inference can check an object literal before its contextual
            // ThisType<T> has been instantiated. Avoid surfacing diagnostics on the open
            // inference variables; the literal's property checks still report concrete
            // errors against the surrounding parameter type.
            contextualThisType = PrimitiveType.Any;
        }

        var previousFlow = _flow;
        var previousReturn = _currentReturnType;
        var previousAsyncReturn = _currentAsyncReturnType;
        var previousContextualReturn = _currentReturnTypeIsContextual;
        var previousInferredReturn = _currentReturnTypeWasInferred;
        var previousHasReturn = _hasReturnValue;
        var previousThis = _currentThisType;
        var previousConstructorWritablePropertyNames = _constructorWritablePropertyNames;
        var previousStaticBlockClass = _currentStaticBlockClass;
        var previousStaticBlockControlContext = _inStaticBlockControlContext;
        var previousEnumMemberInitializerContext = _inEnumMemberInitializerContext;
        var previousInGenerator = _inGeneratorFunction;
        var previousGeneratorHasReturnType = _currentGeneratorHasReturnType;
        var previousInAsyncFunction = _inAsyncFunction;
        var previousNewTargetType = _currentNewTargetType;

        var body = method.Body;
        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        var methodScope = _localScopes.Peek();
        var methodFlow = new FlowState();
        if (explicitThisType is not null)
        {
            BindObjectLiteralMethodParameterPattern(
                method.Parameters[0].Name,
                explicitThisType,
                methodScope,
                methodFlow,
                hasExplicitTypeAnnotation: method.Parameters[0].Type is not null);
        }

        for (var parameterIndex = 0; parameterIndex < runtimeMethodParameters.Count; parameterIndex++)
        {
            var contextualParameter = contextualMethodType is not null && parameterIndex < contextualMethodType.Parameters.Count
                ? contextualMethodType.Parameters[parameterIndex]
                : null;
            var parameterType = ResolveFunctionBodyParameterType(
                runtimeMethodParameters[parameterIndex],
                methodParameters[parameterIndex],
                contextualParameter,
                methodEnvironment);
            BindObjectLiteralMethodParameterPattern(
                runtimeMethodParameters[parameterIndex].Name,
                parameterType,
                methodScope,
                methodFlow,
                hasExplicitTypeAnnotation: runtimeMethodParameters[parameterIndex].Type is not null);
            if (runtimeMethodParameters[parameterIndex].Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
            {
                CheckBindingPatternExpressions(
                    runtimeMethodParameters[parameterIndex].Name,
                    runtimeMethodParameters[parameterIndex].Type is not null ? parameterType : null,
                    checkDefaults: true);
            }
        }

        // Object-literal methods are non-arrow functions and own a runtime `arguments` binding.
        methodScope.TryAdd(
            "arguments",
            new ValueSymbol("arguments", method.Name.Span)
            {
                IsTypeResolved = false,
                DeferredTypeResolver = ResolveImplicitArgumentsType,
            });

        SeedCapturedMethodFlow(methodFlow, previousFlow);

        PushBlockScopes(body, isFunctionBody: true);
        Dictionary<VariableDeclarationSyntax, ValueSymbol> hoisted;
        try
        {
            hoisted = HoistFunctionScope(body, methodScope, methodEnvironment);
        }
        catch
        {
            PopBlockScopes();
            _localScopes.Pop();
            throw;
        }

        ReportFunctionBodyEnumScopeConflicts(body, methodScope);
        _hoistedDeclarationScopes.Push(hoisted);
        _typeEnvironments.Push(methodEnvironment);
        ReturnTypeCollector? returnTypeCollector = null;
        if (collectInferredReturns)
        {
            returnTypeCollector = new ReturnTypeCollector();
            _returnTypeCollectors.Push(returnTypeCollector);
        }

        try
        {
            _flow = methodFlow;
            SeedCapturedParameterNarrowings(
                previousFlow,
                methodFlow,
                methodScope,
                method.Span,
                hoisted.Values);
            _currentThisType = explicitThisType ?? contextualThisType ?? previousThis;
            _currentReturnType = bodyReturnType;
            _currentAsyncReturnType = asyncReturnType;
            _currentReturnTypeIsContextual = explicitReturnType is null && contextualReturnType is not null;
            _currentReturnTypeWasInferred = collectInferredReturns;
            _inGeneratorFunction = isGenerator;
            _currentGeneratorHasReturnType = isGenerator && method.ReturnType is not null;
            _inAsyncFunction = (method.Modifiers & SyntaxModifiers.Async) != 0;
            _currentNewTargetType = null;
            _constructorWritablePropertyNames = null;
            _currentStaticBlockClass = null;
            _inStaticBlockControlContext = false;
            _inEnumMemberInitializerContext = false;
            _hasReturnValue = false;
            _functionNestingDepth++;
            _nonArrowFunctionDepth++;
            _controlFlowNestingDepth++;
            _jumpContexts.Push(new JumpContext(JumpContextKind.FunctionBoundary));
            FlowResult bodyResult;
            try
            {
                bodyResult = CheckBlockContents(body);
                _flow = MergeStates(bodyResult.Normals) ?? new FlowState { IsUnreachable = true };
                if (!isGenerator &&
                    explicitReturnType is not null &&
                    !ReturnTypeAllowsMissingValue(method.ReturnType, bodyReturnType) &&
                    bodyResult.Normals.Count > 0)
                {
                    if (!_hasReturnValue)
                    {
                        if (ReturnTypeIsNever(bodyReturnType))
                        {
                            Report(
                                method.ReturnType!.Span,
                                2534,
                                DiagnosticMessages.Format(2534));
                        }
                        else
                        {
                            Report(
                                method.ReturnType?.Span ?? method.Name.Span,
                                2355,
                                DiagnosticMessages.Format(2355));
                        }
                    }
                    else
                    {
                        Report(method.ReturnType!.Span, 2366, DiagnosticMessages.Format(2366));
                    }
                }
            }
            finally
            {
                _jumpContexts.Pop();
                _functionNestingDepth--;
                _nonArrowFunctionDepth--;
                _controlFlowNestingDepth--;
            }

            if (explicitReturnType is not null)
            {
                return explicitReturnType;
            }

            var finalizedReturnType = !collectInferredReturns
                ? contextualReturnType ?? (isAsync ? WrapPromiseType(PrimitiveType.Any) : PrimitiveType.Any)
                : FinalizeInferredReturnType(
                    returnTypeCollector!,
                    hasReachableEnd: bodyResult.Normals.Count > 0,
                    contextualReturnType: contextualReturnType is null ? null : bodyReturnType,
                    isAsync: isAsync,
                    inferNeverForUnreachableEnd: true);
            if (NoImplicitReturns &&
                bodyResult.Normals.Count > 0 &&
                !IsUnwrappedInferredReturnTypeUndefinedVoidOrAny(finalizedReturnType, isAsync))
            {
                Report(method.Name.Span, 7030, DiagnosticMessages.Format(7030));
            }

            return finalizedReturnType;
        }
        finally
        {
            _flow = previousFlow;
            _currentThisType = previousThis;
            _currentReturnType = previousReturn;
            _currentAsyncReturnType = previousAsyncReturn;
            _currentReturnTypeIsContextual = previousContextualReturn;
            _currentReturnTypeWasInferred = previousInferredReturn;
            if (collectInferredReturns)
            {
                _returnTypeCollectors.Pop();
            }

            _hasReturnValue = previousHasReturn;
            _constructorWritablePropertyNames = previousConstructorWritablePropertyNames;
            _currentStaticBlockClass = previousStaticBlockClass;
            _inStaticBlockControlContext = previousStaticBlockControlContext;
            _inEnumMemberInitializerContext = previousEnumMemberInitializerContext;
            _inGeneratorFunction = previousInGenerator;
            _currentGeneratorHasReturnType = previousGeneratorHasReturnType;
            _inAsyncFunction = previousInAsyncFunction;
            _currentNewTargetType = previousNewTargetType;
            _typeEnvironments.Pop();
            _hoistedDeclarationScopes.Pop();
            PopBlockScopes();
            _localScopes.Pop();
        }
    }

    // Provenance: mirrors the binding pattern rules in Checker.cs BindParameterPatternCore,
    // with the default-initializer handling already used by BindTopLevelBindingPattern: a
    // binding element default removes undefined from the destructured property type (required
    // for exactOptionalPropertyTypes object destructuring defaults).
    private void BindObjectLiteralMethodParameterPattern(
        NameSyntax name,
        TsType type,
        Dictionary<string, ValueSymbol> scope,
        FlowState flow,
        bool hasExplicitTypeAnnotation = false)
    {
        var group = name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax
            ? CreateDestructuredBindingGroup(type)
            : null;
        BindObjectLiteralMethodParameterPatternCore(
            name,
            type,
            scope,
            flow,
            group,
            propertyPath: null,
            hasExplicitTypeAnnotation: hasExplicitTypeAnnotation);
    }

    private void BindObjectLiteralMethodParameterPatternCore(
        NameSyntax name,
        TsType type,
        Dictionary<string, ValueSymbol> scope,
        FlowState flow,
        DestructuredBindingGroup? group,
        string? propertyPath,
        bool hasExplicitTypeAnnotation = false)
    {
        if (name is ObjectBindingPatternSyntax objectPattern)
        {
            var keys = new ObjectDestructuringKey?[objectPattern.Elements.Count];
            var excludedKeys = new List<ObjectDestructuringKey>(objectPattern.Elements.Count);
            for (var index = 0; index < objectPattern.Elements.Count; index++)
            {
                var element = objectPattern.Elements[index];
                if (element.IsRest)
                {
                    continue;
                }

                var key = ResolveObjectDestructuringKey(element.PropertyName ?? element.Name);
                keys[index] = key;
                excludedKeys.Add(key);
            }

            for (var index = 0; index < objectPattern.Elements.Count; index++)
            {
                var element = objectPattern.Elements[index];
                TsType elementType;
                string? propertyName = null;
                if (element.IsRest)
                {
                    if (!IsValidObjectSpreadType(TypeRelations.Materialize(type)))
                    {
                        Report(element.Name.Span, 2700, DiagnosticMessages.Format(2700));
                    }
                    elementType = GetObjectRestType(type, excludedKeys);
                }
                else
                {
                    var key = keys[index]!.Value;
                    propertyName = key.PropertyName;
                    var hasDefault = element.Initializer is not null;
                    var allowMissingBinding = hasDefault &&
                        !hasExplicitTypeAnnotation &&
                        IsFreshObjectLiteralBindingType(type);
                    if (propertyName is not null)
                    {
                        CheckObjectDestructuringMemberAccessibility(
                            type,
                            propertyName,
                            element,
                            element.PropertyName?.Span ?? element.Name.Span);
                        if (!hasDefault || hasExplicitTypeAnnotation || !IsFreshObjectLiteralBindingType(type))
                        {
                            ReportMissingObjectDestructuringPropertyIfNeeded(type, key, key.ErrorSpan);
                        }
                    }
                    elementType = ResolveObjectBindingElementTypeForKey(
                        type,
                        key,
                        reportErrors: true,
                        allowMissing: allowMissingBinding,
                        diagnosticSpan: element.Name.Span);
                }

                if (element.Initializer is not null)
                {
                    elementType = ApplyBindingDefaultType(
                        elementType,
                        element.Initializer,
                        hasExplicitTypeAnnotation,
                        preserveLiteral: false);
                }

                var isNestedPattern = element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax;
                BindObjectLiteralMethodParameterPatternCore(
                    element.Name,
                    elementType,
                    scope,
                    flow,
                    isNestedPattern || element.Initializer is not null ? null : group,
                    isNestedPattern || propertyName is null
                        ? null
                        : AppendFlowPathProperty(propertyPath, propertyName),
                    hasExplicitTypeAnnotation);
            }

            return;
        }

        if (name is ArrayBindingPatternSyntax arrayPattern)
        {
            for (var index = 0; index < arrayPattern.Elements.Count; index++)
            {
                var element = arrayPattern.Elements[index];
                if (IsOmittedArrayBindingElement(element))
                {
                    continue;
                }

                var elementType = ResolveArrayBindingElementType(type, index);
                if (element.Initializer is not null)
                {
                    elementType = ApplyBindingDefaultType(
                        elementType,
                        element.Initializer,
                        hasExplicitTypeAnnotation,
                        preserveLiteral: false);
                }

                var isNestedPattern = element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax;
                BindObjectLiteralMethodParameterPatternCore(
                    element.Name,
                    elementType,
                    scope,
                    flow,
                    isNestedPattern || element.Initializer is not null ? null : group,
                    isNestedPattern ? null : AppendFlowPathProperty(propertyPath, index.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    hasExplicitTypeAnnotation);
            }

            return;
        }

        var simple = new ValueSymbol(name.Value, name.Span) { Type = type, IsTypeResolved = true, IsConst = true };
        scope[name.Value] = simple;
        flow.Assigned[simple] = true;
        if (propertyPath is not null)
        {
            RegisterDestructuredBindingAlias(group, simple, propertyPath, isConst: true);
        }
    }

    // Provenance: mirrors Checker.Flow.cs CopyCapturedArrowFlow for object-literal methods.
    // Captured outer bindings are excluded from the method's definite-assignment graph so
    // branch-local assignments to an outer `let` do not make later reads look unassigned,
    // and narrowed outer `const` bindings remain visible inside the method body.
    private void SeedCapturedMethodFlow(FlowState target, FlowState outer)
    {
        ActivateFlowChecker();
        var outerVariables = new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
        var skipMethodScope = true;
        foreach (var scope in _localScopes)
        {
            if (skipMethodScope)
            {
                skipMethodScope = false;
                continue;
            }

            foreach (var symbol in scope.Values)
            {
                outerVariables.Add(symbol);
            }
        }

        foreach (var symbol in _values.Values)
        {
            outerVariables.Add(symbol);
        }

        target.OuterVariables = outerVariables;

        foreach (var pair in outer.Narrowed)
        {
            if (pair.Key.IsConst)
            {
                target.Narrowed[pair.Key] = pair.Value;
            }
        }

        foreach (var pair in outer.Paths)
        {
            if (pair.Key.Root.IsConst && pair.Key.Property != OptionalFlowPathProperty)
            {
                target.Paths[pair.Key] = pair.Value;
            }
        }

        foreach (var path in outer.UnionFilteredPaths)
        {
            if (path.Root.IsConst && path.Property != OptionalFlowPathProperty)
            {
                target.UnionFilteredPaths.Add(path);
            }
        }
    }

    private static void CollectObjectSpreadProperties(TsType rawType, List<TsProperty> properties)
    {
        switch (TypeRelations.Materialize(rawType))
        {
            case ObjectType obj:
                properties.AddRange(obj.Properties
                    .Where(IsSpreadableProperty)
                    .Select(NormalizeDistributedSpreadProperty));
                break;
            case IntersectionType intersection:
                foreach (var member in intersection.Types)
                {
                    CollectObjectSpreadProperties(member, properties);
                }

                break;
        }
    }

    // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go
    // isSpreadableProperty. Class methods/accessors live on the prototype and are not own
    // properties, whereas methods/accessors on interfaces and object literals are retained.
    // C# records class accessibility flags on TsProperty, so those flags distinguish class
    // declarations from otherwise-identical object/interface method declarations.
    private static bool IsSpreadableProperty(TsProperty property)
    {
        if (property.CheckFlags.HasAny(CheckFlags.ContainsPrivate | CheckFlags.ContainsProtected))
        {
            return false;
        }

        if (IsPrivateIdentifierClassElement(property.Declaration))
        {
            return false;
        }

        return property.Declaration is not (MethodDeclarationSyntax or GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax) ||
            !property.CheckFlags.HasAny(
                CheckFlags.ContainsPublic |
                CheckFlags.ContainsProtected |
                CheckFlags.ContainsPrivate |
                CheckFlags.ContainsStatic);
    }

    private static bool IsPrivateIdentifierClassElement(SyntaxNode? declaration) => declaration switch
    {
        PropertyDeclarationSyntax { Name: LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier } } => true,
        MethodDeclarationSyntax { Name: LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier } } => true,
        GetAccessorDeclarationSyntax { Name: LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier } } => true,
        SetAccessorDeclarationSyntax { Name: LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier } } => true,
        _ => false,
    };

    private static TsProperty NormalizeDistributedSpreadProperty(TsProperty property)
    {
        if (!property.IsOptional || TypeRelations.Materialize(property.Type) is not UnionType union)
        {
            return property;
        }

        var remaining = union.Types
            .Where(static type => TypeRelations.Materialize(type) is not PrimitiveType { DisplayName: "undefined" })
            .ToArray();
        return remaining.Length == 0
            ? property with { Type = PrimitiveType.Undefined }
            : remaining.Length == 1
                ? property with { Type = remaining[0] }
                : property with { Type = new UnionType(remaining) };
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
            if (symbol.IsEvolvingAny && _controlFlowNestingDepth > symbol.ImplicitAnyDeclarationDepth)
            {
                if (Strict)
                {
                    if (!symbol.ImplicitAnyDeclarationReported)
                    {
                        symbol.ImplicitAnyDeclarationReported = true;
                        Report(symbol.Span, 7034, DiagnosticMessages.Format(7034, symbol.Name, "any"));
                    }

                    Report(name.Span, 7005, DiagnosticMessages.Format(7005, symbol.Name, "any"));
                }

                return PrimitiveType.Any;
            }

            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            return GetFlowType(symbol);
        }

        if (_module is { Syntax.IsExternalModule: true } &&
            _module.UmdNamespaceTargets.TryGetValue(name.Value, out var umdTarget))
        {
            Report(name.Span, 2686, DiagnosticMessages.Format(2686, name.Value));
            return new ModuleNamespaceType(umdTarget, isTypeOnlyImport: false);
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // getCannotFindNameDiagnosticForName returns TS18004 for an unresolved shorthand
        // property assignment identifier.
        Report(name.Span, 18004, DiagnosticMessages.Format(18004, name.Value));
        return ErrorType.Instance;
    }

    private static string GetPropertyName(NameSyntax name) => name switch
    {
        ComputedPropertyNameSyntax computed when computed.Expression is LiteralExpressionSyntax literal =>
            literal.Kind == SyntaxKind.NumericLiteralExpression
                ? TemplateLiteralFormatting.FormatNumberLiteral(literal.Text ?? string.Empty)
                : Unquote(literal.Text ?? string.Empty),
        LiteralNameSyntax { Kind: SyntaxKind.NumericLiteral } numericLiteral =>
            TemplateLiteralFormatting.FormatNumberLiteral(numericLiteral.Value),
        _ => Unquote(name.Value),
    };

    [Flags]
    private enum ObjectLiteralGrammarMemberKind
    {
        Property = 1,
        Method = 2,
        GetAccessor = 4,
        SetAccessor = 8,
    }

    // Provenance: pinned typescript-go 89d5d5b internal/checker/grammarchecks.go
    // checkGrammarObjectLiteralExpression. Duplicate data properties report TS1117 at
    // the later property name. Method/accessor duplicates have distinct diagnostics
    // in upstream; preserve their early-return behavior so a later data-property
    // duplicate is not over-reported when an earlier mixed/accessor conflict stops
    // the grammar pass.
    private bool ReportObjectLiteralDuplicatePropertyNames(ObjectLiteralExpressionSyntax literal)
    {
        if (literal.Properties.Count < 2)
        {
            return false;
        }

        Dictionary<string, ObjectLiteralGrammarMemberKind>? seen = null;
        var hasDuplicateProperties = false;
        foreach (var element in literal.Properties)
        {
            NameSyntax name;
            ObjectLiteralGrammarMemberKind currentKind;
            switch (element)
            {
                case PropertyAssignmentSyntax property:
                    name = property.Name;
                    currentKind = ObjectLiteralGrammarMemberKind.Property;
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    name = shorthand.Name;
                    currentKind = ObjectLiteralGrammarMemberKind.Property;
                    break;
                case MethodDeclarationSyntax method:
                    name = method.Name;
                    currentKind = ObjectLiteralGrammarMemberKind.Method;
                    break;
                case GetAccessorDeclarationSyntax getter:
                    name = getter.Name;
                    currentKind = ObjectLiteralGrammarMemberKind.GetAccessor;
                    break;
                case SetAccessorDeclarationSyntax setter:
                    name = setter.Name;
                    currentKind = ObjectLiteralGrammarMemberKind.SetAccessor;
                    break;
                default:
                    continue;
            }

            if (!TryGetObjectLiteralGrammarPropertyName(name, out var key))
            {
                continue;
            }

            seen ??= new Dictionary<string, ObjectLiteralGrammarMemberKind>(StringComparer.Ordinal);
            if (!seen.TryGetValue(key, out var existingKind))
            {
                seen.Add(key, currentKind);
                continue;
            }

            if (existingKind == ObjectLiteralGrammarMemberKind.Property &&
                currentKind == ObjectLiteralGrammarMemberKind.Property)
            {
                Report(name.Span, 1117, DiagnosticMessages.Format(1117));
                hasDuplicateProperties = true;
                continue;
            }

            if (existingKind == ObjectLiteralGrammarMemberKind.Method &&
                currentKind == ObjectLiteralGrammarMemberKind.Method)
            {
                // TS2300 for duplicate object-literal methods is produced by the
                // identifier/declaration duplicate path; keep scanning for TS1117.
                continue;
            }

            const ObjectLiteralGrammarMemberKind accessorMask =
                ObjectLiteralGrammarMemberKind.GetAccessor | ObjectLiteralGrammarMemberKind.SetAccessor;
            if ((existingKind & accessorMask) != 0 && (currentKind & accessorMask) != 0)
            {
                if (existingKind != accessorMask && currentKind != existingKind)
                {
                    seen[key] = existingKind | currentKind;
                    continue;
                }

                return hasDuplicateProperties;
            }

            return hasDuplicateProperties;
        }

        return hasDuplicateProperties;
    }

    private bool TryGetObjectLiteralGrammarPropertyName(NameSyntax name, out string propertyName)
    {
        switch (name)
        {
            case IdentifierNameSyntax:
                propertyName = DecodeObjectLiteralIdentifierEscapes(name.Value);
                return propertyName.Length > 0;
            case LiteralNameSyntax { Kind: SyntaxKind.NumericLiteral } literal:
                propertyName = TemplateLiteralFormatting.FormatNumberLiteral(literal.Value);
                return propertyName.Length > 0;
            case LiteralNameSyntax { Kind: SyntaxKind.StringLiteral } literal:
                var decoded = JsStringLiteralDecoder.DecodeQuoted(literal.Source.Slice(literal.Span));
                propertyName = decoded.IsValid ? decoded.Value : Unquote(literal.Value);
                return true;
            case ComputedPropertyNameSyntax computed:
                var keyType = TypeRelations.Materialize(EvaluateBindingComputedPropertyName(computed));
                if (keyType is LiteralType literalType)
                {
                    switch (literalType.BaseType.DisplayName)
                    {
                        case "string":
                            propertyName = TypeOperations.Unquote(literalType.Value);
                            return true;
                        case "number":
                            propertyName = TemplateLiteralFormatting.FormatNumberLiteral(TypeOperations.Unquote(literalType.Value));
                            return true;
                        case "symbol":
                            propertyName = GetPropertyName(computed);
                            return true;
                    }
                }

                propertyName = string.Empty;
                return false;
            default:
                propertyName = string.Empty;
                return false;
        }
    }

    private static string DecodeObjectLiteralIdentifierEscapes(string raw)
    {
        if (raw.IndexOf('\\') < 0)
        {
            return raw;
        }

        var builder = new System.Text.StringBuilder(raw.Length);
        var position = 0;
        while (position < raw.Length)
        {
            var escape = raw.IndexOf('\\', position);
            if (escape < 0)
            {
                builder.Append(raw, position, raw.Length - position);
                break;
            }

            builder.Append(raw, position, escape - position);
            if (escape + 1 >= raw.Length || raw[escape + 1] != 'u')
            {
                return raw;
            }

            var cursor = escape + 2;
            int codePoint;
            if (cursor < raw.Length && raw[cursor] == '{')
            {
                var close = raw.IndexOf('}', cursor + 1);
                if (close < 0 ||
                    !int.TryParse(
                        raw.AsSpan(cursor + 1, close - cursor - 1),
                        System.Globalization.NumberStyles.AllowHexSpecifier,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out codePoint) ||
                    codePoint is < 0 or > 0x10FFFF)
                {
                    return raw;
                }

                position = close + 1;
            }
            else
            {
                if (cursor + 4 > raw.Length ||
                    !int.TryParse(
                        raw.AsSpan(cursor, 4),
                        System.Globalization.NumberStyles.AllowHexSpecifier,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out codePoint) ||
                    codePoint < 0)
                {
                    return raw;
                }

                position = cursor + 4;
            }

            if (codePoint is >= 0xD800 and <= 0xDFFF)
            {
                builder.Append((char)codePoint);
            }
            else
            {
                builder.Append(char.ConvertFromUtf32(codePoint));
            }
        }

        return builder.ToString();
    }

    private void CheckComputedPropertyName(NameSyntax name)
    {
        if (name is ComputedPropertyNameSyntax computed)
        {
            var keyType = TypeRelations.Materialize(EvaluateBindingComputedPropertyName(computed));
            if (!IsValidObjectComputedPropertyNameType(keyType) &&
                _reportedInvalidObjectComputedPropertyNames.Add(computed))
            {
                // Provenance: pinned typescript-go internal/checker/checker.go
                // checkComputedPropertyName rejects nullable and non string/number/symbol keys.
                Report(computed.Span, 2464, DiagnosticMessages.Format(2464));
            }
        }
    }

    private static bool IsValidObjectComputedPropertyNameType(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return true;
        }

        var type = TypeRelations.Materialize(rawType);
        if (type is ErrorType || type.IsAny)
        {
            return true;
        }

        if (ContainsNullish(type))
        {
            return false;
        }

        if (type is UnionType union)
        {
            return union.Types.All(member =>
                IsValidObjectComputedPropertyNameType(member, depth + 1));
        }

        if (type is TypeParameterType { Constraint: { } constraint })
        {
            return IsValidObjectComputedPropertyNameType(constraint, depth + 1);
        }

        var flags = TypeFlagsClassifier.GetFlags(type);
        if ((flags & (TypeFlags.StringLike | TypeFlags.NumberLike | TypeFlags.ESSymbolLike)) !=
            TypeFlags.None)
        {
            return true;
        }

        return TypeRelations.IsAssignableTo(type, PrimitiveType.String) ||
            TypeRelations.IsAssignableTo(type, PrimitiveType.Number) ||
            TypeRelations.IsAssignableTo(type, PrimitiveType.Symbol);
    }

    private readonly record struct ObjectLiteralResolvedKey(string Name, string? IndexKind, bool IsSymbolKey, bool IsComputed);

    private ObjectLiteralResolvedKey ResolveObjectLiteralKey(NameSyntax name)
    {
        if (name is not ComputedPropertyNameSyntax computed)
        {
            return new ObjectLiteralResolvedKey(GetPropertyName(name), null, false, false);
        }

        var keyType = TypeRelations.Materialize(EvaluateBindingComputedPropertyName(computed));
        if (keyType is LiteralType literal)
        {
            if (literal.BaseType.DisplayName is "string" or "number" &&
                TypeOperations.TryGetLiteralKey(keyType, out var literalName))
            {
                return new ObjectLiteralResolvedKey(literalName, null, false, true);
            }

            if (literal.BaseType.DisplayName == "symbol")
            {
                return new ObjectLiteralResolvedKey(GetPropertyName(name), null, true, true);
            }
        }

        if (IsUniqueSymbolKeyExpression(computed.Expression))
        {
            // `unique symbol` declarations without a literal initializer resolve their value
            // type as plain symbol, but object-literal keys still denote a distinct named
            // property rather than a dynamic symbol index signature.
            return new ObjectLiteralResolvedKey(GetPropertyName(name), null, true, true);
        }

        var indexKind = TypeRelations.IsAssignableTo(keyType, PrimitiveType.Number)
            ? "number"
            : TypeRelations.IsAssignableTo(keyType, PrimitiveType.Symbol)
                ? "symbol"
                : "string";
        return new ObjectLiteralResolvedKey(GetPropertyName(name), indexKind, false, true);
    }

    private TsType EvaluateBindingComputedPropertyName(ComputedPropertyNameSyntax computed)
    {
        if (_bindingComputedPropertyKeyTypes.TryGetValue(computed, out var cached))
        {
            return cached;
        }

        // Seed the cache before evaluating so a self-referential computed key cannot recurse.
        _bindingComputedPropertyKeyTypes[computed] = PrimitiveType.Any;
        var type = TypeRelations.Materialize(CheckExpression(computed.Expression));
        if (!StrictNullChecks && type is UnionType union)
        {
            var nonNullish = union.Types
                .Where(static member => member is not PrimitiveType { DisplayName: "null" or "undefined" })
                .ToArray();
            if (nonNullish.Length > 0 && nonNullish.Length < union.Types.Count)
            {
                type = nonNullish.Length == 1 ? nonNullish[0] : new UnionType(nonNullish);
            }
        }

        _bindingComputedPropertyKeyTypes[computed] = type;
        return type;
    }

    private ObjectDestructuringKey ResolveObjectDestructuringKey(NameSyntax name)
    {
        if (name is ComputedPropertyNameSyntax computed)
        {
            CheckComputedPropertyName(computed);
            var keyType = EvaluateBindingComputedPropertyName(computed);
            var isUniqueSymbol = IsUniqueSymbolKeyExpression(computed.Expression);
            var computedPropertyName = TryGetStaticPropertyNameFromKeyType(keyType);
            if (computedPropertyName is null && isUniqueSymbol)
            {
                // Interface/object computed members keyed by a unique symbol retain the
                // bracketed source name (for example `[Key]`) in TsProperty.Name.
                computedPropertyName = $"[{computed.Expression.Text}]";
            }

            return new ObjectDestructuringKey(
                keyType,
                computedPropertyName,
                computed.Expression.Span,
                isUniqueSymbol);
        }

        var propertyName = GetPropertyName(name);
        var staticKeyType = name is LiteralNameSyntax { Kind: SyntaxKind.NumericLiteral }
            ? new LiteralType(new ExpressionSyntaxValue(propertyName), PrimitiveType.Number)
            : new LiteralType(new ExpressionSyntaxValue(JsStringCodec.Quote(propertyName)), PrimitiveType.String);
        return new ObjectDestructuringKey(staticKeyType, propertyName, name.Span);
    }

    private bool IsUniqueSymbolKeyExpression(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is not IdentifierExpressionSyntax identifier ||
            !TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            return false;
        }

        return symbol.VariableDeclaration?.Type is TypeOperatorSyntax
            {
                OperatorToken: SyntaxKind.UniqueKeyword,
            } ||
            TypeRelations.Materialize(symbol.Type) is LiteralType
            {
                BaseType.DisplayName: "symbol",
            };
    }

    private static string? TryGetStaticPropertyNameFromKeyType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type is LiteralType { BaseType.DisplayName: "string" or "number" } literal
            ? Unquote(literal.Value)
            : null;
    }

    private TsType ResolveObjectBindingElementTypeForKey(
        TsType rawSource,
        ObjectDestructuringKey key,
        bool reportErrors,
        bool allowMissing = false,
        TextSpan? diagnosticSpan = null)
    {
        if (key.PropertyName is { } propertyName)
        {
            return ResolveObjectBindingElementType(rawSource, propertyName, allowMissing, diagnosticSpan);
        }

        return ResolveDynamicObjectBindingElementType(rawSource, key, reportErrors, out _);
    }

    private TsType ResolveDynamicObjectBindingElementType(
        TsType rawSource,
        ObjectDestructuringKey key,
        bool reportErrors,
        out bool matched)
    {
        matched = false;
        var source = TypeRelations.Materialize(rawSource);
        if (source.IsAny || source is ErrorType)
        {
            matched = true;
            return PrimitiveType.Any;
        }

        var keyType = TypeRelations.Materialize(key.Type);
        if (keyType is UnionType keyUnion)
        {
            return ResolveDynamicObjectBindingElementTypeForUnionKey(
                source,
                key,
                keyUnion,
                reportErrors,
                out matched);
        }

        if (source is TypeParameterType { Constraint: not null } parameter)
        {
            return ResolveDynamicObjectBindingElementType(parameter.Constraint, key, reportErrors, out matched);
        }

        if (source is UnionType union)
        {
            var parts = new List<TsType>(union.Types.Count);
            var anyMatched = false;
            foreach (var member in union.Types)
            {
                var materializedMember = TypeRelations.Materialize(member);
                if (materializedMember is PrimitiveType { DisplayName: "null" or "undefined" })
                {
                    continue;
                }

                var part = ResolveDynamicObjectBindingElementType(materializedMember, key, reportErrors: false, out var memberMatched);
                anyMatched |= memberMatched;
                if (!part.IsNever)
                {
                    parts.Add(part);
                }
            }

            matched = anyMatched;
            if (reportErrors && !matched)
            {
                ReportMissingObjectIndexSignature(source, key);
            }

            return parts.Count switch
            {
                0 => PrimitiveType.Any,
                1 => parts[0],
                _ => new UnionType(parts),
            };
        }

        if (source is ObjectType objectType)
        {
            var indexValueType = objectType.GetIndexValueType(keyType) ??
                (keyType.IsAny ? objectType.GetIndexValueType(PrimitiveType.String) : null);
            if (indexValueType is not null)
            {
                matched = true;
                return indexValueType;
            }

            if (reportErrors && keyType.IsAny)
            {
                matched = true;
                var displayName = keyType is ErrorType ? "any" : keyType.DisplayName;
                Report(key.ErrorSpan, 2538, DiagnosticMessages.Format(2538, displayName));
                return PrimitiveType.Any;
            }

            if (reportErrors)
            {
                ReportMissingObjectIndexSignature(objectType, key);
            }

            return PrimitiveType.Any;
        }

        return PrimitiveType.Any;
    }

    private TsType ResolveDynamicObjectBindingElementTypeForUnionKey(
        TsType source,
        ObjectDestructuringKey key,
        UnionType keyUnion,
        bool reportErrors,
        out bool matched)
    {
        matched = false;
        var parts = new List<TsType>(keyUnion.Types.Count);
        foreach (var member in keyUnion.Types)
        {
            var materializedMember = TypeRelations.Materialize(member);
            if (!StrictNullChecks &&
                materializedMember is PrimitiveType { DisplayName: "null" or "undefined" })
            {
                continue;
            }

            var part = ResolveDynamicObjectBindingElementType(
                source,
                key with { Type = materializedMember },
                reportErrors,
                out var memberMatched);
            matched |= memberMatched;
            if (!part.IsNever)
            {
                parts.Add(part);
            }
        }

        return parts.Count switch
        {
            0 => PrimitiveType.Any,
            1 => parts[0],
            _ => new UnionType(parts),
        };
    }

    private void ReportMissingObjectIndexSignature(TsType source, ObjectDestructuringKey key)
    {
        var keyType = TypeRelations.Materialize(key.Type);
        if (keyType is ErrorType || keyType is PrimitiveType { IsNever: true })
        {
            return;
        }

        if (keyType is PrimitiveType { DisplayName: "string" or "number" } primitiveKey)
        {
            Report(
                key.ErrorSpan,
                2537,
                DiagnosticMessages.Format(2537, source.DisplayName, primitiveKey.DisplayName));
            return;
        }

        if (keyType is LiteralType literalKey &&
            literalKey.BaseType.DisplayName is "string" or "number")
        {
            Report(
                key.ErrorSpan,
                2339,
                DiagnosticMessages.Format(2339, Unquote(literalKey.Value), source.DisplayName));
            return;
        }

        if (keyType is PrimitiveType { DisplayName: "symbol" } ||
            keyType is LiteralType { BaseType.DisplayName: "symbol" })
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // getPropertyTypeForIndexType reports TS2538 for symbol/unique-symbol keys when
            // the object has no matching index signature.
            var symbolDisplay = key.IsUniqueSymbol || keyType is LiteralType
                ? "unique symbol"
                : keyType.DisplayName;
            Report(key.ErrorSpan, 2538, DiagnosticMessages.Format(2538, symbolDisplay));
            return;
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // getPropertyTypeForIndexType ends with TS2538 for non-indexable computed keys
        // (any, unknown, boolean, object, null, undefined, and other object/type values).
        Report(key.ErrorSpan, 2538, DiagnosticMessages.Format(2538, keyType.DisplayName));
    }

    // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go getRestType.
    // Object rest keeps spreadable own properties whose literal keys are not assignable to
    // the omitted key type, and maps the operation across union constituents.
    private TsType GetObjectRestType(TsType rawSource, IReadOnlyList<ObjectDestructuringKey> excludedKeys)
    {
        var source = TypeRelations.Materialize(rawSource);
        if (source.IsAny || source is ErrorType)
        {
            return source;
        }

        if (source is IntersectionType { AliasDisplayName: not null })
        {
            // Named intersection aliases can contain deferred constituents whose resolution
            // normalizes to unknown locally. Keep the any fallback rather than omitting those
            // members from a partial rest object.
            return PrimitiveType.Any;
        }

        if (source is UnionType union)
        {
            var restMembers = new List<TsType>(union.Types.Count);
            foreach (var member in union.Types)
            {
                var materializedMember = TypeRelations.Materialize(member);
                if (materializedMember is PrimitiveType { DisplayName: "null" or "undefined" or "never" })
                {
                    continue;
                }

                var restMember = GetObjectRestType(materializedMember, excludedKeys);
                if (restMember is PrimitiveType { IsAny: true })
                {
                    return PrimitiveType.Any;
                }

                if (!restMember.IsNever)
                {
                    restMembers.Add(restMember);
                }
            }

            return restMembers.Count switch
            {
                0 => new ObjectType(null),
                1 => restMembers[0],
                _ => new UnionType(restMembers),
            };
        }

        if (source.IsNever)
        {
            return new ObjectType(null);
        }

        if (source is not (ObjectType or IntersectionType))
        {
            return PrimitiveType.Any;
        }

        var sourceProperties = new List<TsProperty>();
        if (!TryCollectRestSourceProperties(source, sourceProperties))
        {
            // An intersection containing an unresolved/deferred constituent cannot be
            // flattened losslessly here. Preserve the previous any fallback instead of
            // reporting properties missing from a partial rest type.
            return PrimitiveType.Any;
        }

        var retainedProperties = new List<TsProperty>();
        foreach (var property in sourceProperties)
        {
            if (!IsSpreadableProperty(property) || IsExcludedFromObjectRest(property, excludedKeys))
            {
                continue;
            }

            var retained = property with
            {
                IsReadonly = false,
                CheckFlags = property.CheckFlags & ~CheckFlags.Readonly,
                IsObjectLiteralDirectProperty = false,
            };
            var existingIndex = retainedProperties.FindIndex(candidate => candidate.Name == retained.Name);
            if (existingIndex >= 0)
            {
                retainedProperties[existingIndex] = retained;
            }
            else
            {
                retainedProperties.Add(retained);
            }
        }

        var indexSignatures = source is ObjectType objectType
            ? objectType.IndexSignatures
            : Array.Empty<IndexSignatureType>();
        return new ObjectType(null, () => retainedProperties, indexSignatures: indexSignatures);
    }

    private static bool TryCollectRestSourceProperties(TsType source, List<TsProperty> properties)
    {
        switch (TypeRelations.Materialize(source))
        {
            case ObjectType objectType:
                properties.AddRange(objectType.Properties);
                return true;
            case IntersectionType intersection:
                foreach (var member in intersection.Types)
                {
                    if (!TryCollectRestSourceProperties(member, properties))
                    {
                        return false;
                    }
                }

                return true;
            default:
                return false;
        }
    }

    private static bool IsExcludedFromObjectRest(
        TsProperty property,
        IReadOnlyList<ObjectDestructuringKey> excludedKeys)
    {
        var propertyKeyType = GetObjectRestPropertyKeyType(property);
        foreach (var excluded in excludedKeys)
        {
            if (excluded.PropertyName is { } propertyName &&
                string.Equals(propertyName, property.Name, StringComparison.Ordinal))
            {
                return true;
            }

            if (TypeRelations.IsAssignableTo(propertyKeyType, TypeRelations.Materialize(excluded.Type)))
            {
                return true;
            }
        }

        return false;
    }

    private static TsType GetObjectRestPropertyKeyType(TsProperty property)
    {
        var isNumeric = property.Declaration switch
        {
            PropertyDeclarationSyntax { Name: LiteralNameSyntax { Kind: SyntaxKind.NumericLiteral } } => true,
            MethodDeclarationSyntax { Name: LiteralNameSyntax { Kind: SyntaxKind.NumericLiteral } } => true,
            GetAccessorDeclarationSyntax { Name: LiteralNameSyntax { Kind: SyntaxKind.NumericLiteral } } => true,
            SetAccessorDeclarationSyntax { Name: LiteralNameSyntax { Kind: SyntaxKind.NumericLiteral } } => true,
            PropertySignatureSyntax { Name: LiteralNameSyntax { Kind: SyntaxKind.NumericLiteral } } => true,
            MethodSignatureSyntax { Name: LiteralNameSyntax { Kind: SyntaxKind.NumericLiteral } } => true,
            PropertyAssignmentSyntax { Name: LiteralNameSyntax { Kind: SyntaxKind.NumericLiteral } } => true,
            _ => false,
        };
        return isNumeric
            ? new LiteralType(new ExpressionSyntaxValue(property.Name), PrimitiveType.Number)
            : new LiteralType(new ExpressionSyntaxValue(JsStringCodec.Quote(property.Name)), PrimitiveType.String);
    }

    // Provenance: pinned typescript-go internal/checker/grammarchecks.go
    // checkGrammarObjectLiteralExpression and checker.go checkAccessorDeclaration.
    private void CheckObjectLiteralGetterDiagnostics(GetAccessorDeclarationSyntax getter)
    {
        ReportInvalidObjectLiteralGetterModifiers(getter);

        if (getter.Body is not null &&
            !BlockContainsExplicitReturn(getter.Body) &&
            !BlockAlwaysThrows(getter.Body))
        {
            Report(getter.Name.Span, 2378, DiagnosticMessages.Format(2378));
        }
    }

    private void ReportInvalidObjectLiteralGetterModifiers(GetAccessorDeclarationSyntax getter)
    {
        if (getter.Modifiers == SyntaxModifiers.None)
        {
            return;
        }

        var words = new List<(string Text, TextSpan Span)>();
        var bytes = _sourceFile.Source.Bytes;
        var position = Math.Clamp(getter.Span.Start, 0, bytes.Length);
        var limit = Math.Clamp(getter.Name.Span.Start, position, bytes.Length);
        while (position < limit)
        {
            if (!IsAsciiIdentifierStart(bytes[position]))
            {
                position++;
                continue;
            }

            var wordStart = position;
            while (position < limit && IsAsciiIdentifierPart(bytes[position]))
            {
                position++;
            }

            words.Add((_sourceFile.Source.ToString(wordStart, position - wordStart), new TextSpan(wordStart, position - wordStart)));
        }

        var modifierKinds = new (SyntaxModifiers Flag, string Text)[]
        {
            (SyntaxModifiers.Public, "public"),
            (SyntaxModifiers.Private, "private"),
            (SyntaxModifiers.Protected, "protected"),
            (SyntaxModifiers.Static, "static"),
            (SyntaxModifiers.Readonly, "readonly"),
            (SyntaxModifiers.Abstract, "abstract"),
            (SyntaxModifiers.Override, "override"),
            (SyntaxModifiers.Declare, "declare"),
            (SyntaxModifiers.Accessor, "accessor"),
            (SyntaxModifiers.Async, "async"),
        };
        foreach (var (flag, text) in modifierKinds)
        {
            if ((getter.Modifiers & flag) == 0)
            {
                continue;
            }

            var span = new TextSpan(getter.Span.Start, Math.Min(text.Length, getter.Span.Length));
            foreach (var word in words)
            {
                if (word.Text == text)
                {
                    span = word.Span;
                    break;
                }
            }

            Report(span, 1042, DiagnosticMessages.Format(1042, text));
        }
    }

    private static bool IsAsciiIdentifierStart(byte value) =>
        value >= (byte)'a' && value <= (byte)'z' ||
        value >= (byte)'A' && value <= (byte)'Z' ||
        value == (byte)'_' || value == (byte)'$';

    private static bool IsAsciiIdentifierPart(byte value) =>
        IsAsciiIdentifierStart(value) || value >= (byte)'0' && value <= (byte)'9';

    private static bool BlockContainsExplicitReturn(BlockSyntax block) =>
        block.Statements.Any(StatementContainsExplicitReturn);

    private static bool StatementContainsExplicitReturn(StatementSyntax statement) => statement switch
    {
        ReturnStatementSyntax => true,
        BlockSyntax block => BlockContainsExplicitReturn(block),
        IfStatementSyntax ifStatement => StatementContainsExplicitReturn(ifStatement.ThenStatement) ||
            ifStatement.ElseStatement is not null && StatementContainsExplicitReturn(ifStatement.ElseStatement),
        WhileStatementSyntax whileStatement => StatementContainsExplicitReturn(whileStatement.Statement),
        DoStatementSyntax doStatement => StatementContainsExplicitReturn(doStatement.Statement),
        ForStatementSyntax forStatement => StatementContainsExplicitReturn(forStatement.Statement),
        ForInStatementSyntax forInStatement => StatementContainsExplicitReturn(forInStatement.Statement),
        ForOfStatementSyntax forOfStatement => StatementContainsExplicitReturn(forOfStatement.Statement),
        SwitchStatementSyntax switchStatement => switchStatement.Clauses.Any(static clause =>
            clause.Statements.Any(StatementContainsExplicitReturn)),
        TryStatementSyntax tryStatement => BlockContainsExplicitReturn(tryStatement.TryBlock) ||
            tryStatement.CatchClause is not null && BlockContainsExplicitReturn(tryStatement.CatchClause.Block) ||
            tryStatement.FinallyBlock is not null && BlockContainsExplicitReturn(tryStatement.FinallyBlock),
        LabeledStatementSyntax labeledStatement => StatementContainsExplicitReturn(labeledStatement.Statement),
        WithStatementSyntax withStatement => StatementContainsExplicitReturn(withStatement.Statement),
        _ => false,
    };

    private static bool BlockAlwaysThrows(BlockSyntax block) =>
        block.Statements.Any(StatementAlwaysThrows);

    private static bool StatementAlwaysThrows(StatementSyntax statement) => statement switch
    {
        ThrowStatementSyntax => true,
        BlockSyntax block => BlockAlwaysThrows(block),
        IfStatementSyntax { ElseStatement: { } elseStatement } ifStatement =>
            StatementAlwaysThrows(ifStatement.ThenStatement) && StatementAlwaysThrows(elseStatement),
        TryStatementSyntax tryStatement => BlockAlwaysThrows(tryStatement.TryBlock) &&
            (tryStatement.CatchClause is null || BlockAlwaysThrows(tryStatement.CatchClause.Block)) &&
            (tryStatement.FinallyBlock is null || BlockAlwaysThrows(tryStatement.FinallyBlock)),
        LabeledStatementSyntax labeledStatement => StatementAlwaysThrows(labeledStatement.Statement),
        WithStatementSyntax withStatement => StatementAlwaysThrows(withStatement.Statement),
        _ => false,
    };

    private static TsType? GetContextualIndexValueType(ObjectType context, NameSyntax propertyName)
    {
        var keyType = GetContextualPropertyKeyType(propertyName);
        var indexType = context.GetIndexValueType(keyType);
        if (indexType is null && keyType == PrimitiveType.Number)
        {
            indexType = context.GetIndexValueType(PrimitiveType.String);
        }

        return indexType;
    }

    private static TsType? GetContextualComputedIndexType(ObjectType context, string indexKind) => indexKind switch
    {
        "number" => context.GetIndexValueType(PrimitiveType.Number) ?? context.GetIndexValueType(PrimitiveType.String),
        "symbol" => context.GetIndexValueType(PrimitiveType.Symbol),
        _ => context.GetIndexValueType(PrimitiveType.String),
    };

    private static bool SuppressComputedExcessPropertyReport(NameSyntax propertyName) =>
        propertyName is ComputedPropertyNameSyntax { Expression: not LiteralExpressionSyntax };

    private static TsType GetContextualPropertyKeyType(NameSyntax propertyName)
    {
        if (propertyName is ComputedPropertyNameSyntax computed)
        {
            if (computed.Expression is LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression })
            {
                return PrimitiveType.Number;
            }

            return PrimitiveType.String;
        }

        var name = GetPropertyName(propertyName);
        if (name.Length > 0 && (name[0] != '-' || name.Length > 1))
        {
            var allDigits = true;
            for (var i = name[0] == '-' ? 1 : 0; i < name.Length; i++)
            {
                if (!char.IsDigit(name[i]))
                {
                    allDigits = false;
                    break;
                }
            }

            if (allDigits)
            {
                return PrimitiveType.Number;
            }
        }

        return PrimitiveType.String;
    }

    private enum JsxReferenceKind
    {
        Component,
        Function,
        Mixed,
    }

    private sealed record JsxSignatureInfo(
        IReadOnlyList<ParameterType> Parameters,
        IReadOnlyList<TypeParameterType> TypeParameters,
        TsType ReturnType,
        bool IsConstruct);

    private sealed class JsxSpreadResult(JsxSpreadAttributeSyntax syntax)
    {
        public JsxSpreadAttributeSyntax Syntax { get; } = syntax;

        public List<TsProperty> Properties { get; set; } = [];
    }

    private readonly record struct JsxAttributeOperation(int DirectIndex, int SpreadIndex, bool IsChildren);

    private sealed class JsxAttributesResult
    {
        public List<TsProperty> RawProperties { get; } = [];

        public List<(JsxAttributeSyntax Attribute, string Name, TextSpan NameSpan, TsType RawType)> Direct { get; } = [];

        public List<JsxSpreadResult> Spreads { get; } = [];

        public List<JsxAttributeOperation> Operations { get; } = [];

        public TsProperty? ChildrenProperty { get; set; }

        public bool HasSpread { get; set; }

        public bool HasSpreadAny { get; set; }

        public ObjectType RawType { get; set; } = new(null);

        public List<TsType>? ChildTypes { get; set; }

        public List<ExpressionSyntax>? SemanticChildren { get; set; }

        public string? ChildrenPropertyName { get; set; }

        public bool ChildrenPropertyLookupAttempted { get; set; }

        public HashSet<int> DeferredDirectIndexes { get; } = [];

        public HashSet<int> DeferredChildIndexes { get; } = [];
    }

    // A context-sensitive JSX callback is non-inferrable during the first generic
    // signature pass, matching upstream CheckMode.SkipContextSensitive (which produces
    // anyFunctionType). Outside type-argument inference it materializes as `any`, so
    // object-level inference still observes the property while direct callback returns
    // cannot clobber candidates from sibling attributes.
    private sealed class JsxDeferredCallbackType : DeferredType
    {
        public static readonly JsxDeferredCallbackType Instance = new();

        private JsxDeferredCallbackType()
        {
        }

        public override string DisplayName => "any";

        internal override TsType Materialize() => PrimitiveType.Any;

        internal override TsType Substitute(TypeRelations.TypeSubstituter substituter) => this;
    }

    private JsxPragmas GetJsxPragmas() => _jsxPragmas ??= JsxEmitHelpers.ParsePragmas(_sourceFile.Source);

    private string GetDefaultJsxNamespaceName()
    {
        var pragmas = GetJsxPragmas();
        if (!string.IsNullOrEmpty(pragmas.Jsx) && JsxEmitHelpers.TryParseEntityName(pragmas.Jsx, out var pragmaFactory))
        {
            return pragmaFactory.Split('.')[0];
        }

        var options = Options;
        if (options is not null && !string.IsNullOrEmpty(options.JsxFactory) &&
            JsxEmitHelpers.TryParseEntityName(options.JsxFactory, out var optionFactory))
        {
            return optionFactory.Split('.')[0];
        }

        var reactNamespace = options?.ReactNamespace;
        return string.IsNullOrEmpty(reactNamespace) ? "React" : reactNamespace;
    }

    private string GetJsxNamespaceName(bool isOpeningFragment)
    {
        var options = Options;
        if (isOpeningFragment)
        {
            var pragmas = GetJsxPragmas();
            if (!string.IsNullOrEmpty(pragmas.JsxFrag) && JsxEmitHelpers.TryParseEntityName(pragmas.JsxFrag, out var pragmaFragment))
            {
                return pragmaFragment.Split('.')[0];
            }

            if (options is not null && !string.IsNullOrEmpty(options.JsxFragmentFactory) &&
                JsxEmitHelpers.TryParseEntityName(options.JsxFragmentFactory, out var optionFragment))
            {
                return optionFragment.Split('.')[0];
            }
        }

        return GetDefaultJsxNamespaceName();
    }

    private string GetJsxImplicitImportBase()
    {
        var pragmas = GetJsxPragmas();
        if (string.Equals(pragmas.JsxRuntime, "classic", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        var options = Options;
        var jsxMode = options?.Jsx ?? "preserve";
        var automatic = string.Equals(jsxMode, "react-jsx", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(jsxMode, "react-jsxdev", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(options?.JsxImportSource) ||
            !string.IsNullOrEmpty(pragmas.JsxImportSource) ||
            string.Equals(pragmas.JsxRuntime, "automatic", StringComparison.OrdinalIgnoreCase);
        if (!automatic)
        {
            return string.Empty;
        }

        var importBase = pragmas.JsxImportSource;
        if (string.IsNullOrEmpty(importBase))
        {
            importBase = options?.JsxImportSource;
        }

        return string.IsNullOrEmpty(importBase) ? "react" : importBase;
    }

    private ModuleBinder? GetJsxImplicitImportBinder()
    {
        if (_jsxImplicitImportResolved)
        {
            return _jsxImplicitImportBinder;
        }

        _jsxImplicitImportResolved = true;
        var importBase = GetJsxImplicitImportBase();
        if (string.IsNullOrEmpty(importBase))
        {
            return null;
        }

        var dev = string.Equals(Options?.Jsx, "react-jsxdev", StringComparison.OrdinalIgnoreCase);
        var runtimePath = importBase + "/" + (dev ? "jsx-dev-runtime" : "jsx-runtime");
        var found = false;
        if (_linkContext is not null)
        {
            if (_linkContext.GetAmbientModule(runtimePath) is { } ambientModule)
            {
                found = true;
                _jsxImplicitImportBinder = ambientModule.Binder;
            }
            else
            {
                var resolved = new ModuleResolver(_linkContext.Options).Resolve(_sourceFile.Source.FilePath, runtimePath);
                if (resolved is not null)
                {
                    found = true;
                    _jsxImplicitImportBinder = _linkContext.GetModule(resolved.FilePath)?.Binder;
                }
            }
        }
        else
        {
            var resolved = new ModuleResolver(Options).Resolve(_sourceFile.Source.FilePath, runtimePath);
            found = resolved is not null;
        }

        _jsxImplicitImportPresent = found;
        if (!found && !_jsxImplicitImportReported)
        {
            _jsxImplicitImportReported = true;
            var span = FindFirstJsxTagSpan() ?? _sourceFile.Span;
            Report(span, 2875, DiagnosticMessages.Format(2875, runtimePath));
        }

        return _jsxImplicitImportBinder;
    }

    private bool TryResolveJsxNamespaceRoot(string name) =>
        TryLookupValueIncludingGlobals(name, out _) || _resolver.FindNamespaceScope([name]) is not null;

    private bool HasRuntimeJsxNamespaceValue(string name)
    {
        if (!TryLookupValueIncludingGlobals(name, out var value))
        {
            return false;
        }

        if (value.Type is ModuleNamespaceType moduleNamespace)
        {
            return SymbolFlagsAdapter.IsInstantiatedNamespace(moduleNamespace.Target.Module.Syntax.Statements);
        }

        if (ValueSymbol.IsNamespaceValueSymbol(value))
        {
            var scope = _resolver.FindNamespaceScope([name]) ??
                _resolver.FindGlobalNamespaceScope([name]);
            return scope is not null &&
                IsInstantiatedNamespaceScope(scope, new HashSet<NamespaceScope>(ReferenceEqualityComparer.Instance));
        }

        return true;
    }

    private static bool IsInstantiatedNamespaceScope(
        NamespaceScope scope,
        HashSet<NamespaceScope> active)
    {
        if (!active.Add(scope))
        {
            return false;
        }

        if (scope.Values.Count > 0 || scope.NamespaceValueDeclarations.Count > 0)
        {
            return true;
        }

        foreach (var nested in scope.Namespaces.Values)
        {
            if (nested.AliasTargetPath is null && IsInstantiatedNamespaceScope(nested, active))
            {
                return true;
            }
        }

        return false;
    }

    private void MarkJsxAliasReferenced(ExpressionSyntax? tagName, bool isOpeningFragment, TextSpan reportSpan)
    {
        _ = GetJsxImplicitImportBinder();
        if (_jsxImplicitImportPresent)
        {
            return;
        }

        var jsxMode = Options?.Jsx ?? "preserve";
        var shouldFactoryRefErr = !string.Equals(jsxMode, "preserve", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(jsxMode, "react-native", StringComparison.OrdinalIgnoreCase);
        var jsxFactoryRefErr = string.Equals(jsxMode, "react", StringComparison.OrdinalIgnoreCase) ? 2874 : (int?)null;
        var namespaceName = GetJsxNamespaceName(isOpeningFragment);
        var hasNamespaceRoot = TryResolveJsxNamespaceRoot(namespaceName);
        if (!(isOpeningFragment && namespaceName == "null") && jsxFactoryRefErr is int code)
        {
            var span = isOpeningFragment ? reportSpan : tagName!.Span;
            if (!hasNamespaceRoot)
            {
                Report(span, code, DiagnosticMessages.Format(code, namespaceName));
            }
            else if (!HasRuntimeJsxNamespaceValue(namespaceName))
            {
                Report(span, 2708, DiagnosticMessages.Format(2708, namespaceName));
            }
        }

        if (isOpeningFragment)
        {
            var factoryName = GetDefaultJsxNamespaceName();
            if (!string.Equals(factoryName, namespaceName, StringComparison.Ordinal) &&
                !TryResolveJsxNamespaceRoot(factoryName) && jsxFactoryRefErr is int factoryCode && shouldFactoryRefErr)
            {
                Report(reportSpan, factoryCode, DiagnosticMessages.Format(factoryCode, factoryName));
            }
        }
    }

    private NamespaceScope? GetJsxNamespaceScope(bool isOpeningFragment)
    {
        _ = GetJsxImplicitImportBinder();
        var namespaceName = GetJsxNamespaceName(isOpeningFragment);
        if (!string.IsNullOrEmpty(namespaceName))
        {
            var nested = _resolver.FindGlobalNamespaceScope([namespaceName, "JSX"]) ??
                _resolver.FindNamespaceScope([namespaceName, "JSX"]);
            if (nested is not null)
            {
                return nested;
            }
        }

        // Provenance: pinned typescript-go internal/checker/jsx.go getJsxNamespaceAt.
        // The fallback resolves only the global JSX symbol; a module- or function-local
        // namespace named JSX does not supply the implicit JSX namespace.
        return _resolver.FindGlobalOnlyNamespaceScope(["JSX"]);
    }

    private static TypeSymbol? GetJsxNamespaceType(NamespaceScope? scope, string name) =>
        scope is not null && scope.Types.TryGetValue(name, out var symbol) ? symbol : null;

    private TsType GetJsxElementType()
    {
        var symbol = GetJsxNamespaceType(GetJsxNamespaceScope(isOpeningFragment: false), "Element");
        return symbol?.Type ?? ErrorType.Instance;
    }

    private static bool IsJsxIntrinsicTagName(ExpressionSyntax tagName) =>
        tagName is IdentifierExpressionSyntax identifier && JsxEmitHelpers.IsIntrinsicJsxName(identifier.Value) ||
        tagName is IdentifierNameSyntax identifierName && JsxEmitHelpers.IsIntrinsicJsxName(identifierName.Value) ||
        tagName is JsxNamespacedNameSyntax;

    private static string GetJsxTagNameText(ExpressionSyntax tagName) => tagName switch
    {
        IdentifierExpressionSyntax identifier => identifier.Value,
        IdentifierNameSyntax identifierName => identifierName.Value,
        JsxNamespacedNameSyntax namespaced => namespaced.Value,
        _ => tagName.Text,
    };

    private TsType ResolveJsxTagIdentifier(IdentifierNameSyntax identifier)
    {
        if (TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            return ResolveValueUse(symbol, identifier.Value, identifier.Span, applyFlow: true);
        }

        Report(identifier.Span, 2304, DiagnosticMessages.Format(2304, identifier.Value));
        return ErrorType.Instance;
    }

    private void CheckGrammarJsxExpression(JsxExpressionSyntax expression)
    {
        if (expression.Expression is BinaryExpressionSyntax { OperatorToken: SyntaxKind.CommaToken } comma)
        {
            Report(comma.Span, 18007, DiagnosticMessages.Format(18007));
        }
    }

    private TsType CheckJsxExpression(JsxExpressionSyntax expression)
    {
        CheckGrammarJsxExpression(expression);
        if (expression.Expression is null)
        {
            return ErrorType.Instance;
        }

        var type = CheckExpression(expression.Expression);
        if (expression.IsSpread)
        {
            // Provenance: pinned typescript-go internal/checker/jsx.go checkJsxExpression
            // and checker.go isArrayType: spread children accept the exact any type and
            // direct Array/ReadonlyArray references, but not tuples or error types.
            var materialized = TypeRelations.Materialize(type);
            if (!ReferenceEquals(materialized, PrimitiveType.Any) && materialized is not ArrayType)
            {
                Report(expression.Span, 2609, DiagnosticMessages.Format(2609));
            }
        }

        return type;
    }

    private List<TsType> CheckJsxChildren(IReadOnlyList<ExpressionSyntax> children)
    {
        return GetSemanticJsxChildren(children).Select(CheckJsxChildType).ToList();
    }

    private TsType CheckJsxChildType(ExpressionSyntax child) => child switch
    {
        JsxTextSyntax => PrimitiveType.String,
        JsxExpressionSyntax expression => CheckJsxExpression(expression),
        _ => CheckExpression(child),
    };

    // Provenance: pinned typescript-go 89d5d5b internal/ast/utilities.go
    // GetSemanticJsxChildren. Empty JSX expressions and whitespace-only text are
    // not semantic children and do not synthesize a children property.
    private static List<ExpressionSyntax> GetSemanticJsxChildren(IReadOnlyList<ExpressionSyntax> children)
    {
        var semantic = new List<ExpressionSyntax>();
        foreach (var child in children)
        {
            switch (child)
            {
                case JsxTextSyntax text when text.ContainsOnlyTriviaWhiteSpaces:
                    break;
                case JsxExpressionSyntax expression when expression.Expression is null:
                    break;
                default:
                    semantic.Add(child);
                    break;
            }
        }

        return semantic;
    }

    private TsType CheckJsxElement(JsxElementSyntax element)
    {
        CheckJsxOpeningElement(
            element.OpeningElement.TagName,
            element.OpeningElement.TypeArguments,
            element.OpeningElement.Attributes,
            element.OpeningElement.Span,
            element.Children);
        if (IsJsxIntrinsicTagName(element.ClosingElement.TagName))
        {
            _ = ResolveJsxIntrinsicAttributesType(element.ClosingElement.TagName, element.ClosingElement.Span, reportDiagnostics: true);
        }
        else
        {
            _ = CheckExpression(element.ClosingElement.TagName);
        }

        return GetJsxElementType();
    }

    private TsType CheckJsxSelfClosingElement(JsxSelfClosingElementSyntax element)
    {
        CheckJsxOpeningElement(element.TagName, element.TypeArguments, element.Attributes, element.Span);
        return GetJsxElementType();
    }

    private TsType CheckJsxFragment(JsxFragmentSyntax fragment)
    {
        if (Options is { HasExplicitJsx: false })
        {
            Report(fragment.OpeningFragment.Span, 17004, DiagnosticMessages.Format(17004));
        }

        MarkJsxAliasReferenced(null, isOpeningFragment: true, fragment.OpeningFragment.Span);
        var jsxMode = Options?.Jsx ?? "preserve";
        var factoryName = GetJsxNamespaceName(isOpeningFragment: true);
        var shouldResolveFactory = string.Equals(jsxMode, "react", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(Options?.JsxFragmentFactory);
        if (shouldResolveFactory && factoryName != "null" && !_jsxImplicitImportPresent)
        {
            if (!TryResolveJsxNamespaceRoot(factoryName))
            {
                Report(fragment.OpeningFragment.Span, 2879, DiagnosticMessages.Format(2879, factoryName));
            }
            else if (string.Equals(jsxMode, "preserve", StringComparison.OrdinalIgnoreCase) &&
                     !HasRuntimeJsxNamespaceValue(factoryName))
            {
                Report(fragment.OpeningFragment.Span, 2708, DiagnosticMessages.Format(2708, factoryName));
            }
        }

        _ = CheckJsxChildren(fragment.Children);
        return GetJsxElementType();
    }

    private TsType ResolveJsxIntrinsicAttributesType(ExpressionSyntax tagName, TextSpan elementSpan, bool reportDiagnostics)
    {
        var scope = GetJsxNamespaceScope(isOpeningFragment: false);
        var intrinsicElementsSymbol = GetJsxNamespaceType(scope, "IntrinsicElements");
        if (intrinsicElementsSymbol is null)
        {
            if (reportDiagnostics && Strict)
            {
                Report(elementSpan, 7026, DiagnosticMessages.Format(7026, "IntrinsicElements"));
            }

            return ErrorType.Instance;
        }

        var intrinsicType = TypeRelations.Materialize(intrinsicElementsSymbol.Type);
        var tagText = GetJsxTagNameText(tagName);
        if (TryFindJsxProperty(intrinsicType, tagText, out var property) &&
            !(property.Name == tagText && IsSyntheticIndexProperty(intrinsicType, tagText)))
        {
            return GetJsxAssignablePropertyType(property);
        }

        if (TryGetJsxIndexValueType(intrinsicType, out var indexValueType))
        {
            return indexValueType;
        }

        if (reportDiagnostics)
        {
            Report(elementSpan, 2339, DiagnosticMessages.Format(2339, tagText, "JSX.IntrinsicElements"));
        }

        return ErrorType.Instance;
    }

    private static bool IsSyntheticIndexProperty(TsType intrinsicType, string tagText) =>
        TypeRelations.Materialize(intrinsicType) is ObjectType obj &&
        obj.Properties.All(property => property.Name != tagText);

    private static bool TryGetJsxIndexValueType(TsType rawType, out TsType indexValueType)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case ObjectType objectType when objectType.GetIndexValueType(PrimitiveType.String) is { } value:
                indexValueType = value;
                return true;
            case IntersectionType intersection:
                foreach (var member in intersection.Types)
                {
                    if (TryGetJsxIndexValueType(member, out indexValueType))
                    {
                        return true;
                    }
                }

                break;
            case UnionType union:
                foreach (var member in union.Types)
                {
                    if (TryGetJsxIndexValueType(member, out indexValueType))
                    {
                        return true;
                    }
                }

                break;
        }

        indexValueType = PrimitiveType.Any;
        return false;
    }

    private void CheckJsxOpeningElement(
        ExpressionSyntax tagName,
        IReadOnlyList<TypeSyntax> typeArguments,
        JsxAttributesSyntax attributes,
        TextSpan elementSpan,
        IReadOnlyList<ExpressionSyntax>? children = null)
    {
        if (Options is { HasExplicitJsx: false })
        {
            Report(elementSpan, 17004, DiagnosticMessages.Format(17004));
        }

        MarkJsxAliasReferenced(tagName, isOpeningFragment: false, elementSpan);
        var jsxScope = GetJsxNamespaceScope(isOpeningFragment: false);
        JsxAttributesResult? rawAttributes = null;
        if (IsJsxIntrinsicTagName(tagName))
        {
            var intrinsicProps = ResolveJsxIntrinsicAttributesType(tagName, elementSpan, reportDiagnostics: true);
            var intrinsicContextProps = DiscriminateJsxContextualProps(attributes, intrinsicProps);
            var intrinsicAttributes = BuildJsxAttributes(attributes, intrinsicContextProps, children: children);
            CheckJsxAttributes(tagName, intrinsicAttributes, intrinsicProps);
            CheckJsxElementTypeConstraint(
                tagName,
                CreateJsxStringLiteralType(GetJsxTagNameText(tagName)),
                jsxScope);

            return;
        }

        var rawTagType = CheckExpression(tagName);
        var tagType = TypeRelations.Materialize(rawTagType);
        if (tagType is ErrorType || tagType.IsAny)
        {
            _ = BuildJsxAttributes(attributes, children: children);
            return;
        }

        // Preserve the legacy untyped-signature handling when JSX.ElementType is absent;
        // the pinned checker reports TS2604/TS2786 for unknown tags once that constraint exists.
        if (tagType is PrimitiveType { DisplayName: "unknown" } &&
            !TryGetJsxElementTypeConstraint(jsxScope, out _))
        {
            _ = BuildJsxAttributes(attributes, children: children);
            return;
        }

        if (tagType is PrimitiveType { DisplayName: "string" })
        {
            // Dynamic string-typed tag names have an untyped JSX signature in the pinned checker.
            _ = BuildJsxAttributes(attributes, children: children);
            CheckJsxElementTypeConstraint(tagName, rawTagType, jsxScope);

            return;
        }

        if (tagType is LiteralType { BaseType.DisplayName: "string" } stringLiteral)
        {
            var intrinsicElementsSymbol = GetJsxNamespaceType(GetJsxNamespaceScope(isOpeningFragment: false), "IntrinsicElements");
            if (intrinsicElementsSymbol is null)
            {
                _ = BuildJsxAttributes(attributes, children: children);
                CheckJsxElementTypeConstraint(tagName, rawTagType, jsxScope);

                return;
            }

            var intrinsicElementsType = TypeRelations.Materialize(intrinsicElementsSymbol.Type);
            var literalTagName = Unquote(stringLiteral.Value);
            if (TryFindJsxProperty(intrinsicElementsType, literalTagName, out var intrinsicProperty))
            {
                var intrinsicProps = GetJsxAssignablePropertyType(intrinsicProperty);
                var intrinsicContextProps = DiscriminateJsxContextualProps(attributes, intrinsicProps);
                var intrinsicAttributes = BuildJsxAttributes(attributes, intrinsicContextProps, children: children);
                CheckJsxAttributes(tagName, intrinsicAttributes, intrinsicProps);
                CheckJsxElementTypeConstraint(tagName, rawTagType, jsxScope);

                return;
            }

            rawAttributes = BuildJsxAttributes(attributes, children: children);
            Report(elementSpan, 2339, DiagnosticMessages.Format(2339, literalTagName, "JSX.IntrinsicElements"));
            // The pinned checker falls through to the signature check for string literal tag
            // types, so an unconstructable literal reports TS2604 after TS2339.
        }

        var signatures = GetJsxSignatures(tagType);
        rawAttributes ??= BuildJsxAttributes(
            attributes,
            deferCallbackDiagnostics: signatures.Count > 0,
            children: children);
        if (signatures.Count == 0)
        {
            Report(tagName.Span, 2604, DiagnosticMessages.Format(2604, tagName.Text));
            CheckJsxElementTypeConstraint(tagName, rawTagType, jsxScope);

            return;
        }

        var explicitTypeArguments = typeArguments.Select(type => _resolver.ResolveType(type, CurrentTypeEnvironment)).ToArray();
        ValidateJsxExplicitTypeArguments(signatures, typeArguments, explicitTypeArguments);
        var elementTypes = new List<TsType>();
        TsType? propsForCheck = null;
        TsType? propsForContext = null;
        foreach (var signature in signatures)
        {
            var rawPropsParameter = signature.Parameters.Count > 0 ? signature.Parameters[0].Type : PrimitiveType.Unknown;
            var propsParameter = rawPropsParameter;
            var contextualPropsParameter = rawPropsParameter;
            var returnType = signature.ReturnType;
            if (signature.TypeParameters.Count > 0)
            {
                var mapping = BindJsxTypeArguments(signature, explicitTypeArguments, propsParameter, rawAttributes);
                contextualPropsParameter = BuildJsxContextualParameter(rawPropsParameter, signature, mapping);
                propsParameter = TypeRelations.Materialize(TypeRelations.Substitute(propsParameter, mapping));
                returnType = TypeRelations.Materialize(TypeRelations.Substitute(returnType, mapping));
            }

            elementTypes.Add(returnType);
            var baseProps = signature.IsConstruct
                ? GetJsxClassAttributesType(returnType, propsParameter, jsxScope, attributes, elementSpan)
                : propsParameter;
            var managedProps = ApplyJsxLibraryManagedAttributes(tagName, rawTagType, baseProps, jsxScope);
            managedProps = ApplyJsxIntrinsicAttributes(managedProps, returnType, signature.IsConstruct, jsxScope);
            var contextualManagedProps = managedProps;
            if (!signature.IsConstruct)
            {
                contextualManagedProps = ApplyJsxLibraryManagedAttributes(
                    tagName,
                    rawTagType,
                    contextualPropsParameter,
                    jsxScope);
                contextualManagedProps = ApplyJsxIntrinsicAttributes(
                    contextualManagedProps,
                    returnType,
                    signature.IsConstruct,
                    jsxScope);
            }

            propsForCheck ??= managedProps;
            propsForContext ??= contextualManagedProps;
        }

        var elementType = elementTypes.Count == 1 ? elementTypes[0] : new UnionType(elementTypes);
        if (propsForCheck is not null)
        {
            RecheckJsxAttributeCallbacks(rawAttributes, attributes, propsForCheck, propsForContext);
            CheckJsxAttributes(tagName, rawAttributes, propsForCheck);
        }

        if (TryGetJsxElementTypeConstraint(jsxScope, out var elementTypeConstraint))
        {
            CheckJsxElementTypeBound(tagName, rawTagType, elementTypeConstraint);
        }
        else
        {
            CheckJsxReturnBound(tagName, rawTagType, elementType, jsxScope);
        }
    }

    private JsxAttributesResult BuildJsxAttributes(
        JsxAttributesSyntax attributes,
        TsType? effectiveProps = null,
        bool deferCallbackDiagnostics = false,
        IReadOnlyList<ExpressionSyntax>? children = null)
    {
        var result = new JsxAttributesResult();
        Dictionary<string, JsxAttributeSyntax>? explicitJsxAttributes = null;
        foreach (var element in attributes.Properties)
        {
            switch (element)
            {
                case JsxAttributeSyntax attribute:
                    var name = attribute.Name.Value;
                    TsType? attributeContext = null;
                    if (effectiveProps is not null &&
                        !IsJsxUnconstrainedProps(effectiveProps) &&
                        TryFindJsxProperty(effectiveProps, name, out var targetProperty))
                    {
                        attributeContext = targetProperty.Type;
                    }

                    var deferredCallback = deferCallbackDiagnostics &&
                        effectiveProps is null &&
                        attribute.Initializer is JsxExpressionSyntax { Expression: { } initializerExpression } &&
                        UnwrapParentheses(initializerExpression) is ArrowFunctionSyntax or FunctionExpressionSyntax;
                    TsType rawType;
                    if (deferredCallback)
                    {
                        _diagnosticSuppressionDepth++;
                        try
                        {
                            rawType = EvaluateRawJsxAttribute(attribute, attributeContext);
                        }
                        finally
                        {
                            _diagnosticSuppressionDepth--;
                        }
                    }
                    else
                    {
                        rawType = EvaluateRawJsxAttribute(attribute, attributeContext);
                    }
                    var directIndex = result.Direct.Count;
                    result.Direct.Add((attribute, name, attribute.Name.Span, rawType));
                    result.Operations.Add(new JsxAttributeOperation(directIndex, -1, false));
                    SetJsxAttributeProperty(result.RawProperties, new TsProperty(name, rawType, false, false));
                    if (StrictNullChecks)
                    {
                        (explicitJsxAttributes ??= new Dictionary<string, JsxAttributeSyntax>(StringComparer.Ordinal))[name] = attribute;
                    }

                    if (deferredCallback)
                    {
                        result.DeferredDirectIndexes.Add(directIndex);
                    }
                    break;
                case JsxSpreadAttributeSyntax spread:
                    result.HasSpread = true;
                    var deferredSpread = deferCallbackDiagnostics && effectiveProps is null;
                    TsType rawSpreadType;
                    if (deferredSpread)
                    {
                        _diagnosticSuppressionDepth++;
                        try
                        {
                            rawSpreadType = TypeRelations.Materialize(CheckExpression(spread.Expression));
                        }
                        finally
                        {
                            _diagnosticSuppressionDepth--;
                        }
                    }
                    else if (effectiveProps is not null && !IsJsxUnconstrainedProps(effectiveProps))
                    {
                        rawSpreadType = TypeRelations.Materialize(CheckExpressionWithContextResult(
                            spread.Expression,
                            effectiveProps,
                            reportContextualMismatches: false).Type);
                    }
                    else
                    {
                        rawSpreadType = TypeRelations.Materialize(CheckExpression(spread.Expression));
                    }

                    var spreadIndex = result.Spreads.Count;
                    var spreadResult = new JsxSpreadResult(spread);
                    result.Spreads.Add(spreadResult);
                    result.Operations.Add(new JsxAttributeOperation(-1, spreadIndex, false));
                    if (rawSpreadType.IsAny)
                    {
                        result.HasSpreadAny = true;
                        break;
                    }

                    if (rawSpreadType is ObjectType spreadObject)
                    {
                        spreadResult.Properties = spreadObject.Properties.ToList();
                        foreach (var spreadProperty in spreadObject.Properties)
                        {
                            if (StrictNullChecks &&
                                !spreadProperty.IsOptional &&
                                !spreadProperty.CheckFlags.IsPartial() &&
                                explicitJsxAttributes is not null &&
                                explicitJsxAttributes.TryGetValue(spreadProperty.Name, out var overriddenAttribute))
                            {
                                Report(
                                    overriddenAttribute.Name.Span,
                                    2783,
                                    DiagnosticMessages.Format(2783, overriddenAttribute.Name.Value));
                            }

                            SetJsxAttributeProperty(result.RawProperties, spreadProperty);
                        }
                    }

                    break;
            }
        }

        if (children is { Count: > 0 })
        {
            // Provenance: pinned typescript-go 89d5d5b internal/checker/jsx.go
            // createJsxAttributesTypeFromAttributesProperty. Semantic JSX children are
            // checked after explicit attributes and synthesized as a required
            // ElementChildrenAttribute-named property (or "children" in automatic JSX modes).
            var semanticChildren = GetSemanticJsxChildren(children);
            var childTypes = new List<TsType>(semanticChildren.Count);
            var deferChildCallbacks = deferCallbackDiagnostics && effectiveProps is null;
            for (var i = 0; i < semanticChildren.Count; i++)
            {
                var child = semanticChildren[i];
                if (deferChildCallbacks &&
                    child is JsxExpressionSyntax { Expression: { } childExpression } &&
                    UnwrapParentheses(childExpression) is ArrowFunctionSyntax or FunctionExpressionSyntax)
                {
                    result.DeferredChildIndexes.Add(i);
                    _diagnosticSuppressionDepth++;
                    try
                    {
                        childTypes.Add(CheckJsxChildType(child));
                    }
                    finally
                    {
                        _diagnosticSuppressionDepth--;
                    }

                    continue;
                }

                childTypes.Add(CheckJsxChildType(child));
            }
            result.ChildTypes = childTypes;
            result.SemanticChildren = semanticChildren;
            if (!result.HasSpreadAny && childTypes.Count > 0)
            {
                result.ChildrenPropertyLookupAttempted = true;
                var childrenPropertyName = GetJsxElementChildrenPropertyName(GetJsxNamespaceScope(isOpeningFragment: false));
                if (!string.IsNullOrEmpty(childrenPropertyName))
                {
                    if (result.Direct.Any(entry => entry.Name == childrenPropertyName))
                    {
                        Report(attributes.Span, 2710, DiagnosticMessages.Format(2710, childrenPropertyName));
                    }

                    result.ChildrenPropertyName = childrenPropertyName;
                    var childrenProperty = new TsProperty(
                        childrenPropertyName,
                        BuildJsxChildrenType(childTypes, effectiveProps, childrenPropertyName),
                        false,
                        false);
                    result.ChildrenProperty = childrenProperty;
                    SetJsxAttributeProperty(result.RawProperties, childrenProperty);
                    result.Operations.Add(new JsxAttributeOperation(-1, -1, true));
                }
            }
        }

        result.RawType = new ObjectType(null, () => result.RawProperties) { IsJsxAttributes = true };
        return result;
    }

    private TsType BuildJsxChildrenType(
        IReadOnlyList<TsType> childTypes,
        TsType? effectiveProps,
        string childrenPropertyName)
    {
        if (childTypes.Count == 1)
        {
            return childTypes[0];
        }

        if (effectiveProps is not null &&
            !IsJsxUnconstrainedProps(effectiveProps) &&
            TryFindJsxProperty(effectiveProps, childrenPropertyName, out var targetProperty) &&
            IsTupleContextualType(targetProperty.Type, 0))
        {
            return new TupleType(childTypes);
        }

        return new ArrayType(CreateCollapsedUnion(childTypes));
    }

    private TsType EvaluateRawJsxAttribute(JsxAttributeSyntax attribute, TsType? contextualType = null)
    {
        if (attribute.Initializer is null)
        {
            return new LiteralType(new ExpressionSyntaxValue("true"), PrimitiveType.Boolean);
        }

        if (attribute.Initializer is JsxExpressionSyntax expression)
        {
            CheckGrammarJsxExpression(expression);
            if (expression.Expression is null)
            {
                return ErrorType.Instance;
            }

            if (contextualType is not null &&
                UnwrapParentheses(expression.Expression) is ArrowFunctionSyntax or FunctionExpressionSyntax)
            {
                return CheckExpressionWithContextResult(expression.Expression, contextualType).Type;
            }

            if (contextualType is not null)
            {
                return CheckExpressionWithContextResult(
                    expression.Expression,
                    contextualType,
                    reportContextualMismatches: false).Type;
            }

            return CheckExpression(expression.Expression);
        }

        if (contextualType is not null)
        {
            return CheckExpressionWithContextResult(
                attribute.Initializer,
                contextualType,
                reportContextualMismatches: false).Type;
        }

        return CheckExpression(attribute.Initializer);
    }

    private static void SetJsxAttributeProperty(List<TsProperty> properties, TsProperty property)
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

    private static void RebuildJsxRawProperties(JsxAttributesResult raw)
    {
        raw.RawProperties.Clear();
        foreach (var operation in raw.Operations)
        {
            if (operation.DirectIndex >= 0)
            {
                var entry = raw.Direct[operation.DirectIndex];
                SetJsxAttributeProperty(
                    raw.RawProperties,
                    new TsProperty(entry.Name, entry.RawType, false, false));
            }
            else if (operation.SpreadIndex >= 0)
            {
                foreach (var property in raw.Spreads[operation.SpreadIndex].Properties)
                {
                    SetJsxAttributeProperty(raw.RawProperties, property);
                }
            }
            else if (operation.IsChildren && raw.ChildrenProperty is { } childrenProperty)
            {
                SetJsxAttributeProperty(raw.RawProperties, childrenProperty);
            }
        }
    }

    private void RecheckJsxAttributeCallbacks(
        JsxAttributesResult raw,
        JsxAttributesSyntax attributes,
        TsType? propsForCheck,
        TsType? propsForContext)
    {
        var checkedContext = propsForCheck is null
            ? null
            : DiscriminateJsxContextualProps(attributes, propsForCheck);
        var fallbackContext = propsForContext is null
            ? null
            : DiscriminateJsxContextualProps(attributes, propsForContext);
        var changed = false;
        for (var i = 0; i < raw.Direct.Count; i++)
        {
            var entry = raw.Direct[i];
            if (entry.Attribute.Initializer is not JsxExpressionSyntax { Expression: { } expression } ||
                UnwrapParentheses(expression) is not (ArrowFunctionSyntax or FunctionExpressionSyntax))
            {
                continue;
            }

            var selectedContext = SelectJsxCallbackContext(
                FindJsxContextualFunction(checkedContext, entry.Name),
                FindJsxContextualFunction(fallbackContext, entry.Name));
            var updatedType = CheckJsxCallbackWithContext(expression, selectedContext);
            raw.Direct[i] = (entry.Attribute, entry.Name, entry.NameSpan, updatedType);
            changed = true;
        }

        if (raw.DeferredChildIndexes.Count > 0 &&
            raw.SemanticChildren is { Count: > 0 } semanticChildren &&
            raw.ChildTypes is { } childTypes &&
            childTypes.Count == semanticChildren.Count)
        {
            var childrenPropertyName = raw.ChildrenPropertyName;
            foreach (var childIndex in raw.DeferredChildIndexes)
            {
                if ((uint)childIndex >= (uint)semanticChildren.Count ||
                    semanticChildren[childIndex] is not JsxExpressionSyntax { Expression: { } childExpression })
                {
                    continue;
                }

                FunctionType? selectedContext = null;
                if (!string.IsNullOrEmpty(childrenPropertyName))
                {
                    var checkedChildType = GetJsxChildContextType(
                        checkedContext,
                        childrenPropertyName,
                        semanticChildren.Count,
                        childIndex);
                    var fallbackChildType = GetJsxChildContextType(
                        fallbackContext,
                        childrenPropertyName,
                        semanticChildren.Count,
                        childIndex);
                    selectedContext = SelectJsxCallbackContext(
                        checkedChildType is null ? null : FindContextualFunctionType(checkedChildType),
                        fallbackChildType is null ? null : FindContextualFunctionType(fallbackChildType));
                }

                childTypes[childIndex] = CheckJsxCallbackWithContext(childExpression, selectedContext);
                changed = true;
            }

            if (raw.ChildrenProperty is { } childrenProperty &&
                !string.IsNullOrEmpty(childrenPropertyName))
            {
                raw.ChildrenProperty = childrenProperty with
                {
                    Type = BuildJsxChildrenType(childTypes, propsForCheck, childrenProperty.Name),
                };
            }
        }

        if (raw.Spreads.Count > 0)
        {
            var spreadContext = checkedContext is not null && !IsJsxUnconstrainedProps(checkedContext)
                ? checkedContext
                : fallbackContext is not null && !IsJsxUnconstrainedProps(fallbackContext)
                    ? fallbackContext
                    : null;
            var hasSpreadAny = false;
            foreach (var spread in raw.Spreads)
            {
                var spreadType = spreadContext is null
                    ? TypeRelations.Materialize(CheckExpression(spread.Syntax.Expression))
                    : TypeRelations.Materialize(CheckExpressionWithContextResult(
                        spread.Syntax.Expression,
                        spreadContext,
                        reportContextualMismatches: false).Type);
                spread.Properties = spreadType is ObjectType spreadObject
                    ? spreadObject.Properties.ToList()
                    : [];
                hasSpreadAny |= spreadType.IsAny;
            }

            raw.HasSpreadAny = hasSpreadAny;
            changed = true;
        }

        if (changed)
        {
            RebuildJsxRawProperties(raw);
        }
    }

    private static FunctionType? FindJsxContextualFunction(TsType? rawContext, string propertyName)
    {
        if (rawContext is null ||
            IsJsxUnconstrainedProps(rawContext) ||
            !TryFindJsxProperty(rawContext, propertyName, out var property))
        {
            return null;
        }

        return FindContextualFunctionType(property.Type);
    }

    private static FunctionType? SelectJsxCallbackContext(
        FunctionType? checkedFunction,
        FunctionType? contextualFunction)
    {
        var checkedParametersAreAny = checkedFunction is not null &&
            checkedFunction.Parameters.All(static parameter =>
                TypeRelations.Materialize(parameter.Type).IsAny);
        return contextualFunction is not null && (checkedFunction is null || checkedParametersAreAny)
            ? contextualFunction
            : checkedFunction;
    }

    private TsType? GetJsxChildContextType(
        TsType? rawProps,
        string childrenPropertyName,
        int childCount,
        int childIndex)
    {
        if (rawProps is null ||
            IsJsxUnconstrainedProps(rawProps) ||
            !TryFindJsxProperty(rawProps, childrenPropertyName, out var childrenProperty))
        {
            return null;
        }

        var targetType = childrenProperty.Type;
        if (childCount <= 1)
        {
            return targetType;
        }

        var materialized = TypeRelations.Materialize(targetType);
        if (materialized is ArrayType or TupleType &&
            TryGetJsxChildrenIndexedElementType(materialized, childIndex, out var indexedElement))
        {
            return indexedElement;
        }

        return targetType;
    }

    private TsType CheckJsxCallbackWithContext(ExpressionSyntax expression, FunctionType? context)
    {
        if (context is null)
        {
            return CheckExpression(expression);
        }

        return CheckExpressionWithContextResult(
            expression,
            context,
            reportContextualMismatches: true,
            reportContextualReturnMismatch: true).Type;
    }

    private sealed class JsxFinalAttributes
    {
        public List<TsProperty> Properties { get; } = [];

        public Dictionary<string, TextSpan> DirectSpans { get; } = new(StringComparer.Ordinal);

        public ObjectType Type { get; set; } = new(null);

        public bool HasSpreadAny { get; set; }

        public TsType GetType(string name) => Properties.FirstOrDefault(property => property.Name == name)?.Type ?? PrimitiveType.Any;
    }

    private JsxFinalAttributes WidenJsxAttributes(JsxAttributesResult raw, TsType? effectiveProps)
    {
        var final = new JsxFinalAttributes { HasSpreadAny = raw.HasSpreadAny };
        foreach (var entry in raw.Direct)
        {
            final.DirectSpans[entry.Name] = entry.NameSpan;
        }

        var contextualTupleChildren = raw.ChildTypes is { Count: > 1 } childTypes &&
            raw.ChildrenPropertyName is { } childrenPropertyName &&
            effectiveProps is not null &&
            !IsJsxUnconstrainedProps(effectiveProps) &&
            TryFindJsxProperty(effectiveProps, childrenPropertyName, out var targetChildrenProperty) &&
            IsTupleContextualType(targetChildrenProperty.Type, 0)
                ? childTypes
                : null;
        var targetChildrenType = raw.ChildrenPropertyName is not null &&
            effectiveProps is not null &&
            !IsJsxUnconstrainedProps(effectiveProps) &&
            TryFindJsxProperty(effectiveProps, raw.ChildrenPropertyName, out var rawTargetChildrenProperty)
                ? rawTargetChildrenProperty.Type
                : null;

        foreach (var property in raw.RawProperties)
        {
            TsProperty? targetProperty = null;
            var hasTarget = effectiveProps is not null &&
                !IsJsxUnconstrainedProps(effectiveProps) &&
                TryFindJsxProperty(effectiveProps, property.Name, out targetProperty);
            var preserveLiteral = hasTarget && ShouldPreserveJsxLiteral(targetProperty!.Type);
            TsType valueType;
            if (property.Name == raw.ChildrenPropertyName &&
                raw.ChildTypes is { Count: > 1 } rawChildTypes)
            {
                if (contextualTupleChildren is not null)
                {
                    valueType = new TupleType(contextualTupleChildren);
                }
                else if (targetChildrenType is not null && !ShouldPreserveJsxLiteral(targetChildrenType))
                {
                    valueType = new ArrayType(CreateCollapsedUnion(rawChildTypes.Select(WidenMutableLiteralType)));
                }
                else
                {
                    valueType = preserveLiteral ? property.Type : WidenMutableLiteralType(property.Type);
                }
            }
            else
            {
                valueType = preserveLiteral ? property.Type : WidenMutableLiteralType(property.Type);
            }

            final.Properties.Add(property with { Type = valueType });
        }

        final.Type = new ObjectType(null, () => final.Properties) { IsJsxAttributes = true };
        return final;
    }

    private static bool ShouldPreserveJsxLiteral(TsType? rawTarget) =>
        ShouldPreserveJsxLiteral(rawTarget, new HashSet<TsType>(ReferenceEqualityComparer.Instance));

    private static bool ShouldPreserveJsxLiteral(TsType? rawTarget, HashSet<TsType> active)
    {
        if (rawTarget is null)
        {
            return false;
        }

        var target = TypeRelations.Materialize(rawTarget);
        if (!active.Add(target))
        {
            return false;
        }

        try
        {
            if (ShouldPreserveLiteral(target))
            {
                return true;
            }

            return target switch
            {
                ArrayType array => ShouldPreserveJsxLiteral(array.ElementType, active),
                TupleType tuple => tuple.ElementTypes.Any(element => ShouldPreserveJsxLiteral(element, active)),
                // Nullish union constituents do not provide a literal slot for fresh JSX
                // attributes; `foo?: number` must widen `foo="no"` to `string`.
                UnionType union => union.Types.Any(member =>
                    TypeRelations.Materialize(member) is not PrimitiveType { DisplayName: "null" or "undefined" } &&
                    ShouldPreserveJsxLiteral(member, active)),
                _ => false,
            };
        }
        finally
        {
            active.Remove(target);
        }
    }

    private static bool IsJsxUnconstrainedProps(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type.IsAny || type is ErrorType || type is PrimitiveType { DisplayName: "unknown" };
    }

    private static bool IsJsxEmptyObjectProps(TsType rawType) =>
        TypeRelations.Materialize(rawType) is ObjectType
        {
            Properties.Count: 0,
            IndexSignatures.Count: 0,
            IndexValueType: null,
            CallSignatures.Count: 0,
            ConstructSignatures.Count: 0,
        };

    private void CheckJsxAttributes(ExpressionSyntax tagName, JsxAttributesResult raw, TsType effectiveProps)
    {
        if (raw.HasSpreadAny ||
            IsJsxUnconstrainedProps(effectiveProps))
        {
            return;
        }

        var finalAttributes = WidenJsxAttributes(raw, effectiveProps);
        // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go
        // getNarrowableTypeForReference / hasContextualTypeWithNoGenericTypes. A JSX
        // attribute reference whose contextual property type contains no generics has its
        // instantiable union-constrained constituents replaced by their base constraints.
        for (var i = 0; i < raw.Direct.Count; i++)
        {
            var entry = raw.Direct[i];
            if (!IsJsxContextualReference(entry.Attribute) ||
                !TryFindJsxProperty(effectiveProps, entry.Name, out var contextualProperty))
            {
                continue;
            }

            var contextualType = TypeRelations.Materialize(contextualProperty.Type);
            if (ContainsGenericTypeForJsxContext(contextualType))
            {
                continue;
            }

            var sourceType = finalAttributes.GetType(entry.Name);
            if (!ContainsInstantiableUnionConstraint(sourceType))
            {
                continue;
            }

            var narrowedType = SubstituteJsxContextualConstraints(sourceType);
            var propertyIndex = finalAttributes.Properties.FindIndex(property => property.Name == entry.Name);
            if (propertyIndex >= 0)
            {
                finalAttributes.Properties[propertyIndex] = finalAttributes.Properties[propertyIndex] with { Type = narrowedType };
            }
        }

        var hadPropertyError = false;
        foreach (var entry in raw.Direct)
        {
            if (!TryFindJsxProperty(effectiveProps, entry.Name, out var targetProperty))
            {
                continue;
            }

            var targetType = GetJsxAssignablePropertyType(targetProperty);
            var sourceType = finalAttributes.GetType(entry.Name);
            if (!TypeRelations.IsAssignableTo(sourceType, targetType))
            {
                ReportRelationFailure(sourceType, targetType, entry.NameSpan, 2322);
                hadPropertyError = true;
            }
        }

        if (hadPropertyError)
        {
            return;
        }

        foreach (var property in finalAttributes.Properties)
        {
            if (IsJsxEmptyObjectProps(effectiveProps) &&
                raw.SemanticChildren is { Count: > 0 } &&
                property.Name == raw.ChildrenPropertyName)
            {
                continue;
            }

            if (property.Name.Contains('-', StringComparison.Ordinal))
            {
                continue;
            }

            if (!IsKnownJsxProperty(effectiveProps, property.Name))
            {
                var span = finalAttributes.DirectSpans.TryGetValue(property.Name, out var directSpan) ? directSpan : tagName.Span;
                var message = $"Type '{finalAttributes.Type.DisplayName}' is not assignable to type '{effectiveProps.DisplayName}'.\n  Property '{property.Name}' does not exist on type '{effectiveProps.DisplayName}'.";
                Report(span, 2322, message);
                return;
            }
        }

        if (IsJsxEmptyObjectProps(effectiveProps) &&
            raw.SemanticChildren is { Count: > 0 } &&
            finalAttributes.Properties.All(property => property.Name == raw.ChildrenPropertyName))
        {
            return;
        }

        if (!TypeRelations.TryCheckAssignable(finalAttributes.Type, effectiveProps, out var failure))
        {
            if (TryElaborateJsxChildren(tagName, raw, finalAttributes, effectiveProps))
            {
                return;
            }

            var code = failure.PreferredCode ?? 2322;
            Report(tagName.Span, code, failure.Format());
        }
    }

    // Provenance: pinned typescript-go 89d5d5b internal/checker/jsx.go
    // elaborateJsxComponents / elaborateIterableOrArrayLikeTargetElementwise.
    // When the attributes relation fails for a JSX element with semantic children,
    // report arity/text/element errors against the children prop before falling back
    // to the whole-attributes relation diagnostic.
    private bool TryElaborateJsxChildren(
        ExpressionSyntax tagName,
        JsxAttributesResult raw,
        JsxFinalAttributes finalAttributes,
        TsType effectiveProps)
    {
        if (raw.SemanticChildren is not { Count: > 0 } semanticChildren ||
            raw.ChildTypes is not { Count: > 0 } childTypes ||
            semanticChildren.Count != childTypes.Count)
        {
            return false;
        }

        var configuredChildrenName = raw.ChildrenPropertyLookupAttempted
            ? raw.ChildrenPropertyName
            : GetJsxElementChildrenPropertyName(GetJsxNamespaceScope(isOpeningFragment: false));
        var childrenPropertyName = string.IsNullOrEmpty(configuredChildrenName)
            ? "children"
            : configuredChildrenName;
        if (!TryFindJsxProperty(effectiveProps, childrenPropertyName, out var targetChildrenProperty))
        {
            return false;
        }

        var targetChildrenType = GetContextualPropertyType(targetChildrenProperty);
        var sourceChildrenProperty = finalAttributes.Properties.FirstOrDefault(
            property => property.Name == childrenPropertyName);
        var sourceChildrenType = sourceChildrenProperty?.Type ?? PrimitiveType.Undefined;
        var hasGlobalIterable = HasGlobalIterableType();
        var arrayLikeParts = new List<TsType>();
        var nonArrayLikeParts = new List<TsType>();
        var targetMaterialized = TypeRelations.Materialize(targetChildrenType);
        if (targetMaterialized is UnionType targetUnion)
        {
            foreach (var member in targetUnion.Types)
            {
                ClassifyTargetPart(member);
            }
        }
        else
        {
            ClassifyTargetPart(targetMaterialized);
        }

        if (semanticChildren.Count == 1)
        {
            var child = semanticChildren[0];
            var childType = childTypes[0];
            if (nonArrayLikeParts.Count > 0)
            {
                var effectiveChildType = ShouldPreserveLiteral(targetChildrenType)
                    ? childType
                    : WidenMutableLiteralType(childType);
                if (TypeRelations.IsAssignableTo(effectiveChildType, targetChildrenType))
                {
                    return false;
                }

                if (child is JsxTextSyntax)
                {
                    Report(
                        child.Span,
                        2747,
                        DiagnosticMessages.Format(
                            2747,
                            GetJsxTagNameText(tagName),
                            childrenPropertyName,
                            targetChildrenType.DisplayName));
                    return true;
                }

                ReportRelationFailure(effectiveChildType, targetChildrenType, child.Span, 2322);
                return true;
            }

            var singleChildType = ShouldPreserveLiteral(targetChildrenType)
                ? sourceChildrenType
                : WidenMutableLiteralType(sourceChildrenType);
            if (TypeRelations.IsAssignableTo(singleChildType, targetChildrenType))
            {
                return false;
            }

            Report(
                tagName.Span,
                2745,
                DiagnosticMessages.Format(2745, childrenPropertyName, targetChildrenType.DisplayName));
            return true;
        }

        if (arrayLikeParts.Count == 0)
        {
            if (TypeRelations.IsAssignableTo(sourceChildrenType, targetChildrenType))
            {
                return false;
            }

            Report(
                tagName.Span,
                2746,
                DiagnosticMessages.Format(2746, childrenPropertyName, targetChildrenType.DisplayName));
            return true;
        }

        var iterationTypes = new List<TsType>();
        foreach (var part in arrayLikeParts.Concat(nonArrayLikeParts))
        {
            if (TypeRelations.Materialize(part) is ArrayType or TupleType)
            {
                continue;
            }

            if (TryGetJsxChildrenIterationElementType(part, out var iterationElement))
            {
                iterationTypes.Add(iterationElement);
            }
        }

        var iterationType = iterationTypes.Count == 0 ? null : CreateCollapsedUnion(iterationTypes);
        var arrayOrTupleParts = arrayLikeParts
            .Where(static part => TypeRelations.Materialize(part) is ArrayType or TupleType)
            .ToArray();
        var reported = false;
        for (var i = 0; i < semanticChildren.Count; i++)
        {
            TsType? targetElementType = null;
            if (arrayOrTupleParts.Length > 0)
            {
                var indexedTypes = new List<TsType>();
                foreach (var part in arrayOrTupleParts)
                {
                    if (TryGetJsxChildrenIndexedElementType(part, i, out var indexedElement))
                    {
                        indexedTypes.Add(indexedElement);
                    }
                }

                if (indexedTypes.Count > 0)
                {
                    targetElementType = CreateCollapsedUnion(indexedTypes);
                }
            }

            if (iterationType is not null)
            {
                targetElementType = targetElementType is null
                    ? iterationType
                    : CreateCollapsedUnion([targetElementType, iterationType]);
            }

            if (targetElementType is null)
            {
                continue;
            }

            var child = semanticChildren[i];
            var childType = childTypes[i];
            var effectiveChildType = ShouldPreserveLiteral(targetElementType)
                ? childType
                : WidenMutableLiteralType(childType);
            if (TypeRelations.IsAssignableTo(effectiveChildType, targetElementType))
            {
                continue;
            }

            if (child is JsxTextSyntax)
            {
                Report(
                    child.Span,
                    2747,
                    DiagnosticMessages.Format(
                        2747,
                        GetJsxTagNameText(tagName),
                        childrenPropertyName,
                        targetChildrenType.DisplayName));
            }
            else
            {
                ReportRelationFailure(effectiveChildType, targetElementType, child.Span, 2322);
            }

            reported = true;
        }

        return reported;

        void ClassifyTargetPart(TsType part)
        {
            if (IsJsxChildrenArrayLikeType(part, hasGlobalIterable))
            {
                arrayLikeParts.Add(part);
            }
            else
            {
                nonArrayLikeParts.Add(part);
            }
        }
    }

    private bool HasGlobalIterableType()
    {
        if (Options is { NoLib: true })
        {
            return false;
        }

        if (Options?.Lib is { Count: > 0 } lib)
        {
            foreach (var rawName in lib)
            {
                var name = rawName.Trim().Replace('\\', '/').ToLowerInvariant();
                var slash = name.LastIndexOf('/');
                if (slash >= 0)
                {
                    name = name[(slash + 1)..];
                }

                if (name.StartsWith("lib.", StringComparison.Ordinal))
                {
                    name = name[4..];
                }

                if (name.EndsWith(".d.ts", StringComparison.Ordinal))
                {
                    name = name[..^5];
                }

                var dot = name.IndexOf('.');
                var root = dot >= 0 ? name[..dot] : name;
                if (root == "esnext" ||
                    root == "es6" ||
                    (root is "es2015" or "es2016" or "es2017" or "es2018" or "es2019" or "es2020" or "es2021" or "es2022" or "es2023" or "es2024" or "es2025") &&
                    (dot < 0 || name.EndsWith(".full", StringComparison.Ordinal) || name.Contains(".iterable", StringComparison.Ordinal)) ||
                    name.Contains("iterable", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        var target = (Options?.Target ?? "es2025").Trim().ToLowerInvariant();
        return target is not ("es3" or "es5");
    }

    private bool IsJsxChildrenArrayLikeType(TsType rawType, bool hasGlobalIterable)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ArrayType or TupleType => true,
            UnionType union => union.Types.Any(member => IsJsxChildrenArrayLikeType(member, hasGlobalIterable)),
            IntersectionType intersection => intersection.Types.Any(member => IsJsxChildrenArrayLikeType(member, hasGlobalIterable)),
            TypeParameterType { Constraint: { } constraint } => IsJsxChildrenArrayLikeType(constraint, hasGlobalIterable),
            PrimitiveType { DisplayName: "string" } => hasGlobalIterable,
            LiteralType { BaseType.DisplayName: "string" } => hasGlobalIterable,
            _ => hasGlobalIterable && TryGetIterableElementType(type, out _),
        };
    }

    private bool TryGetJsxChildrenIterationElementType(TsType rawPart, out TsType elementType)
    {
        switch (TypeRelations.Materialize(rawPart))
        {
            case ArrayType array:
                elementType = array.ElementType;
                return true;
            case TupleType tuple when tuple.ElementTypes.Count > 0:
                elementType = CreateCollapsedUnion(tuple.ElementTypes);
                return true;
            case PrimitiveType { DisplayName: "string" } or LiteralType { BaseType.DisplayName: "string" }:
                elementType = PrimitiveType.String;
                return true;
            case IntersectionType intersection:
                foreach (var member in intersection.Types)
                {
                    if (TryGetJsxChildrenIterationElementType(member, out elementType))
                    {
                        return true;
                    }
                }

                break;
            case TypeParameterType { Constraint: { } constraint }:
                return TryGetJsxChildrenIterationElementType(constraint, out elementType);
            default:
                if (TryGetIterableElementType(TypeRelations.Materialize(rawPart), out elementType))
                {
                    return true;
                }

                break;
        }

        elementType = null!;
        return false;
    }

    private bool TryGetJsxChildrenIndexedElementType(TsType rawPart, int index, out TsType elementType)
    {
        switch (TypeRelations.Materialize(rawPart))
        {
            case ArrayType array:
                elementType = array.ElementType;
                return true;
            case TupleType tuple:
                if (index < tuple.ElementTypes.Count)
                {
                    elementType = tuple.ElementTypes[index] is ArrayType rest && index == tuple.ElementTypes.Count - 1
                        ? rest.ElementType
                        : GetContextualTupleElementType(tuple, index);
                    return true;
                }

                if (tuple.ElementTypes.Count > 0 && tuple.ElementTypes[^1] is ArrayType restElement)
                {
                    elementType = restElement.ElementType;
                    return true;
                }

                elementType = PrimitiveType.Undefined;
                return true;
            default:
                elementType = null!;
                return false;
        }
    }

    private static bool TryFindJsxProperty(TsType rawTarget, string name, out TsProperty property)
    {
        var target = TypeRelations.Materialize(rawTarget);
        switch (target)
        {
            case ObjectType objectType:
                var direct = objectType.Properties.FirstOrDefault(candidate => candidate.Name == name);
                if (direct is not null)
                {
                    property = BindJsxPropertyThis(direct, objectType);
                    return true;
                }

                if (objectType.GetIndexValueType(PrimitiveType.String) is { } indexValue)
                {
                    property = new TsProperty(
                        name,
                        TypeRelations.SubstituteThis(indexValue, objectType),
                        false,
                        false);
                    return true;
                }

                break;
            case IntersectionType intersection:
                TsProperty? optionalCandidate = null;
                foreach (var member in intersection.Types)
                {
                    if (TryFindJsxProperty(member, name, out var memberProperty))
                    {
                        if (!memberProperty.IsOptional)
                        {
                            property = memberProperty;
                            return true;
                        }

                        optionalCandidate ??= memberProperty;
                    }
                }

                if (optionalCandidate is not null)
                {
                    property = optionalCandidate;
                    return true;
                }

                break;
            case UnionType union:
                TsProperty? combinedProperty = null;
                foreach (var member in union.Types)
                {
                    if (!TryFindJsxProperty(member, name, out var memberProperty))
                    {
                        continue;
                    }

                    if (combinedProperty is null)
                    {
                        combinedProperty = memberProperty;
                    }
                    else
                    {
                        combinedProperty = combinedProperty with
                        {
                            Type = new UnionType([combinedProperty.Type, memberProperty.Type]),
                            IsOptional = combinedProperty.IsOptional || memberProperty.IsOptional,
                            IsReadonly = combinedProperty.IsReadonly && memberProperty.IsReadonly,
                        };
                    }
                }

                if (combinedProperty is not null)
                {
                    property = combinedProperty;
                    return true;
                }

                break;
            case TypeParameterType { Constraint: not null } parameter:
                return TryFindJsxProperty(parameter.Constraint, name, out property);
        }

        property = null!;
        return false;
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // getTypeOfPropertyOfContextualType applies getTypeWithThisArgument to substitute the
    // polymorphic `this` in a property signature with its containing JSX props type.
    private static TsProperty BindJsxPropertyThis(TsProperty property, ObjectType owner)
    {
        var boundType = TypeRelations.SubstituteThis(property.Type, owner);
        return ReferenceEquals(boundType, property.Type)
            ? property
            : property with { Type = boundType };
    }

    private static bool IsJsxContextualReference(JsxAttributeSyntax attribute)
    {
        if (attribute.Initializer is not JsxExpressionSyntax { Expression: { } expression })
        {
            return false;
        }

        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        while (expression is NonNullExpressionSyntax nonNull)
        {
            expression = nonNull.Expression;
            while (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
            }
        }

        return expression is IdentifierExpressionSyntax or PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax;
    }

    private static bool ContainsGenericTypeForJsxContext(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            TypeParameterType => true,
            UnionType union => union.Types.Any(ContainsGenericTypeForJsxContext),
            IntersectionType intersection => intersection.Types.Any(ContainsGenericTypeForJsxContext),
            _ => (TypeFlagsClassifier.GetFlags(type) & TypeFlags.Instantiable) != 0,
        };
    }

    private static bool ContainsInstantiableUnionConstraint(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case TypeParameterType { Constraint: { } constraint }:
                var constraintFlags = TypeFlagsClassifier.GetFlags(TypeRelations.Materialize(constraint));
                if ((constraintFlags & (TypeFlags.Union | TypeFlags.Nullable)) != 0)
                {
                    return true;
                }

                return ContainsInstantiableUnionConstraint(constraint);
            case UnionType union:
                return union.Types.Any(ContainsInstantiableUnionConstraint);
            case IntersectionType intersection:
                return intersection.Types.Any(ContainsInstantiableUnionConstraint);
            default:
                return false;
        }
    }

    private static TsType SubstituteJsxContextualConstraints(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case TypeParameterType { Constraint: { } constraint } parameter:
                var effectiveConstraint = TypeRelations.Materialize(parameter.ActualConstraint ?? constraint);
                var constraintFlags = TypeFlagsClassifier.GetFlags(effectiveConstraint);
                if ((constraintFlags & (TypeFlags.Union | TypeFlags.Nullable)) == 0)
                {
                    return type;
                }

                return SubstituteJsxContextualConstraints(effectiveConstraint);
            case EnumType enumType when !enumType.HasUnknownValues && enumType.KnownNumericValues.Count > 0:
                var members = new List<TsType>(enumType.KnownNumericValues.Count);
                foreach (var value in enumType.KnownNumericValues)
                {
                    members.Add(new LiteralType(
                        new ExpressionSyntaxValue(value == 0 ? "0" : value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)),
                        PrimitiveType.Number));
                }

                return members.Count == 1 ? members[0] : new UnionType(members);
            case UnionType union:
                return new UnionType(union.Types.Select(SubstituteJsxContextualConstraints));
            case IntersectionType intersection:
                return new IntersectionType(intersection.Types.Select(SubstituteJsxContextualConstraints).ToArray());
            default:
                return type;
        }
    }

    private static bool IsKnownJsxProperty(TsType rawTarget, string name)
    {
        var target = TypeRelations.Materialize(rawTarget);
        switch (target)
        {
            case ObjectType objectType:
                return objectType.Properties.Any(property => property.Name == name) ||
                    objectType.GetIndexValueType(PrimitiveType.String) is not null;
            case IntersectionType intersection:
                return intersection.Types.Any(member => IsKnownJsxProperty(member, name));
            case UnionType union:
                return union.Types.Any(member => IsKnownJsxProperty(member, name));
            case TypeParameterType { Constraint: not null } parameter:
                return IsKnownJsxProperty(parameter.Constraint, name);
            default:
                return true;
        }
    }

    private TsType GetJsxAssignablePropertyType(TsProperty property)
    {
        if (property.IsOptional && StrictNullChecks && !ExactOptionalPropertyTypes)
        {
            if (property.Type is UnionType union && union.Types.Any(static member => member is PrimitiveType { DisplayName: "undefined" }))
            {
                return property.Type;
            }

            return new UnionType([property.Type, PrimitiveType.Undefined]);
        }

        return property.Type;
    }

    private List<JsxSignatureInfo> GetJsxSignatures(TsType rawTagType)
    {
        var tagType = TypeRelations.Materialize(rawTagType);
        var result = new List<JsxSignatureInfo>();
        switch (tagType)
        {
            case FunctionType function:
                result.Add(new JsxSignatureInfo(function.Parameters, function.TypeParameters, function.ReturnType, IsConstruct: false));
                break;
            case ConstructorType constructor:
                result.Add(new JsxSignatureInfo(constructor.Parameters, constructor.TypeParameters, constructor.InstanceType, IsConstruct: true));
                break;
            case ObjectType objectType:
                if (objectType.ConstructSignatures.Count > 0)
                {
                    foreach (var construct in objectType.ConstructSignatures)
                    {
                        result.Add(new JsxSignatureInfo(construct.Parameters, construct.TypeParameters, construct.InstanceType, IsConstruct: true));
                    }
                }
                else
                {
                    foreach (var call in objectType.CallSignatures)
                    {
                        result.Add(new JsxSignatureInfo(call.Parameters, call.TypeParameters, call.ReturnType, IsConstruct: false));
                    }
                }

                break;
            case UnionType union:
                foreach (var member in union.Types)
                {
                    result.AddRange(GetJsxSignatures(member));
                }

                break;
        }

        return result;
    }

    private JsxReferenceKind GetJsxReferenceKind(TsType rawTagType)
    {
        var tagType = TypeRelations.Materialize(rawTagType);
        switch (tagType)
        {
            case FunctionType:
                return JsxReferenceKind.Function;
            case ConstructorType:
                return JsxReferenceKind.Component;
            case ObjectType objectType:
                if (objectType.ConstructSignatures.Count > 0)
                {
                    return JsxReferenceKind.Component;
                }

                return objectType.CallSignatures.Count > 0 ? JsxReferenceKind.Function : JsxReferenceKind.Mixed;
            case UnionType union:
                var kinds = union.Types.Select(GetJsxReferenceKind).Distinct().ToArray();
                return kinds.Length == 1 ? kinds[0] : JsxReferenceKind.Mixed;
            default:
                return JsxReferenceKind.Mixed;
        }
    }

    private Dictionary<object, TsType> BindJsxTypeArguments(
        JsxSignatureInfo signature,
        IReadOnlyList<TsType> explicitTypeArguments,
        TsType propsParameter,
        JsxAttributesResult rawAttributes)
    {
        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < signature.TypeParameters.Count && i < explicitTypeArguments.Count; i++)
        {
            mapping[signature.TypeParameters[i].Identity] = explicitTypeArguments[i];
        }

        InferTypeArguments(
            propsParameter,
            BuildJsxInferenceType(rawAttributes),
            mapping,
            signature.TypeParameters);
        if (signature.TypeParameters.Any(typeParameter => !mapping.ContainsKey(typeParameter.Identity)))
        {
            // Callback-only generics still infer from their explicit annotations or raw
            // shape in the normal contextual pass. Parameters already bound from sibling
            // non-callback attributes keep their higher-priority candidates.
            InferTypeArguments(propsParameter, rawAttributes.RawType, mapping, signature.TypeParameters);
        }

        foreach (var typeParameter in signature.TypeParameters)
        {
            if (!mapping.ContainsKey(typeParameter.Identity))
            {
                mapping[typeParameter.Identity] = GetMissingTypeArgument(typeParameter, mapping);
            }
        }

        return mapping;
    }

    private void ValidateJsxExplicitTypeArguments(
        IReadOnlyList<JsxSignatureInfo> signatures,
        IReadOnlyList<TypeSyntax> typeArgumentSyntax,
        IReadOnlyList<TsType> typeArguments)
    {
        if (typeArguments.Count == 0 || signatures.Count == 0)
        {
            return;
        }

        var hasArityCandidate = false;
        (int Index, TsType Argument, TsType Constraint)? firstConstraintFailure = null;
        foreach (var signature in signatures)
        {
            var typeParameters = signature.TypeParameters;
            var minimum = typeParameters.Count(static parameter => parameter.DefaultType is null);
            if (typeArguments.Count < minimum || typeArguments.Count > typeParameters.Count)
            {
                continue;
            }

            hasArityCandidate = true;
            var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
            var matched = true;
            for (var i = 0; i < typeArguments.Count; i++)
            {
                var parameter = typeParameters[i];
                var constraint = parameter.ActualConstraint ?? parameter.Constraint;
                if (constraint is not null)
                {
                    constraint = TypeRelations.Materialize(
                        TypeRelations.Substitute(constraint, mapping));
                    if (!TypeRelations.IsAssignableTo(typeArguments[i], constraint))
                    {
                        firstConstraintFailure ??= (i, typeArguments[i], constraint);
                        matched = false;
                        break;
                    }
                }

                mapping[parameter.Identity] = typeArguments[i];
            }

            if (matched)
            {
                return;
            }
        }

        var reportSpan = typeArgumentSyntax.Count > 0
            ? typeArgumentSyntax[0].Span
            : default;
        if (!hasArityCandidate)
        {
            var expected = signatures[0].TypeParameters.Count.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
            if (signatures.Count == 1 &&
                signatures[0].TypeParameters.Count(static parameter => parameter.DefaultType is null) <
                signatures[0].TypeParameters.Count)
            {
                var minimum = signatures[0].TypeParameters.Count(static parameter => parameter.DefaultType is null);
                expected = $"{minimum}-{signatures[0].TypeParameters.Count}";
            }

            Report(reportSpan, 2558, DiagnosticMessages.Format(2558, expected, typeArguments.Count));
            return;
        }

        if (firstConstraintFailure is { } failure && failure.Index < typeArgumentSyntax.Count)
        {
            Report(
                typeArgumentSyntax[failure.Index].Span,
                2344,
                DiagnosticMessages.Format(
                    2344,
                    failure.Argument.DisplayName,
                    failure.Constraint.DisplayName));
        }
    }

    private static TsType BuildJsxInferenceType(JsxAttributesResult raw)
    {
        if (raw.DeferredDirectIndexes.Count == 0 && raw.DeferredChildIndexes.Count == 0)
        {
            return raw.RawType;
        }

        var properties = new List<TsProperty>();
        foreach (var operation in raw.Operations)
        {
            if (operation.DirectIndex >= 0)
            {
                var entry = raw.Direct[operation.DirectIndex];
                var propertyType = raw.DeferredDirectIndexes.Contains(operation.DirectIndex)
                    ? JsxDeferredCallbackType.Instance
                    : entry.RawType;
                SetJsxAttributeProperty(properties, new TsProperty(entry.Name, propertyType, false, false));
            }
            else if (operation.SpreadIndex >= 0)
            {
                foreach (var property in raw.Spreads[operation.SpreadIndex].Properties)
                {
                    SetJsxAttributeProperty(properties, property);
                }
            }
            else if (operation.IsChildren && raw.ChildrenProperty is { } childrenProperty)
            {
                var propertyType = raw.DeferredChildIndexes.Count > 0
                    ? JsxDeferredCallbackType.Instance
                    : childrenProperty.Type;
                SetJsxAttributeProperty(properties, childrenProperty with { Type = propertyType });
            }
        }

        return new ObjectType(null, () => properties);
    }

    private static TsType BuildJsxContextualParameter(
        TsType rawPropsParameter,
        JsxSignatureInfo signature,
        IReadOnlyDictionary<object, TsType> inferredMapping)
    {
        if (signature.TypeParameters.Count == 0)
        {
            return rawPropsParameter;
        }

        var contextualMapping = new Dictionary<object, TsType>(
            inferredMapping,
            ReferenceEqualityComparer.Instance);
        foreach (var typeParameter in signature.TypeParameters)
        {
            if (typeParameter.Constraint is null)
            {
                continue;
            }

            var contextualConstraint = TypeRelations.Materialize(
                TypeRelations.Substitute(typeParameter.Constraint, inferredMapping));
            contextualMapping[typeParameter.Identity] = contextualConstraint;
        }

        return TypeRelations.Materialize(TypeRelations.Substitute(rawPropsParameter, contextualMapping));
    }

    private string? GetJsxElementPropertiesName(NamespaceScope? scope) =>
        GetJsxElementAttributesContainerName(scope, "ElementAttributesProperty");

    // Provenance: pinned typescript-go 89d5d5b internal/checker/jsx.go
    // getJsxElementChildrenPropertyName / getNameFromJsxElementAttributesContainer.
    private string? GetJsxElementChildrenPropertyName(NamespaceScope? scope)
    {
        var jsx = Options?.Jsx ?? "preserve";
        if (string.Equals(jsx, "react-jsx", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(jsx, "react-jsxdev", StringComparison.OrdinalIgnoreCase))
        {
            return "children";
        }

        return GetJsxElementAttributesContainerName(scope, "ElementChildrenAttribute");
    }

    private string? GetJsxElementAttributesContainerName(NamespaceScope? scope, string containerName)
    {
        var symbol = GetJsxNamespaceType(scope, containerName);
        if (symbol is null)
        {
            return null;
        }

        if (TypeRelations.Materialize(symbol.Type) is ObjectType objectType)
        {
            var properties = objectType.Properties;
            if (properties.Count == 0)
            {
                return string.Empty;
            }

            if (properties.Count == 1)
            {
                return properties[0].Name;
            }

            Report(symbol is InterfaceSymbol interfaceSymbol ? interfaceSymbol.Declaration.Name.Span : symbol.Span,
                2608,
                DiagnosticMessages.Format(2608, containerName));
        }

        return null;
    }

    private TsType GetJsxClassAttributesType(
        TsType instanceType,
        TsType propsParameter,
        NamespaceScope? jsxScope,
        JsxAttributesSyntax attributes,
        TextSpan elementSpan)
    {
        var propertiesName = GetJsxElementPropertiesName(jsxScope);
        if (propertiesName is null)
        {
            return propsParameter;
        }

        if (propertiesName.Length == 0)
        {
            return instanceType;
        }

        // Provenance: pinned typescript-go internal/checker/jsx.go
        // getJsxPropsTypeForSignatureFromMember returns the instance type unchanged when it
        // is `any`, leaving class attributes unconstrained instead of reporting TS2607.
        if (TypeRelations.Materialize(instanceType).IsAny)
        {
            return instanceType;
        }

        if (TryFindJsxProperty(instanceType, propertiesName, out var property))
        {
            return GetJsxAssignablePropertyType(property);
        }

        if (attributes.Properties.Count > 0)
        {
            Report(elementSpan, 2607, DiagnosticMessages.Format(2607, propertiesName));
        }

        return PrimitiveType.Unknown;
    }

    private TsType ApplyJsxIntrinsicAttributes(TsType propsType, TsType hostType, bool isConstruct, NamespaceScope? scope)
    {
        if (IsJsxUnconstrainedProps(propsType))
        {
            return propsType;
        }

        var current = propsType;
        if (isConstruct)
        {
            var classAttributesSymbol = GetJsxNamespaceType(scope, "IntrinsicClassAttributes");
            if (classAttributesSymbol is not null)
            {
                var classAttributes = InstantiateJsxIntrinsicType(classAttributesSymbol, hostType);
                current = new IntersectionType([classAttributes, current]);
            }
        }

        var attributesSymbol = GetJsxNamespaceType(scope, "IntrinsicAttributes");
        if (attributesSymbol is not null)
        {
            var attributes = InstantiateJsxIntrinsicType(attributesSymbol, null);
            current = new IntersectionType([attributes, current]);
        }

        return current;
    }

    private static TsType InstantiateJsxIntrinsicType(TypeSymbol symbol, TsType? hostType)
    {
        if (symbol is InterfaceSymbol interfaceSymbol && interfaceSymbol.EffectiveTypeParameters.Count > 0)
        {
            return interfaceSymbol.Instantiate(hostType is null ? [] : [hostType]);
        }

        if (symbol is TypeAliasSymbol aliasSymbol && aliasSymbol.Declaration.TypeParameters.Count > 0 && hostType is not null)
        {
            return aliasSymbol.Instantiate([hostType]);
        }

        return symbol.Type;
    }

    private TsType ApplyJsxLibraryManagedAttributes(
        ExpressionSyntax tagName,
        TsType tagType,
        TsType propsType,
        NamespaceScope? jsxScope)
    {
        var managedSymbol = GetJsxNamespaceType(jsxScope, "LibraryManagedAttributes");
        if (managedSymbol is null)
        {
            return propsType;
        }

        var staticType = GetJsxStaticTagType(tagName, tagType);
        // Display names are not identities: block-local components can share the same
        // tag/props spelling while having disjoint managed attribute shapes. Include the
        // actual type graph identities in the cache key.
        var key = $"{tagName.Text}|" +
            $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(tagType)}:" +
            $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(staticType)}:" +
            $"{staticType.DisplayName}|" +
            $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(propsType)}:" +
            propsType.DisplayName;
        if (_jsxManagedAttributesCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        TsType result;
        if (managedSymbol is TypeAliasSymbol alias)
        {
            result = alias.Instantiate([staticType, propsType]);
        }
        else if (managedSymbol is InterfaceSymbol interfaceSymbol)
        {
            result = interfaceSymbol.Instantiate([staticType, propsType]);
        }
        else
        {
            result = managedSymbol.Type;
        }

        result = TypeRelations.MaterializeFresh(result);
        if (managedSymbol is TypeAliasSymbol
            {
                Name: "LibraryManagedAttributes",
                Declaration.Type: not ConditionalTypeSyntax,
            })
        {
            var aliasDisplayName = $"LibraryManagedAttributes<{staticType.DisplayName}, {propsType.DisplayName}>";
            if (!string.Equals(result.DisplayName, aliasDisplayName, StringComparison.Ordinal))
            {
                result = WithJsxManagedAttributeDisplay(result, aliasDisplayName);
            }
        }

        _jsxManagedAttributesCache[key] = result;
        return result;
    }

    private static TsType WithJsxManagedAttributeDisplay(TsType type, string aliasDisplayName) =>
        type switch
        {
            ObjectType objectType => new ObjectType(
                objectType.Name,
                () => objectType.Properties,
                objectType.TypeArguments,
                objectType.IndexValueType,
                objectType.ConstructSignatures,
                objectType.CallSignatures,
                objectType.ArrayElementType,
                objectType.IsArrayDerived,
                aliasDisplayName,
                objectType.IndexSignatures)
            {
                IsFreshLiteral = objectType.IsFreshLiteral,
                OriginatesFromObjectLiteral = objectType.OriginatesFromObjectLiteral,
                ContainsSpread = objectType.ContainsSpread,
                IsMaterializedMappedType = objectType.IsMaterializedMappedType,
                IsUnresolvedMappedProxy = objectType.IsUnresolvedMappedProxy,
                UnresolvedMappedKeyConstraint = objectType.UnresolvedMappedKeyConstraint,
                SourceMappedType = objectType.SourceMappedType,
                MappedIntersectionSource = objectType.MappedIntersectionSource,
                GenericSymbol = objectType.GenericSymbol,
                GenericArguments = objectType.GenericArguments,
                IsClassConstructorValue = objectType.IsClassConstructorValue,
            },
            UnionType union => new UnionType(union.Types)
            {
                AliasDisplayName = aliasDisplayName,
            },
            IntersectionType intersection => new IntersectionType(intersection.Types)
            {
                AliasDisplayName = aliasDisplayName,
            },
            MappedType mapped => new MappedType(
                mapped.Parameter,
                mapped.Constraint,
                mapped.NameType,
                mapped.ValueType,
                mapped.IsOptional,
                mapped.IsReadonly,
                mapped.RemoveOptional,
                mapped.RemoveReadonly,
                mapped.HomomorphicSource,
                mapped.HomomorphicConstraint,
                mapped.HomomorphicSourceParameter,
                mapped.DisplayText,
                mapped.RebindableSourceParameter,
                mapped.RebindableNameType,
                mapped.RebindableValueType,
                mapped.HomomorphicSourceVariable,
                mapped.DiagnosticResolver)
            {
                AliasDisplayName = aliasDisplayName,
                IsSelfIndexedRecursiveAlias = mapped.IsSelfIndexedRecursiveAlias,
            },
            _ => type,
        };

    private TsType GetJsxStaticTagType(ExpressionSyntax tagName, TsType rawTagType)
    {
        var tagType = TypeRelations.Materialize(rawTagType);
        if (tagType is ConstructorType constructor &&
            tagName is IdentifierNameSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var valueSymbol) &&
            valueSymbol.DeclarationTypeSymbol is ClassSymbol classSymbol)
        {
            var environment = _resolver.CreateTypeArgumentMap(classSymbol.Declaration.TypeParameters);
            var staticProperties = ResolveClassStaticProperties(classSymbol.Declaration, environment);
            return new ObjectType($"typeof {classSymbol.Name}", () => staticProperties, environment, constructSignatures: [constructor])
            {
                IsClassConstructorValue = true,
            };
        }

        return tagType;
    }

    private IReadOnlyList<TsProperty> ResolveClassStaticProperties(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment)
    {
        if (_classStaticMemberCache.TryGetValue(declaration, out var cached))
        {
            return cached;
        }

        var properties = new List<TsProperty>();
        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    if ((property.Modifiers & SyntaxModifiers.Static) == 0)
                    {
                        break;
                    }

                    TsType propertyType;
                    if (property.Type is not null)
                    {
                        propertyType = _resolver.ResolveType(property.Type, environment);
                    }
                    else if (property.Initializer is not null)
                    {
                        propertyType = InferClassStaticInitializerType(property.Initializer, environment);
                    }
                    else
                    {
                        // Provenance: pinned typescript-go internal/checker/checker.go
                        // getTypeForVariableLikeDeclaration / getFlowTypeInStaticBlocks infers
                        // unannotated static properties from reachable static-block assignments.
                        propertyType = TryInferStaticBlockPropertyType(declaration, property, environment) ??
                            PrimitiveType.Any;
                    }

                    AddOrMergeStaticProperty(properties, new TsProperty(
                        Unquote(property.Name.Value),
                        propertyType,
                        property.IsOptional,
                        (property.Modifiers & SyntaxModifiers.Readonly) != 0,
                        CheckFlags: TypeResolver.GetAccessibilityCheckFlags(property.Modifiers),
                        Declaration: property));
                    break;
                case MethodDeclarationSyntax method:
                    if ((method.Modifiers & SyntaxModifiers.Static) == 0)
                    {
                        break;
                    }

                    var methodEnvironment = _resolver.CreateTypeArgumentMap(method.TypeParameters, environment);
                    var methodValueBindings = TypeResolver.CreateTypeQueryBindings();
                    var runtimeParameters = TypeResolver.GetRuntimeParameters(method.Parameters);
                    var parameters = new ParameterType[runtimeParameters.Count];
                    for (var i = 0; i < runtimeParameters.Count; i++)
                    {
                        parameters[i] = _resolver.ResolveParameterWithTypeQueryBindings(
                            runtimeParameters[i],
                            methodEnvironment,
                            methodValueBindings,
                            reportUnusedRenames: method.Body is null);
                    }
                    TypePredicateInfo? methodPredicate = null;
                    TsType returnType;
                    if (method.ReturnType is TypePredicateSyntax typePredicate)
                    {
                        methodPredicate = TypePredicateInfo.FromSyntax(
                            typePredicate,
                            typePredicate.Type is null
                                ? null
                                : _resolver.ResolveTypeWithTypeQueryBindings(typePredicate.Type, methodEnvironment, methodValueBindings));
                        returnType = typePredicate.IsAsserts ? PrimitiveType.Void : PrimitiveType.Boolean;
                    }
                    else
                    {
                        returnType = method.ReturnType is null
                            ? PrimitiveType.Any
                            : _resolver.ResolveTypeWithTypeQueryBindings(method.ReturnType, methodEnvironment, methodValueBindings);
                    }

                    AddOrMergeStaticProperty(properties, new TsProperty(
                        Unquote(method.Name.Value),
                        new FunctionType(
                            parameters,
                            returnType,
                            typeParameters: TypeResolver.GetTypeParameters(methodEnvironment, method.TypeParameters),
                            typePredicate: methodPredicate),
                        method.IsOptional,
                        (method.Modifiers & SyntaxModifiers.Readonly) != 0,
                        CheckFlags: TypeResolver.GetAccessibilityCheckFlags(method.Modifiers),
                        Declaration: method));
                    break;
                case GetAccessorDeclarationSyntax getter:
                    if ((getter.Modifiers & SyntaxModifiers.Static) == 0)
                    {
                        break;
                    }

                    var staticGetterName = Unquote(getter.Name.Value);
                    var hasStaticSetter = declaration.Members
                        .OfType<SetAccessorDeclarationSyntax>()
                        .Any(setter =>
                            (setter.Modifiers & SyntaxModifiers.Static) != 0 &&
                            Unquote(setter.Name.Value) == staticGetterName);
                    var getterType = getter.ReturnType is not null
                        ? _resolver.ResolveType(getter.ReturnType, environment)
                        : getter.Body is { Statements.Count: 1 } getterBody &&
                          getterBody.Statements[0] is ReturnStatementSyntax { Expression: { } getterExpression }
                            ? _resolver.InferSimpleExpressionReturnType(getterExpression, environment)
                            : PrimitiveType.Any;
                    AddOrMergeStaticProperty(properties, new TsProperty(
                        staticGetterName,
                        getterType,
                        IsOptional: false,
                        IsReadonly: !hasStaticSetter,
                        CheckFlags: TypeResolver.GetAccessibilityCheckFlags(getter.Modifiers),
                        Declaration: getter));
                    break;
                case SetAccessorDeclarationSyntax setter:
                    if ((setter.Modifiers & SyntaxModifiers.Static) == 0)
                    {
                        break;
                    }

                    var setterName = Unquote(setter.Name.Value);
                    var existingIndex = properties.FindIndex(property => property.Name == setterName);
                    if (existingIndex >= 0)
                    {
                        properties[existingIndex] = properties[existingIndex] with { IsReadonly = false };
                        break;
                    }

                    TsType setterType = PrimitiveType.Any;
                    if (setter.Parameters.Count > 0)
                    {
                        var setterBindings = TypeResolver.CreateTypeQueryBindings();
                        setterType = _resolver.ResolveParameterWithTypeQueryBindings(
                            setter.Parameters[0],
                            environment,
                            setterBindings,
                            reportUnusedRenames: setter.Body is null).Type;
                    }
                    AddOrMergeStaticProperty(properties, new TsProperty(
                        setterName,
                        setterType,
                        IsOptional: false,
                        IsReadonly: false,
                        CheckFlags: TypeResolver.GetAccessibilityCheckFlags(setter.Modifiers),
                        Declaration: setter));
                    break;
            }
        }

        _classStaticMemberCache[declaration] = properties;
        return properties;
    }

    private static void AddOrMergeStaticProperty(List<TsProperty> properties, TsProperty property)
    {
        var index = properties.FindIndex(existing => existing.Name == property.Name);
        if (index < 0)
        {
            properties.Add(property);
            return;
        }

        var existingType = properties[index].Type;
        if (property.Type is not FunctionType incomingFunction)
        {
            properties[index] = property;
            return;
        }

        IReadOnlyList<FunctionType> signatures = existingType switch
        {
            FunctionType existingFunction => [existingFunction, incomingFunction],
            ObjectType { CallSignatures.Count: > 0 } overloads => [.. overloads.CallSignatures, incomingFunction],
            _ => [],
        };
        properties[index] = signatures.Count == 0
            ? property
            : property with
            {
                Type = new ObjectType(property.Name, callSignatures: signatures)
                {
                    IsSyntheticOverloadHolder = true,
                },
            };
    }

    private TsType InferClassStaticInitializerType(ExpressionSyntax initializer, IReadOnlyDictionary<string, TsType> environment)
    {
        var unwrapped = UnwrapParentheses(initializer);
        if (unwrapped is ArrowFunctionSyntax arrow)
        {
            var arrowEnvironment = _resolver.CreateTypeArgumentMap(arrow.TypeParameters, environment);
            var arrowValueBindings = TypeResolver.CreateTypeQueryBindings();
            var parameters = new ParameterType[arrow.Parameters.Count];
            for (var i = 0; i < arrow.Parameters.Count; i++)
            {
                parameters[i] = _resolver.ResolveParameterWithTypeQueryBindings(
                    arrow.Parameters[i],
                    arrowEnvironment,
                    arrowValueBindings,
                    reportUnusedRenames: false);
            }
            TypePredicateInfo? predicate = null;
            TsType returnType;
            if (arrow.ReturnType is TypePredicateSyntax typePredicate)
            {
                predicate = TypePredicateInfo.FromSyntax(
                    typePredicate,
                    typePredicate.Type is null
                        ? null
                        : _resolver.ResolveTypeWithTypeQueryBindings(typePredicate.Type, arrowEnvironment, arrowValueBindings));
                returnType = typePredicate.IsAsserts ? PrimitiveType.Void : PrimitiveType.Boolean;
            }
            else
            {
                returnType = arrow.ReturnType is not null
                    ? _resolver.ResolveTypeWithTypeQueryBindings(arrow.ReturnType, arrowEnvironment, arrowValueBindings)
                    : arrow.Body is ExpressionSyntax bodyExpression
                        ? _resolver.InferSimpleExpressionReturnType(bodyExpression, arrowEnvironment)
                        : PrimitiveType.Any;
            }

            return new FunctionType(
                parameters,
                returnType,
                typeParameters: TypeResolver.GetTypeParameters(arrowEnvironment, arrow.TypeParameters),
                typePredicate: predicate);
        }

        if (unwrapped is FunctionExpressionSyntax functionExpression)
        {
            var declaration = functionExpression.Declaration;
            var functionEnvironment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters, environment);
            var functionValueBindings = TypeResolver.CreateTypeQueryBindings();
            var runtimeParameters = TypeResolver.GetRuntimeParameters(declaration.Parameters);
            var parameters = new ParameterType[runtimeParameters.Count];
            for (var i = 0; i < runtimeParameters.Count; i++)
            {
                parameters[i] = _resolver.ResolveParameterWithTypeQueryBindings(
                    runtimeParameters[i],
                    functionEnvironment,
                    functionValueBindings,
                    reportUnusedRenames: declaration.Body is null);
            }
            var returnType = declaration.ReturnType is not null
                ? _resolver.ResolveTypeWithTypeQueryBindings(declaration.ReturnType, functionEnvironment, functionValueBindings)
                : PrimitiveType.Any;
            return new FunctionType(
                parameters,
                returnType,
                declaration.Name.Value,
                typeParameters: TypeResolver.GetTypeParameters(functionEnvironment, declaration.TypeParameters));
        }

        var previousFlow = _flow;
        var previousThis = _currentThisType;
        var previousClassFieldInitializerContext = _inClassFieldInitializerContext;
        _typeEnvironments.Push(environment);
        _flow = new FlowState();
        _inClassFieldInitializerContext = true;
        try
        {
            return WidenType(CheckExpression(initializer));
        }
        finally
        {
            _inClassFieldInitializerContext = previousClassFieldInitializerContext;
            _flow = previousFlow;
            _currentThisType = previousThis;
            _typeEnvironments.Pop();
        }
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/jsx.go checkJsxOpeningLikeElementOrOpeningFragment and
    // getJsxElementTypeTypeAt. When JSX.ElementType exists it constrains the tag type
    // directly and replaces the legacy return/instance bound check.
    private bool TryGetJsxElementTypeConstraint(NamespaceScope? jsxScope, out TsType constraint)
    {
        var symbol = GetJsxNamespaceType(jsxScope, "ElementType");
        if (symbol is not null)
        {
            var type = TypeRelations.Materialize(symbol.Type);
            if (type is not ErrorType)
            {
                constraint = type;
                return true;
            }
        }

        constraint = ErrorType.Instance;
        return false;
    }

    private static LiteralType CreateJsxStringLiteralType(string value) =>
        new(new ExpressionSyntaxValue(JsStringCodec.Quote(value)), PrimitiveType.String);

    private void CheckJsxElementTypeConstraint(ExpressionSyntax tagName, TsType tagType, NamespaceScope? jsxScope)
    {
        if (TryGetJsxElementTypeConstraint(jsxScope, out var constraint))
        {
            CheckJsxElementTypeBound(tagName, tagType, constraint);
        }
    }

    private void CheckJsxElementTypeBound(ExpressionSyntax tagName, TsType tagType, TsType constraint)
    {
        var materializedTagType = TypeRelations.Materialize(tagType);
        if (materializedTagType is ErrorType || materializedTagType.IsAny)
        {
            return;
        }

        if (TypeRelations.IsAssignableTo(materializedTagType, constraint))
        {
            return;
        }

        var failureTarget = SelectJsxElementTypeFailureTarget(materializedTagType, constraint);
        var relativeLines = failureTarget is null
            ? []
            : BuildJsxElementTypeFailureLines(materializedTagType, failureTarget);
        var message = $"'{tagName.Text}' cannot be used as a JSX component.\n  Its type '{materializedTagType.DisplayName}' is not a valid JSX element type.";
        if (relativeLines.Count > 0)
        {
            message += "\n" + string.Join("\n", relativeLines.Select(static line => "  " + line));
        }

        Report(tagName.Span, 2786, message);
    }

    private static List<string> BuildJsxElementTypeFailureLines(TsType tagType, TsType target)
    {
        var lines = new List<string>();
        if (TypeRelations.TryCheckAssignable(TypeRelations.Materialize(tagType), target, out var detail))
        {
            return lines;
        }

        lines.Add("  " + detail.Message);
        lines.AddRange(detail.Chain.Select(static line => "  " + line));
        return lines;
    }

    private static TsType? SelectJsxElementTypeFailureTarget(TsType rawTagType, TsType constraint)
    {
        var tagType = TypeRelations.Materialize(rawTagType);
        TsType? callableTarget = null;
        TsType? constructableTarget = null;
        Collect(TypeRelations.Materialize(constraint), depth: 0);

        if (tagType is ConstructorType || tagType is ObjectType { ConstructSignatures.Count: > 0 })
        {
            return constructableTarget ?? callableTarget;
        }

        if (tagType is FunctionType || tagType is ObjectType { CallSignatures.Count: > 0 })
        {
            return callableTarget ?? constructableTarget;
        }

        return null;

        void Collect(TsType type, int depth)
        {
            if (depth > 8)
            {
                return;
            }

            if (type is UnionType union)
            {
                foreach (var member in union.Types)
                {
                    Collect(TypeRelations.Materialize(member), depth + 1);
                }

                return;
            }

            if (type is FunctionType function)
            {
                callableTarget ??= function;
            }
            else if (type is ConstructorType constructor)
            {
                constructableTarget ??= constructor;
            }
        }
    }

    private void CheckJsxReturnBound(ExpressionSyntax tagName, TsType rawTagType, TsType elementType, NamespaceScope? jsxScope)
    {
        var materializedElement = TypeRelations.Materialize(elementType);
        if (materializedElement is ErrorType || materializedElement.IsAny || materializedElement is PrimitiveType { DisplayName: "unknown" })
        {
            return;
        }

        var kind = GetJsxReferenceKind(rawTagType);
        var element = GetJsxNamespaceType(jsxScope, "Element")?.Type;
        var elementClass = GetJsxNamespaceType(jsxScope, "ElementClass")?.Type;
        TsType? target;
        string headMessage;
        switch (kind)
        {
            case JsxReferenceKind.Function:
                if (element is null)
                {
                    return;
                }

                target = new UnionType([element, PrimitiveType.Null]);
                headMessage = $"Its return type '{materializedElement.DisplayName}' is not a valid JSX element.";
                break;
            case JsxReferenceKind.Component:
                if (elementClass is null)
                {
                    return;
                }

                target = elementClass;
                headMessage = $"Its instance type '{materializedElement.DisplayName}' is not a valid JSX element.";
                break;
            default:
                if (element is null || elementClass is null)
                {
                    return;
                }

                target = new UnionType([element, elementClass, PrimitiveType.Null]);
                headMessage = $"Its element type '{materializedElement.DisplayName}' is not a valid JSX element.";
                break;
        }

        if (TypeRelations.IsAssignableTo(materializedElement, target))
        {
            return;
        }

        var relativeLines = BuildJsxBoundFailureLines(materializedElement, target);
        var message = $"'{tagName.Text}' cannot be used as a JSX component.\n  {headMessage}";
        if (relativeLines.Count > 0)
        {
            message += "\n" + string.Join("\n", relativeLines.Select(static line => "  " + line));
        }

        Report(tagName.Span, 2786, message);
    }

    private List<string> BuildJsxBoundFailureLines(TsType elementType, TsType target)
    {
        var lines = new List<string>();
        var source = TypeRelations.Materialize(elementType);
        if (source is UnionType sourceUnion)
        {
            TsType? failingMember = null;
            foreach (var member in sourceUnion.Types)
            {
                if (!TypeRelations.IsAssignableTo(member, target))
                {
                    failingMember = TypeRelations.Materialize(member);
                    break;
                }
            }

            failingMember ??= sourceUnion.Types.FirstOrDefault();
            if (failingMember is null)
            {
                return lines;
            }

            lines.Add($"  Type '{failingMember.DisplayName}' is not assignable to type '{target.DisplayName}'.");
            var effectiveTarget = target;
            if (IsDefinitelyNonNullableJsxType(failingMember) && target is UnionType targetUnion)
            {
                var nonNullish = targetUnion.Types
                    .Where(static member => member is not PrimitiveType { DisplayName: "null" or "undefined" })
                    .ToArray();
                if (nonNullish.Length > 0 && nonNullish.Length < targetUnion.Types.Count)
                {
                    effectiveTarget = nonNullish.Length == 1 ? nonNullish[0] : new UnionType(nonNullish);
                    lines.Add($"    Type '{failingMember.DisplayName}' is not assignable to type '{effectiveTarget.DisplayName}'.");
                }
            }

            if (effectiveTarget is UnionType effectiveUnion && effectiveUnion.Types.Count > 1)
            {
                var best = ChooseBestMatchingJsxTarget(failingMember, effectiveUnion);
                if (best is not null && !TypeRelations.TryCheckAssignable(failingMember, best, out var bestFailure))
                {
                    lines.Add("      " + bestFailure.Message);
                    lines.AddRange(bestFailure.Chain.Select(static line => "      " + line));
                }

                return lines;
            }

            if (!TypeRelations.TryCheckAssignable(failingMember, effectiveTarget, out var detailFailure))
            {
                lines.Add("      " + detailFailure.Message);
                lines.AddRange(detailFailure.Chain.Select(static line => "      " + line));
            }

            return lines;
        }

        var detailTarget = target;
        if (target is UnionType targetUnionBest)
        {
            var best = ChooseBestMatchingJsxTarget(source, targetUnionBest);
            if (best is not null)
            {
                detailTarget = best;
            }
        }

        if (TypeRelations.TryCheckAssignable(source, detailTarget, out var detail))
        {
            return lines;
        }

        if (detail.PreferredCode is 2739 or 2740 or 2741 || !detail.Message.StartsWith("Type '", StringComparison.Ordinal))
        {
            lines.Add("  " + detail.Message);
            lines.AddRange(detail.Chain.Select(static line => "  " + line));
        }
        else if (detail.Chain.Count > 0)
        {
            lines.AddRange(detail.Chain);
        }
        else
        {
            lines.Add("  " + detail.Message);
        }

        return lines;
    }

    private static bool IsDefinitelyNonNullableJsxType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            PrimitiveType { DisplayName: "string" or "number" or "bigint" or "boolean" or "symbol" or "object" } => true,
            LiteralType or EnumType or ArrayType or TupleType or ObjectType or FunctionType or ConstructorType => true,
            _ => false,
        };
    }

    private static TsType? ChooseBestMatchingJsxTarget(TsType rawSource, UnionType targetUnion)
    {
        var source = TypeRelations.Materialize(rawSource);
        TsType? best = null;
        var bestScore = -1;
        foreach (var rawMember in targetUnion.Types)
        {
            var member = TypeRelations.Materialize(rawMember);
            if (member is PrimitiveType { DisplayName: "null" or "undefined" })
            {
                continue;
            }

            var score = 0;
            if (member is ObjectType memberObject)
            {
                score = 1;
                if (source is ObjectType sourceObject)
                {
                    score += memberObject.Properties.Count(targetProperty =>
                        sourceObject.Properties.Any(sourceProperty => sourceProperty.Name == targetProperty.Name)) * 2;
                }

                if (memberObject.Name is not null || memberObject.AliasDisplayName is not null)
                {
                    score += 1;
                }
            }

            if (score >= bestScore)
            {
                bestScore = score;
                best = member;
            }
        }

        return best;
    }

    private TextSpan? FindFirstJsxTagSpan()
    {
        foreach (var statement in _sourceFile.Statements)
        {
            var span = FindFirstJsxTagSpan(statement);
            if (span is not null)
            {
                return span;
            }
        }

        return null;
    }

    private static TextSpan? FindFirstJsxTagSpan(SyntaxNode? node)
    {
        switch (node)
        {
            case null:
                return null;
            case JsxElementSyntax element:
                // Mirrors canonicalErrorTag in the pinned checker: the full JSX element is
                // used for implicit-runtime TS2875, while intrinsic TS7026 uses the shorter
                // opening element span so TS7026 sorts before TS2875 at the same start.
                return element.Span;
            case JsxSelfClosingElementSyntax selfClosing:
                return selfClosing.Span;
            case JsxFragmentSyntax fragment:
                return fragment.OpeningFragment.Span;
            case BlockSyntax block:
                foreach (var statement in block.Statements)
                {
                    if (FindFirstJsxTagSpan(statement) is { } span) return span;
                }

                return null;
            case ExpressionStatementSyntax expressionStatement:
                return FindFirstJsxTagSpan(expressionStatement.Expression);
            case VariableStatementSyntax variableStatement:
                foreach (var declaration in variableStatement.DeclarationList.Declarations)
                {
                    if (FindFirstJsxTagSpan(declaration.Initializer) is { } span) return span;
                }

                return null;
            case ReturnStatementSyntax returnStatement:
                return FindFirstJsxTagSpan(returnStatement.Expression);
            case IfStatementSyntax ifStatement:
                return FindFirstJsxTagSpan(ifStatement.ThenStatement) ?? FindFirstJsxTagSpan(ifStatement.ElseStatement);
            case ClassDeclarationSyntax classDeclaration:
                foreach (var member in classDeclaration.Members)
                {
                    if (FindFirstJsxTagSpan(member) is { } span) return span;
                }

                return null;
            case ClassExpressionSyntax classExpression:
                foreach (var member in classExpression.Members)
                {
                    if (FindFirstJsxTagSpan(member) is { } span) return span;
                }

                return null;
            case PropertyDeclarationSyntax propertyDeclaration:
                return FindFirstJsxTagSpan(propertyDeclaration.Initializer);
            case MethodDeclarationSyntax methodDeclaration:
                return FindFirstJsxTagSpan(methodDeclaration.Body);
            case ConstructorDeclarationSyntax constructorDeclaration:
                return FindFirstJsxTagSpan(constructorDeclaration.Body);
            case FunctionDeclarationSyntax functionDeclaration:
                return FindFirstJsxTagSpan(functionDeclaration.Body);
            case FunctionExpressionSyntax functionExpression:
                return FindFirstJsxTagSpan(functionExpression.Declaration.Body);
            case ModuleDeclarationSyntax moduleDeclaration:
                return FindFirstJsxTagSpan(moduleDeclaration.ModuleBlock);
            case ParenthesizedExpressionSyntax parenthesized:
                return FindFirstJsxTagSpan(parenthesized.Expression);
            case BinaryExpressionSyntax binary:
                return FindFirstJsxTagSpan(binary.Left) ?? FindFirstJsxTagSpan(binary.Right);
            case PrefixUnaryExpressionSyntax prefix:
                return FindFirstJsxTagSpan(prefix.Operand);
            case PostfixUnaryExpressionSyntax postfix:
                return FindFirstJsxTagSpan(postfix.Operand);
            case ConditionalExpressionSyntax conditional:
                return FindFirstJsxTagSpan(conditional.WhenTrue) ?? FindFirstJsxTagSpan(conditional.WhenFalse);
            case CallExpressionSyntax call:
                if (FindFirstJsxTagSpan(call.Expression) is { } callSpan) return callSpan;
                foreach (var argument in call.Arguments)
                {
                    if (FindFirstJsxTagSpan(argument) is { } argumentSpan) return argumentSpan;
                }

                return null;
            case PropertyAccessExpressionSyntax access:
                return FindFirstJsxTagSpan(access.Expression);
            case ElementAccessExpressionSyntax elementAccess:
                return FindFirstJsxTagSpan(elementAccess.Expression) ?? FindFirstJsxTagSpan(elementAccess.ArgumentExpression);
            case AssignmentExpressionSyntax assignment:
                return FindFirstJsxTagSpan(assignment.Right) ?? FindFirstJsxTagSpan(assignment.Left);
            case ArrowFunctionSyntax arrow:
                return arrow.Body is ExpressionSyntax bodyExpression ? FindFirstJsxTagSpan(bodyExpression) : FindFirstJsxTagSpan(arrow.Body);
            case ArrayLiteralExpressionSyntax array:
                foreach (var item in array.Elements)
                {
                    if (FindFirstJsxTagSpan(item) is { } itemSpan) return itemSpan;
                }

                return null;
            case ObjectLiteralExpressionSyntax obj:
                foreach (var property in obj.Properties)
                {
                    var propertySpan = property switch
                    {
                        PropertyAssignmentSyntax propertyAssignment => FindFirstJsxTagSpan(propertyAssignment.Initializer),
                        SpreadAssignmentSyntax spreadAssignment => FindFirstJsxTagSpan(spreadAssignment.Expression),
                        MethodDeclarationSyntax method => FindFirstJsxTagSpan(method.Body),
                        _ => null,
                    };
                    if (propertySpan is not null) return propertySpan;
                }

                return null;
            case SpreadElementSyntax spreadElement:
                return FindFirstJsxTagSpan(spreadElement.Expression);
            case JsxExpressionSyntax jsxExpression:
                return FindFirstJsxTagSpan(jsxExpression.Expression);
            case JsxAttributeSyntax jsxAttribute:
                return FindFirstJsxTagSpan(jsxAttribute.Initializer);
            case NewExpressionSyntax newExpression:
                return FindFirstJsxTagSpan(newExpression.Expression);
            case AsExpressionSyntax asExpression:
                return FindFirstJsxTagSpan(asExpression.Expression);
            default:
                return null;
        }
    }


    // Mirrors isSideEffectFree in the pinned checker: used for the comma operator TS2695 diagnostic.
    private static bool IsSideEffectFreeExpression(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case IdentifierExpressionSyntax:
            case RegularExpressionLiteralSyntax:
            case TemplateExpressionSyntax:
            case TaggedTemplateExpressionSyntax:
            case FunctionExpressionSyntax:
            case ClassExpressionSyntax:
            case ArrowFunctionSyntax:
            case ArrayLiteralExpressionSyntax:
            case ObjectLiteralExpressionSyntax:
            case NonNullExpressionSyntax:
            case JsxSelfClosingElementSyntax:
            case JsxElementSyntax:
                return true;
            case LiteralExpressionSyntax literal when literal.Kind is SyntaxKind.StringLiteralExpression or
                SyntaxKind.NumericLiteralExpression or SyntaxKind.BigIntLiteralExpression or
                SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression or
                SyntaxKind.NullLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral:
                return true;
            case ConditionalExpressionSyntax conditional:
                return IsSideEffectFreeExpression(conditional.WhenTrue) && IsSideEffectFreeExpression(conditional.WhenFalse);
            case BinaryExpressionSyntax binary:
                if ((int)binary.OperatorToken >= (int)SyntaxFacts.FirstAssignment && (int)binary.OperatorToken <= (int)SyntaxFacts.LastAssignment)
                {
                    return false;
                }

                return IsSideEffectFreeExpression(binary.Left) && IsSideEffectFreeExpression(binary.Right);
            case PrefixUnaryExpressionSyntax prefix when prefix.OperatorToken is SyntaxKind.ExclamationToken or
                SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.TildeToken or SyntaxKind.TypeOfKeyword:
                return true;
            default:
                return false;
        }
    }

    // Provenance: pinned typescript-go internal/checker/relater.go reportRelationError and
    // typeCouldHaveTopLevelSingletonTypes. A boolean literal in a non-literal-only union is
    // displayed as written in the outer message, while the failing constituent in the nested
    // relation chain is generalized to boolean when the target has no top-level singleton types.
    private static RelationFailure GeneralizeBooleanLiteralRelationFailure(
        TsType rawSource,
        TsType rawTarget,
        RelationFailure original)
    {
        var source = TypeRelations.Materialize(rawSource);
        var target = TypeRelations.Materialize(rawTarget);
        if (source is not (LiteralType or UnionType) ||
            target is PrimitiveType { IsNever: true } ||
            TypeCouldHaveTopLevelSingletonTypes(target))
        {
            return original;
        }

        var hasBooleanLiteral = false;
        var allLiteral = true;
        var generalizedMembers = new List<TsType>();
        Collect(source);

        void Collect(TsType rawMember)
        {
            var member = TypeRelations.Materialize(rawMember);
            if (member is UnionType union)
            {
                foreach (var item in union.Types)
                {
                    Collect(item);
                }

                return;
            }

            if (member is LiteralType { BaseType.DisplayName: "boolean" })
            {
                hasBooleanLiteral = true;
                generalizedMembers.Add(PrimitiveType.Boolean);
                return;
            }

            if (member is not (LiteralType or PrimitiveType { DisplayName: "null" or "undefined" }))
            {
                allLiteral = false;
            }

            generalizedMembers.Add(member);
        }

        if (!hasBooleanLiteral)
        {
            return original;
        }

        var generalized = generalizedMembers.Count == 1
            ? generalizedMembers[0]
            : new UnionType(generalizedMembers);
        if (TypeRelations.TryCheckAssignable(generalized, target, out var generalizedFailure) ||
            generalizedFailure is null)
        {
            return original;
        }

        if (allLiteral)
        {
            return generalizedFailure;
        }

        return new RelationFailure(
            original.Message,
            generalizedFailure.Chain,
            original.PreferredCode ?? generalizedFailure.PreferredCode);
    }

    private static RelationFailure GeneralizeEnumLiteralRelationFailure(
        TsType rawSource,
        TsType rawTarget,
        RelationFailure original)
    {
        var source = TypeRelations.Materialize(rawSource);
        var target = TypeRelations.Materialize(rawTarget);
        if (target is PrimitiveType { IsNever: true } ||
            TypeCouldHaveTopLevelSingletonTypes(target))
        {
            return original;
        }

        var sourceMembers = source is UnionType union
            ? FlattenUnionMembers(union).ToArray()
            : [source];
        var enumGroups = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        var generalizedMembers = new List<TsType>(sourceMembers.Length);
        var hasEnumLiteral = false;
        var allLiteral = true;
        foreach (var rawMember in sourceMembers)
        {
            var member = TypeRelations.Materialize(rawMember);
            if (member is LiteralType
                {
                    BaseType.DisplayName: "number",
                    UnderlyingValue: { } underlyingValue,
                } literal &&
                TrySplitEnumMemberDisplayName(literal.DisplayName, out var enumName) &&
                double.TryParse(
                    underlyingValue,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var numericValue))
            {
                hasEnumLiteral = true;
                if (!enumGroups.TryGetValue(enumName, out var values))
                {
                    values = [];
                    enumGroups[enumName] = values;
                    generalizedMembers.Add(new EnumType(
                        enumName,
                        values,
                        hasUnknownValues: false,
                        isNumeric: true));
                }

                if (!values.Any(existing => Math.Abs(existing - numericValue) < double.Epsilon))
                {
                    values.Add(numericValue);
                }

                continue;
            }

            if (member is not (LiteralType or PrimitiveType { DisplayName: "null" or "undefined" }))
            {
                allLiteral = false;
            }

            generalizedMembers.Add(member);
        }

        if (!hasEnumLiteral)
        {
            return original;
        }

        var generalized = generalizedMembers.Count == 1
            ? generalizedMembers[0]
            : new UnionType(generalizedMembers);
        if (TypeRelations.TryCheckAssignable(generalized, target, out var generalizedFailure) ||
            generalizedFailure is null)
        {
            return original;
        }

        var generalizedChain = generalizedFailure.Chain.Count > 0
            ? generalizedFailure.Chain
            : ["  " + generalizedFailure.Message];
        if (allLiteral)
        {
            return new RelationFailure(
                generalizedFailure.Message,
                generalizedChain,
                original.PreferredCode ?? generalizedFailure.PreferredCode);
        }

        return new RelationFailure(
            original.Message,
            generalizedChain,
            original.PreferredCode ?? generalizedFailure.PreferredCode);
    }

    private static bool TrySplitEnumMemberDisplayName(string displayName, out string enumName)
    {
        var separator = displayName.LastIndexOf('.');
        if (separator <= 0 || separator == displayName.Length - 1)
        {
            enumName = string.Empty;
            return false;
        }

        enumName = displayName[..separator];
        return true;
    }

    private static bool TypeCouldHaveTopLevelSingletonTypes(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is UnionType unionType)
        {
            TsType? onlyNonNullish = null;
            var nonNullishCount = 0;
            var hasNullish = false;
            foreach (var rawMember in unionType.Types)
            {
                var member = TypeRelations.Materialize(rawMember);
                if (member is PrimitiveType { DisplayName: "null" or "undefined" })
                {
                    hasNullish = true;
                    continue;
                }

                onlyNonNullish = member;
                nonNullishCount++;
            }

            if (hasNullish &&
                nonNullishCount == 1 &&
                onlyNonNullish is PrimitiveType)
            {
                // A nullable two-member union collapses to its sole non-nullish primitive
                // for diagnostic display; boolean literals widen to `boolean` there.
                return false;
            }
        }

        return type switch
        {
            PrimitiveType { DisplayName: "boolean" } => false,
            PrimitiveType { DisplayName: "null" or "undefined" } => true,
            LiteralType or TemplateLiteralType or EnumType => true,
            UnionType union => union.Types.Any(TypeCouldHaveTopLevelSingletonTypes),
            IntersectionType intersection => intersection.Types.Any(TypeCouldHaveTopLevelSingletonTypes),
            TypeParameterType { Constraint: not null } parameter => TypeCouldHaveTopLevelSingletonTypes(parameter.Constraint),
            _ => false,
        };
    }

    // Class declaration checking in Checker.Classes.cs walks methods and constructors; accessor
    // bodies are checked here with the same function-body pipeline so flow narrowing and
    // definite-assignment diagnostics match ordinary methods and the pinned checker.
    private void CheckClassAccessorBodies()
    {
        if (_module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (var statement in _sourceFile.Statements)
        {
            CheckClassAccessorBodiesInStatement(statement, [], inAmbientContext: false, namespaceBlock: null);
        }
    }

    private void CheckClassAccessorBodiesInStatement(
        StatementSyntax statement,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext,
        ModuleBlockSyntax? namespaceBlock)
    {
        switch (statement)
        {
            case ClassDeclarationSyntax classDeclaration when !inAmbientContext:
                var blockScope = namespaceBlock is null
                    ? null
                    : _resolver.FindNamespaceBlockScope(namespaceBlock);
                var classSymbol = ResolveClassSymbol(namespacePath, classDeclaration, blockScope);
                if (classSymbol is not null && !ReferenceEquals(classSymbol.Declaration, classDeclaration))
                {
                    classSymbol = null;
                }

                var pushedScopes = _resolver.PushNamespaceLookupScopes(namespaceBlock, namespacePath);
                try
                {
                    CheckClassAccessorBodies(classDeclaration, classSymbol);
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
                if (ambient)
                {
                    break;
                }

                var nestedPath = module.Name is IdentifierNameSyntax moduleName
                    ? (namespacePath.Count == 0 ? [moduleName.Value] : [.. namespacePath, moduleName.Value])
                    : namespacePath;
                foreach (var nested in moduleBlock.Statements)
                {
                    CheckClassAccessorBodiesInStatement(nested, nestedPath, ambient, moduleBlock);
                }

                break;
        }
    }

    private void CheckClassAccessorBodies(ClassDeclarationSyntax declaration, ClassSymbol? classSymbol)
    {
        if ((declaration.Modifiers & SyntaxModifiers.Declare) != 0)
        {
            return;
        }

        var instanceType = classSymbol?.Type ??
            (declaration.Name is not null && _types.TryGetValue(declaration.Name.Value, out var typeSymbol)
                ? typeSymbol.Type
                : null);
        foreach (var member in declaration.Members)
        {
            _classBodiesByMember[member] = declaration;
        }

        var previousClassBodyCount = _enclosingClassBodies.Count;
        _enclosingClassBodies.Add(declaration);
        try
        {
            var typeEnvironment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
            var namespacePath = _classDeclarationNamespacePaths.TryGetValue(declaration, out var recordedPath)
                ? recordedPath
                : [];
            TsType? staticThisType = null;
            foreach (var member in declaration.Members)
            {
                switch (member)
                {
                    case GetAccessorDeclarationSyntax getter:
                        if (getter.Body is null ||
                            (getter.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
                        {
                            continue;
                        }

                        CheckClassAccessorBody(
                            getter,
                            getter.Modifiers,
                            getter.Name,
                            getter.Span,
                            getter.Parameters,
                            getter.ReturnType,
                            getter.Body,
                            declaration,
                            typeEnvironment,
                            instanceType,
                            isStatic: (getter.Modifiers & SyntaxModifiers.Static) != 0,
                            contextualType: null,
                            isSetter: false,
                            ref staticThisType);
                        break;
                    case SetAccessorDeclarationSyntax setter:
                        if (setter.Body is null ||
                            (setter.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0)
                        {
                            continue;
                        }

                        var setterIsStatic = (setter.Modifiers & SyntaxModifiers.Static) != 0;
                        var setterName = ResolveClassAccessorMemberKey(setter.Name, typeEnvironment, namespacePath);
                        GetAccessorDeclarationSyntax? pairedGetter = null;
                        foreach (var candidate in declaration.Members)
                        {
                            if (candidate is GetAccessorDeclarationSyntax candidateGetter &&
                                ((candidateGetter.Modifiers & SyntaxModifiers.Static) != 0) == setterIsStatic &&
                                ResolveClassAccessorMemberKey(candidateGetter.Name, typeEnvironment, namespacePath) ==
                                    setterName)
                            {
                                pairedGetter = candidateGetter;
                                break;
                            }
                        }

                        // A setter parameter without an annotation inherits the paired getter's
                        // return type; without a getter the property is implicitly any (TS7032).
                        FunctionType? setterContext = null;
                        if (pairedGetter is not null)
                        {
                            if (setter.Parameters.Count > 0 && setter.Parameters[0].Type is null)
                            {
                                var getterType = ResolveClassAccessorGetterType(
                                    pairedGetter,
                                    declaration,
                                    typeEnvironment,
                                    instanceType,
                                    setterIsStatic,
                                    ref staticThisType);
                                setterContext = new FunctionType(
                                    [new ParameterType(setter.Parameters[0].Name.Value, getterType, false, false)],
                                    PrimitiveType.Void,
                                    setterName);
                            }
                        }
                        else if (NoImplicitAny &&
                                 (setter.Parameters.Count == 0 || setter.Parameters[0].Type is null))
                        {
                            Report(setter.Name.Span, 7032, DiagnosticMessages.Format(7032, setterName));
                        }

                        CheckClassAccessorBody(
                            setter,
                            setter.Modifiers,
                            setter.Name,
                            setter.Span,
                            setter.Parameters,
                            setter.ReturnType,
                            setter.Body,
                            declaration,
                            typeEnvironment,
                            instanceType,
                            isStatic: setterIsStatic,
                            contextualType: setterContext,
                            isSetter: true,
                            ref staticThisType);
                        break;
                }
            }
        }
        finally
        {
            _enclosingClassBodies.RemoveRange(
                previousClassBodyCount,
                _enclosingClassBodies.Count - previousClassBodyCount);
        }
    }

    private string ResolveClassAccessorMemberKey(
        NameSyntax name,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        IReadOnlyList<string> namespacePath)
    {
        if (name is IdentifierNameSyntax identifier)
        {
            return Unquote(identifier.Value);
        }

        if (name is LiteralNameSyntax numericLiteral && numericLiteral.Kind == SyntaxKind.NumericLiteral)
        {
            return TemplateLiteralFormatting.FormatNumberLiteral(numericLiteral.Value);
        }

        if (name is LiteralNameSyntax literalName)
        {
            return Unquote(literalName.Value);
        }

        if (name is ComputedPropertyNameSyntax computed)
        {
            if (computed.Expression is LiteralExpressionSyntax literal)
            {
                return TryGetLiteralExpressionPropertyKey(literal, out var literalKey)
                    ? literalKey
                    : GetPropertyName(name);
            }

            if (TryResolveConstantEntityPropertyKey(
                    computed.Expression,
                    Array.Empty<Dictionary<string, LocalConstantBinding>>(),
                    typeEnvironment,
                    namespacePath,
                    new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance),
                    out var resolvedKey))
            {
                return resolvedKey;
            }
        }

        return GetPropertyName(name);
    }

    private TsType ResolveClassAccessorGetterType(
        GetAccessorDeclarationSyntax getter,
        ClassDeclarationSyntax declaringClass,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        TsType? instanceType,
        bool isStatic,
        ref TsType? staticThisType)
    {
        if (getter.ReturnType is not null)
        {
            var returnEnvironment = typeEnvironment;
            if (!isStatic &&
                instanceType is not null &&
                !returnEnvironment.ContainsKey("this"))
            {
                var builder = new Dictionary<string, TsType>(returnEnvironment, StringComparer.Ordinal);
                builder["this"] = TypeResolver.CreatePolymorphicThisType(instanceType);
                returnEnvironment = builder;
            }

            return _resolver.ResolveType(getter.ReturnType, returnEnvironment);
        }

        var propertyName = GetPropertyName(getter.Name);
        var carrierType = isStatic
            ? staticThisType ??= ResolveClassStaticThisType(declaringClass, typeEnvironment)
            : instanceType;
        if (carrierType is ObjectType objectType)
        {
            var property = objectType.Properties.FirstOrDefault(candidate => candidate.Name == propertyName);
            if (property is not null && !TypeRelations.Materialize(property.Type).IsAny)
            {
                return property.Type;
            }
        }

        if (getter.Body is not null)
        {
            var getterName = getter.Name is IdentifierNameSyntax identifierName
                ? identifierName
                : new IdentifierNameSyntax(getter.Source, getter.Name.Span);
            var getterFunction = new FunctionDeclarationSyntax(
                getter.Source,
                getter.Span,
                getter.Modifiers,
                isGenerator: false,
                getterName,
                [],
                getter.Parameters,
                getter.ReturnType,
                getter.Body);
            return ResolveFunctionSignature(getterFunction, out _, typeEnvironment).ReturnType;
        }

        return PrimitiveType.Any;
    }

    private void CheckClassAccessorBody(
        SyntaxNode member,
        SyntaxModifiers modifiers,
        NameSyntax name,
        TextSpan span,
        IReadOnlyList<ParameterSyntax> parameters,
        TypeSyntax? returnType,
        BlockSyntax body,
        ClassDeclarationSyntax declaringClass,
        IReadOnlyDictionary<string, TsType> typeEnvironment,
        TsType? instanceType,
        bool isStatic,
        FunctionType? contextualType,
        bool isSetter,
        ref TsType? staticThisType)
    {
        var accessorName = name is IdentifierNameSyntax identifierName
            ? identifierName
            : new IdentifierNameSyntax(body.Source, name.Span);
        var function = new FunctionDeclarationSyntax(
            body.Source,
            span,
            modifiers,
            isGenerator: false,
            accessorName,
            [],
            parameters,
            returnType,
            body);
        var thisType = isStatic
            ? staticThisType ??= ResolveClassStaticThisType(declaringClass, typeEnvironment)
            : instanceType;
        PushClassMemberCheckFrame(member);
        try
        {
            CheckFunctionDeclaration(
                function,
                typeEnvironment,
                contextualType,
                thisType,
                isMethod: true,
                allowThisType: !isStatic,
                allowThisTypeInBody: !isStatic,
                isSetter: isSetter);
        }
        finally
        {
            PopClassMemberCheckFrame();
        }
    }

    // Candidate's ResolveIdentifier treats uninitialized top-level named object/tuple bindings
    // as benign, while the pinned checker reports TS2454 for them because the declaration and
    // read share the top-level flow container. Condition expressions narrowed through flow
    // analysis are the point where those reads participate in a branch, so walk the condition
    // and emit the suppressed diagnostic for reachable identifier reads.
    private void ReportBenignSuppressedConditionReads(FlowState state, ExpressionSyntax condition)
    {
        if (_diagnosticSuppressionDepth > 0 ||
            _topLevelInitializerFlowDepth > 0 ||
            _topLevelInitializerCheckDepth > 0)
        {
            return;
        }

        var hasCandidate = false;
        foreach (var pair in state.Assigned)
        {
            if (!pair.Value && IsBenignSuppressedUnassigned(pair.Key))
            {
                hasCandidate = true;
                break;
            }
        }

        if (!hasCandidate)
        {
            return;
        }

        var pending = new Stack<(ExpressionSyntax Expression, bool Reachable)>();
        pending.Push((condition, true));
        while (pending.Count > 0)
        {
            var (rawExpression, reachable) = pending.Pop();
            if (!reachable)
            {
                continue;
            }

            var expression = UnwrapParentheses(rawExpression);
            switch (expression)
            {
                case IdentifierExpressionSyntax identifier:
                    if (TryLookupValueIncludingGlobals(identifier.Value, out var symbol) &&
                        state.Assigned.TryGetValue(symbol, out var assigned) &&
                        !assigned &&
                        IsBenignSuppressedUnassigned(symbol))
                    {
                        Report(identifier.Span, 2454, DiagnosticMessages.Format(2454, identifier.Value));
                    }

                    break;
                case AssignmentExpressionSyntax assignment:
                    if (assignment.OperatorToken != SyntaxKind.EqualsToken)
                    {
                        pending.Push((assignment.Left, true));
                    }
                    else if (UnwrapParentheses(assignment.Left) is not (IdentifierExpressionSyntax or ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax))
                    {
                        pending.Push((assignment.Left, true));
                    }

                    pending.Push((assignment.Right, true));
                    break;
                case BinaryExpressionSyntax binary:
                    switch (binary.OperatorToken)
                    {
                        case SyntaxKind.AmpersandAmpersandToken:
                            pending.Push((binary.Left, true));
                            if (!(TryGetKnownConditionTruthiness(binary.Left, out var andLeft) && !andLeft))
                            {
                                pending.Push((binary.Right, true));
                            }

                            break;
                        case SyntaxKind.BarBarToken:
                            pending.Push((binary.Left, true));
                            if (!(TryGetKnownConditionTruthiness(binary.Left, out var orLeft) && orLeft))
                            {
                                pending.Push((binary.Right, true));
                            }

                            break;
                        default:
                            pending.Push((binary.Left, true));
                            pending.Push((binary.Right, true));
                            break;
                    }

                    break;
                case ConditionalExpressionSyntax conditional:
                    pending.Push((conditional.Condition, true));
                    if (TryGetKnownConditionTruthiness(conditional.Condition, out var conditionalValue))
                    {
                        pending.Push((conditionalValue ? conditional.WhenTrue : conditional.WhenFalse, true));
                    }
                    else
                    {
                        pending.Push((conditional.WhenTrue, true));
                        pending.Push((conditional.WhenFalse, true));
                    }

                    break;
                case PrefixUnaryExpressionSyntax prefix:
                    pending.Push((prefix.Operand, true));
                    break;
                case PostfixUnaryExpressionSyntax postfix:
                    pending.Push((postfix.Operand, true));
                    break;
                case CallExpressionSyntax call:
                    pending.Push((call.Expression, true));
                    foreach (var argument in call.Arguments)
                    {
                        pending.Push((argument, true));
                    }

                    break;
                case NewExpressionSyntax newExpression:
                    pending.Push((newExpression.Expression, true));
                    foreach (var argument in newExpression.Arguments)
                    {
                        pending.Push((argument, true));
                    }

                    break;
                case PropertyAccessExpressionSyntax access:
                    pending.Push((access.Expression, true));
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    pending.Push((elementAccess.Expression, true));
                    pending.Push((elementAccess.ArgumentExpression, true));
                    break;
                case TemplateExpressionSyntax template:
                    foreach (var span in template.Spans)
                    {
                        pending.Push((span.Expression, true));
                    }

                    break;
                case TaggedTemplateExpressionSyntax taggedTemplate:
                    pending.Push((taggedTemplate.Tag, true));
                    pending.Push((taggedTemplate.Template, true));
                    break;
                case AsExpressionSyntax assertion:
                    pending.Push((assertion.Expression, true));
                    break;
                case TypeAssertionExpressionSyntax typeAssertion:
                    pending.Push((typeAssertion.Expression, true));
                    break;
                case NonNullExpressionSyntax nonNull:
                    if (nonNull.Expression is not IdentifierExpressionSyntax)
                    {
                        pending.Push((nonNull.Expression, true));
                    }

                    break;
                case YieldExpressionSyntax { Expression: { } yielded }:
                    pending.Push((yielded, true));
                    break;
                case SpreadElementSyntax spread:
                    pending.Push((spread.Expression, true));
                    break;
                case InstantiationExpressionSyntax instantiation:
                    pending.Push((instantiation.Expression, true));
                    break;
                case ArrayLiteralExpressionSyntax array:
                    foreach (var item in array.Elements)
                    {
                        pending.Push((item, true));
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
                                    pending.Push((computed.Expression, true));
                                }

                                pending.Push((propertyAssignment.Initializer, true));
                                break;
                            case ShorthandPropertyAssignmentSyntax { Initializer: { } shorthandInitializer }:
                                pending.Push((shorthandInitializer, true));
                                break;
                            case SpreadAssignmentSyntax spreadAssignment:
                                pending.Push((spreadAssignment.Expression, true));
                                break;
                        }
                    }

                    break;
                case JsxExpressionSyntax { Expression: { } jsxExpression }:
                    pending.Push((jsxExpression, true));
                    break;
            }
        }
    }

    private bool IsBenignSuppressedUnassigned(ValueSymbol symbol)
    {
        if (_functionNestingDepth > 0 ||
            !StrictNullChecks ||
            symbol.VariableDeclaration is { HasExclamation: true })
        {
            return false;
        }

        var type = TypeRelations.Materialize(symbol.Type);
        if (type.IsAny || type is ErrorType)
        {
            return false;
        }

        if (type is PrimitiveType { DisplayName: "unknown" or "void" or "undefined" })
        {
            return false;
        }

        if (type is UnionType union &&
            union.Types.Any(static member => TypeRelations.Materialize(member) is PrimitiveType { DisplayName: "undefined" }))
        {
            return false;
        }

        if (_topLevelInitializerFlowDepth > 0 || _topLevelInitializerCheckDepth > 0)
        {
            return false;
        }

        if (!_values.TryGetValue(symbol.Name, out var topLevel) || !ReferenceEquals(topLevel, symbol))
        {
            return false;
        }

        return type is ObjectType { Name: not null } or TupleType;
    }

    private bool TryGetKnownConditionTruthiness(ExpressionSyntax expression, out bool value)
    {
        if (TryEvaluateConstantCondition(expression, out value))
        {
            return true;
        }

        expression = UnwrapParentheses(expression);
        if (expression is LiteralExpressionSyntax literal)
        {
            switch (literal.Kind)
            {
                case SyntaxKind.TrueLiteralExpression:
                    value = true;
                    return true;
                case SyntaxKind.FalseLiteralExpression or SyntaxKind.NullLiteralExpression:
                    value = false;
                    return true;
                case SyntaxKind.NumericLiteralExpression:
                    if (double.TryParse(
                            literal.Text,
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out var number))
                    {
                        value = number != 0;
                        return true;
                    }

                    break;
                case SyntaxKind.BigIntLiteralExpression:
                    var digits = literal.Text.TrimEnd('n', 'N').Replace("_", string.Empty, StringComparison.Ordinal);
                    value = digits.Any(static character => character is >= '1' and <= '9');
                    return true;
                case SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral:
                    value = literal.CookedValue.Length != 0;
                    return true;
            }
        }

        if (expression is RegularExpressionLiteralSyntax)
        {
            value = true;
            return true;
        }

        switch (GetSyntacticTruthiness(expression))
        {
            case SyntacticTruthiness.Always:
                value = true;
                return true;
            case SyntacticTruthiness.Never:
                value = false;
                return true;
        }

        value = true;
        return false;
    }
}
