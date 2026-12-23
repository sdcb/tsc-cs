using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class InferenceCandidateModelWave11Tests
{
    [Fact]
    public void PriorityBitsMatchPinnedUpstreamModel()
    {
        Assert.Equal(0, (int)InferencePriority.None);
        Assert.Equal(1 << 0, (int)InferencePriority.NakedTypeVariable);
        Assert.Equal(1 << 6, (int)InferencePriority.ContravariantConditional);
        Assert.Equal(1 << 7, (int)InferencePriority.ReturnType);
        Assert.Equal(1 << 11, (int)InferencePriority.MaxValue);
        Assert.Equal(-1, (int)InferencePriority.Circularity);
        Assert.True(InferencePriority.Circularity < InferencePriority.None);
        Assert.Equal(
            InferencePriority.ReturnType | InferencePriority.MappedTypeConstraint | InferencePriority.LiteralKeyof,
            InferencePriorityMasks.PriorityImpliesCombination);
        Assert.True(InferencePriorityMasks.ImpliesCombination(InferencePriority.ReturnType));
        Assert.False(InferencePriorityMasks.ImpliesCombination(InferencePriority.NakedTypeVariable));
    }

    [Fact]
    public void HigherPrecedencePriorityReplacesCandidatesAndResetsTopLevel()
    {
        var candidates = new InferenceCandidateSet();
        candidates.Add(PrimitiveType.String, InferencePriority.ReturnType);
        candidates.MarkNotTopLevel();
        Assert.False(candidates.TopLevel);
        Assert.Equal(InferencePriority.ReturnType, candidates.Priority);

        candidates.Add(PrimitiveType.Number, InferencePriority.NakedTypeVariable);
        Assert.Equal(InferencePriority.NakedTypeVariable, candidates.Priority);
        Assert.True(candidates.TopLevel);
        Assert.Equal([PrimitiveType.Number], candidates.Candidates);
        Assert.Empty(candidates.ContraCandidates);

        candidates.Add(PrimitiveType.String, InferencePriority.ReturnType);
        Assert.Equal([PrimitiveType.Number], candidates.Candidates);
    }

    [Fact]
    public void SamePriorityDeduplicatesAndSeparatesContravariantCandidates()
    {
        var candidates = new InferenceCandidateSet();
        candidates.Add(PrimitiveType.String, InferencePriority.None, contravariant: true);
        candidates.Add(PrimitiveType.Boolean, InferencePriority.None, contravariant: true);
        candidates.Add(PrimitiveType.String, InferencePriority.None, contravariant: true);
        candidates.Add(PrimitiveType.Number, InferencePriority.None);
        candidates.Add(PrimitiveType.Number, InferencePriority.None, bivariant: true);
        candidates.Add(PrimitiveType.BigInt, InferencePriority.None, contravariant: true, bivariant: true);

        Assert.Equal([PrimitiveType.Number, PrimitiveType.BigInt], candidates.Candidates);
        Assert.Equal([PrimitiveType.String, PrimitiveType.Boolean], candidates.ContraCandidates);
    }

    [Fact]
    public void CombinationPrioritiesUseUnionIntersectionDelegates()
    {
        var candidates = new InferenceCandidateSet();
        candidates.Add(PrimitiveType.String, InferencePriority.ReturnType);
        candidates.Add(PrimitiveType.Number, InferencePriority.ReturnType);

        var covariantSelections = 0;
        var contravariantSelections = 0;
        var widened = PrimitiveType.Boolean;
        var covariant = candidates.GetCovariantInference(
            _ =>
            {
                covariantSelections++;
                return PrimitiveType.String;
            },
            _ => throw new InvalidOperationException("Non-combination path should not run."),
            type =>
            {
                Assert.Same(PrimitiveType.String, type);
                return widened;
            });
        Assert.Same(widened, covariant);
        Assert.Equal(1, covariantSelections);

        candidates.Add(PrimitiveType.BigInt, InferencePriority.ReturnType, contravariant: true);
        var contravariant = candidates.GetContravariantInference(
            _ =>
            {
                contravariantSelections++;
                return PrimitiveType.BigInt;
            },
            _ => throw new InvalidOperationException("Non-combination path should not run."));
        Assert.Same(PrimitiveType.BigInt, contravariant);
        Assert.Equal(1, contravariantSelections);
    }

    [Fact]
    public void NonCombinationPrioritiesUseCommonSuperAndSubtypeDelegates()
    {
        var candidates = new InferenceCandidateSet();
        candidates.Add(PrimitiveType.String, InferencePriority.NakedTypeVariable);
        candidates.Add(PrimitiveType.Number, InferencePriority.NakedTypeVariable);
        candidates.Add(PrimitiveType.BigInt, InferencePriority.NakedTypeVariable, contravariant: true);

        var covariant = candidates.GetCovariantInference(
            _ => throw new InvalidOperationException("Combination path should not run."),
            values => values[0],
            type => type);
        Assert.Same(PrimitiveType.String, covariant);

        var contravariant = candidates.GetContravariantInference(
            _ => throw new InvalidOperationException("Combination path should not run."),
            values => values[0]);
        Assert.Same(PrimitiveType.BigInt, contravariant);
    }

    [Fact]
    public void FixedCandidatesIgnoreFurtherTraversalAttempts()
    {
        var candidates = new InferenceCandidateSet
        {
            IsFixed = true,
        };
        candidates.Add(PrimitiveType.String, InferencePriority.None);
        Assert.False(candidates.HasCandidates);
        Assert.Equal(InferencePriority.MaxValue, candidates.Priority);
        Assert.Equal(InferencePriority.MaxValue, candidates.MinVisitedPriority);
    }
}
