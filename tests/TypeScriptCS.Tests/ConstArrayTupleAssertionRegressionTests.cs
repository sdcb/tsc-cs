namespace TypeScriptCS.Tests;

public sealed class ConstArrayTupleAssertionRegressionTests
{
    [Fact]
    public void ConstAssertedArrayLiteralInfersForOfDestructuredPositions()
    {
        const string source = """
            declare function consume(name: string, flag: boolean): void;
            for (const [name, flag] of [
              ['Retry-After', false],
              ['RateLimit-Reset', true],
            ] as const) {
              consume(name, flag);
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void ConstAssertedArrayLiteralPreservesNestedReadonlyTuplesAndLiterals()
    {
        const string source = """
            declare function consume(
              name: "Retry-After" | "RateLimit-Reset",
              pair: readonly [false, 1] | readonly [true, 2],
            ): void;

            const table = [
              ["Retry-After", [false, 1]],
              ["RateLimit-Reset", [true, 2]],
            ] as const;
            const exact: readonly [
              readonly ["Retry-After", readonly [false, 1]],
              readonly ["RateLimit-Reset", readonly [true, 2]],
            ] = table;

            for (const [name, pair] of table) {
              consume(name, pair);
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void NonConstArrayLiteralStillWidensElements()
    {
        const string source = """
            const values = ["Retry-After", false];
            const name: string = values[0];
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("'string | boolean'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConstAssertedArrayLiteralStillRejectsSwappedDestructuredPositions()
    {
        const string source = """
            declare function consume(name: string, flag: boolean): void;
            for (const [name, flag] of [
              ["Retry-After", false],
              ["RateLimit-Reset", true],
            ] as const) {
              consume(flag, name);
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source, target: "es2022");
        Assert.Equal([2345, 2345], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }
}
