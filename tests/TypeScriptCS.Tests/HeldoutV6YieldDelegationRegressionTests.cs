using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6YieldDelegationRegressionTests
{
    [Fact]
    public void ReportsDelegatedYieldOverNonIterableFunctionValue()
    {
        var diagnostics = CompileCheck("""
            function* foo() {
              yield*foo
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 9, 2488), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type '() => Generator<any, void, unknown>' must have a '[Symbol.iterator]()' method that returns an iterator.",
            diagnostic.Message);
    }

    [Fact]
    public void ChecksGeneratorReturnExpressionAgainstReturnTypeParameter()
    {
        var diagnostics = CompileCheck("""
            function* g() {
                return "";
            }
            """);

        Assert.Empty(diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", strict: null, noErrorTruncation: true, sortByFile: false);
}
