namespace TypeScriptCS.Tests;

public sealed class FlowPropertyNarrowingRegressionTests
{
    [Fact]
    public void StringMethodPropertyGuardPreservesReturnType()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare const s: string;
            if (s.toUpperCase) {
              const n: number = s.toUpperCase();
            }
            """,
            target: "esnext",
            strict: true));

        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void StringElementPropertyGuardPreservesReturnType()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare const s: string;
            if (s["toUpperCase"]) {
              const n: number = s["toUpperCase"]();
            }
            """,
            target: "esnext",
            strict: true));

        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void ArrayMethodPropertyGuardPreservesElementType()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare const arr: string[];
            if (arr.slice) {
              const n: number = arr.slice();
            }
            """,
            target: "esnext",
            strict: true));

        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'string[]' is not assignable to type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void TupleMethodPropertyGuardKeepsContextualCallbackType()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare const t: [string, number];
            if (t.map) {
              t.map(x => x);
            }
            """,
            target: "esnext",
            strict: true));
    }

    [Fact]
    public void TupleRestFlowPositionProjectsElementType()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare const t: [string, ...number[]];
            if (t[1] !== undefined) {
              t[1].push(1);
            }
            """,
            target: "esnext",
            strict: true));

        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal("Property 'push' does not exist on type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void TupleRestFlowPositionAcceptsNumberMethods()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare const t: [string, ...number[]];
            if (t[1] !== undefined) {
              t[1].toFixed();
            }
            """,
            target: "esnext",
            strict: true));
    }

    [Fact]
    public void TupleRestOutOfStoredSlotProjectsElementType()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare const t: [string, ...number[]];
            if (t[2] !== undefined) {
              t[2].push(1);
            }
            """,
            target: "esnext",
            strict: true));

        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal("Property 'push' does not exist on type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void NestedTupleRestFlowsUseFlattenedPositions()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare const t: [string, ...[number, boolean]];
            if (t[1] !== undefined) {
              t[1].toFixed();
            }
            if (t[2] !== undefined) {
              const value: boolean = t[2];
            }
            declare const variadic: [string, ...[number, ...boolean[]]];
            if (variadic[1] !== undefined) {
              variadic[1].toFixed();
            }
            if (variadic[2] !== undefined) {
              const value: boolean = variadic[2];
            }
            """,
            target: "esnext",
            strict: true));
    }

    [Fact]
    public void MiddleTupleRestRetainsAlternativeElementType()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare const t: [string, ...number[], boolean];
            if (t[2] !== undefined) {
              const value: boolean = t[2];
            }
            """,
            target: "esnext",
            strict: true));

        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains(
            "Type 'number | boolean' is not assignable to type 'boolean'.",
            diagnostic.Message,
            StringComparison.Ordinal);
    }
}
