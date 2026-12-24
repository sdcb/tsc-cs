using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MethodBivarianceRegressionTests
{
    [Fact]
    public void UsesTargetMethodBivarianceWithoutRelaxingFunctionProperties()
    {
        const string source = """
            interface WithMethod {
              tx(input: unknown): unknown;
            }
            interface WithProperty {
              tx: (input: unknown) => unknown;
            }
            declare const generic: <T>(input: T) => T;
            const a: WithMethod = {tx: generic};
            const b: WithProperty = {tx: generic};
            const c: WithMethod = {tx: (input: string) => input};
            const d: WithProperty = {tx: (input: string) => input};
            """;

        var diagnostics = CompileCheck(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(11, diagnostic.Line);
        Assert.Equal(2322, diagnostic.Code);
    }

    private static (int Line, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithLineCode(source, target: "es2015");
}
