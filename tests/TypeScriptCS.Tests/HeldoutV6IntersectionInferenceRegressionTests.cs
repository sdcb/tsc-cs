using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6IntersectionInferenceRegressionTests
{
    [Fact]
    public void ContextualIntersectionReturnInferenceAllowsArgumentInferenceToReplaceProvisionalBinding()
    {
        const string source = """
            interface Foo {
                fooProp: boolean;
            }

            interface Bar {
                barProp: string;
            }

            interface FooBar extends Foo, Bar {
            }

            declare function mixBar<T>(obj: T): T & Bar;

            let fooBar: FooBar = mixBar({
                fooProp: "frizzlebizzle"
            });
            """;

        var diagnostics = CompileCheck(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((14, 5, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type '{ fooProp: string; } & Bar' is not assignable to type 'FooBar'.\n" +
            "  Types of property 'fooProp' are incompatible.\n" +
            "    Type 'string' is not assignable to type 'boolean'.",
            diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", strict: null, noErrorTruncation: true, sortByFile: false);
}

