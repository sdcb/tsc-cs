using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class GenericInferenceWave11Tests
{
    [Fact]
    public void PromiseThenInfersCallbackResultAndAppliesDeclaredDefaults()
    {
        const string source = """
            type Task<A> = () => Promise<A>;
            function bind<A>(ma: Task<A>): Task<A> {
              return () => new Promise((resolve) => {
                Promise.resolve().then(ma).then(resolve);
              });
            }
            declare const p: Promise<number>;
            const r1 = p.then();
            const r2 = p.then(x => x.toString());
            const r3 = p.catch(() => "fallback");
            const ok1: Promise<number> = r1;
            const ok2: Promise<string> = r2;
            const ok3: Promise<number | string> = r3;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PromiseThenInfersGenericCallbackReturnWithDeclaredDefaults()
    {
        const string source = """
            interface Left<E> { readonly _tag: "Left"; readonly left: E }
            interface Right<A> { readonly _tag: "Right"; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>;
            declare function right<E = never, A = never>(a: A): Either<E, A>;
            declare function get(): Promise<number>;
            const r = get().then(right);
            const ok: Promise<Either<never, number>> = r;
            const bad: string = r;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void ContextualReturnTypesNestedGenericCalls()
    {
        const string source = """
            type Mapper<T, U> = (x: T) => U;
            declare function wrap<T, U>(cb: Mapper<T, U>): Mapper<T, U>;
            declare function arrayize<T, U>(cb: Mapper<T, U>): Mapper<T, U[]>;
            declare function combine<A, B, C>(f: (x: A) => B, g: (x: B) => C): (x: A) => C;
            const f2: Mapper<string, number> = wrap(s => s.length);
            const f3: Mapper<string, number[]> = arrayize(wrap(s => s.length));
            const f4: Mapper<string, boolean> = combine(wrap(s => s.length), wrap(n => n >= 10));
            const a2 = ["a", "b"].map(wrap(s => s.length));
            const ok: number[] = a2;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ContextualReturnFlowsIntoFunctionExpressionBodies()
    {
        const string source = """
            interface Left<E> { readonly _tag: "Left"; readonly left: E }
            interface Right<A> { readonly _tag: "Right"; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>;
            declare function left<E = never, A = never>(e: E): Either<E, A>;
            declare function right<E = never, A = never>(a: A): Either<E, A>;
            type TaskEither<E, A> = () => Promise<Either<E, A>>;
            function taskify<L, R>(): () => TaskEither<L, R> {
              return function () {
                return () => new Promise((resolve) => {
                  const callback = (e: L, r: R) => (e != null ? resolve(left(e)) : resolve(right(r)));
                  void callback;
                });
              };
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ContextualReturnReachesRecursiveGenericClassMethodCallbacks()
    {
        const string source = """
            class SetOf<A> {
              _store: A[] = [];
              add(a: A) { this._store.push(a); }
              transform<B>(transformer: (a: SetOf<A>) => SetOf<B>): SetOf<B> { return transformer(this); }
            }
            declare function compose<A, B, C, D, E>(
              fnA: (a: SetOf<A>) => SetOf<B>,
              fnB: (b: SetOf<B>) => SetOf<C>,
              fnC: (c: SetOf<C>) => SetOf<D>,
              fnD: (c: SetOf<D>) => SetOf<E>
            ): (x: SetOf<A>) => SetOf<E>;
            declare function map<A, B>(fn: (a: A) => B): (s: SetOf<A>) => SetOf<B>;
            declare function filter<A>(predicate: (a: A) => boolean): (s: SetOf<A>) => SetOf<A>;
            const testSet = new SetOf<number>();
            const result = testSet.transform(
              compose(
                filter(x => x % 1 === 0),
                map(x => x + x),
                map(x => x + "!!!"),
                map(x => x.toUpperCase())
              )
            );
            const ok: SetOf<string> = result;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NestedPromiseThenUnionContextDoesNotBindInnerMethodParameters()
    {
        const string source = """
            function collect(as: number[], f: (i: number) => Promise<number>): Promise<number[]> {
              return as.reduce<Promise<number[]>>(
                (acc, a, i) =>
                  acc.then((bs) =>
                    Promise.resolve()
                      .then(() => f(i))
                      .then((b) => {
                        bs.push(b);
                        return bs;
                      })
                  ),
                Promise.resolve([])
              );
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void OverloadCandidateRespectsLiteralConstraint()
    {
        const string source = """
            interface URItoKind2<E, A> { readonly Either: [E, A] }
            type URIS2 = keyof URItoKind2<any, any>;
            type Kind2<URI extends URIS2, E, A> = URI extends URIS2 ? URItoKind2<E, A>[URI] : any;
            type Kind<URI, A> = URI extends "IO" ? () => A : never;
            interface Functor1<F extends string> {
              URI: F;
              map: <A, B>(fa: Kind<F, A>, f: (a: A) => B) => Kind<F, B>;
            }
            interface Functor2<F extends URIS2> {
              URI: F;
              map: <E, A, B>(fa: Kind2<F, E, A>, f: (a: A) => B) => Kind2<F, E, B>;
            }
            declare function pick<F extends URIS2>(x: Functor2<F>): F;
            declare const io: Functor1<"IO">;
            const r = pick(io);
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2345, diagnostic.Code);
    }

    [Fact]
    public void ContextualReturnRefinesFunctionTypedProvisionalMapping()
    {
        const string source = """
            interface Ord<A> { compare(x: A, y: A): number }
            interface Monoid<A> { readonly empty: A; concat(x: A, y: A): A }
            declare const S: { readonly Ord: Ord<string> };
            declare function foldMapWithIndex(O: Ord<string>): <M>(M: Monoid<M>) => <K extends string, A>(f: (k: K, a: A) => M) => (fa: { [P in K]: A }) => M;
            declare function foldMapWithIndex<M>(M: Monoid<M>): <K extends string, A>(f: (k: K, a: A) => M) => (fa: { [P in K]: A }) => M;
            function impl<M>(O: Ord<string> | Monoid<M>):
              | ((M: Monoid<M>) => <A>(f: (k: string, a: A) => M) => (fa: { [P: string]: A }) => M)
              | (<A>(f: (k: string, a: A) => M) => (fa: { [P: string]: A }) => M) {
              if ("compare" in O) {
                return (M: Monoid<M>) => (f: (k: string, a: any) => M) => (fa: { [P: string]: any }) => M.empty;
              }
              return foldMapWithIndex(S.Ord)(O);
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ContextualReturnInfersAcrossIntersectionOfOpenTypeParameters()
    {
        const string source = """
            type IOEither<E, A> = () => E | A;
            type Either<E, A> = { readonly e: E } | { readonly a: A };
            declare function dual<DataLast extends (...args: any[]) => any, DataFirst extends (...args: any[]) => any>(
              arity: Parameters<DataFirst>["length"],
              body: DataFirst
            ): DataLast & DataFirst;
            declare const body: <A, E, B>(self: IOEither<E, A>, f: (a: A) => Either<E, B>) => IOEither<E, A>;
            const as: {
              <A, E2, _>(f: (a: A) => Either<E2, _>): <E1>(self: IOEither<E1, A>) => IOEither<E2 | E1, A>;
              <E1, A, E2, _>(self: IOEither<E1, A>, f: (a: A) => Either<E2, _>): IOEither<E1 | E2, A>;
            } = dual(2, body);
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = """
            {
              "compilerOptions": {
                "target": "es2015",
                "strict": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """;
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-generic-inference-wave11", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

