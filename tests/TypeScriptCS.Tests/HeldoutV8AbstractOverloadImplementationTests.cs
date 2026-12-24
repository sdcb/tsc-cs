namespace TypeScriptCS.Tests;

public sealed class HeldoutV8AbstractOverloadImplementationTests
{
    [Fact]
    public void ReportsAbstractOverloadAgreementAndConsecutiveness()
    {
        const string source = """
            abstract class A {
                abstract foo();
                abstract foo() : number;
                abstract foo();

                abstract bar();
                bar();
                abstract bar();

                abstract baz();
                baz();
                abstract baz();
                baz() {}

                qux();
            }

            abstract class B {
                abstract foo() : number;
                abstract foo();
                x : number;
                abstract foo();
                abstract foo();
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: false,
            sortByFile: false);

        Assert.Equal(
            [(7, 5, 2512), (10, 14, 2512), (12, 14, 2512), (15, 5, 2391), (20, 14, 2516)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(diagnostics.Take(3), static diagnostic => Assert.Equal(
            "Overload signatures must all be abstract or non-abstract.",
            diagnostic.Message));
        Assert.Equal("Function implementation is missing or not immediately following the declaration.", diagnostics[3].Message);
        Assert.Equal("All declarations of an abstract method must be consecutive.", diagnostics[4].Message);
    }
}
