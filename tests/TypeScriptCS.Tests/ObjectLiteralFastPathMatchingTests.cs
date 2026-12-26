namespace TypeScriptCS.Tests;

public sealed class ObjectLiteralFastPathMatchingTests
{
    [Fact]
    public void UnicodeAndAsciiPropertyNamesMatchWithoutChangingTypeChecking()
    {
        const string source = """
            interface Target { 名前: string; count: number; values: readonly number[] }
            const good: Target = { 名前: 'ok', count: 1, values: [1, 2, 3] };
            const bad: Target = { 名前: 1, count: 2, values: [1, 2, 3] };
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        var diagnostic = Assert.Single(diagnostics, static item => item.Code == 2322);
        Assert.Equal((3, 23), (diagnostic.Line, diagnostic.Column));
        Assert.Equal("Type 'number' is not assignable to type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void ArrayElementsAreValidatedAfterEarlierMatchingProperties()
    {
        const string source = """
            interface Target { count: number; values: readonly number[] }
            const bad: Target = { count: 1, values: [1, 2, 'wrong'] };
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        var diagnostic = Assert.Single(diagnostics, static item => item.Code == 2322);
        Assert.Equal((2, 48), (diagnostic.Line, diagnostic.Column));
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void ComplexNestedInitializerFallsBackAndKeepsGrammarDiagnostics()
    {
        const string source = """
            const value = {
                fn: <symbol>(input: number) => input,
                nested: { count: 1, values: [1, 2, 3] }
            };
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        var diagnostic = Assert.Single(diagnostics, static item => item.Code == 2368);
        Assert.Contains("symbol", diagnostic.Message);
    }
}
