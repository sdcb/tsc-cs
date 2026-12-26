namespace TypeScriptCS.Tests;

public sealed class InvalidJumpFlowRegressionTests
{
    [Fact]
    public void InvalidBreakKeepsFollowingFlowReachableAndReportsMissingReturn()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            function f(): number {
              break;
            }
            """, allowUnreachableCode: false, sortByFile: false);

        Assert.Equal(
            [(1, 15, 2355), (2, 3, 1107)],
            diagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
    }

    [Fact]
    public void InvalidBreakDoesNotProduceSpuriousUnreachableDiagnostic()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            function f(): number {
              break;
              return 1;
            }
            """, allowUnreachableCode: false, sortByFile: false);

        Assert.Equal(
            [(2, 3, 1107)],
            diagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
    }

    [Fact]
    public void InvalidContinueToNonIterationLabelDoesNotTerminateFlow()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            function f(): number {
              L: {
                continue L;
                const x: number = 's';
              }
              return 1;
            }
            """, allowUnreachableCode: false, sortByFile: false);

        Assert.Equal(
            [(3, 5, 1115), (4, 11, 2322)],
            diagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
    }

    [Fact]
    public void ValidLabeledBreakStillTerminatesFlow()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            function f(): number {
              L: {
                break L;
              }
              return 1;
            }
            """, allowUnreachableCode: false));
    }
}
