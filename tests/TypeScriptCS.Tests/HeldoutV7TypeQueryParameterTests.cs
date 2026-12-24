namespace TypeScriptCS.Tests;

public sealed class HeldoutV7TypeQueryParameterTests
{
    private static readonly IReadOnlyDictionary<string, string> PositiveCases = new Dictionary<string, string>
    {
        ["ReturnTypeQueryResolvesDeclaredFunctionParameter"] = """
            declare function f(a2: (x: number) => string[]): typeof a2;
            declare function f(a2: any): any;
            """,
        ["ParameterTypeQueryShadowsOuterValue"] = """
            declare const value: string;
            declare function f(value: number): typeof value;
            const result: number = f(1);
            """,
        ["ParameterTypeQueryResolvesEarlierParameterType"] = """
            declare function f(first: string, second: typeof first): number;
            const result: number = f("a", "b");
            """,
    };

    public static TheoryData<string> PositiveCaseNames => new(PositiveCases.Keys);

    [Theory]
    [MemberData(nameof(PositiveCaseNames))]
    public void CompilesWithoutDiagnostics(string caseName)
    {
        Assert.Empty(TestCompiler.CompileDiagnostics(PositiveCases[caseName], target: "es2015"));
    }
}
