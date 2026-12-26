namespace TypeScriptCS.Tests;

public sealed class UniqueSymbolObjectLiteralBindingRegressionTests
{
    [Fact]
    public void UniqueSymbolComputedObjectLiteralPropertyIsDestructurable()
    {
        const string source = """
            declare const k: unique symbol;
            const { [k]: a } = { [k]: 1 };
            const ok: number = a;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void UniqueSymbolPropertyFlowsIntoDynamicSymbolIndexUnion()
    {
        const string source = """
            declare const uniqueKey: unique symbol;
            declare const dynamicKey: symbol;
            const values = { [uniqueKey]: true, [dynamicKey]: 1 };
            const both: boolean | number = values[dynamicKey];
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
