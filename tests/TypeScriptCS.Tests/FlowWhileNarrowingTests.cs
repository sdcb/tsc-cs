namespace TypeScriptCS.Tests;

public sealed class FlowWhileNarrowingTests
{
    [Fact]
    public void WhileConditionNarrowsNullableElement()
    {
        const string source = """
            declare function getFrameElement(win: Window): Element | null;
            declare let currentWin: Window;
            declare let offsetWin: Window;
            let currentIFrame = getFrameElement(currentWin);
            while (currentIFrame && offsetWin !== currentWin) {
                currentIFrame.getBoundingClientRect();
                currentIFrame.clientLeft;
                currentWin = currentWin;
                currentIFrame = getFrameElement(currentWin);
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        Assert.True(diagnostics.Length == 0, string.Join("\n", diagnostics.Select(static item => $"{item.Line}:{item.Column}:{item.Code}:{item.Message}")));
    }
}
