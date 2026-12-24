using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DeclaredAndArrayMemberRegressionTests
{
    [Fact]
    public void ArrayTypesExposeObjectPrototypeMembers()
    {
        var diagnostics = CompileCheck("""
            declare const values: Array<string>;
            const constructor = values.constructor;
            const text = values.toString();
            const missing = values.notAnArrayMember;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 24, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    [Fact]
    public void AmbientNamespaceVariablesAreConsideredAssigned()
    {
        var diagnostics = CompileCheck("""
            namespace Outer {
                export interface A { foo: string; }
                namespace Inner {
                    declare var value: A;
                    var result = value.foo;
                }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ConstructorEqualityNarrowsPrimitiveAndArrayUnion()
    {
        var diagnostics = CompileCheck("""
            let value: string | number | boolean | any[] | symbol | bigint;
            if (value.constructor === String) {
                const text: string = value;
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 5, 2454), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2020", noErrorTruncation: true, sortByFile: false);
}
