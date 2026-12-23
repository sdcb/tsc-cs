using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class RelationFlagsAlignmentTests
{
    [Fact]
    public void SignatureAndIntersectionModesMatchPinnedNumericValues()
    {
        Assert.Equal(0u, (uint)SignatureCheckMode.None);
        Assert.Equal(1u << 0, (uint)SignatureCheckMode.BivariantCallback);
        Assert.Equal(1u << 1, (uint)SignatureCheckMode.StrictCallback);
        Assert.Equal(1u << 2, (uint)SignatureCheckMode.IgnoreReturnTypes);
        Assert.Equal(1u << 3, (uint)SignatureCheckMode.StrictArity);
        Assert.Equal(1u << 4, (uint)SignatureCheckMode.StrictTopSignature);
        Assert.Equal(3u, (uint)SignatureCheckMode.Callback);

        Assert.Equal(1u << 0, (uint)MinArgumentCountFlags.StrongArityForUntypedJS);
        Assert.Equal(1u << 1, (uint)MinArgumentCountFlags.VoidIsNonOptional);

        Assert.Equal(1u << 0, (uint)IntersectionState.Source);
        Assert.Equal(1u << 1, (uint)IntersectionState.Target);
        Assert.Equal(3u, (uint)RecursionFlags.Both);
        Assert.Equal((byte)3, (byte)ExpandingFlags.Both);
    }

    [Fact]
    public void RelationComparisonFlagsMatchUpstreamBitsAndMasks()
    {
        Assert.Equal(1u << 0, (uint)RelationComparisonResult.Succeeded);
        Assert.Equal(1u << 1, (uint)RelationComparisonResult.Failed);
        Assert.Equal(1u << 3, (uint)RelationComparisonResult.ReportsUnmeasurable);
        Assert.Equal(1u << 4, (uint)RelationComparisonResult.ReportsUnreliable);
        Assert.Equal(1u << 5, (uint)RelationComparisonResult.ComplexityOverflow);
        Assert.Equal((1u << 3) | (1u << 4), (uint)RelationComparisonResult.ReportsMask);
        Assert.Equal(1u << 5, (uint)RelationComparisonResult.Overflow);

        var result = RelationComparisonResult.Succeeded | RelationComparisonResult.ReportsUnreliable;
        Assert.True(result.IsSucceeded());
        Assert.False(result.IsFailed());
        Assert.True(result.ReportsApproximation());
        Assert.False(result.IsOverflow());

        var replaced = result.WithReportsMask(RelationComparisonResult.ReportsUnmeasurable);
        Assert.True(replaced.IsSucceeded());
        Assert.Equal(RelationComparisonResult.ReportsUnmeasurable, replaced & RelationComparisonResult.ReportsMask);

        var failedOverflow = RelationComparisonResult.Failed | RelationComparisonResult.ComplexityOverflow;
        Assert.True(failedOverflow.IsFailed());
        Assert.True(failedOverflow.IsOverflow());
    }

    [Fact]
    public void TernaryOrderingMatchesUpstreamContract()
    {
        Assert.Equal(0, (int)Ternary.False);
        Assert.Equal(1, (int)Ternary.Unknown);
        Assert.Equal(3, (int)Ternary.Maybe);
        Assert.Equal(-1, (int)Ternary.True);

        Assert.Equal(Ternary.False, Ternary.False.And(Ternary.True));
        Assert.Equal(Ternary.Unknown, Ternary.Unknown.And(Ternary.Maybe));
        Assert.Equal(Ternary.Maybe, Ternary.True.And(Ternary.Maybe));
        Assert.Equal(Ternary.Maybe, Ternary.Unknown.Or(Ternary.Maybe));
        Assert.Equal(Ternary.True, Ternary.False.Or(Ternary.True));
    }
}
