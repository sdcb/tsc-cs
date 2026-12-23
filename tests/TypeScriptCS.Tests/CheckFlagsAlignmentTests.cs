using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class CheckFlagsAlignmentTests
{
    [Fact]
    public void PinnedSingleBitFlagsMatchUpstreamNumericValues()
    {
        var expected = new (CheckFlags Flag, uint Value)[]
        {
            (CheckFlags.None, 0u),
            (CheckFlags.Instantiated, 1u << 0),
            (CheckFlags.SyntheticProperty, 1u << 1),
            (CheckFlags.SyntheticMethod, 1u << 2),
            (CheckFlags.Readonly, 1u << 3),
            (CheckFlags.ReadPartial, 1u << 4),
            (CheckFlags.WritePartial, 1u << 5),
            (CheckFlags.HasNonUniformType, 1u << 6),
            (CheckFlags.HasLiteralType, 1u << 7),
            (CheckFlags.ContainsPublic, 1u << 8),
            (CheckFlags.ContainsProtected, 1u << 9),
            (CheckFlags.ContainsPrivate, 1u << 10),
            (CheckFlags.ContainsStatic, 1u << 11),
            (CheckFlags.Late, 1u << 12),
            (CheckFlags.ReverseMapped, 1u << 13),
            (CheckFlags.OptionalParameter, 1u << 14),
            (CheckFlags.RestParameter, 1u << 15),
            (CheckFlags.DeferredType, 1u << 16),
            (CheckFlags.HasNeverType, 1u << 17),
            (CheckFlags.Mapped, 1u << 18),
            (CheckFlags.StripOptional, 1u << 19),
            (CheckFlags.Unresolved, 1u << 20),
            (CheckFlags.IsDiscriminantComputed, 1u << 21),
            (CheckFlags.IsDiscriminant, 1u << 22),
            (CheckFlags.IndexSymbol, 1u << 23),
        };

        foreach (var (flag, value) in expected)
        {
            Assert.Equal(value, (uint)flag);
        }

        Assert.Equal(0x00FFFFFFu, (uint)Enum.GetValues<CheckFlags>().Aggregate(CheckFlags.None, static (all, flag) => all | flag));
    }

    [Fact]
    public void CompositeMasksMatchUpstreamExpressionsAndDoNotOverlapUnrelatedBits()
    {
        Assert.Equal(CheckFlags.SyntheticProperty | CheckFlags.SyntheticMethod, CheckFlags.Synthetic);
        Assert.Equal(0x00000006u, (uint)CheckFlags.Synthetic);

        Assert.Equal(CheckFlags.HasNonUniformType | CheckFlags.HasLiteralType, CheckFlags.NonUniformAndLiteral);
        Assert.Equal(0x000000C0u, (uint)CheckFlags.NonUniformAndLiteral);

        Assert.Equal(CheckFlags.ReadPartial | CheckFlags.WritePartial, CheckFlags.Partial);
        Assert.Equal(0x00000030u, (uint)CheckFlags.Partial);

        Assert.Equal(CheckFlags.None, CheckFlags.Synthetic & CheckFlags.Partial);
        Assert.Equal(CheckFlags.None, CheckFlags.NonUniformAndLiteral & CheckFlags.Synthetic);
    }

    [Fact]
    public void PredicatesExposeTheSymbolChecksThatReadCheckFlags()
    {
        var method = CheckFlags.SyntheticMethod | CheckFlags.Readonly | CheckFlags.Late | CheckFlags.Mapped;
        Assert.True(method.IsSynthetic());
        Assert.True(method.IsSyntheticMethod());
        Assert.False(method.IsSyntheticProperty());
        Assert.True(method.IsReadonly());
        Assert.True(method.IsLate());
        Assert.True(method.IsMapped());
        Assert.False(method.IsPartial());
        Assert.False(method.IsDeferredType());

        var partial = CheckFlags.ReadPartial | CheckFlags.WritePartial | CheckFlags.HasNonUniformType | CheckFlags.HasLiteralType;
        Assert.True(partial.IsPartial());
        Assert.True(partial.IsReadPartial());
        Assert.True(partial.IsWritePartial());
        Assert.True(partial.IsNonUniformAndLiteral());
        Assert.False(partial.HasAll(CheckFlags.NonUniformAndLiteral | CheckFlags.HasNeverType));

        var parameter = CheckFlags.RestParameter;
        Assert.True(parameter.IsRestParameter());
        Assert.False(parameter.IsOptionalParameter());
        Assert.False(parameter.IsDiscriminant());
    }

    [Fact]
    public void ExistingSymbolsCarryCheckFlagsSeparatelyFromDerivedMeaningFlags()
    {
        var span = new TextSpan(0, 1);
        var value = new ValueSymbol("x", span)
        {
            IsConst = true,
            CheckFlags = CheckFlags.DeferredType | CheckFlags.Late,
        };

        Assert.True(value.CheckFlags.IsDeferredType());
        Assert.True(value.CheckFlags.IsLate());
        Assert.Equal(SymbolFlags.BlockScopedVariable, value.Flags);

        var synthetic = new ValueSymbol("$optional", span);
        Assert.Equal(SymbolFlags.None, synthetic.Flags);
        Assert.Equal(CheckFlags.None, synthetic.CheckFlags);

        synthetic.CheckFlags = CheckFlags.DeferredType;
        Assert.True(synthetic.CheckFlags.IsDeferredType());
    }
}
