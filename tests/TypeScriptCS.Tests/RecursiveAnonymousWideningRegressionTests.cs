using System.Reflection;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class RecursiveAnonymousWideningRegressionTests
{
    [Fact]
    public void WidensRecursiveAnonymousObjectCycleWithSharedWidenedIdentity()
    {
        ObjectType? recursive = null;
        recursive = new ObjectType(null, () =>
        [
            new TsProperty(
                "next",
                new UnionType(new List<TsType> { recursive!, PrimitiveType.Undefined }),
                false,
                false),
        ]);

        // Match a real lazy type graph whose properties have already been materialized before
        // the enclosing expression is widened.
        _ = recursive.Properties;

        var widen = typeof(Checker).GetMethod(
            "WidenType",
            BindingFlags.Static | BindingFlags.NonPublic,
            binder: null,
            types: [typeof(TsType)],
            modifiers: null);
        Assert.NotNull(widen);

        var widened = Assert.IsType<ObjectType>(widen.Invoke(null, [recursive]));
        var next = Assert.Single(widened.Properties, static property => property.Name == "next");
        var nextType = Assert.IsType<UnionType>(next.Type);
        Assert.Contains(nextType.Types, type => ReferenceEquals(type, widened));
        Assert.DoesNotContain(nextType.Types, type => ReferenceEquals(type, recursive));
    }
}
