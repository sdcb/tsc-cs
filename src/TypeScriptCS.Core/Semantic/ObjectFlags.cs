namespace TypeScriptCS.Semantic;

/// <summary>
/// Structural flags for object, union, and intersection types.
/// </summary>
/// <remarks>
/// Provenance: ported from pinned typescript-go commit
/// 89d5d5b2849a0db0957065889ca58536fa6d2e4a, <c>internal/checker/types.go</c>
/// (<c>type ObjectFlags uint32</c>). Several bit positions intentionally have
/// different meanings depending on the owning <see cref="TypeFlags"/>; the
/// comments retain those scope constraints so callers do not treat the flags as
/// unconditionally interchangeable.
/// </remarks>
[Flags]
public enum ObjectFlags : uint
{
    None = 0u,

    Class = 1u << 0, // Class
    Interface = 1u << 1, // Interface
    Reference = 1u << 2, // Generic type reference
    Tuple = 1u << 3, // Synthesized generic tuple type
    Anonymous = 1u << 4, // Anonymous
    Mapped = 1u << 5, // Mapped
    Instantiated = 1u << 6, // Instantiated anonymous or mapped type
    ObjectLiteral = 1u << 7, // Originates in an object literal
    EvolvingArray = 1u << 8, // Evolving array type
    ObjectLiteralPatternWithComputedProperties = 1u << 9, // Object literal pattern with computed properties
    ReverseMapped = 1u << 10, // Object contains a property from a reverse-mapped type
    JsxAttributes = 1u << 11, // JSX attributes type
    JsLiteral = 1u << 12, // Object type declared in JS
    FreshLiteral = 1u << 13, // Fresh object literal
    ArrayLiteral = 1u << 14, // Originates in an array literal
    PrimitiveUnion = 1u << 15, // Union of only primitive types
    ContainsWideningType = 1u << 16, // Type is or contains undefined or null widening type
    ContainsObjectOrArrayLiteral = 1u << 17, // Type is or contains object literal type
    NonInferrableType = 1u << 18, // Type is or contains anyFunctionType or silentNeverType
    CouldContainTypeVariablesComputed = 1u << 19, // CouldContainTypeVariables has been computed
    CouldContainTypeVariables = 1u << 20, // Type could contain a type variable
    MembersResolved = 1u << 21, // Members have been resolved

    ClassOrInterface = Class | Interface,
    RequiresWidening = ContainsWideningType | ContainsObjectOrArrayLiteral,
    PropagatingFlags = ContainsWideningType | ContainsObjectOrArrayLiteral | NonInferrableType,
    InstantiatedMapped = Mapped | Instantiated,

    // Object flags that uniquely identify the kind of ObjectType. InstantiationExpressionType
    // and SingleSignatureType reuse bits in the following block, as upstream documents.
    ObjectTypeKindMask = ClassOrInterface | Reference | Tuple | Anonymous | Mapped | ReverseMapped |
        EvolvingArray | (1u << 24) | (1u << 25),

    // Flags that require TypeFlags.Object.
    ContainsSpread = 1u << 22, // Object literal contains spread operation
    ObjectRestType = 1u << 23, // Originates in object rest declaration
    InstantiationExpressionType = 1u << 24, // Originates in instantiation expression
    SingleSignatureType = 1u << 25, // A single signature type extracted from a broader type
    IsClassInstanceClone = 1u << 26, // Type is a clone of a class instance type

    // Flags that require TypeFlags.Object and ObjectFlags.Reference.
    IdenticalBaseTypeCalculated = 1u << 27,
    IdenticalBaseTypeExists = 1u << 28,
    UnresolvedMembers = 1u << 29,
    FromTypeNode = 1u << 30,

    // Flags that require TypeFlags.UnionOrIntersection or TypeFlags.Substitution.
    IsGenericTypeComputed = 1u << 22,
    IsGenericObjectType = 1u << 23,
    IsGenericIndexType = 1u << 24,
    IsGenericType = IsGenericObjectType | IsGenericIndexType,

    // Flags that require TypeFlags.Union.
    ContainsIntersections = 1u << 25,
    IsUnknownLikeUnionComputed = 1u << 26,
    IsUnknownLikeUnion = 1u << 27,
    IsUniformEnumComputed = 1u << 28,
    IsUniformEnum = 1u << 29,

    // Flags that require TypeFlags.Intersection.
    IsNeverIntersectionComputed = 1u << 25,
    IsNeverIntersection = 1u << 26,
    IsConstrainedTypeVariable = 1u << 27,
}

public static class ObjectFlagsExtensions
{
    public static bool HasAny(this ObjectFlags flags, ObjectFlags mask) => (flags & mask) != 0;

    public static bool HasAll(this ObjectFlags flags, ObjectFlags mask) => (flags & mask) == mask;

    public static bool IsClassOrInterface(this ObjectFlags flags) => flags.HasAny(ObjectFlags.ClassOrInterface);

    public static bool IsInstantiatedMapped(this ObjectFlags flags) => flags.HasAll(ObjectFlags.InstantiatedMapped);

    public static bool RequiresWidening(this ObjectFlags flags) => flags.HasAny(ObjectFlags.RequiresWidening);

    public static bool IsGenericType(this ObjectFlags flags) => flags.HasAny(ObjectFlags.IsGenericType);
}
