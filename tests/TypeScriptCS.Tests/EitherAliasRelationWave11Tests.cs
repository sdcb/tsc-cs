using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class EitherAliasRelationWave11Tests
{
    [Fact]
    public void DoesNotBindNestedCallableParameterToUnresolvedOuterTypeParameter()
    {
        const string source = """
            interface Left<E> { readonly _tag: "Left"; readonly left: E }
            interface Right<A> { readonly _tag: "Right"; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>;
            interface IO<A> { (): A }
            interface IOEither<E, A> extends IO<Either<E, A>> {}
            declare const of: <A>(a: A) => IO<A>;
            declare const ioFlatMap: {
              <A, B>(f: (a: A) => IO<B>): (ma: IO<A>) => IO<B>;
              <A, B>(ma: IO<A>, f: (a: A) => IO<B>): IO<B>;
            };
            declare const ioEitherFlatMap: {
              <A, E2, B>(f: (a: A) => IOEither<E2, B>): <E1>(ma: IOEither<E1, A>) => IOEither<E1 | E2, B>;
              <E1, A, E2, B>(ma: IOEither<E1, A>, f: (a: A) => IOEither<E2, B>): IOEither<E1 | E2, B>;
            };
            export const bracketW: <E1, A, E2, B, E3>(
              acquire: IOEither<E1, A>,
              use: (a: A) => IOEither<E2, B>,
              release: (a: A, e: Either<E2, B>) => IOEither<E3, void>
            ) => IOEither<E1 | E2 | E3, B> = (acquire, use, release) =>
              ioEitherFlatMap(acquire, (a) => ioFlatMap(use(a), (e) => ioEitherFlatMap(release(a, e), () => of(e))));
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "esnext", module: "esnext");
}
