namespace TypeScriptCS.Tests;

public sealed class TypeofSwitchExhaustivenessRegressionTests
{
    [Fact]
    public void UnknownUnionWithUndefinedAcceptsCompleteTypeofSwitch()
    {
        const string source = """
            declare const x: unknown | undefined;
            function f(): number {
              switch (typeof x) {
                case "undefined": return 0;
                case "object": return 1;
                case "boolean": return 2;
                case "number": return 3;
                case "bigint": return 4;
                case "string": return 5;
                case "symbol": return 6;
                case "function": return 7;
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void MissingTypeofWitnessStillReportsTS2366()
    {
        const string source = """
            declare const x: unknown | undefined;
            function f(): number {
              switch (typeof x) {
                case "undefined": return 0;
                case "object": return 1;
                case "boolean": return 2;
                case "number": return 3;
                case "bigint": return 4;
                case "string": return 5;
                case "symbol": return 6;
              }
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2366, diagnostic.Code);
    }
}
