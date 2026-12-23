using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class ObjectFlagsAlignmentTests
{
    [Fact]
    public void PinnedSingleBitValuesAndAliasesMatchUpstream()
    {
        Assert.Equal(1u << 0, (uint)ObjectFlags.Class);
        Assert.Equal(1u << 1, (uint)ObjectFlags.Interface);
        Assert.Equal(1u << 2, (uint)ObjectFlags.Reference);
        Assert.Equal(1u << 3, (uint)ObjectFlags.Tuple);
        Assert.Equal(1u << 4, (uint)ObjectFlags.Anonymous);
        Assert.Equal(1u << 5, (uint)ObjectFlags.Mapped);
        Assert.Equal(1u << 6, (uint)ObjectFlags.Instantiated);
        Assert.Equal(1u << 21, (uint)ObjectFlags.MembersResolved);
        Assert.Equal(1u << 22, (uint)ObjectFlags.ContainsSpread);
        Assert.Equal(1u << 30, (uint)ObjectFlags.FromTypeNode);

        Assert.Equal(ObjectFlags.Class | ObjectFlags.Interface, ObjectFlags.ClassOrInterface);
        Assert.Equal(ObjectFlags.Mapped | ObjectFlags.Instantiated, ObjectFlags.InstantiatedMapped);
        Assert.Equal(
            ObjectFlags.ContainsWideningType | ObjectFlags.ContainsObjectOrArrayLiteral | ObjectFlags.NonInferrableType,
            ObjectFlags.PropagatingFlags);
        Assert.Equal(ObjectFlags.IsGenericObjectType | ObjectFlags.IsGenericIndexType, ObjectFlags.IsGenericType);

        Assert.Equal(0x00000003u, (uint)ObjectFlags.ClassOrInterface);
        Assert.Equal(0x00030000u, (uint)ObjectFlags.RequiresWidening);
        Assert.Equal(0x00070000u, (uint)ObjectFlags.PropagatingFlags);
        Assert.Equal(0x01800000u, (uint)ObjectFlags.IsGenericType);
    }

    [Fact]
    public void ReusedBitPositionsStayScopedByOwningTypeFlags()
    {
        Assert.Equal(1u << 22, (uint)ObjectFlags.ContainsSpread);
        Assert.Equal(1u << 22, (uint)ObjectFlags.IsGenericTypeComputed);
        Assert.Equal(1u << 25, (uint)ObjectFlags.SingleSignatureType);
        Assert.Equal(1u << 25, (uint)ObjectFlags.ContainsIntersections);
        Assert.Equal(1u << 25, (uint)ObjectFlags.IsNeverIntersectionComputed);
        Assert.Equal(1u << 26, (uint)ObjectFlags.IsClassInstanceClone);
        Assert.Equal(1u << 26, (uint)ObjectFlags.IsUnknownLikeUnionComputed);
        Assert.Equal(1u << 26, (uint)ObjectFlags.IsNeverIntersection);

        var anonymous = ObjectFlags.Anonymous | ObjectFlags.Instantiated;
        Assert.True(anonymous.HasAny(ObjectFlags.Anonymous));
        Assert.False(anonymous.IsClassOrInterface());
        Assert.False(anonymous.IsInstantiatedMapped());
        Assert.True((ObjectFlags.Mapped | ObjectFlags.Instantiated).IsInstantiatedMapped());
        Assert.True((ObjectFlags.IsGenericObjectType).IsGenericType());
    }
}
