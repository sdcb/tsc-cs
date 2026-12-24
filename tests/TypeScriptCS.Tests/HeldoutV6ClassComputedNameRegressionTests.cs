using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6ClassComputedNameRegressionTests
{
    [Fact]
    public void ReportsUnresolvedComputedFieldName()
    {
        var diagnostics = CompileCheck("""
            class C {
               [e] = 1
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 5, 2304), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Cannot find name 'e'.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", strict: null, noErrorTruncation: true, sortByFile: false);
}
