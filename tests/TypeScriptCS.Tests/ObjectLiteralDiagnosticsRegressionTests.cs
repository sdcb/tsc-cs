namespace TypeScriptCS.Tests;

public sealed class ObjectLiteralDiagnosticsRegressionTests
{
    [Fact]
    public void DuplicatePropertiesReportTs1117AtLaterNamesWithCanonicalKeys()
    {
        const string source = """
            const plain = { a: 1, a: 2, a: 3 };
            const numeric = { 1: 1, 1.0: 2 };
            const computed = { ['key']: 1, key: 2 };
            const escaped = { q: 1, "\u0071": 2 };
            const key = 'z';
            const viaConst = { [key]: 1, z: 2 };
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 23), (1, 29), (2, 25), (3, 32), (4, 25), (6, 30)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column)).ToArray());
        Assert.All(diagnostics, static diagnostic =>
        {
            Assert.Equal(1117, diagnostic.Code);
            Assert.Equal("An object literal cannot have multiple properties with the same name.", diagnostic.Message);
        });
    }

    [Fact]
    public void DuplicateExcessReportsFirstExcessSpanThenLaterDuplicateSpan()
    {
        const string source = """
            type Target = { keep?: number };
            const bad: Target = { b: 1, c: 1, b: 2, c: 2 };
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(2, 23, 2353), (2, 35, 1117), (2, 41, 1117)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Object literal may only specify known properties, and 'b' does not exist in type 'Target'.",
            diagnostics[0].Message);
        Assert.All(diagnostics.Skip(1), static diagnostic =>
            Assert.Equal("An object literal cannot have multiple properties with the same name.", diagnostic.Message));
    }

    [Fact]
    public void TopLevelConstDuplicateExcessKeepsOracleSpanOrder()
    {
        const string source = """
            const v: { a?: number; b?: number } = { c: 1, c: 2, c: 3 };
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 41, 2353), (1, 47, 1117), (1, 53, 1117)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Object literal may only specify known properties, and 'c' does not exist in type '{ a?: number | undefined; b?: number | undefined; }'.",
            diagnostics[0].Message);
    }

    [Fact]
    public void DuplicateAndSpreadDiagnosticsPreserveWholeObjectMismatchBehavior()
    {
        const string source = """
            const dup: { a: number; b: number } = { a: 1, a: 2 };
            declare const input: { a: number; b: number };
            const spread: { a: string; b?: number } = { a: 1, ...input };
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 7, 2741), (1, 47, 1117), (3, 7, 2322), (3, 45, 2783)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Property 'b' is missing in type '{ a: number; }' but required in type '{ a: number; b: number; }'.",
            diagnostics[0].Message);
        Assert.Contains("not assignable to type '{ a: string; b?: number | undefined; }'", diagnostics[2].Message, StringComparison.Ordinal);
        Assert.Contains("Types of property 'a' are incompatible.", diagnostics[2].Message, StringComparison.Ordinal);
        Assert.Equal("'a' is specified more than once, so this usage will be overwritten.", diagnostics[3].Message);
    }

    [Fact]
    public void TopLevelConstSpreadOverwriteReportsWhenWholeObjectSucceeds()
    {
        const string source = """
            declare const input: { a: number; b: number };
            const v: { a?: number; b?: number } = { a: 1, ...input };
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));

        Assert.Equal((2, 41, 2783), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("'a' is specified more than once, so this usage will be overwritten.", diagnostic.Message);
    }

    [Fact]
    public void SpreadOverwriteReportsAcrossConditionalLetAndArgumentContexts()
    {
        const string source = """
            declare const input: { a: number; b: number };
            declare const cond: boolean;
            const conditional: { a?: number; b?: number } = cond
              ? { a: 1, ...input }
              : { b: 2 };
            let local: { a?: number; b?: number } = {
              a: 1,
              ...input
            };
            declare function consume(value: { a?: number; b?: number }): void;
            consume({
              a: 1,
              ...input
            });
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(4, 7, 2783), (7, 3, 2783), (12, 3, 2783)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(diagnostics, static diagnostic =>
            Assert.Equal("'a' is specified more than once, so this usage will be overwritten.", diagnostic.Message));
    }

    [Fact]
    public void SpreadOverwriteUsesFirstExplicitSpanWhenPropertyIsDuplicated()
    {
        const string source = """
            declare const input: { a: number };
            const value = {
              a: 1,
              a: 2,
              ...input
            };
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(3, 3, 2783), (4, 3, 1117)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal("'a' is specified more than once, so this usage will be overwritten.", diagnostics[0].Message);
        Assert.Equal("An object literal cannot have multiple properties with the same name.", diagnostics[1].Message);
    }

    [Fact]
    public void OptionalSpreadPropertyDoesNotReportOverwrite()
    {
        const string source = """
            declare const input: { a?: number; b: number };
            const v: { a?: number; b?: number } = { a: 1, ...input };
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}

