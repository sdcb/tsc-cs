using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ConditionalTruthinessRegressionTests
{
    [Fact]
    public void ReportsGlobalUndefinedConditionAsAlwaysFalsyButAllowsShadowedUndefined()
    {
        const string source = """
            declare const flag: boolean;
            const a = undefined ? 1 : 2;
            const b = undefined ? 3 : 4;
            function shadowed(undefined: string) {
              return undefined ? 5 : 6;
            }
            void [a, b, flag, shadowed];
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2, 3], diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2873, diagnostic.Code));
        Assert.All(diagnostics, static diagnostic =>
            Assert.Contains("This kind of expression is always falsy.", diagnostic.Message, StringComparison.Ordinal));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false);
}
