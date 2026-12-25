namespace TypeScriptCS.Tests;

public sealed class ForInNarrowingRegressionTests
{
    [Fact]
    public void ForInNarrowsOptionalRhsInsideBodyOnly()
    {
        const string source = """
            declare let record: { a: number } | undefined;
            for (const k in record) {
              const inside: { a: number } = record;
              void inside;
            }
            record.a;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((6, 1, 18048), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("'record' is possibly 'undefined'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ForInRejectsPrimitiveLiteralAndUnknownRhs()
    {
        const string source = """
            declare const num: number | undefined;
            for (const k in num) {}
            for (const k in 'abc') {}
            declare const unknownValue: unknown;
            for (const k in unknownValue) {}
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false);
        Assert.Equal(
            [(2, 17, 2407), (3, 17, 2407), (5, 17, 2407)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Contains("has type 'number'.", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("has type '\"abc\"'.", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.Contains("has type 'unknown'.", diagnostics[2].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ForInAcceptsAnyAndObjectUnions()
    {
        const string source = """
            declare const anyValue: any;
            for (const key in anyValue) { void key; }

            declare const unionValue: { a: number } | { b: string };
            for (const key in unionValue) {
              const inside: { a: number } | { b: string } = unionValue;
              void inside;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void ForInSelfReferenceUsesProvisionalAnyDuringRhsEvaluation()
    {
        const string source = """
            for (var key in key) { }
            for (var nested in nested.length) { }
            var existing = "value";
            for (var existing in existing) { }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: false,
            sortByFile: false));
        Assert.Equal((4, 22, 2407), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("has type 'string'.", diagnostic.Message, StringComparison.Ordinal);
    }
}
