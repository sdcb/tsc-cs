namespace TypeScriptCS.Tests;

public sealed class HeldoutV7ClassHeritageConstructorTests
{
    [Fact]
    public void ReportsNonConstructorValueInExtendsClause()
    {
        const string source = """
            class A {
                a: number;
            }
            namespace A {
                export var v: string;
            }

            namespace Foo {
                var A = 1;
                class B extends A {
                    b: string;
                }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", sortByFile: false);

        Assert.Equal([(2, 5, 2564), (10, 21, 2507), (11, 9, 2564)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal("Type 'number' is not a constructor function type.", diagnostics[1].Message);
    }
}
