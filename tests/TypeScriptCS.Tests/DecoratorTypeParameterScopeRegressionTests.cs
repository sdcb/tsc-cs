namespace TypeScriptCS.Tests;

public sealed class DecoratorTypeParameterScopeRegressionTests
{
    [Fact]
    public void LegacyMethodDecoratorResolvesClassTypeParameterBeforeOuterAlias()
    {
        const string source = """
            declare function y(...args: any[]): any;
            type T = number;
            @y(1 as T, () => C)
            class C<T> {
                @y(null as T)
                method(@y x, y) {}
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: false,
            sortByFile: false,
            experimentalDecorators: true);

        Assert.Empty(diagnostics);
    }
}

