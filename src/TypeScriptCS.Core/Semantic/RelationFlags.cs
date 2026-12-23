namespace TypeScriptCS.Semantic;

// Provenance: numeric values and composites are ported from pinned typescript-go
// 89d5d5b2849a0db0957065889ca58536fa6d2e4a: internal/checker/relater.go
// (SignatureCheckMode, MinArgumentCountFlags, IntersectionState, RecursionFlags,
// ExpandingFlags, RelationComparisonResult) and internal/checker/types.go (Ternary).

[Flags]
public enum SignatureCheckMode : uint
{
    None = 0u,
    BivariantCallback = 1u << 0,
    StrictCallback = 1u << 1,
    IgnoreReturnTypes = 1u << 2,
    StrictArity = 1u << 3,
    StrictTopSignature = 1u << 4,
    Callback = BivariantCallback | StrictCallback,
}

[Flags]
public enum MinArgumentCountFlags : uint
{
    None = 0u,
    StrongArityForUntypedJS = 1u << 0,
    VoidIsNonOptional = 1u << 1,
}

[Flags]
public enum IntersectionState : uint
{
    None = 0u,
    Source = 1u << 0, // Source type is a constituent of an outer intersection
    Target = 1u << 1, // Target type is a constituent of an outer intersection
}

[Flags]
public enum RecursionFlags : uint
{
    None = 0u,
    Source = 1u << 0,
    Target = 1u << 1,
    Both = Source | Target,
}

[Flags]
public enum ExpandingFlags : byte
{
    None = 0,
    Source = 1 << 0,
    Target = 1 << 1,
    Both = Source | Target,
}

[Flags]
public enum RelationComparisonResult : uint
{
    None = 0u,
    Succeeded = 1u << 0,
    Failed = 1u << 1,
    ReportsUnmeasurable = 1u << 3,
    ReportsUnreliable = 1u << 4,
    ComplexityOverflow = 1u << 5,
    ReportsMask = ReportsUnmeasurable | ReportsUnreliable,
    Overflow = ComplexityOverflow,
}

/// <summary>
/// Ordered three-valued relation result. The numeric ordering is part of the upstream
/// contract: False (0) &lt; Unknown (1) &lt; Maybe (3) &lt; True (-1), and combining
/// results uses greatest/least order semantics rather than boolean operators.
/// </summary>
public enum Ternary : sbyte
{
    True = -1,
    False = 0,
    Unknown = 1,
    Maybe = 3,
}

public static class RelationFlagsExtensions
{
    public static bool IsSucceeded(this RelationComparisonResult result) =>
        (result & RelationComparisonResult.Succeeded) != 0;

    public static bool IsFailed(this RelationComparisonResult result) =>
        (result & RelationComparisonResult.Failed) != 0;

    public static bool ReportsApproximation(this RelationComparisonResult result) =>
        (result & RelationComparisonResult.ReportsMask) != 0;

    public static bool IsOverflow(this RelationComparisonResult result) =>
        (result & RelationComparisonResult.ComplexityOverflow) != 0;

    public static RelationComparisonResult WithReportsMask(this RelationComparisonResult result, RelationComparisonResult reports) =>
        (result & ~RelationComparisonResult.ReportsMask) | (reports & RelationComparisonResult.ReportsMask);

    // Upstream combines Ternary values with bitwise operators (True is -1/all bits set),
    // which yields the least/greatest value in the order False < Unknown < Maybe < True.
    public static Ternary And(this Ternary left, Ternary right) =>
        (Ternary)((int)left & (int)right);

    public static Ternary Or(this Ternary left, Ternary right) =>
        (Ternary)((int)left | (int)right);
}
