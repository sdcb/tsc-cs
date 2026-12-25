namespace TypeScriptCS.Tests;

public sealed class TypePredicateIntersectionNarrowingRegressionTests
{
    [Fact]
    public void PredicateNarrowsUnionByCallableConstituent()
    {
        const string source = """
            interface Opts { options?: string; render?: Function }
            interface Func { (x: unknown): unknown }
            type Comp = Opts | Func;
            declare function isFunction(v: unknown): v is Function;
            declare let comp: Comp;
            if (isFunction(comp)) {
              comp.render;
            } else {
              const render: Function | undefined = comp.render;
              void render;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            source,
            sortByFile: false));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("on type 'Func'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PredicateOnNonUnionPreservesOptionalSourceProperties()
    {
        const string source = """
            interface Opts { options?: string; render?: Function }
            declare function isFunction(v: unknown): v is Function;
            declare let opts: Opts;
            if (isFunction(opts)) {
              const value: string | undefined = opts.options;
              const render: Function | undefined = opts.render;
              void value;
              void render;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
