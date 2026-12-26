namespace TypeScriptCS.Tests;

public sealed class RestrictedLexicalBindingRegressionTests
{
    [Fact]
    public void UsingAndAwaitUsingReportTs1214AndTs2480ForLetName()
    {
        var usingDiagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const r: any;
            using let = r;
            export {};
            """, target: "esnext", module: "esnext");
        Assert.Equal(
            [(2, 7, 1214), (2, 7, 2480)],
            usingDiagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());

        var awaitUsingDiagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const r: any;
            async function f() {
              await using let = r;
            }
            export {};
            """, target: "esnext", module: "esnext");
        Assert.Equal(
            [(3, 15, 1214), (3, 15, 2480)],
            awaitUsingDiagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
    }

    [Fact]
    public void ForInAndForOfReportTs1212AndTs2480ForLetName()
    {
        var loopDiagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            for (let let in {}) {}
            for (let let of []) {}
            """, target: "esnext", module: "esnext");
        Assert.Equal(
            [(1, 10, 1212), (1, 10, 2480), (2, 10, 1212), (2, 10, 2480)],
            loopDiagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());

        var ordinaryFor = TestCompiler.CompileDiagnosticsWithPositions(
            "for (let let = 0;;) {}",
            target: "esnext",
            module: "esnext");
        Assert.Equal(
            [(1, 10, 1212), (1, 10, 2480)],
            ordinaryFor.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
    }
}
