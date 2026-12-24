namespace TypeScriptCS.Tests;

public sealed class HeldoutV7EmptyTupleIndexRegressionTests
{
    [Fact]
    public void ReportsOutOfRangeIndexOnEmptyTupleAssertion()
    {
        const string source = """
            let x = <[]>[];
            let y = x[0];
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 11, 2493), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Tuple type '[]' of length '0' has no element at index '0'.", diagnostic.Message);
    }

    [Fact]
    public void AllowsOutOfRangeNumericIndexWhenTupleHasRestElement()
    {
        const string source = """
            declare let x: [number, ...string[]];
            let y = x[5];
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }
}
