using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6ControlFlowRegressionTests
{
    [Fact]
    public void TypeofObjectNarrowingOfUnknownRetainsNullUntilTruthinessCheck()
    {
        var diagnostics = CompileCheck("""
            function foo(x: unknown) {
                if (typeof x === 'object') {
                    x.toString();
                }
                if (typeof x === 'object' && x) {
                    x.toString();
                }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 9, 18047), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("'x' is possibly 'null'.", diagnostic.Message);
    }

    [Fact]
    public void ClearedNullBranchRemainsExcludedFromUnknownTypeofObjectNarrowing()
    {
        var diagnostics = CompileCheck("""
            declare function recordEvery<K extends PropertyKey, T>(record: Record<K, T>): void;
            function match(value: unknown) {
                if (value === null || typeof value !== 'object' || Array.isArray(value)) {
                    return;
                }
                recordEvery(value);
            }
            function keepUndefined(value: unknown) {
                if (value !== null) {
                    const object: object = value;
                }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((10, 15, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("Type '{} | undefined' is not assignable to type 'object'.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2020", noErrorTruncation: true, sortByFile: false);
}
