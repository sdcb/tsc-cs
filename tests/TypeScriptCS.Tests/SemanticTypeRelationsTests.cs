using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class SemanticTypeRelationsTests
{
    [Fact]
    public void HandlesReadonlyArraysAndConstrainedTypeParameters()
    {
        var mutable = new ArrayType(PrimitiveType.Number);
        var readOnly = new ArrayType(PrimitiveType.Number, isReadonly: true);
        var constrained = new TypeParameterType("T", PrimitiveType.Number);

        Assert.True(TypeRelations.IsAssignableTo(mutable, readOnly));
        Assert.False(TypeRelations.IsAssignableTo(readOnly, mutable));
        Assert.True(TypeRelations.IsAssignableTo(constrained, PrimitiveType.Number));
        Assert.False(TypeRelations.IsAssignableTo(PrimitiveType.Number, constrained));
    }

    [Fact]
    public void ReportsNestedObjectRelationFailuresWithPreferredCode()
    {
        var source = new ObjectType(null, () => [new TsProperty("name", PrimitiveType.Number, false, false)]);
        var target = new ObjectType("Item", () => [new TsProperty("name", PrimitiveType.String, false, false)]);

        var assignable = TypeRelations.TryCheckAssignable(source, target, out var failure);

        Assert.False(assignable);
        Assert.Equal(2322, failure.PreferredCode);
        Assert.Contains("not assignable to type 'Item'", failure.Message);
        Assert.NotEmpty(failure.Chain);
    }

    [Fact]
    public void ChecksNumericEnumOverlapAndNormalizedUnionOrder()
    {
        var direction = new EnumType("Direction", [0, 2], hasUnknownValues: false);
        var known = new LiteralType(new ExpressionSyntaxValue("2"), PrimitiveType.Number);
        var unknown = new LiteralType(new ExpressionSyntaxValue("3"), PrimitiveType.Number);

        Assert.True(TypeRelations.AreComparable(direction, known));
        Assert.False(TypeRelations.AreComparable(direction, unknown));
        Assert.Equal("string | number", new UnionType([PrimitiveType.Number, PrimitiveType.String]).DisplayName);
    }
}
