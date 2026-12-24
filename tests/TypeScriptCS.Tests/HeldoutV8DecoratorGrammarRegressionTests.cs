namespace TypeScriptCS.Tests;

public sealed class HeldoutV8DecoratorGrammarRegressionTests
{
    [Fact]
    public void ReportsDecoratorOnImportEqualsInsideNamespace()
    {
        const string source = """
            declare function dec<T>(target: T): T;

            namespace M1 {
                export var X: number;
            }

            namespace M2 {
                @dec
                import X = M1.X;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: false,
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((8, 5, 1206), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Decorators are not valid here.", diagnostic.Message);
    }
}
