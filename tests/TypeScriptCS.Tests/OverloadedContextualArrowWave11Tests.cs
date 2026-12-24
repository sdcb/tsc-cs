using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class OverloadedContextualArrowWave11Tests
{
    [Fact]
    public void UsesMatchingGenericOverloadForContextuallyTypedArrowInitializer()
    {
        const string source = """
            interface HKT<F, A> { readonly _A: A }
            interface MonadThrow<F> {
              readonly of: <A>(a: A) => HKT<F, A>;
              readonly throwError: <E, A>(e: E) => HKT<F, A>;
            }
            interface Holder<F> {
              readonly fromPredicate: {
                <E, A, B extends A>(refinement: (a: A) => a is B, onFalse: (a: A) => E): (a: A) => HKT<F, B>;
                <E, A>(predicate: (a: A) => boolean, onFalse: (a: A) => E): (a: A) => HKT<F, A>;
              }
            }
            declare function build<F>(I: MonadThrow<F>): Holder<F> {
              const fromPredicate: Holder<F>["fromPredicate"] =
                <E, A>(predicate: (a: A) => boolean, onFalse: (a: A) => E) =>
                (a: A) => predicate(a) ? I.of(a) : I.throwError(onFalse(a));
              return { fromPredicate };
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "esnext", module: "esnext");
}
