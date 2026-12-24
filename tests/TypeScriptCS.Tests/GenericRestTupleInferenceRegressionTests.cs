namespace TypeScriptCS.Tests;

public sealed class GenericRestTupleInferenceRegressionTests
{
    [Fact]
    public void AcceptsNestedGenericFunctionInferredThroughGenericRestTuple()
    {
        const string source = """
            declare function wrap<X>(x: X): { x: X };
            declare function call<A extends unknown[], T>(x: { x: (...args: A) => T }, ...args: A): T;
            const leak = call(wrap(<T>(x: T) => x), 1);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void AssignsGenericFunctionToFixedTupleRestFunction()
    {
        const string source = """
            const generic = <T>(x: T) => x;
            const target: (...args: [1]) => unknown = generic;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void StillRejectsGenericFunctionViolatingRestArgumentConstraint()
    {
        const string source = """
            declare function wrap<X>(x: X): { x: X };
            declare function call<A extends unknown[], T>(x: { x: (...args: A) => T }, ...args: A): T;
            const bad = call(wrap(<T extends string>(x: T) => x), 1);
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2015"));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("not assignable", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StillRejectsMismatchedNonGenericRestArgument()
    {
        const string source = """
            declare function wrap<X>(x: X): { x: X };
            declare function call<A extends unknown[], T>(x: { x: (...args: A) => T }, ...args: A): T;
            const bad = call(wrap((x: number) => x), "no");
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2015"));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("not assignable", diagnostic.Message, StringComparison.Ordinal);
    }
}

