namespace TypeScriptCS.Tests;

public sealed class OptionalAccessFlowResidualRegressionTests
{
    [Fact]
    public void NarrowedNullishOptionalPropertyReportsMissingProperty()
    {
        const string source = """
            declare let x: { a: string } | null;
            if (x === null) {
              x?.a;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((3, 6, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'a' does not exist on type 'never'.", diagnostic.Message);
    }

    [Fact]
    public void NarrowedUnknownOptionalMethodReportsMissingProperty()
    {
        const string source = """
            function f(x: unknown) {
              if (x === null) {
                x?.toString();
              }
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((3, 8, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'toString' does not exist on type 'never'.", diagnostic.Message);
    }

    [Fact]
    public void NarrowedUndefinedOptionalMethodCallReportsMissingProperty()
    {
        const string source = """
            declare let x: { m(): number } | undefined;
            if (x === undefined) {
              const n: number | undefined = x?.m();
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((3, 36, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'm' does not exist on type 'never'.", diagnostic.Message);
    }

    [Fact]
    public void AssignedNullOptionalPropertyReportsMissingProperty()
    {
        const string source = """
            declare let x: { a: string } | null;
            x = null;
            x?.a;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((3, 4, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'a' does not exist on type 'never'.", diagnostic.Message);
    }

    [Fact]
    public void PureVoidOptionalPropertyReportsMissingProperty()
    {
        var property = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare let x: void;
            x?.a;
            """));
        Assert.Equal((2, 4, 2339), (property.Line, property.Column, property.Code));
        Assert.Equal("Property 'a' does not exist on type 'never'.", property.Message);

        var union = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare let x: void | undefined;
            x?.a;
            """));
        Assert.Equal((2, 4, 2339), (union.Line, union.Column, union.Code));
        Assert.Equal("Property 'a' does not exist on type 'never'.", union.Message);
    }

    [Fact]
    public void PureVoidOptionalMethodReportsPropertyErrorInsteadOfCallError()
    {
        const string source = """
            declare let x: void;
            x?.toString();
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((2, 4, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'toString' does not exist on type 'never'.", diagnostic.Message);
    }

    [Fact]
    public void OptionalAccessControlsPreserveVoidUnionsElementsAndTupleFallback()
    {
        const string source = """
            declare let withObject: { a: string } | void;
            withObject?.a;
            declare let loose: { a: string } | null;
            loose?.a;
            declare let v: void;
            v?.["a"];
            declare let n: { a: string } | null;
            if (n === null) { n?.["a"]; }
            declare const args: [patternKey?: unknown];
            if (args.length === 0) { args[0]?.toString(); }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void DeclaredNullOptionalPropertyStillReportsMissingProperty()
    {
        const string source = """
            declare let x: null;
            x?.a;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((2, 4, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'a' does not exist on type 'never'.", diagnostic.Message);
    }
}
