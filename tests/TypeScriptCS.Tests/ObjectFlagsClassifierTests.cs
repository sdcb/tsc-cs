using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ObjectFlagsClassifierTests
{
    [Fact]
    public void ClassifiesCoreObjectShapesThroughPinnedFlags()
    {
        var array = new ArrayType(PrimitiveType.String);
        Assert.Equal(ObjectFlags.Reference, ObjectFlagsClassifier.GetObjectFlags(array));
        Assert.True(ObjectFlagsClassifier.IsReference(array));

        var tuple = new TupleType([PrimitiveType.String, PrimitiveType.Number]);
        Assert.Equal(ObjectFlags.Reference | ObjectFlags.Tuple, ObjectFlagsClassifier.GetObjectFlags(tuple));
        Assert.True(ObjectFlagsClassifier.IsTuple(tuple));

        var function = new FunctionType([], PrimitiveType.Number);
        Assert.Equal(ObjectFlags.Anonymous, ObjectFlagsClassifier.GetObjectFlags(function));

        var anonymous = new ObjectType(null, () => []);
        Assert.Equal(ObjectFlags.Anonymous, ObjectFlagsClassifier.GetObjectFlags(anonymous));
    }

    [Fact]
    public void DistinguishesGenericReferencesFromAnonymousInstances()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("interface Box<T> { value: T }\ntype Id<T> = { value: T }\ntype Alias = { a: string }"),
            diagnostics);
        var model = new Checker(file, diagnostics).Check();
        Assert.Empty(model.Diagnostics.Diagnostics);

        var boxSymbol = Assert.IsType<InterfaceSymbol>(model.Types["Box"]);
        var box = boxSymbol.Instantiate([PrimitiveType.String]);
        Assert.Equal(ObjectFlags.Interface | ObjectFlags.Reference, ObjectFlagsClassifier.GetObjectFlags(box));

        var alias = Assert.IsType<TypeAliasSymbol>(model.Types["Alias"]).Type;
        Assert.Equal(ObjectFlags.Anonymous, ObjectFlagsClassifier.GetObjectFlags(alias));

        var idSymbol = Assert.IsType<TypeAliasSymbol>(model.Types["Id"]);
        var instantiated = idSymbol.Instantiate([PrimitiveType.String]);
        Assert.Equal(ObjectFlags.Anonymous | ObjectFlags.Instantiated, ObjectFlagsClassifier.GetObjectFlags(instantiated));
    }

    [Fact]
    public void PropagatesUnionAndIntersectionInvariants()
    {
        var primitiveUnion = new UnionType([PrimitiveType.String, PrimitiveType.Number, PrimitiveType.Null]);
        var unionFlags = ObjectFlagsClassifier.GetObjectFlags(primitiveUnion);
        Assert.True(unionFlags.HasAny(ObjectFlags.PrimitiveUnion));
        Assert.False(unionFlags.HasAny(ObjectFlags.ContainsIntersections));

        var objectWithIntersection = new UnionType([
            new IntersectionType([PrimitiveType.String, new ObjectType("Brand", () => [])]),
            PrimitiveType.Number,
        ]);
        var mixedFlags = ObjectFlagsClassifier.GetObjectFlags(objectWithIntersection);
        Assert.True(mixedFlags.HasAny(ObjectFlags.ContainsIntersections));
        Assert.False(mixedFlags.HasAny(ObjectFlags.PrimitiveUnion));

        var nullishEmpty = new UnionType([
            PrimitiveType.Null,
            PrimitiveType.Undefined,
            new ObjectType(null, () => []),
        ]);
        Assert.True(ObjectFlagsClassifier.GetObjectFlags(nullishEmpty).HasAny(ObjectFlags.IsUnknownLikeUnion));

        var neverIntersection = new IntersectionType([PrimitiveType.Never, PrimitiveType.String]);
        Assert.True(ObjectFlagsClassifier.GetObjectFlags(neverIntersection).HasAny(ObjectFlags.IsNeverIntersection));

        var parameter = new TypeParameterType("T");
        var constrainedIntersection = new IntersectionType([parameter, PrimitiveType.String]);
        Assert.True(ObjectFlagsClassifier.GetObjectFlags(constrainedIntersection).HasAny(ObjectFlags.IsConstrainedTypeVariable));
    }
}
