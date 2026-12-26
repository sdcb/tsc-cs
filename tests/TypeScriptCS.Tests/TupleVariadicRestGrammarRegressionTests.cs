namespace TypeScriptCS.Tests;

public sealed class TupleVariadicRestGrammarRegressionTests
{
    [Fact]
    public void VariadicTupleElementsOnlyCountAsRestWhenDefinitelyArrayOrRestTuple()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            type Generic<A extends unknown[], B extends unknown[]> = [...A, ...B];
            type FixedFirst = [...[number, string], ...boolean[]];
            """, target: "esnext"));

        var arrays = Assert.Single(TestCompiler.CompileDiagnostics("""
            type Arrays = [...number[], ...string[]];
            """, target: "esnext"));
        Assert.Equal(1265, arrays.Code);

        var restTuple = Assert.Single(TestCompiler.CompileDiagnostics("""
            type RestTuple = [...[number, ...string[]], ...boolean[]];
            """, target: "esnext"));
        Assert.Equal(1265, restTuple.Code);
    }
}
