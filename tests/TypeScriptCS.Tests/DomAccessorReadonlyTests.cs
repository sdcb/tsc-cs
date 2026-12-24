namespace TypeScriptCS.Tests;

public sealed class DomAccessorReadonlyTests
{
    [Fact]
    public void InterfaceSetterClearsInheritedGetterReadonlyState()
    {
        const string source = """
            declare const element: Element;
            element.textContent = "x";
            declare const documentNode: Document;
            documentNode.textContent = null;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false));
        Assert.Equal((4, 14, 2540), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }
}
