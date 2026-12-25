using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class NonNullDiscriminantFlowRegressionTests
{
    [Fact]
    public void NonNullAssertedDiscriminantNarrowsPropertyReadThroughAssertion()
    {
        const string source = """
            type Result =
              | { ok: true; value: string }
              | { ok: false; reason: number };

            function read(result: Result | undefined) {
              if (result!.ok === true) {
                const value: string = result!.value;
                void value;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NonNullAssertedDiscriminantKeepsRootPossiblyUndefinedForUnassertedReads()
    {
        const string source = """
            type Result =
              | { ok: true; value: string }
              | { ok: false; reason: number };

            function read(result: Result | undefined) {
              if (result!.ok === true) {
                const value: string = result.value;
                void value;
              }
            }
            """;

        var diagnostic = Assert.Single(CompileCheckWithPositions(source));
        Assert.Equal((7, 27, 18048), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true);

    private static (int Line, int Column, int Code, string Message)[] CompileCheckWithPositions(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
}
