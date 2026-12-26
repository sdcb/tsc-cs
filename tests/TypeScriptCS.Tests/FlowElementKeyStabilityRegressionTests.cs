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

    [Fact]
    public void ObjectLiteralMethodReassignedParameterKeyDoesNotReuseEarlierElementNarrowing()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            function f(xs: { a?: string }[], i: number) {
              const reset = {
                run() {
                  i = 1;
                }
              };
              if (xs[i].a !== undefined) {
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
    public void ObjectLiteralMethodReassignedLocalLetKeyDoesNotReuseEarlierElementNarrowing()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            function f(xs: { a?: string }[]) {
              let i = 0;
              const reset = {
                run() {
                  i = 1;
                }
              };
              if (xs[i].a !== undefined) {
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
    public void NestedArrowReassignedParameterKeyDoesNotReuseEarlierElementNarrowing()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            function f(xs: { a?: string }[], i: number) {
              const reset = () => {
                i = 1;
              };
              if (xs[i].a !== undefined) {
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
    public void NestedFunctionReassignedParameterKeyDoesNotReuseEarlierElementNarrowing()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            function f(xs: { a?: string }[], i: number) {
              function reset() {
                i = 1;
              }
              if (xs[i].a !== undefined) {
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
    public void NestedClassMethodReassignedParameterKeyDoesNotReuseEarlierElementNarrowing()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            function f(xs: { a?: string }[], i: number) {
              class Resetter {
                run() {
                  i = 1;
                }
              }
              if (xs[i].a !== undefined) {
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
    public void ObjectLiteralMethodReadingUnassignedParameterKeyStillReusesElementNarrowing()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            function f(xs: { a?: string }[], i: number) {
              const reader = {
                run() {
                  return i;
                }
              };
              if (xs[i].a !== undefined) {
                xs[i].a.toUpperCase();
              }
            }
            """,
            target: "esnext",
            strict: true));
    }

    [Fact]
    public void ObjectLiteralMethodShadowedAssignmentStillReusesOuterElementNarrowing()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            function f(xs: { a?: string }[], i: number) {
              const reset = {
                run(i: number) {
                  i = 1;
                }
              };
              if (xs[i].a !== undefined) {
                xs[i].a.toUpperCase();
              }
            }
            """,
            target: "esnext",
            strict: true));
    }

    [Fact]
    public void ConstKeyWithObjectLiteralMethodStillReusesElementNarrowing()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare const xs: { a?: string }[];
            const i = 0;
            const reader = {
              run() {
                return i;
              }
            };
            if (xs[i].a !== undefined) {
              xs[i].a.toUpperCase();
            }
            """,
            target: "esnext",
            strict: true));
    }
}
