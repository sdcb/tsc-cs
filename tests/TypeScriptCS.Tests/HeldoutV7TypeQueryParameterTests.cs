namespace TypeScriptCS.Tests;

public sealed class HeldoutV7TypeQueryParameterTests
{
    [Fact]
    public void ReturnTypeQueryResolvesDeclaredFunctionParameter()
    {
        const string source = """
            declare function f(a2: (x: number) => string[]): typeof a2;
            declare function f(a2: any): any;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void ParameterTypeQueryShadowsOuterValue()
    {
        const string source = """
            declare const value: string;
            declare function f(value: number): typeof value;
            const result: number = f(1);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void ParameterTypeQueryResolvesEarlierParameterType()
    {
        const string source = """
            declare function f(first: string, second: typeof first): number;
            const result: number = f("a", "b");
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }
}
