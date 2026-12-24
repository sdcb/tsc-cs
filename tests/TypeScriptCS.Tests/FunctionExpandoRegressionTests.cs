using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FunctionExpandoRegressionTests
{
    [Fact]
    public void AllowsFunctionExpandoAssignmentAndTracksItsType()
    {
        const string source = """
            function f() {}
            f.bar = 1;
            const ok: number = f.bar;
            const bad: string = f.bar;
            """;

        var diagnostics = CompileCheck(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(4, diagnostic.Line);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'number' is not assignable to type 'string'.", diagnostic.Message, StringComparison.Ordinal);
    }

    private static (int Line, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithLineCode(source, target: "es2015");
}
