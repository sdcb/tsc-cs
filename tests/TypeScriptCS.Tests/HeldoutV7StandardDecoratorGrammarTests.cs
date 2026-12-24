namespace TypeScriptCS.Tests;

public sealed class HeldoutV7StandardDecoratorGrammarTests
{
    [Fact]
    public void ReportsStandardDecoratorsOnAbstractMethodsAsOverloadDecorators()
    {
        const string source = """
            declare let dec: any;

            const method3 = "method3";

            abstract class C {
                @dec(1) abstract method1(): void;
                @dec(2) abstract ["method2"](): void;
                @dec(3) abstract [method3](): void;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", sortByFile: false);

        Assert.Equal([(6, 5, 1249), (7, 5, 1249), (8, 5, 1249)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(diagnostics, static diagnostic =>
            Assert.Equal("A decorator can only decorate a method implementation, not an overload.", diagnostic.Message));
    }
}
