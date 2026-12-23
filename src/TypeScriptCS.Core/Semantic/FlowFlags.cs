using TypeScriptCS.Syntax;

namespace TypeScriptCS.Semantic;

// Provenance: numeric bit values, composites, and graph data shapes are ported from
// pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
// internal/ast/flow.go (FlowFlags, FlowNode, FlowList, FlowSwitchClauseData,
// FlowReduceLabelData). Checker.Flow.cs still uses its bootstrap FlowState; these
// graph nodes are the target representation for staged CFG migration.

[Flags]
public enum FlowFlags : uint
{
    None = 0u,
    Unreachable = 1u << 0,
    Start = 1u << 1,
    BranchLabel = 1u << 2,
    LoopLabel = 1u << 3,
    Assignment = 1u << 4,
    TrueCondition = 1u << 5,
    FalseCondition = 1u << 6,
    SwitchClause = 1u << 7,
    ArrayMutation = 1u << 8,
    Call = 1u << 9,
    ReduceLabel = 1u << 10,
    Referenced = 1u << 11,
    Shared = 1u << 12,
    Label = BranchLabel | LoopLabel,
    Condition = TrueCondition | FalseCondition,
}

/// <summary>Flow graph node; labels are represented by the same node shape upstream.</summary>
public sealed class FlowNode
{
    public FlowFlags Flags { get; set; }

    /// <summary>Associated AST node, when the flow node originates from syntax.</summary>
    public SyntaxNode? Node { get; set; }

    /// <summary>Single antecedent used by non-label flow nodes.</summary>
    public FlowNode? Antecedent { get; set; }

    /// <summary>Antecedent list used by branch and loop labels.</summary>
    public FlowList? Antecedents { get; set; }
}

/// <summary>Linked antecedent list matching upstream <c>FlowList</c>.</summary>
public sealed class FlowList
{
    public FlowList(FlowNode flow, FlowList? next = null)
    {
        Flow = flow;
        Next = next;
    }

    public FlowNode Flow { get; set; }

    public FlowList? Next { get; set; }
}

/// <summary>Synthetic data attached to <see cref="FlowFlags.SwitchClause"/> nodes.</summary>
public sealed class FlowSwitchClauseData
{
    public FlowSwitchClauseData(SwitchStatementSyntax switchStatement, int clauseStart, int clauseEnd)
    {
        SwitchStatement = switchStatement;
        ClauseStart = clauseStart;
        ClauseEnd = clauseEnd;
    }

    public SwitchStatementSyntax SwitchStatement { get; }

    public int ClauseStart { get; }

    public int ClauseEnd { get; }

    public bool IsEmpty => ClauseStart == ClauseEnd;
}

/// <summary>Synthetic data attached to <see cref="FlowFlags.ReduceLabel"/> nodes.</summary>
public sealed class FlowReduceLabelData
{
    public FlowReduceLabelData(FlowNode target, FlowList antecedents)
    {
        Target = target;
        Antecedents = antecedents;
    }

    public FlowNode Target { get; }

    public FlowList Antecedents { get; }
}

public static class FlowFlagsExtensions
{
    public static bool HasAny(this FlowFlags flags, FlowFlags mask) => (flags & mask) != 0;

    public static bool HasAll(this FlowFlags flags, FlowFlags mask) => (flags & mask) == mask;

    public static bool IsLabel(this FlowFlags flags) => flags.HasAny(FlowFlags.Label);

    public static bool IsCondition(this FlowFlags flags) => flags.HasAny(FlowFlags.Condition);

    public static bool IsUnreachable(this FlowFlags flags) => flags.HasAny(FlowFlags.Unreachable);
}
