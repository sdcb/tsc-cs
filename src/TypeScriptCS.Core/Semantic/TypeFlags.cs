namespace TypeScriptCS.Semantic;

/// <summary>
/// Upstream-shaped flags describing the kind of a TypeScript type.
/// </summary>
/// <remarks>
/// Provenance: the numeric bit assignments, ordering, and composite masks are ported from the
/// pinned TypeScript Go checker in <c>typescript-go/internal/checker/types.go</c> (the
/// <c>TypeFlags</c> declaration and its const block), with the corresponding compiler vocabulary
/// in <c>typescript-go/_submodules/TypeScript/src/compiler/types.ts</c>. The ordering follows the
/// upstream contract that simpler type kinds receive lower bits and potentially recursive indexed
/// access and conditional types sort last.
///
/// The pinned Go definition omits <c>BooleanLiteral</c> from <c>TypeFlagsIntrinsic</c>, whereas
/// the TypeScript compiler definition in <c>types.ts</c> includes it; this port follows the pinned
/// Go model. Intentionally absent upstream flags: none. Every upstream bit and helper composite is
/// represented here. The current C# hierarchy does not yet produce top-level template-literal,
/// string-mapping, substitution, or unique-symbol literal kinds; those slots remain available for
/// future alignment. <c>Reserved1</c> through <c>Reserved3</c> are retained because upstream uses
/// them in union/intersection construction and error-state masks.
/// </remarks>
[Flags]
public enum TypeFlags : uint
{
    None = 0u,

    Any = 1u << 0,
    Unknown = 1u << 1,
    Undefined = 1u << 2,
    Null = 1u << 3,
    Void = 1u << 4,
    String = 1u << 5,
    Number = 1u << 6,
    BigInt = 1u << 7,
    Boolean = 1u << 8,
    ESSymbol = 1u << 9,
    StringLiteral = 1u << 10,
    NumberLiteral = 1u << 11,
    BigIntLiteral = 1u << 12,
    BooleanLiteral = 1u << 13,
    UniqueESSymbol = 1u << 14,
    EnumLiteral = 1u << 15,
    Enum = 1u << 16,
    NonPrimitive = 1u << 17,
    Never = 1u << 18,
    TypeParameter = 1u << 19,
    Object = 1u << 20,
    Index = 1u << 21,
    TemplateLiteral = 1u << 22,
    StringMapping = 1u << 23,
    Substitution = 1u << 24,
    IndexedAccess = 1u << 25,
    Conditional = 1u << 26,
    Union = 1u << 27,
    Intersection = 1u << 28,
    Reserved1 = 1u << 29,
    Reserved2 = 1u << 30,
    Reserved3 = 1u << 31,

    AnyOrUnknown = Any | Unknown,
    Nullable = Undefined | Null,
    Literal = StringLiteral | NumberLiteral | BigIntLiteral | BooleanLiteral,
    Unit = Enum | Literal | UniqueESSymbol | Nullable,
    Freshable = Enum | Literal,
    StringOrNumberLiteral = StringLiteral | NumberLiteral,
    StringOrNumberLiteralOrUnique = StringLiteral | NumberLiteral | UniqueESSymbol,
    DefinitelyFalsy = StringLiteral | NumberLiteral | BigIntLiteral | BooleanLiteral | Void | Undefined | Null,
    PossiblyFalsy = DefinitelyFalsy | String | Number | BigInt | Boolean,
    Intrinsic = Any | Unknown | String | Number | BigInt | ESSymbol | Void | Undefined | Null | Never | NonPrimitive,
    StringLike = String | StringLiteral | TemplateLiteral | StringMapping,
    NumberLike = Number | NumberLiteral | Enum,
    BigIntLike = BigInt | BigIntLiteral,
    BooleanLike = Boolean | BooleanLiteral,
    EnumLike = Enum | EnumLiteral,
    ESSymbolLike = ESSymbol | UniqueESSymbol,
    VoidLike = Void | Undefined,
    Primitive = StringLike | NumberLike | BigIntLike | BooleanLike | EnumLike | ESSymbolLike | VoidLike | Null,
    DefinitelyNonNullable = StringLike | NumberLike | BigIntLike | BooleanLike | EnumLike | ESSymbolLike | Object | NonPrimitive,
    DisjointDomains = NonPrimitive | StringLike | NumberLike | BigIntLike | BooleanLike | ESSymbolLike | VoidLike | Null,
    UnionOrIntersection = Union | Intersection,
    StructuredType = Object | Union | Intersection,
    TypeVariable = TypeParameter | IndexedAccess,
    InstantiableNonPrimitive = TypeVariable | Conditional | Substitution,
    InstantiablePrimitive = Index | TemplateLiteral | StringMapping,
    Instantiable = InstantiableNonPrimitive | InstantiablePrimitive,
    StructuredOrInstantiable = StructuredType | Instantiable,
    ObjectFlagsType = Any | Nullable | Never | Object | Union | Intersection,
    Simplifiable = IndexedAccess | Conditional | Index,
    Singleton = Any | Unknown | String | Number | Boolean | BigInt | ESSymbol | Void | Undefined | Null | Never | NonPrimitive,
    Narrowable = Any | Unknown | StructuredOrInstantiable | StringLike | NumberLike | BigIntLike | BooleanLike | ESSymbol | UniqueESSymbol | NonPrimitive,
    IncludesMask = Any | Unknown | Primitive | Never | Object | Union | Intersection | NonPrimitive | TemplateLiteral | StringMapping,
    IncludesMissingType = TypeParameter,
    IncludesNonWideningType = Index,
    IncludesWildcard = IndexedAccess,
    IncludesEmptyObject = Conditional,
    IncludesInstantiable = Substitution,
    IncludesConstrainedTypeVariable = Reserved1,
    IncludesError = Reserved2,
    NotPrimitiveUnion = Any | Unknown | Void | Never | Object | Intersection | IncludesInstantiable,
}

/// <summary>
/// Maps the current C# type representation to the upstream <see cref="TypeFlags"/> vocabulary.
/// </summary>
/// <remarks>
/// Kind mapping follows the pinned checker's <c>internal/checker/types.go</c> definitions and the
/// compiler type kinds declared in <c>TypeScript compiler types.ts</c>. The upstream checker
/// normalizes empty/singleton unions and intersections while constructing them; because the C#
/// representation can retain those envelopes, this classifier performs the equivalent lightweight
/// normalization. Computational deferred wrappers keep their upstream kind without forcing
/// evaluation. Transparent alias wrappers are materialized only when their underlying kind cannot
/// be known otherwise; cyclic or unresolved wrappers report <see cref="TypeFlags.None"/>.
/// </remarks>
public static class TypeFlagsClassifier
{
    public static TypeFlags GetFlags(TsType? type) =>
        GetFlagsFast(type) ?? Classify(type, new HashSet<TsType>(ReferenceEqualityComparer.Instance));

    private static TypeFlags? GetFlagsFast(TsType? type)
    {
        if (type is null)
        {
            return TypeFlags.None;
        }

        if (TryGetSimpleFlags(type, out var simpleFlags))
        {
            return simpleFlags;
        }

        switch (type)
        {
            case UnionType union when union.Types.Count != 1:
                return union.Types.Count == 0 ? TypeFlags.Never : TypeFlags.Union;
            case DistributedConditionalType distributed when distributed.Branches.Count != 1:
                return distributed.Branches.Count == 0 ? TypeFlags.Never : TypeFlags.Union;
            case IntersectionType intersection:
                var remainingCount = 0;
                var remainingFlags = TypeFlags.None;
                foreach (var member in intersection.Types)
                {
                    if (!TryGetSimpleFlags(member, out var memberFlags))
                    {
                        return null;
                    }

                    if ((memberFlags & TypeFlags.Never) != 0)
                    {
                        return TypeFlags.Never;
                    }

                    if ((memberFlags & TypeFlags.Any) != 0)
                    {
                        return TypeFlags.Any;
                    }

                    if ((memberFlags & TypeFlags.Unknown) != 0)
                    {
                        continue;
                    }

                    remainingCount++;
                    remainingFlags = memberFlags;
                }

                return remainingCount switch
                {
                    0 => TypeFlags.Unknown,
                    1 => remainingFlags,
                    _ => TypeFlags.Intersection,
                };
            default:
                return null;
        }
    }

    private static bool TryGetSimpleFlags(TsType type, out TypeFlags flags)
    {
        switch (type)
        {
            case PrimitiveType primitive:
                flags = ClassifyPrimitive(primitive);
                return true;
            case ErrorType:
                flags = TypeFlags.Any;
                return true;
            case LiteralType literal:
                flags = ClassifyLiteral(literal);
                return true;
            case ArrayType or TupleType or ObjectType or FunctionType or ConstructorType or ModuleNamespaceType or MappedType or NamedObjectReference:
                flags = TypeFlags.Object;
                return true;
            case TypeParameterType or InferTypePlaceholder:
                flags = TypeFlags.TypeParameter;
                return true;
            case EnumType enumType:
                flags = ClassifyEnum(enumType);
                return true;
            case KeyOfType:
                flags = TypeFlags.Index;
                return true;
            case IndexedAccessType or IntersectionAwareIndexedAccess or MappedIndexedAccessType:
                flags = TypeFlags.IndexedAccess;
                return true;
            case ConditionalType or InferenceConditionalType:
                flags = TypeFlags.Conditional;
                return true;
            case TemplateLiteralType:
                flags = TypeFlags.TemplateLiteral;
                return true;
            case OpaqueType:
                flags = TypeFlags.None;
                return true;
            default:
                flags = TypeFlags.None;
                return false;
        }
    }

    public static TypeFlags GetTypeFlags(TsType? type) => GetFlags(type);

    public static bool IsPrimitive(TypeFlags flags) => (flags & TypeFlags.Primitive) != 0;

    public static bool IsPrimitive(TsType? type) => IsPrimitive(GetFlags(type));

    public static bool IsObject(TypeFlags flags) => (flags & TypeFlags.Object) != 0;

    public static bool IsObject(TsType? type) => IsObject(GetFlags(type));

    public static bool IsUnion(TypeFlags flags) => (flags & TypeFlags.Union) != 0;

    public static bool IsUnion(TsType? type) => IsUnion(GetFlags(type));

    public static bool IsIntersection(TypeFlags flags) => (flags & TypeFlags.Intersection) != 0;

    public static bool IsIntersection(TsType? type) => IsIntersection(GetFlags(type));

    public static bool IsLiteral(TypeFlags flags) => (flags & TypeFlags.Literal) != 0;

    public static bool IsLiteral(TsType? type) => IsLiteral(GetFlags(type));

    public static bool IsUnit(TypeFlags flags) => (flags & TypeFlags.Unit) != 0;

    public static bool IsUnit(TsType? type) => IsUnit(GetFlags(type));

    /// <summary>
    /// Flags-only object-like check. It recognizes kinds carrying <see cref="TypeFlags.Object"/>;
    /// use the <see cref="IsObjectLike(TsType?)"/> overload to inspect intersection constituents.
    /// </summary>
    public static bool IsObjectLike(TypeFlags flags) => (flags & TypeFlags.Object) != 0;

    /// <summary>
    /// Mirrors the C# notion of an object-like type, including an intersection containing at least
    /// one object-like constituent.
    /// </summary>
    public static bool IsObjectLike(TsType? type) => type switch
    {
        null => false,
        IntersectionType intersection => intersection.Types.Any(IsObjectLike),
        _ => (GetFlags(type) & TypeFlags.Object) != 0,
    };

    private static TypeFlags Classify(TsType? type, HashSet<TsType> active)
    {
        if (type is null || !active.Add(type))
        {
            return TypeFlags.None;
        }

        try
        {
            switch (type)
            {
                case PrimitiveType primitive:
                    return ClassifyPrimitive(primitive);
                case ErrorType:
                    // Upstream constructs errorType as newIntrinsicType(TypeFlagsAny, "error").
                    return TypeFlags.Any;
                case LiteralType literal:
                    return ClassifyLiteral(literal);
                case UnionType union:
                    return ClassifyUnion(union.Types, active);
                case IntersectionType intersection:
                    return ClassifyIntersection(intersection.Types, active);
                case ArrayType or TupleType or ObjectType or FunctionType or ConstructorType or ModuleNamespaceType:
                    return TypeFlags.Object;
                case TypeParameterType or InferTypePlaceholder:
                    // Upstream infer type parameters are declared TypeParameter types.
                    return TypeFlags.TypeParameter;
                case EnumType enumType:
                    return ClassifyEnum(enumType);
                case KeyOfType:
                    return TypeFlags.Index;
                case IndexedAccessType or IntersectionAwareIndexedAccess or MappedIndexedAccessType:
                    return TypeFlags.IndexedAccess;
                case ConditionalType or InferenceConditionalType:
                    return TypeFlags.Conditional;
                case TemplateLiteralType:
                    return TypeFlags.TemplateLiteral;
                case MappedType:
                    // Mapped types are object types with ObjectFlags.Mapped upstream.
                    return TypeFlags.Object;
                case DistributedConditionalType distributed:
                    return ClassifyUnion(distributed.Branches, active);
                case NamedObjectReference:
                    return TypeFlags.Object;
                case DeferredTypeReference deferredReference:
                    return Classify(deferredReference.Target, active);
                case TypeAliasReference typeAliasReference:
                    return MaterializeTransparentAlias(typeAliasReference, active);
                case RecursiveAliasInstantiation recursiveAlias:
                    return MaterializeRecursiveAlias(recursiveAlias, active);
                case OpaqueType:
                    return TypeFlags.None;
                default:
                    return TypeFlags.None;
            }
        }
        finally
        {
            active.Remove(type);
        }
    }

    private static TypeFlags ClassifyPrimitive(PrimitiveType primitive) => primitive.DisplayName switch
    {
        "any" => TypeFlags.Any,
        "unknown" => TypeFlags.Unknown,
        "undefined" => TypeFlags.Undefined,
        "null" => TypeFlags.Null,
        "void" => TypeFlags.Void,
        "string" => TypeFlags.String,
        "number" => TypeFlags.Number,
        "bigint" => TypeFlags.BigInt,
        "boolean" => TypeFlags.Boolean,
        "symbol" => TypeFlags.ESSymbol,
        "never" => TypeFlags.Never,
        "object" => TypeFlags.NonPrimitive,
        _ => TypeFlags.None,
    };

    private static TypeFlags ClassifyLiteral(LiteralType literal) => literal.BaseType.DisplayName switch
    {
        "string" => TypeFlags.StringLiteral,
        "number" => TypeFlags.NumberLiteral,
        "bigint" => TypeFlags.BigIntLiteral,
        "boolean" => TypeFlags.BooleanLiteral,
        "symbol" => TypeFlags.UniqueESSymbol,
        _ => TypeFlags.None,
    };

    private static TypeFlags ClassifyEnum(EnumType enumType)
    {
        if (!enumType.IsNumeric)
        {
            return TypeFlags.Enum;
        }

        if (enumType.KnownNumericValues.Count == 0)
        {
            // No known numeric literal members: the C# enum corresponds to upstream's computed
            // enum type (or its single computed member), which carries TypeFlags.Enum.
            return TypeFlags.Enum;
        }

        if (enumType.KnownNumericValues.Count == 1 && !enumType.HasUnknownValues)
        {
            // A one-member numeric enum reduces upstream to an enum literal type.
            return TypeFlags.NumberLiteral | TypeFlags.EnumLiteral;
        }

        // Multiple known members, or a mix of known and computed members, form a union marked
        // with EnumLiteral. C# does not retain the count of unknown members when no value is known.
        return TypeFlags.Union | TypeFlags.EnumLiteral;
    }

    private static TypeFlags ClassifyUnion(IReadOnlyList<TsType> types, HashSet<TsType> active) => types.Count switch
    {
        0 => TypeFlags.Never,
        1 => Classify(types[0], active),
        _ => TypeFlags.Union,
    };

    private static TypeFlags ClassifyIntersection(IReadOnlyList<TsType> types, HashSet<TsType> active)
    {
        if (types.Count == 0)
        {
            return TypeFlags.Unknown;
        }

        var remaining = new List<TypeFlags>(types.Count);
        foreach (var member in types)
        {
            var memberFlags = Classify(member, active);

            if ((memberFlags & TypeFlags.Never) != 0)
            {
                return TypeFlags.Never;
            }

            if ((memberFlags & TypeFlags.Any) != 0)
            {
                return TypeFlags.Any;
            }

            if ((memberFlags & TypeFlags.Unknown) != 0)
            {
                // Unknown is the identity element for an upstream intersection.
                continue;
            }

            remaining.Add(memberFlags);
        }

        return remaining.Count switch
        {
            0 => TypeFlags.Unknown,
            1 => remaining[0],
            _ => TypeFlags.Intersection,
        };
    }

    private static TypeFlags MaterializeTransparentAlias(TypeAliasReference reference, HashSet<TsType> active)
    {
        // Generic aliases are transparent upstream, so resolving the alias is necessary to learn
        // its underlying kind. The active set breaks recursive alias chains without evaluating
        // unrelated computational deferred types.
        var materialized = reference.Materialize();
        return ReferenceEquals(materialized, reference)
            ? TypeFlags.None
            : Classify(materialized, active);
    }

    private static TypeFlags MaterializeRecursiveAlias(RecursiveAliasInstantiation reference, HashSet<TsType> active)
    {
        var materialized = reference.Materialize();
        return ReferenceEquals(materialized, reference)
            ? TypeFlags.None
            : Classify(materialized, active);
    }
}

