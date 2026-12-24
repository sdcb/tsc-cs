using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FpTsConstructorContextWave8Tests
{
    [Fact]
    public void ContextualizesPromiseConstructorFromExpectedTaskReturn()
    {
        const string source = """
            type Task<A> = () => Promise<A>;
            export function delay(millis: number): <A>(ma: Task<A>) => Task<A> {
              return (ma) => () =>
                new Promise((resolve) => {
                  Promise.resolve().then(ma).then(resolve);
                });
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void PreservesOverloadedMapTupleContextWhenConstructorReturnsContext()
    {
        const string source = """
            export const singleton = <K, A>(k: K, a: A): Map<K, A> => new Map([[k, a]]);
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2015");
}
