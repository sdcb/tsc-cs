using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class FlowFlagsAlignmentTests
{
    [Fact]
    public void PinnedFlowFlagBitsAndCompositesMatchUpstream()
    {
        var expected = new (FlowFlags Flag, uint Value)[]
        {
            (FlowFlags.None, 0u),
            (FlowFlags.Unreachable, 1u << 0),
            (FlowFlags.Start, 1u << 1),
            (FlowFlags.BranchLabel, 1u << 2),
            (FlowFlags.LoopLabel, 1u << 3),
            (FlowFlags.Assignment, 1u << 4),
            (FlowFlags.TrueCondition, 1u << 5),
            (FlowFlags.FalseCondition, 1u << 6),
            (FlowFlags.SwitchClause, 1u << 7),
            (FlowFlags.ArrayMutation, 1u << 8),
            (FlowFlags.Call, 1u << 9),
            (FlowFlags.ReduceLabel, 1u << 10),
            (FlowFlags.Referenced, 1u << 11),
            (FlowFlags.Shared, 1u << 12),
        };

        foreach (var (flag, value) in expected)
        {
            Assert.Equal(value, (uint)flag);
        }

        Assert.Equal(FlowFlags.BranchLabel | FlowFlags.LoopLabel, FlowFlags.Label);
        Assert.Equal(FlowFlags.TrueCondition | FlowFlags.FalseCondition, FlowFlags.Condition);
        Assert.True(FlowFlags.Label.IsLabel());
        Assert.True(FlowFlags.Condition.IsCondition());
        Assert.False(FlowFlags.Assignment.IsLabel());
        Assert.True((FlowFlags.Unreachable | FlowFlags.Start).IsUnreachable());
    }

    [Fact]
    public void FlowNodeAndAntecedentListsPreserveUpstreamGraphShape()
    {
        var start = new FlowNode { Flags = FlowFlags.Start };
        var branch = new FlowNode
        {
            Flags = FlowFlags.TrueCondition,
            Antecedent = start,
        };
        var label = new FlowNode
        {
            Flags = FlowFlags.BranchLabel | FlowFlags.Shared,
            Antecedents = new FlowList(branch, new FlowList(start)),
        };

        Assert.Same(start, branch.Antecedent);
        Assert.Same(branch, label.Antecedents!.Flow);
        Assert.Same(start, label.Antecedents.Next!.Flow);
        Assert.Null(label.Antecedents.Next.Next);
        Assert.True(label.Flags.HasAny(FlowFlags.Label | FlowFlags.Shared));
    }

    [Fact]
    public void FlowReduceLabelAndSwitchClauseDataRetainTargetsAndRanges()
    {
        var target = new FlowNode { Flags = FlowFlags.LoopLabel };
        var start = new FlowNode { Flags = FlowFlags.Start };
        var reduce = new FlowReduceLabelData(target, new FlowList(start));
        Assert.Same(target, reduce.Target);
        Assert.Same(start, reduce.Antecedents.Flow);

        var switchData = new FlowSwitchClauseData(null!, 2, 2);
        Assert.True(switchData.IsEmpty);
        Assert.Equal(2, switchData.ClauseStart);
        Assert.Equal(2, switchData.ClauseEnd);
    }
}
