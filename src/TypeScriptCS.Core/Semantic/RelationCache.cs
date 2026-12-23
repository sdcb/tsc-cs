using System.Runtime.CompilerServices;

namespace TypeScriptCS.Semantic;

// Provenance: mirrors the Relation cache carrier in pinned typescript-go
// 89d5d5b2849a0db0957065889ca58536fa6d2e4a internal/checker/relater.go
// (Relation.get/set/size) and getRelationKey's inclusion of intersection state.
// The C# key uses structural type object identity and an explicit relation kind rather
// than packing Go TypeIds into an xxhash key.

public enum RelationKind
{
    Identity,
    Assignable,
    Subtype,
    StrictSubtype,
    Comparable,
}

public readonly record struct RelationCacheKey(
    TsType Source,
    TsType Target,
    RelationKind Kind,
    IntersectionState IntersectionState = IntersectionState.None)
{
    public static RelationCacheKey Create(
        TsType source,
        TsType target,
        RelationKind kind,
        IntersectionState intersectionState = IntersectionState.None)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        if (kind == RelationKind.Identity &&
            RuntimeHelpers.GetHashCode(source) > RuntimeHelpers.GetHashCode(target))
        {
            (source, target) = (target, source);
        }

        return new RelationCacheKey(source, target, kind, intersectionState);
    }
}

/// <summary>
/// Per-relation associative cache. Missing entries return 
/// <see cref="RelationComparisonResult.None"/> and a cached result keeps all report/overflow bits.
/// </summary>
public sealed class RelationCache
{
    private readonly Dictionary<RelationCacheKey, RelationComparisonResult> _results = [];

    public int Count => _results.Count;

    public RelationComparisonResult Get(RelationCacheKey key) =>
        _results.TryGetValue(key, out var result)
            ? result
            : RelationComparisonResult.None;

    public RelationComparisonResult Get(
        TsType source,
        TsType target,
        RelationKind kind,
        IntersectionState intersectionState = IntersectionState.None) =>
        Get(RelationCacheKey.Create(source, target, kind, intersectionState));

    public void Set(RelationCacheKey key, RelationComparisonResult result) =>
        _results[key] = result;

    public void Set(
        TsType source,
        TsType target,
        RelationKind kind,
        RelationComparisonResult result,
        IntersectionState intersectionState = IntersectionState.None) =>
        Set(RelationCacheKey.Create(source, target, kind, intersectionState), result);

    public void Clear() => _results.Clear();
}
