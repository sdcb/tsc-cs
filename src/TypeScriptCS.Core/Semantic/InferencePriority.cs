namespace TypeScriptCS.Semantic;

// Provenance: ported from microsoft/typescript-go internal/checker/checker.go
// (InferencePriority constants) and internal/checker/inference.go (candidate priority and
// contravariance rules) at pinned commit 89d5d5b2849a0db0957065889ca58536fa6d2e4a.

/// <summary>
/// Priority of an inference traversal.  Lower numeric values have higher precedence;
/// <see cref="Circularity"/> is the sentinel below every real priority, and
/// <see cref="MaxValue"/> seeds the minimum-priority tracking.
/// </summary>
[Flags]
public enum InferencePriority
{
    None = 0,
    NakedTypeVariable = 1 << 0,
    SpeculativeTuple = 1 << 1,
    SubstituteSource = 1 << 2,
    HomomorphicMappedType = 1 << 3,
    PartialHomomorphicMappedType = 1 << 4,
    MappedTypeConstraint = 1 << 5,
    ContravariantConditional = 1 << 6,
    ReturnType = 1 << 7,
    LiteralKeyof = 1 << 8,
    NoConstraints = 1 << 9,
    AlwaysStrict = 1 << 10,
    MaxValue = 1 << 11,
    Circularity = -1,
}

public static class InferencePriorityMasks
{
    /// <summary>
    /// Mirrors upstream <c>InferencePriorityPriorityImpliesCombination</c>: these priorities
    /// combine all candidates as a union/intersection instead of selecting a common super/subtype.
    /// </summary>
    public const InferencePriority PriorityImpliesCombination =
        InferencePriority.ReturnType |
        InferencePriority.MappedTypeConstraint |
        InferencePriority.LiteralKeyof;

    public static bool ImpliesCombination(InferencePriority priority) =>
        (priority & PriorityImpliesCombination) != 0;
}

/// <summary>
/// Mirrors the candidate bookkeeping of upstream <c>InferenceInfo</c> and the priority reset
/// branch in <c>inferFromTypes</c>.  Type-system operations used to combine final candidates are
/// supplied by delegates so the model stays independent of a particular checker traversal.
/// </summary>
public sealed class InferenceCandidateSet
{
    private readonly List<TsType> _candidates = [];
    private readonly List<TsType> _contraCandidates = [];

    public InferencePriority Priority { get; private set; } = InferencePriority.MaxValue;

    public InferencePriority MinVisitedPriority { get; private set; } = InferencePriority.MaxValue;

    public bool TopLevel { get; private set; } = true;

    public bool IsFixed { get; set; }

    public IReadOnlyList<TsType> Candidates => _candidates;

    public IReadOnlyList<TsType> ContraCandidates => _contraCandidates;

    public bool HasCandidates => _candidates.Count != 0 || _contraCandidates.Count != 0;

    public void Add(
        TsType candidate,
        InferencePriority priority,
        bool contravariant = false,
        bool bivariant = false)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (IsFixed)
        {
            return;
        }

        if (priority < Priority)
        {
            _candidates.Clear();
            _contraCandidates.Clear();
            TopLevel = true;
            Priority = priority;
        }

        if (priority == Priority)
        {
            var target = contravariant && !bivariant ? _contraCandidates : _candidates;
            if (!target.Any(existing => ReferenceEquals(existing, candidate)))
            {
                target.Add(candidate);
            }
        }

        if (priority < MinVisitedPriority)
        {
            MinVisitedPriority = priority;
        }
    }

    public void MarkNotTopLevel()
    {
        TopLevel = false;
    }

    public TsType? GetCovariantInference(
        Func<IReadOnlyList<TsType>, TsType> combineUnion,
        Func<IReadOnlyList<TsType>, TsType> getCommonSupertype,
        Func<TsType, TsType> widen)
    {
        ArgumentNullException.ThrowIfNull(combineUnion);
        ArgumentNullException.ThrowIfNull(getCommonSupertype);
        ArgumentNullException.ThrowIfNull(widen);
        if (_candidates.Count == 0)
        {
            return null;
        }

        var unified = InferencePriorityMasks.ImpliesCombination(Priority)
            ? combineUnion(_candidates)
            : getCommonSupertype(_candidates);
        return widen(unified);
    }

    public TsType? GetContravariantInference(
        Func<IReadOnlyList<TsType>, TsType> combineIntersection,
        Func<IReadOnlyList<TsType>, TsType> getCommonSubtype)
    {
        ArgumentNullException.ThrowIfNull(combineIntersection);
        ArgumentNullException.ThrowIfNull(getCommonSubtype);
        if (_contraCandidates.Count == 0)
        {
            return null;
        }

        return InferencePriorityMasks.ImpliesCombination(Priority)
            ? combineIntersection(_contraCandidates)
            : getCommonSubtype(_contraCandidates);
    }
}
