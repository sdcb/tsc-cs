namespace TypeScriptCS.Semantic;

/// <summary>
/// Flags describing checker-created or specialized symbol metadata.
/// </summary>
/// <remarks>
/// Provenance: bit values, ordering, comments, and composite masks are ported from the
/// pinned typescript-go checkout at commit 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
/// <c>internal/ast/checkflags.go</c>. Upstream stores these bits on <c>ast.Symbol</c>
/// alongside <see cref="SymbolFlags"/>; this enum intentionally mirrors that split.
/// </remarks>
[Flags]
public enum CheckFlags : uint
{
    None = 0u,

    Instantiated = 1u << 0, // Instantiated symbol
    SyntheticProperty = 1u << 1, // Property in union or intersection type
    SyntheticMethod = 1u << 2, // Method in union or intersection type
    Readonly = 1u << 3, // Readonly transient symbol
    ReadPartial = 1u << 4, // Synthetic property present in some but not all constituents
    WritePartial = 1u << 5, // Synthetic property present in some but only satisfied by an index signature in others
    HasNonUniformType = 1u << 6, // Synthetic property with non-uniform type in constituents
    HasLiteralType = 1u << 7, // Synthetic property with at least one literal type in constituents
    ContainsPublic = 1u << 8, // Synthetic property with public constituent(s)
    ContainsProtected = 1u << 9, // Synthetic property with protected constituent(s)
    ContainsPrivate = 1u << 10, // Synthetic property with private constituent(s)
    ContainsStatic = 1u << 11, // Synthetic property with static constituent(s)
    Late = 1u << 12, // Late-bound symbol for a computed property with a dynamic name
    ReverseMapped = 1u << 13, // Property of reverse-inferred homomorphic mapped type
    OptionalParameter = 1u << 14, // Optional parameter
    RestParameter = 1u << 15, // Rest parameter
    DeferredType = 1u << 16, // Calculation of the type of this symbol is deferred
    HasNeverType = 1u << 17, // Synthetic property with at least one never type in constituents
    Mapped = 1u << 18, // Property of mapped type
    StripOptional = 1u << 19, // Strip optionality in mapped property
    Unresolved = 1u << 20, // Unresolved type alias symbol
    IsDiscriminantComputed = 1u << 21, // IsDiscriminant flags has been computed
    IsDiscriminant = 1u << 22, // Discriminant property
    IndexSymbol = 1u << 23, // Synthetic property created from index signature

    Synthetic = SyntheticProperty | SyntheticMethod,
    NonUniformAndLiteral = HasNonUniformType | HasLiteralType,
    Partial = ReadPartial | WritePartial,
}

/// <summary>
/// Predicates corresponding to the symbol checks that read <see cref="CheckFlags"/> upstream.
/// </summary>
public static class CheckFlagsExtensions
{
    public static bool HasAny(this CheckFlags flags, CheckFlags mask) => (flags & mask) != 0;

    public static bool HasAll(this CheckFlags flags, CheckFlags mask) => (flags & mask) == mask;

    public static bool IsSynthetic(this CheckFlags flags) => flags.HasAny(CheckFlags.Synthetic);

    public static bool IsSyntheticProperty(this CheckFlags flags) => flags.HasAny(CheckFlags.SyntheticProperty);

    public static bool IsSyntheticMethod(this CheckFlags flags) => flags.HasAny(CheckFlags.SyntheticMethod);

    public static bool IsReadonly(this CheckFlags flags) => flags.HasAny(CheckFlags.Readonly);

    public static bool IsPartial(this CheckFlags flags) => flags.HasAny(CheckFlags.Partial);

    public static bool IsReadPartial(this CheckFlags flags) => flags.HasAny(CheckFlags.ReadPartial);

    public static bool IsWritePartial(this CheckFlags flags) => flags.HasAny(CheckFlags.WritePartial);

    public static bool IsLate(this CheckFlags flags) => flags.HasAny(CheckFlags.Late);

    public static bool IsMapped(this CheckFlags flags) => flags.HasAny(CheckFlags.Mapped);

    public static bool IsReverseMapped(this CheckFlags flags) => flags.HasAny(CheckFlags.ReverseMapped);

    public static bool IsDeferredType(this CheckFlags flags) => flags.HasAny(CheckFlags.DeferredType);

    public static bool IsOptionalParameter(this CheckFlags flags) => flags.HasAny(CheckFlags.OptionalParameter);

    public static bool IsRestParameter(this CheckFlags flags) => flags.HasAny(CheckFlags.RestParameter);

    public static bool IsIndexSymbol(this CheckFlags flags) => flags.HasAny(CheckFlags.IndexSymbol);

    public static bool IsDiscriminant(this CheckFlags flags) => flags.HasAny(CheckFlags.IsDiscriminant);

    public static bool IsNonUniformAndLiteral(this CheckFlags flags) =>
        flags.HasAll(CheckFlags.NonUniformAndLiteral);
}
