namespace TypeScriptCS.Tests;

public sealed class FlowElementKeyStabilityRegressionTests
{
    [Fact]
    public void ReassignedParameterKeyDoesNotReuseEarlierElementNarrowing()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            function f(xs: { a?: string }[], i: number) {
              if (xs[i].a !== undefined) {
                i = 1;
                xs[i].a.toUpperCase();
              }
            }
            """,
            target: "esnext",
            strict: true));

        Assert.Equal(2532, diagnostic.Code);
        Assert.Equal("Object is possibly 'undefined'.", diagnostic.Message);
    }

    [Fact]
    public void ScriptTopLevelLetKeyDoesNotReuseEarlierElementNarrowing()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare const xs: { a?: string }[];
            let i = 0;
            if (xs[i].a !== undefined) {
              xs[i].a.toUpperCase();
            }
            """,
            target: "esnext",
            strict: true));

        Assert.Equal(2532, diagnostic.Code);
        Assert.Equal("Object is possibly 'undefined'.", diagnostic.Message);
    }

    [Fact]
    public void UnassignedParameterKeyStillReusesElementNarrowing()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            function f(xs: { a?: string }[], i: number) {
              if (xs[i].a !== undefined) {
                xs[i].a.toUpperCase();
              }
            }
            """,
            target: "esnext",
            strict: true));
    }

    [Fact]
    public void ConstKeyStillReusesElementNarrowing()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare const xs: { a?: string }[];
            const i = 0;
            if (xs[i].a !== undefined) {
              xs[i].a.toUpperCase();
            }
            """,
            target: "esnext",
            strict: true));
    }

    [Fact]
    public void UnassignedExternalModuleLetKeyStillReusesElementNarrowing()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare const xs: { a?: string }[];
            let i = 0;
            if (xs[i].a !== undefined) {
              xs[i].a.toUpperCase();
            }
            export {};
            """,
            target: "esnext",
            strict: true));
    }
}
