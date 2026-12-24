using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5ContextualCallbackRegressionTests
{
    [Fact]
    public void ElaboratesContextualArrowReturnMismatchAtTheReturnedExpression()
    {
        const string source = """
            function f<T, U>(t1: T, u1: U, pf1: (u2: U) => T, pf2: (t2: T) => U): [T, U] { return [t1, pf2(t1)]; }
            interface A { a: A; }
            interface B extends A { b: B; }

            declare var a: A, b: B;

            var d = f(a, b, u2 => u2.b, t2 => t2);
            """;

        Assert.Equal(
            [
                (7, 35, 2741, "Property 'b' is missing in type 'A' but required in type 'B'."),
            ],
            CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", strict: false, noErrorTruncation: true, sortByFile: false);
}
