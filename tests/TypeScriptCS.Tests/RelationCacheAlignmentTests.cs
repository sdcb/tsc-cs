using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class RelationCacheAlignmentTests
{
    [Fact]
    public void CacheSeparatesKindsAndIntersectionStatesAndReturnsNoneOnMiss()
    {
        var cache = new RelationCache();
        var source = new ObjectType("Source", () => []);
        var target = new ObjectType("Target", () => []);

        Assert.Equal(RelationComparisonResult.None, cache.Get(source, target, RelationKind.Assignable));

        cache.Set(
            source,
            target,
            RelationKind.Assignable,
            RelationComparisonResult.Succeeded | RelationComparisonResult.ReportsUnreliable,
            IntersectionState.Source);

        Assert.Equal(
            RelationComparisonResult.Succeeded | RelationComparisonResult.ReportsUnreliable,
            cache.Get(source, target, RelationKind.Assignable, IntersectionState.Source));
        Assert.Equal(RelationComparisonResult.None, cache.Get(source, target, RelationKind.Assignable));
        Assert.Equal(RelationComparisonResult.None, cache.Get(source, target, RelationKind.Subtype, IntersectionState.Source));
        Assert.Equal(RelationComparisonResult.None, cache.Get(target, source, RelationKind.Assignable, IntersectionState.Source));
    }

    [Fact]
    public void IdentityRelationNormalizesSymmetricKeysAndOverwritePreservesLatestResult()
    {
        var cache = new RelationCache();
        var left = new ObjectType("Left", () => []);
        var right = new ObjectType("Right", () => []);

        cache.Set(left, right, RelationKind.Identity, RelationComparisonResult.Succeeded);
        Assert.Equal(RelationComparisonResult.Succeeded, cache.Get(right, left, RelationKind.Identity));

        cache.Set(left, right, RelationKind.Identity, RelationComparisonResult.Failed | RelationComparisonResult.ComplexityOverflow);
        var result = cache.Get(right, left, RelationKind.Identity);
        Assert.True(result.IsFailed());
        Assert.True(result.IsOverflow());
        Assert.Equal(1, cache.Count);

        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Equal(RelationComparisonResult.None, cache.Get(left, right, RelationKind.Identity));
    }

    [Fact]
    public void RelationKindNumericOrderIsStable()
    {
        Assert.Equal([0, 1, 2, 3, 4], Enum.GetValues<RelationKind>().Select(static kind => (int)kind).ToArray());
        Assert.Equal(RelationKind.Identity, Enum.Parse<RelationKind>("Identity"));
    }
}
