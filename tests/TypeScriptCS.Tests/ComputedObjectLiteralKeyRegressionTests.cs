namespace TypeScriptCS.Tests;

public sealed class ComputedObjectLiteralKeyRegressionTests
{
    [Fact]
    public void DynamicComputedKeysContributeIndexSignaturesForAssertionsAndAssignments()
    {
        const string source = """
            function coords(x: 'x' | 'y', y: 'x' | 'y') {
              const sideAxis = x;
              const alignmentAxis = y;
              const value = { [sideAxis]: 1, [alignmentAxis]: 2 } as { x: number; y: number };
              const record: { [key: string]: number } = {
                [sideAxis]: value.x,
                [alignmentAxis]: value.y,
              };
              return record;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void StaticComputedLiteralIdentifierUsesPropertyNameAndWidensFreshValue()
    {
        const string source = """
            const key: 'foo' = 'foo';
            const value = { [key]: 1 };
            const narrow: 1 = value.foo;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'number' is not assignable to type '1'.", diagnostic.Message);
    }

    [Fact]
    public void NumericComputedKeysContributeNumberIndexSignature()
    {
        const string source = """
            declare const numeric: number;
            const values = { [numeric]: 1 };
            const first: number = values[numeric];
            const second: number = values[0];
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }
}
