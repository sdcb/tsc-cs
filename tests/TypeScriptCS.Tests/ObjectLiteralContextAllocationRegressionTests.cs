namespace TypeScriptCS.Tests;

public sealed class ObjectLiteralContextAllocationRegressionTests
{
    [Fact]
    public void DuplicatePropertiesKeepFirstExcessSpanAndReportLaterDuplicate()
    {
        const string source = """
            type Target = { keep?: number };
            const value: Target = {
              excessFirst: 1,
              p1: 1,
              p2: 2,
              p3: 3,
              p4: 4,
              p5: 5,
              p6: 6,
              p7: 7,
              p8: 8,
              excessSecond: 1,
              excessFirst: 2,
            };
            void value;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022");
        Assert.Equal(
            [(3, 3, 2353), (13, 3, 1117)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Object literal may only specify known properties, and 'excessFirst' does not exist in type 'Target'.",
            diagnostics[0].Message);
        Assert.Equal(
            "An object literal cannot have multiple properties with the same name.",
            diagnostics[1].Message);
    }

    [Fact]
    public void SpreadOverwritesUseFirstExplicitSpansAndReportDuplicateGrammarError()
    {
        const string source = """
            type Target = { overridden?: number };
            declare const input: { overridden: number; excess: number };
            const value: Target = {
              overridden: 1,
              excess: 1,
              overridden: 2,
              ...input,
            };
            void value;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022");
        Assert.Equal(
            [(4, 3, 2783), (5, 3, 2783), (6, 3, 1117)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Contains("'overridden' is specified more than once", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("'excess' is specified more than once", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.Equal(
            "An object literal cannot have multiple properties with the same name.",
            diagnostics[2].Message);
    }

    [Fact]
    public void ComputedStringNumberAndSymbolKeysPreserveIndexSignatureTypes()
    {
        const string source = """
            declare const stringKey: string;
            declare const numberKey: number;
            declare const symbolKey: symbol;
            declare const sym: unique symbol;

            const values = {
              [sym]: true,
              [stringKey]: "text",
              [numberKey]: 1,
              [symbolKey]: 2,
            };

            const stringOrNumber: string | number = values[stringKey];
            const stringOnly: string = values[stringKey];
            const numberOnly: number = values[numberKey];
            const numberAsString: string = values[numberKey];
            const symbolUnion: boolean | number = values[symbolKey];
            const symbolAsNumber: number = values[symbolKey];
            const symbolAsBoolean: boolean = values[symbolKey];
            void [stringOrNumber, numberOnly, symbolUnion];
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022");
        Assert.Equal(
            [14, 16, 18, 19],
            diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2322, diagnostic.Code));
        Assert.StartsWith("Type 'string | number' is not assignable to type 'string'.", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.StartsWith("Type 'number' is not assignable to type 'string'.", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.StartsWith("Type 'number | boolean' is not assignable to type 'number'.", diagnostics[2].Message, StringComparison.Ordinal);
        Assert.StartsWith("Type 'number | boolean' is not assignable to type 'boolean'.", diagnostics[3].Message, StringComparison.Ordinal);
    }
}
