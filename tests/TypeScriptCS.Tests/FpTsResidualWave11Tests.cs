using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FpTsResidualWave11Tests
{
    [Fact]
    public void UnionSourceInferenceCombinesFunctionReturnCandidates()
    {
        const string source = """
            interface HKT<F, A> { readonly _URI: F; readonly _A: A }
            interface Functor<F> {
              readonly map: <A, B>(fa: HKT<F, A>, f: (a: A) => B) => HKT<F, B>
            }
            interface Apply<F> extends Functor<F> {
              readonly ap: <A, B>(fab: HKT<F, (a: A) => B>, fa: HKT<F, A>) => HKT<F, B>
            }
            function curried(f: Function, n: number, acc: ReadonlyArray<unknown>) {
              return function (x: unknown) {
                return n === 0 ? (f as any).apply(null, acc) : curried(f, n - 1, acc)
              }
            }
            function getRecordConstructor(keys: ReadonlyArray<string>) {
              const len = keys.length
              switch (len) {
                case 1:
                  return (a: any) => ({ [keys[0]]: a })
                case 2:
                  return (a: any) => (b: any) => ({ [keys[0]]: a, [keys[1]]: b })
                default:
                  return curried((...args: ReadonlyArray<unknown>) => args, len - 1, [])
              }
            }
            export function sequenceS<F>(F: Apply<F>): (r: Record<string, HKT<F, any>>) => HKT<F, Record<string, any>> {
              return (r) => {
                const keys = Object.keys(r)
                const len = keys.length
                const f = getRecordConstructor(keys)
                let fr = F.map(r[keys[0]], f)
                for (let i = 1; i < len; i++) {
                  fr = F.ap(fr, r[keys[i]])
                }
                return fr
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void UnionSourceInferenceUsesCommonSupertypeAndLiteralUnionRules()
    {
        const string source = """
            interface Box<A> { readonly a: A }
            declare function map<A, B>(fa: Box<A>, f: (a: A) => B): Box<B>
            declare const fa: Box<any>
            declare const anyLast: ((a: any) => { x: any }) | ((a: any) => (b: any) => { x: any; y: any }) | ((x: unknown) => any)
            declare const objectSuper: (() => { a: number }) | (() => { a: number; b: string })
            declare const unionSuper: (() => string) | (() => string | number)
            declare const literals: (() => "a") | (() => "b")
            const p1: number = map(fa, anyLast).a
            const p2: { a: number } = map(fa, objectSuper).a
            const p3: string | number = map(fa, unionSuper).a
            const p4: "a" | "b" = map(fa, literals).a
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void UnionSourceInferenceStillRejectsIncompatibleCommonSupertype()
    {
        const string source = """
            interface Box<A> { readonly a: A }
            declare function map<A, B>(fa: Box<A>, f: (a: A) => B): Box<B>
            declare const fa: Box<any>
            declare const f: ((a: any) => { x: any }) | ((a: any) => (b: any) => { x: any; y: any })
            map(fa, f)
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2345, diagnostic.Code);
    }

    [Fact]
    public void OverloadConstraintFallbackSelectsHktOrElseOverload()
    {
        const string source = """
            interface HKT<F, A> { readonly _URI: F; readonly _A: A }
            interface Functor<F> {
              readonly URI: F
              readonly map: <A, B>(fa: HKT<F, A>, f: (a: A) => B) => HKT<F, B>
            }
            interface Applicative<F> extends Functor<F> {
              readonly of: <A>(a: A) => HKT<F, A>
            }
            interface Chain<F> extends Functor<F> {
              readonly chain: <A, B>(ma: HKT<F, A>, f: (a: A) => HKT<F, B>) => HKT<F, B>
            }
            interface Monad<F> extends Applicative<F>, Chain<F> {}
            interface URItoKind<A> { readonly Array: Array<A> }
            type URIS = keyof URItoKind<any>
            type Kind<URI extends URIS, A> = URI extends URIS ? URItoKind<A>[URI] : any
            interface Functor1<F extends URIS> {
              readonly URI: F
              readonly map: <A, B>(fa: Kind<F, A>, f: (a: A) => B) => Kind<F, B>
            }
            interface Applicative1<F extends URIS> extends Functor1<F> {
              readonly of: <A>(a: A) => Kind<F, A>
            }
            interface Chain1<F extends URIS> extends Functor1<F> {
              readonly chain: <A, B>(ma: Kind<F, A>, f: (a: A) => Kind<F, B>) => Kind<F, B>
            }
            interface Monad1<F extends URIS> extends Applicative1<F>, Chain1<F> {}
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            declare namespace E {
              function isLeft<E>(ma: Either<E, unknown>): ma is Left<E>
              function left<E, A = never>(e: E): Either<E, A>
            }
            declare function pipe<A>(a: A): A
            declare function pipe<A, B>(a: A, ab: (a: A) => B): B
            declare function orElse<M extends URIS>(M: Monad1<M>): <E1, E2, A>(onLeft: (e: E1) => Kind<M, Either<E2, A>>) => (ma: Kind<M, Either<E1, A>>) => Kind<M, Either<E2, A>>
            declare function orElse<M>(M: Monad<M>): <E1, E2, A>(onLeft: (e: E1) => HKT<M, Either<E2, A>>) => (ma: HKT<M, Either<E1, A>>) => HKT<M, Either<E2, A>>
            export function tapError<M>(M: Monad<M>): <E, A, B>(ma: HKT<M, Either<E, A>>, onLeft: (e: E) => HKT<M, Either<E, B>>) => HKT<M, Either<E, A>> {
              const orElseM = orElse(M)
              return (ma, onLeft) =>
                pipe(
                  ma,
                  orElseM((e) => M.map(onLeft(e), (eb) => (E.isLeft(eb) ? eb : E.left(e))))
                )
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void OverloadConstraintFallbackSelectsHktUnfoldForestOverload()
    {
        const string source = """
            export type Forest<A> = Array<Tree<A>>
            export interface Tree<A> {
              readonly value: A
              readonly forest: Forest<A>
            }
            interface HKT<F, A> { readonly _URI: F; readonly _A: A }
            interface Functor<F> {
              readonly URI: F
              readonly map: <A, B>(fa: HKT<F, A>, f: (a: A) => B) => HKT<F, B>
            }
            interface Monad<M> extends Functor<M> {
              readonly of: <A>(a: A) => HKT<M, A>
              readonly chain: <A, B>(ma: HKT<M, A>, f: (a: A) => HKT<M, B>) => HKT<M, B>
            }
            interface URItoKind<A> { readonly Array: Array<A> }
            type URIS = keyof URItoKind<any>
            type Kind<URI extends URIS, A> = URI extends URIS ? URItoKind<A>[URI] : any
            interface Functor1<F extends URIS> {
              readonly URI: F
              readonly map: <A, B>(fa: Kind<F, A>, f: (a: A) => B) => Kind<F, B>
            }
            interface Applicative1<F extends URIS> extends Functor1<F> {
              readonly of: <A>(a: A) => Kind<F, A>
            }
            interface Chain1<F extends URIS> extends Functor1<F> {
              readonly chain: <A, B>(ma: Kind<F, A>, f: (a: A) => Kind<F, B>) => Kind<F, B>
            }
            interface Monad1<F extends URIS> extends Applicative1<F>, Chain1<F> {}
            export function unfoldTreeM<M>(M: Monad<M>): <A, B>(b: B, f: (b: B) => HKT<M, [A, Array<B>]>) => HKT<M, Tree<A>>
            export function unfoldTreeM<M>(M: Monad<M>): <A, B>(b: B, f: (b: B) => HKT<M, [A, Array<B>]>) => HKT<M, Tree<A>> {
              const unfoldForestMM = unfoldForestM(M)
              return (b, f) => M.chain(f(b), ([a, bs]) => M.map(unfoldForestMM(bs, f), (ts) => ({ value: a, forest: ts })))
            }
            export function unfoldForestM<M extends URIS>(M: Monad1<M>): <A, B>(bs: Array<B>, f: (b: B) => Kind<M, [A, Array<B>]>) => Kind<M, Forest<A>>
            export function unfoldForestM<M>(M: Monad<M>): <A, B>(bs: Array<B>, f: (b: B) => HKT<M, [A, Array<B>]>) => HKT<M, Forest<A>>
            export function unfoldForestM<M>(M: Monad<M>): <A, B>(bs: Array<B>, f: (b: B) => HKT<M, [A, Array<B>]>) => HKT<M, Forest<A>> {
              return (bs, f) => M.of(bs.map((b) => unfoldTreeM(M)(b, f)) as any)
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void SupertypeContainingDeferredMembersKeepsContextualTypeForCallArgument()
    {
        const string source = """
            interface NonEmptyArray<A> extends Array<A> { 0: A }
            declare function pipe<A>(a: A): A
            declare function pipe<A, B>(a: A, ab: (a: A) => B): B
            declare function pipe<A, B, C>(a: A, ab: (a: A) => B, bc: (b: B) => C): C
            declare const dual: {
              <DataLast extends (...args: Array<any>) => any, DataFirst extends (...args: Array<any>) => any>(
                arity: Parameters<DataFirst>['length'],
                body: DataFirst
              ): DataLast & DataFirst
              <DataLast extends (...args: Array<any>) => any, DataFirst extends (...args: Array<any>) => any>(
                isDataFirst: (args: IArguments) => boolean,
                body: DataFirst
              ): DataLast & DataFirst
            }
            export const chainWithIndex =
              <A, B>(f: (i: number, a: A) => NonEmptyArray<B>) =>
              (as: NonEmptyArray<A>): NonEmptyArray<B> => {
                const out = [f(0, as[0])] as any
                return out
              }
            export const flatMap: {
              <A, B>(f: (a: A, i: number) => NonEmptyArray<B>): (ma: NonEmptyArray<A>) => NonEmptyArray<B>
              <A, B>(ma: NonEmptyArray<A>, f: (a: A, i: number) => NonEmptyArray<B>): NonEmptyArray<B>
            } = dual(
              2,
              <A, B>(ma: NonEmptyArray<A>, f: (a: A, i: number) => NonEmptyArray<B>): NonEmptyArray<B> =>
                pipe(
                  ma,
                  chainWithIndex((i, a) => f(a, i))
                )
            )
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NestedNonNullableReturnMetadataPropagatesThroughGenericFunctionReturns()
    {
        const string source = """
            interface HKT<F, A> { readonly _URI: F; readonly _A: A }
            interface Pointed<F> {
              readonly URI: F
              readonly of: <A>(a: A) => HKT<F, A>
            }
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            declare namespace E {
              function fromNullable<E>(e: E): <A>(a: A | null | undefined) => Either<E, NonNullable<A>>
            }
            declare function flow<A extends ReadonlyArray<unknown>, B>(ab: (...a: A) => B): (...a: A) => B
            declare function flow<A extends ReadonlyArray<unknown>, B, C>(ab: (...a: A) => B, bc: (b: B) => C): (...a: A) => C
            declare function flow<A extends ReadonlyArray<unknown>, B, C, D, E1, F1, G, H, I, J>(
              ab: (...a: A) => B, bc: (b: B) => C, cd: (c: C) => D, de: (d: D) => E1,
              ef: (e: E1) => F1, fg: (f: F1) => G, gh: (g: G) => H, hi: (h: H) => I, ij: (i: I) => J
            ): (...a: A) => J
            export function fromNullable<F>(F: Pointed<F>): <E>(e: E) => <A>(a: A) => HKT<F, Either<E, NonNullable<A>>> {
              return (e) => flow(E.fromNullable(e), F.of)
            }
            export function fromNullableK<F>(
              F: Pointed<F>
            ): <E>(e: E) => <A extends ReadonlyArray<unknown>, B>(f: (...a: A) => B | null | undefined) => (...a: A) => HKT<F, Either<E, NonNullable<B>>> {
              const fromNullableF = fromNullable(F)
              return (e) => {
                const fromNullableFE = fromNullableF(e)
                return (f) => flow(f, fromNullableFE)
              }
            }
            export function probeK2<F, E, A extends ReadonlyArray<unknown>, B>(F: Pointed<F>, e: E, f: (...a: A) => B | null | undefined) {
              const fromNullableF = fromNullable(F)
              const fromNullableFE = fromNullableF(e)
              const flowTest = flow(f, fromNullableFE)
              const r: (...a: A) => HKT<F, Either<E, NonNullable<B>>> = flowTest
              return r
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
    {
        const string config = """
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
        using var project = TemporaryProject.Create(config, ("index.ts", source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        return result.Diagnostics
            .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-fpts-residual-wave11", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
