namespace TypeScriptCS.Tests;

public sealed class ConstructorFlowNarrowingRegressionTests
{
    [Fact]
    public void NestedConstructorComparisonDoesNotNarrowRootToNever()
    {
        const string source = """
            class A { a = 1; }
            class B { b = 2; }
            declare let o: { inner: A | B };
            if (o.inner.constructor === B) {
              const n: number = o;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((5, 9, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type '{ inner: A | B; }' is not assignable to type 'number'.",
            diagnostic.Message);
    }

    [Fact]
    public void NestedConstructorComparisonNarrowsOnlyTheMatchedPropertyPath()
    {
        const string source = """
            class A { a = 1; }
            class B { b = 2; }
            declare let o: { inner: A | B };
            if (o.inner.constructor === B) {
              o.inner.a;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((5, 11, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'a' does not exist on type 'B'.", diagnostic.Message);
    }

    [Fact]
    public void ConstructorComparisonNarrowsElementAndRootPaths()
    {
        const string elementSource = """
            class A { a = 1; }
            class B { b = 2; }
            declare let o: { inner: A | B };
            if (o["inner"].constructor === B) {
              const n: number = o;
            }
            """;

        var elementDiagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(elementSource));
        Assert.Equal((5, 9, 2322), (elementDiagnostic.Line, elementDiagnostic.Column, elementDiagnostic.Code));
        Assert.Equal(
            "Type '{ inner: A | B; }' is not assignable to type 'number'.",
            elementDiagnostic.Message);

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            class A { a = 1; }
            class B { b = 2; }
            declare let x: A | B;
            if (x.constructor === B) {
              const n: number = x.b;
            }
            """));
    }
}
