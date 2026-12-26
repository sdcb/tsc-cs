namespace TypeScriptCS.Tests;

public sealed class TypeofGenericFlowNarrowingRegressionTests
{
    [Fact]
    public void UnconstrainedGenericTypeofObjectRetainsNullIntersection()
    {
        const string source = """
            function f<T>(x: T) {
              if (typeof x === "object" && x === null) {
                const s: string = x;
              }
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((3, 11, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'T & null' is not assignable to type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void TruthinessNarrowsGenericTypeofObjectToNullIntersection()
    {
        const string source = """
            function f<T>(x: T) {
              if (typeof x === "object") {
                if (!x) {
                  const s: string = x;
                }
              }
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((4, 13, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'T & null' is not assignable to type 'string'.", diagnostic.Message);

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            function f<T extends object>(x: T) {
              if (typeof x === "object" && !x) {
                const s: string = x;
              }
            }
            """));
    }
}
