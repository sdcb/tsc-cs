namespace TypeScriptCS.Tests;

public sealed class LibDomInterfaceMergeTests
{
    [Fact]
    public void UrlSearchParamsIncludesIterableEntriesDeclaration()
    {
        const string source = """
            const params = new URLSearchParams();
            for (const [key, value] of params.entries()) {
                console.log(key, value);
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void NodeListOfGenericArgumentSurvivesInterfaceMerge()
    {
        const string source = """
            declare const nodes: NodeListOf<Element>;
            const first: Element = nodes.item(0);
            const iterator: ArrayIterator<Element> = nodes[Symbol.iterator]();
            const value: Element | undefined = iterator.next().value;
            const iterated = Array.from(nodes);
            const second: Element = iterated[0];
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        Assert.True(diagnostics.Length == 0, string.Join("\n", diagnostics.Select(static item => $"{item.Line}:{item.Column}:{item.Code}:{item.Message}")));
    }

    [Fact]
    public void QuerySelectorAllInfersElementArray()
    {
        const string source = """
            declare const root: Element;
            const first: Element = Array.from(root.querySelectorAll('.item'))[0];
            const bad: number = Array.from(root.querySelectorAll('.item'))[0];
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 21, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("Element", diagnostic.Message);
        Assert.Contains("number", diagnostic.Message);
    }

    [Fact]
    public void HoistedFunctionKeepsElementDiagnostic()
    {
        const string source = """
            declare const root: Element;
            function outer() {
              const wrong: number = getValidItems()[0];
              function getValidItems() {
                return Array.from(root.querySelectorAll(".item"));
              }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2018", strict: false, sortByFile: false);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 9, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("Element", diagnostic.Message);
        Assert.Contains("number", diagnostic.Message);
    }
}
