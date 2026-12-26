using System.Globalization;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

/// <summary>
/// Resolves synthetic properties on union and intersection types.
/// </summary>
/// <remarks>
/// Provenance: ported from pinned typescript-go commit
/// 89d5d5b2849a0db0957065889ca58536fa6d2e4a, <c>internal/checker/checker.go</c>
/// (<c>getPropertyOfUnionOrIntersectionType</c>, <c>getUnionOrIntersectionProperty</c>,
/// <c>createUnionOrIntersectionProperty</c>, <c>hasCommonDeclaration</c>, and
/// <c>isPrototypeProperty</c>) together with the <c>CheckFlags</c> model from
/// <c>internal/ast/checkflags.go</c>.
/// </remarks>
public sealed class UnionOrIntersectionPropertyResolver
{
    private readonly Func<TsType, string, bool, TsProperty?> _lookupConstituentProperty;
    private readonly Func<TsType, string, IndexSignatureType?> _lookupApplicableIndex;
    private readonly Func<TsProperty, bool> _isMethod;
    private readonly Func<TsType, TsType> _getApparentType;
    private readonly Func<TsType, bool> _isObjectLiteralWithoutSpread;
    private readonly Func<IReadOnlyList<TsProperty>, bool>? _hasCommonDeclaration;
    private readonly Func<TsProperty, TsProperty, bool>? _areEquivalentConstituents;
    private readonly Dictionary<TsType, TypePropertyCache> _propertyCaches = new(ReferenceEqualityComparer.Instance);

    public UnionOrIntersectionPropertyResolver(
        Func<TsType, string, bool, TsProperty?>? lookupConstituentProperty = null,
        Func<TsType, string, IndexSignatureType?>? lookupApplicableIndex = null,
        Func<TsProperty, bool>? isMethod = null,
        Func<TsType, TsType>? getApparentType = null,
        Func<TsType, bool>? isObjectLiteralWithoutSpread = null,
        Func<IReadOnlyList<TsProperty>, bool>? hasCommonDeclaration = null,
        Func<TsProperty, TsProperty, bool>? areEquivalentConstituents = null)
    {
        _lookupConstituentProperty = lookupConstituentProperty ?? DefaultLookupConstituentProperty;
        _lookupApplicableIndex = lookupApplicableIndex ?? DefaultLookupApplicableIndex;
        _isMethod = isMethod ?? DefaultIsMethod;
        _getApparentType = getApparentType ?? DefaultGetApparentType;
        _isObjectLiteralWithoutSpread = isObjectLiteralWithoutSpread ?? (static (TsType _) => false);
        _hasCommonDeclaration = hasCommonDeclaration;
        _areEquivalentConstituents = areEquivalentConstituents;
    }

    /// <summary>
    /// Normal property lookup on a union or intersection type.
    /// Mirrors upstream <c>getPropertyOfUnionOrIntersectionType</c>, filtering partial properties
    /// whose <see cref="CheckFlags.ReadPartial"/> flag is set.
    /// </summary>
    public UnionOrIntersectionPropertyResult? GetPropertyOfUnionOrIntersectionType(
        UnionType union,
        string name,
        bool skipObjectFunctionPropertyAugment = false) =>
        GetPropertyOfUnionOrIntersectionType((TsType)union, name, skipObjectFunctionPropertyAugment);

    /// <summary>
    /// Normal property lookup on a union or intersection type.
    /// Mirrors upstream <c>getPropertyOfUnionOrIntersectionType</c>, filtering partial properties
    /// whose <see cref="CheckFlags.ReadPartial"/> flag is set.
    /// </summary>
    public UnionOrIntersectionPropertyResult? GetPropertyOfUnionOrIntersectionType(
        IntersectionType intersection,
        string name,
        bool skipObjectFunctionPropertyAugment = false) =>
        GetPropertyOfUnionOrIntersectionType((TsType)intersection, name, skipObjectFunctionPropertyAugment);

    /// <summary>
    /// Normal property lookup on a union or intersection type.
    /// Mirrors upstream <c>getPropertyOfUnionOrIntersectionType</c>, filtering partial properties
    /// whose <see cref="CheckFlags.ReadPartial"/> flag is set.
    /// </summary>
    public UnionOrIntersectionPropertyResult? GetPropertyOfUnionOrIntersectionType(
        TsType containingType,
        string name,
        bool skipObjectFunctionPropertyAugment = false)
    {
        var prop = GetUnionOrIntersectionProperty(containingType, name, skipObjectFunctionPropertyAugment);
        // Upstream filters out partial properties in union types for ordinary lookup.
        if (prop is not null && prop.Property.CheckFlags.IsReadPartial())
        {
            return null;
        }

        return prop;
    }

    /// <summary>
    /// Raw property lookup on a union or intersection type, retaining partial properties.
    /// Mirrors upstream <c>getUnionOrIntersectionProperty</c>; discriminant analysis needs raw
    /// results because a <see cref="CheckFlags.ReadPartial"/> property is still actionable there.
    /// </summary>
    public UnionOrIntersectionPropertyResult? GetUnionOrIntersectionProperty(
        UnionType union,
        string name,
        bool skipObjectFunctionPropertyAugment = false) =>
        GetUnionOrIntersectionProperty((TsType)union, name, skipObjectFunctionPropertyAugment);

    /// <summary>
    /// Raw property lookup on a union or intersection type, retaining partial properties.
    /// Mirrors upstream <c>getUnionOrIntersectionProperty</c>; discriminant analysis needs raw
    /// results because a <see cref="CheckFlags.ReadPartial"/> property is still actionable there.
    /// </summary>
    public UnionOrIntersectionPropertyResult? GetUnionOrIntersectionProperty(
        IntersectionType intersection,
        string name,
        bool skipObjectFunctionPropertyAugment = false) =>
        GetUnionOrIntersectionProperty((TsType)intersection, name, skipObjectFunctionPropertyAugment);

    /// <summary>
    /// Raw property lookup on a union or intersection type, retaining partial properties.
    /// Mirrors upstream <c>getUnionOrIntersectionProperty</c>; discriminant analysis needs raw
    /// results because a <see cref="CheckFlags.ReadPartial"/> property is still actionable there.
    /// </summary>
    public UnionOrIntersectionPropertyResult? GetUnionOrIntersectionProperty(
        TsType containingType,
        string name,
        bool skipObjectFunctionPropertyAugment = false)
    {
        ArgumentNullException.ThrowIfNull(containingType);
        ArgumentNullException.ThrowIfNull(name);
        if (containingType is not (UnionType or IntersectionType))
        {
            return null;
        }

        var cache = GetTypeCache(containingType);
        var map = skipObjectFunctionPropertyAugment
            ? cache.WithoutFunctionPropertyAugment
            : cache.Augmented;
        if (map.TryGetValue(name, out var cached))
        {
            return cached;
        }

        var prop = CreateUnionOrIntersectionProperty(containingType, name, skipObjectFunctionPropertyAugment);
        if (prop is not null)
        {
            if (!prop.Property.IsUnreportedCircularMappedProperty)
            {
                map[name] = prop;
            }

            // Upstream propagates an entry from the non-augmented cache to the augmented cache
            // unless the property is partial.
            if (!prop.Property.IsUnreportedCircularMappedProperty &&
                skipObjectFunctionPropertyAugment &&
                !prop.Property.CheckFlags.IsPartial())
            {
                cache.Augmented.TryAdd(name, prop);
            }
        }

        return prop;
    }

    private TypePropertyCache GetTypeCache(TsType type)
    {
        if (!_propertyCaches.TryGetValue(type, out var cache))
        {
            cache = new TypePropertyCache();
            _propertyCaches[type] = cache;
        }

        return cache;
    }

    private UnionOrIntersectionPropertyResult? CreateUnionOrIntersectionProperty(
        TsType containingType,
        string name,
        bool skipObjectFunctionPropertyAugment)
    {
        // Provenance: internal/checker/checker.go createUnionOrIntersectionProperty.
        var isUnion = containingType is UnionType;
        IReadOnlyList<TsType> constituentTypes = containingType switch
        {
            UnionType union => union.Types,
            IntersectionType intersection => intersection.Types,
            _ => Array.Empty<TsType>(),
        };

        TsProperty? singleProp = null;
        List<TsProperty>? propSet = null;
        List<TsType>? indexTypes = null;
        // Upstream: flags propagated to the result if they exist in all source symbols.
        // Intersections start readonly/optional and clear when any constituent disagrees;
        // unions start clear and set when any constituent agrees.
        var isOptional = !isUnion;
        var checkFlags = isUnion ? CheckFlags.None : CheckFlags.Readonly;
        var syntheticFlag = CheckFlags.SyntheticMethod;
        var mergedInstantiations = false;
        var hasUnreportedCircularProperty = false;

        for (var i = 0; i < constituentTypes.Count; i++)
        {
            var apparentType = _getApparentType(constituentTypes[i]);
            if (apparentType is ErrorType || IsNeverType(apparentType))
            {
                continue;
            }

            var prop = _lookupConstituentProperty(apparentType, name, skipObjectFunctionPropertyAugment);
            if (prop is not null)
            {
                hasUnreportedCircularProperty |= prop.IsUnreportedCircularMappedProperty;
                // Upstream aggregates SymbolFlagsOptional across SymbolFlagsClassMember constituents.
                if (isUnion)
                {
                    isOptional |= prop.IsOptional;
                }
                else
                {
                    isOptional &= prop.IsOptional;
                }

                if (singleProp is null)
                {
                    singleProp = prop;
                }
                else if (!ReferenceEquals(prop, singleProp))
                {
                    if (_areEquivalentConstituents?.Invoke(singleProp, prop) == true)
                    {
                        // Upstream merges instantiations of one generic target with identical
                        // properties and keeps the first symbol's uninstantiated provenance.
                        mergedInstantiations = true;
                    }
                    else
                    {
                        propSet ??= [];
                        if (propSet.Count == 0)
                        {
                            propSet.Add(singleProp);
                        }

                        if (!propSet.Any(existing => ReferenceEquals(existing, prop)))
                        {
                            propSet.Add(prop);
                        }
                    }
                }

                var propIsReadonly = prop.IsReadonly || prop.CheckFlags.IsReadonly();
                if (isUnion)
                {
                    if (propIsReadonly)
                    {
                        checkFlags |= CheckFlags.Readonly;
                    }
                }
                else if (!propIsReadonly)
                {
                    checkFlags &= ~CheckFlags.Readonly;
                }

                // Upstream getDeclarationModifierFlagsFromSymbol projects public/protected/
                // private/static from declarations; C# TsProperty carries those projections on
                // its source CheckFlags.
                var sourceFlags = prop.CheckFlags;
                if ((sourceFlags & (CheckFlags.ContainsProtected | CheckFlags.ContainsPrivate)) == 0)
                {
                    checkFlags |= CheckFlags.ContainsPublic;
                }

                if ((sourceFlags & CheckFlags.ContainsProtected) != 0)
                {
                    checkFlags |= CheckFlags.ContainsProtected;
                }

                if ((sourceFlags & CheckFlags.ContainsPrivate) != 0)
                {
                    checkFlags |= CheckFlags.ContainsPrivate;
                }

                if ((sourceFlags & CheckFlags.ContainsStatic) != 0)
                {
                    checkFlags |= CheckFlags.ContainsStatic;
                }

                // Upstream isPrototypeProperty: SymbolFlagsMethod || CheckFlagsSyntheticMethod.
                if (!_isMethod(prop))
                {
                    syntheticFlag = CheckFlags.SyntheticProperty;
                }
            }
            else if (isUnion)
            {
                IndexSignatureType? indexInfo = null;
                if (!IsLateBoundName(name))
                {
                    indexInfo = _lookupApplicableIndex(apparentType, name);
                }

                if (indexInfo is not null)
                {
                    // Upstream clear Accessor and sets Property on propFlags; TsProperty does not
                    // carry a separate accessor symbol-flag view.
                    checkFlags |= CheckFlags.WritePartial;
                    if (indexInfo.IsReadonly)
                    {
                        checkFlags |= CheckFlags.Readonly;
                    }

                    indexTypes ??= [];
                    if (apparentType is TupleType tuple)
                    {
                        // Upstream uses the tuple rest element type, or undefined when the tuple
                        // has no rest element.
                        indexTypes.Add(GetTupleRestType(tuple) ?? PrimitiveType.Undefined);
                    }
                    else
                    {
                        indexTypes.Add(indexInfo.ValueType);
                    }
                }
                else if (_isObjectLiteralWithoutSpread(apparentType))
                {
                    checkFlags |= CheckFlags.WritePartial;
                    indexTypes ??= [];
                    indexTypes.Add(PrimitiveType.Undefined);
                }
                else
                {
                    checkFlags |= CheckFlags.ReadPartial;
                }
            }
        }

        var propCount = propSet?.Count ?? 0;
        if (singleProp is null)
        {
            // No property was found in any constituent.
            return null;
        }

        if (isUnion &&
            (propCount != 0 || checkFlags.HasAny(CheckFlags.Partial)) &&
            checkFlags.HasAny(CheckFlags.ContainsPrivate | CheckFlags.ContainsProtected) &&
            !(propCount != 0 && HasCommonDeclaration(propSet!)))
        {
            // Upstream: in a union, a property has a private or protected declaration in one
            // constituent but is missing or differently declared in another, so it is hidden.
            return null;
        }

        if (propCount == 0 && !checkFlags.IsReadPartial() && (indexTypes?.Count ?? 0) == 0)
        {
            if (!mergedInstantiations)
            {
                return new UnionOrIntersectionPropertyResult(
                    singleProp,
                    isUnion,
                    [singleProp.Type],
                    containingType);
            }

            // Upstream clones the single property for merged generic instantiations to reset
            // Parent/containingType. TsProperty has neither, so preserve the source property and
            // record the merged-instantiation outcome on the result.
            return new UnionOrIntersectionPropertyResult(
                singleProp,
                isUnion,
                [singleProp.Type],
                containingType,
                MergedInstantiations: true);
        }

        if (propCount == 0)
        {
            propSet ??= [];
            propSet.Add(singleProp);
            propCount = 1;
        }

        var propTypes = new List<TsType>(propCount + (indexTypes?.Count ?? 0));
        TsType? firstType = null;
        for (var i = 0; i < propSet!.Count; i++)
        {
            var prop = propSet[i];
            var t = TypeRelations.Materialize(prop.Type);
            if (firstType is null)
            {
                firstType = t;
            }
            else if (!AreSameType(firstType, t))
            {
                checkFlags |= CheckFlags.HasNonUniformType;
            }

            if (IsLiteralType(t) || IsPatternLiteralType(t))
            {
                checkFlags |= CheckFlags.HasLiteralType;
            }

            if (IsNeverType(t))
            {
                checkFlags |= CheckFlags.HasNeverType;
            }

            propTypes.Add(t);
        }

        if (indexTypes is not null)
        {
            propTypes.AddRange(indexTypes);
        }

        var firstDeclProp = GetUniformDeclarationProperty(propSet);
        var isDeferred = propTypes.Count > 2;
        var resultFlags = checkFlags | syntheticFlag;
        if (isDeferred)
        {
            // Upstream defers normalization when propTypes has more than two constituents to
            // avoid exploding unions/intersections until the type is actually requested.
            resultFlags |= CheckFlags.DeferredType;
        }

        var resultType = isDeferred
            ? new UnionOrIntersectionPropertyDeferredType(isUnion, propTypes, containingType)
            : CombineTypes(isUnion, propTypes);
        var resultProperty = new TsProperty(
            name,
            resultType,
            isOptional,
            resultFlags.IsReadonly(),
            firstDeclProp?.DeclarationName,
            firstDeclProp?.NameSpan,
            firstDeclProp?.TypeSpan,
            resultFlags,
            IsUnreportedCircularMappedProperty: hasUnreportedCircularProperty);

        return new UnionOrIntersectionPropertyResult(
            resultProperty,
            isUnion,
            propTypes,
            containingType,
            mergedInstantiations);
    }

    private bool HasCommonDeclaration(IReadOnlyList<TsProperty> properties)
    {
        if (_hasCommonDeclaration is not null)
        {
            return _hasCommonDeclaration(properties);
        }

        if (properties.Count == 0 || !HasDeclarationMetadata(properties[0]))
        {
            return false;
        }

        for (var i = 1; i < properties.Count; i++)
        {
            if (!HasDeclarationMetadata(properties[i]) ||
                !SameDeclarationMetadata(properties[0], properties[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static TsProperty? GetUniformDeclarationProperty(IReadOnlyList<TsProperty> properties)
    {
        var firstDeclaration = HasDeclarationMetadata(properties[0]) ? properties[0] : null;
        for (var i = 1; i < properties.Count; i++)
        {
            var prop = properties[i];
            if (HasDeclarationMetadata(prop) &&
                (firstDeclaration is null || !SameDeclarationMetadata(firstDeclaration, prop)))
            {
                return null;
            }
        }

        return firstDeclaration;
    }

    private static bool HasDeclarationMetadata(TsProperty property) =>
        property.NameSpan.HasValue || property.DeclarationName is not null;

    private static bool SameDeclarationMetadata(TsProperty left, TsProperty right) =>
        string.Equals(left.DeclarationName, right.DeclarationName, StringComparison.Ordinal) &&
        Nullable.Equals(left.NameSpan, right.NameSpan) &&
        Nullable.Equals(left.TypeSpan, right.TypeSpan);

    internal static TsType CombineTypes(bool isUnion, IReadOnlyList<TsType> types)
    {
        // Mirrors getUnionType/getIntersectionType's singleton and normalization outcomes through
        // the C# UnionType/IntersectionType constructors.
        if (types.Count == 0)
        {
            return isUnion ? PrimitiveType.Never : PrimitiveType.Unknown;
        }

        if (types.Count == 1)
        {
            return types[0];
        }

        if (isUnion)
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // getUnionOrIntersectionProperty calls getUnionType(propTypes), whose default
            // UnionReductionLiteral removes literal constituents covered by a primitive while
            // preserving unrelated mutable array/object constituents.
            var reduced = ReduceLiteralUnionConstituents(types);
            var union = UnionType.CreateFromResolvedTypes(reduced.ToArray());
            return union.Types.Count == 1 ? union.Types[0] : union;
        }

        var intersection = new IntersectionType(types);
        return intersection.Types.Count == 1 ? intersection.Types[0] : intersection;
    }

    private static List<TsType> ReduceLiteralUnionConstituents(IReadOnlyList<TsType> types)
    {
        var flattened = new List<TsType>(types.Count);
        foreach (var type in types)
        {
            if (type is UnionType { AliasDisplayName: null } union)
            {
                flattened.AddRange(union.Types);
            }
            else
            {
                flattened.Add(type);
            }
        }

        var includes = TypeFlags.None;
        foreach (var type in flattened)
        {
            includes |= TypeFlagsClassifier.GetFlags(type);
        }

        var reduced = new List<TsType>(flattened.Count);
        foreach (var type in flattened)
        {
            var flags = TypeFlagsClassifier.GetFlags(type);
            var coveredByPrimitive =
                ((flags & (TypeFlags.StringLiteral | TypeFlags.TemplateLiteral | TypeFlags.StringMapping)) != TypeFlags.None &&
                    (includes & TypeFlags.String) != TypeFlags.None) ||
                ((flags & TypeFlags.NumberLiteral) != TypeFlags.None &&
                    (includes & TypeFlags.Number) != TypeFlags.None) ||
                ((flags & TypeFlags.BigIntLiteral) != TypeFlags.None &&
                    (includes & TypeFlags.BigInt) != TypeFlags.None) ||
                ((flags & TypeFlags.UniqueESSymbol) != TypeFlags.None &&
                    (includes & TypeFlags.ESSymbol) != TypeFlags.None);
            if (coveredByPrimitive)
            {
                continue;
            }

            if (type is LiteralType { IsFresh: true } freshLiteral &&
                flattened.Any(member =>
                    ReferenceEquals(member, freshLiteral.BaseType) ||
                    TypeRelations.AreIdentical(member, freshLiteral.BaseType)))
            {
                continue;
            }

            reduced.Add(type);
        }

        return reduced;
    }

    private static bool AreSameType(TsType left, TsType right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is DeferredType || right is DeferredType)
        {
            return false;
        }

        return TypeRelations.AreIdentical(left, right);
    }

    private static bool IsLiteralType(TsType type)
    {
        // Provenance: internal/checker/checker.go isLiteralType/isUnitType.
        var flags = TypeFlagsClassifier.GetFlags(type);
        if ((flags & TypeFlags.Boolean) != 0)
        {
            return true;
        }

        if ((flags & TypeFlags.Union) != 0)
        {
            if ((flags & TypeFlags.EnumLiteral) != 0)
            {
                return true;
            }

            if (type is UnionType union)
            {
                for (var i = 0; i < union.Types.Count; i++)
                {
                    if (!IsUnitType(union.Types[i]))
                    {
                        return false;
                    }
                }

                return true;
            }

            return false;
        }

        return IsUnitType(type);
    }

    private static bool IsUnitType(TsType type) =>
        (TypeFlagsClassifier.GetFlags(type) & TypeFlags.Unit) != 0;

    private static bool IsPatternLiteralType(TsType type)
    {
        // Upstream isPatternLiteralType handles template-literal and string-mapping types; the
        // current C# TsType hierarchy does not represent those kinds yet.
        _ = type;
        return false;
    }

    private static bool IsNeverType(TsType type) =>
        type.IsNever || (TypeFlagsClassifier.GetFlags(type) & TypeFlags.Never) != 0;

    private static bool IsLateBoundName(string name) =>
        name.Length >= 2 && name[0] == '\xfe' && name[1] == '@';

    private static TsType? GetTupleRestType(TupleType tuple) =>
        // A fixed trailing array element is not a rest carrier; consult tuple metadata.
        tuple.ElementTypes.Count > 0 &&
        tuple.IsRestElement(tuple.ElementTypes.Count - 1) &&
        tuple.ElementTypes[^1] is ArrayType rest
            ? rest.ElementType
            : null;

    private static TsType DefaultGetApparentType(TsType type) => TypeRelations.Materialize(type);

    private static bool DefaultIsMethod(TsProperty property) =>
        // C# TsProperty has no SymbolFlags view yet; Checker wiring should supply isMethod when
        // declaration-level SymbolFlagsMethod is known. CheckFlags.SyntheticMethod is already
        // available on source properties created by this resolver.
        property.CheckFlags.IsSyntheticMethod();

    private static TsProperty? DefaultLookupConstituentProperty(
        TsType apparentType,
        string name,
        bool skipObjectFunctionPropertyAugment)
    {
        _ = skipObjectFunctionPropertyAugment;
        var type = TypeRelations.Materialize(apparentType);
        if (type is ObjectType obj)
        {
            foreach (var property in obj.Properties)
            {
                if (string.Equals(property.Name, name, StringComparison.Ordinal))
                {
                    return property;
                }
            }

            return null;
        }

        if (type is MappedType mapped && TypeOperations.TryResolveMappedProperty(mapped, name, out var mappedProperty))
        {
            return mappedProperty;
        }

        return null;
    }

    private static IndexSignatureType? DefaultLookupApplicableIndex(TsType apparentType, string propertyName)
    {
        // Approximates getApplicableIndexInfoForName for standalone/object use. Checker wiring
        // should supply lookupApplicableIndex to preserve its full index-type applicability rules.
        var type = TypeRelations.Materialize(apparentType);
        switch (type)
        {
            case ObjectType obj:
            {
                IndexSignatureType? stringIndex = null;
                IndexSignatureType? numberIndex = null;
                foreach (var signature in obj.IndexSignatures)
                {
                    var keyDisplayName = TypeRelations.Materialize(signature.KeyType).DisplayName;
                    if (keyDisplayName == "string")
                    {
                        stringIndex ??= signature;
                    }
                    else if (keyDisplayName == "number")
                    {
                        numberIndex ??= signature;
                    }
                }

                if (IsNumericLiteralName(propertyName) && numberIndex is not null)
                {
                    return numberIndex;
                }

                return stringIndex;
            }
            case TupleType tuple when IsNumericLiteralName(propertyName):
                return new IndexSignatureType(
                    PrimitiveType.Number,
                    GetTupleRestType(tuple) ?? PrimitiveType.Undefined,
                    tuple.IsReadonly);
            case ArrayType array when IsNumericLiteralName(propertyName):
                return new IndexSignatureType(PrimitiveType.Number, array.ElementType, array.IsReadonly);
            default:
                return null;
        }
    }

    private static bool IsNumericLiteralName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        if (name is "Infinity" or "-Infinity" or "NaN")
        {
            return true;
        }

        if (!double.TryParse(name, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ||
            double.IsNaN(number) || double.IsInfinity(number))
        {
            return false;
        }

        if (number == 0d)
        {
            return name == "0";
        }

        var roundTrip = number.ToString("R", CultureInfo.InvariantCulture);
        return string.Equals(name, roundTrip, StringComparison.Ordinal) ||
               string.Equals(name, roundTrip.Replace('E', 'e'), StringComparison.Ordinal);
    }

    private sealed class TypePropertyCache
    {
        public Dictionary<string, UnionOrIntersectionPropertyResult> Augmented { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, UnionOrIntersectionPropertyResult> WithoutFunctionPropertyAugment { get; } = new(StringComparer.Ordinal);
    }
}

/// <summary>
/// Result of resolving a synthetic union or intersection property.
/// </summary>
public sealed record UnionOrIntersectionPropertyResult(
    TsProperty Property,
    bool IsUnion,
    IReadOnlyList<TsType> Constituents,
    TsType ContainingType,
    bool MergedInstantiations = false)
{
    public TsType Type => Property.Type;

    public CheckFlags CheckFlags => Property.CheckFlags;

    /// <summary>True when normalization was deferred because more than two constituents apply.</summary>
    public bool IsDeferredType => Property.CheckFlags.IsDeferredType();

    /// <summary>
    /// Materializes the synthetic property type. Mirrors getTypeOfSymbolWithDeferredType for
    /// deferred properties while returning an already-normalized type unchanged.
    /// </summary>
    public TsType ResolveType() =>
        Property.Type is UnionOrIntersectionPropertyDeferredType deferred
            ? deferred.ResolveType()
            : Property.Type;
}

/// <summary>
/// Deferred union or intersection type stored on a synthetic property when more than two
/// constituent types apply. Mirrors upstream <see cref="CheckFlags.DeferredType"/> together with
/// <c>deferredSymbolLinks.constituents</c> and <c>deferredSymbolLinks.parent</c>.
/// </summary>
public sealed class UnionOrIntersectionPropertyDeferredType : DeferredType
{
    private readonly bool _isUnion;
    private readonly IReadOnlyList<TsType> _constituents;
    private readonly TsType _containingType;
    private TsType? _resolved;

    internal UnionOrIntersectionPropertyDeferredType(
        bool isUnion,
        IReadOnlyList<TsType> constituents,
        TsType containingType)
    {
        _isUnion = isUnion;
        _constituents = constituents;
        _containingType = containingType;
    }

    public bool IsUnion => _isUnion;

    public IReadOnlyList<TsType> Constituents => _constituents;

    public TsType ContainingType => _containingType;

    /// <summary>Materializes the deferred union or intersection from its constituents.</summary>
    public TsType ResolveType() => _resolved ??= UnionOrIntersectionPropertyResolver.CombineTypes(_isUnion, _constituents);

    internal override TsType Materialize() => ResolveType();

    internal override TsType Substitute(TypeRelations.TypeSubstituter substituter)
    {
        TsType[]? substituted = null;
        for (var i = 0; i < _constituents.Count; i++)
        {
            var next = substituter.Apply(_constituents[i]);
            if (ReferenceEquals(next, _constituents[i]))
            {
                if (substituted is not null)
                {
                    substituted[i] = next;
                }

                continue;
            }

            if (substituted is null)
            {
                substituted = new TsType[_constituents.Count];
                for (var j = 0; j < i; j++)
                {
                    substituted[j] = _constituents[j];
                }
            }

            substituted[i] = next;
        }

        return substituted is null
            ? this
            : new UnionOrIntersectionPropertyDeferredType(_isUnion, substituted, _containingType);
    }

    public override string DisplayName => ResolveType().DisplayName;

    public override bool IsNever => ResolveType().IsNever;

    public override bool IsObjectLike => ResolveType().IsObjectLike;
}
