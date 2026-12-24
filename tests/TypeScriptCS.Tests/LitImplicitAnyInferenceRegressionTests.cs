namespace TypeScriptCS.Tests;

public sealed class LitImplicitAnyInferenceRegressionTests
{
    [Fact]
    public void InfersUnannotatedLetAssignedInsideSyncIifes()
    {
        const string source = """
            export {};

            let hasOptions;
            const supportsOptions = (function () {
              if (hasOptions !== undefined) {
                return hasOptions;
              }
              hasOptions = false;
              const options = {
                get capture() {
                  hasOptions = true;
                  return true;
                },
              };
              return hasOptions;
            })();

            declare function acceptBoolean(value: boolean): void;
            acceptBoolean(supportsOptions);
            acceptBoolean(hasOptions);

            let resolvedCount;
            const count = (() => {
              if (resolvedCount !== undefined) {
                return resolvedCount;
              }
              resolvedCount = 1;
              return resolvedCount;
            })();
            const verifiedCount: number = count;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2021", sortByFile: false));
    }

    [Fact]
    public void PreservesImplicitAnyForReadsInsideNonIifeFunctions()
    {
        const string source = """
            export {};

            let unresolved;
            function readUnresolved() {
              if (unresolved !== undefined) {
                return unresolved;
              }
              unresolved = 1;
            }

            let captured;
            const result = (function () {
              if (captured !== undefined) {
                return captured;
              }
              captured = false;
              function readCaptured() {
                return captured;
              }
              return readCaptured();
            })();
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2021",
            sortByFile: false);
        Assert.Equal(
            [(3, 5, 7034), (5, 7, 7005), (6, 12, 7005), (11, 5, 7034), (18, 12, 7005)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Variable 'unresolved' implicitly has type 'any' in some locations where its type cannot be determined.",
            diagnostics[0].Message);
        Assert.Equal("Variable 'unresolved' implicitly has an 'any' type.", diagnostics[1].Message);
        Assert.Equal("Variable 'unresolved' implicitly has an 'any' type.", diagnostics[2].Message);
        Assert.Equal(
            "Variable 'captured' implicitly has type 'any' in some locations where its type cannot be determined.",
            diagnostics[3].Message);
        Assert.Equal("Variable 'captured' implicitly has an 'any' type.", diagnostics[4].Message);
    }
}
