using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class GenericInferenceWave3Tests
{
    [Fact]
    public void InfersGenericCallFromContextualReturnBeforeTypingCallback()
    {
        const string source = """
            interface HKT<F, A> { readonly _F: F; readonly _A: A }
            interface Applicative<F> {
              of: <A>(a: A) => HKT<F, A>
            }
            interface PipeableTraverseWithIndex1<I> {
              <F extends string>(F: Applicative<F>): <A, B>(f: (i: I, a: A) => HKT<F, B>) => (ta: A[]) => HKT<F, B[]>
              <F>(F: Applicative<F>): <A, B>(f: (i: I, a: A) => HKT<F, B>) => (ta: A[]) => HKT<F, B[]>
            }
            declare const traverseWithIndex: PipeableTraverseWithIndex1<number>
            export function traverse<F>(
              F: Applicative<F>
            ): <A, B>(f: (a: A) => HKT<F, B>) => (ta: A[]) => HKT<F, B[]> {
              const traverseWithIndexF = traverseWithIndex(F)
              return (f) => traverseWithIndexF((_, a) => f(a))
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void PreservesGenericOverloadsInSourceInterfaces()
    {
        const string source = """
            interface Source {
              tagged<T>(x: T): T
              tagged(value: string): number
            }
            declare const source: Source
            const text: string = source.tagged('x')
            const number: number = source.tagged('x')
            """;

        var diagnostics = CompileCheck(source, strict: true);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void KeepsArrayFromOverloadsAndInfersNeverInference()
    {
        const string source = """
            declare function f1<T>(x: T[]): T;
            let neverArray: never[] = [];
            let a1 = f1([]);
            let a2 = f1(neverArray);

            type Comparator<T> = (x: T, y: T) => number;
            interface LinkedList<T> { comparator: Comparator<T>; nodes: Node<T> }
            type Node<T> = { value: T; next: Node<T> } | null
            declare function compareNumbers(x: number, y: number): number;
            declare function mkList<T>(items: T[], comparator: Comparator<T>): LinkedList<T>;
            const list: LinkedList<number> = mkList([], compareNumbers);

            declare function f2<a>(as1: a[], as2: a[], cmp: (a1: a, a2: a) => number): void;
            f2(Array.from([0]), [], (a1, a2) => a1 - a2);
            f2(Array.from([]), [0], (a1, a2) => a1 - a2);
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void ArrayFromSelectsMatchingGenericOverload()
    {
        const string source = """
            const nums = Array.from([0]);
            const num: number = nums[0];
            const mapped = Array.from([0], x => x.toString());
            const text: string = mapped[0];
            const bad: string[] = nums;
            """;

        Assert.Equal([2322], CompileCheck(source, strict: true).Select(static diagnostic => diagnostic.Code));
    }

    [Fact]
    public void ResolvesInheritedPointedMemberOnMonadThrow()
    {
        const string source = """
            interface Pointed<F> { readonly of: <A>(a: A) => F }
            interface Applicative<F> extends Pointed<F> { readonly ap: (f: F, a: F) => F }
            interface Monad<F> extends Applicative<F> { readonly chain: (f: F, g: (x: unknown) => F) => F }
            interface MonadThrow<M> extends Monad<M> { readonly throwError: <E, A>(e: E) => M }
            declare const m: MonadThrow<string>
            const a: string = m.of(1)
            const b: string = m.throwError(new Error())
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void InfersCurriedGenericCallbackFromPipeContext()
    {
        const string source = """
            declare function pipe<A, B>(a: A, ab: (a: A) => B): B
            type NonEmptyArray<A> = readonly A[] & { readonly 0: A }
            type Leaf<A> = { readonly value: A }
            declare const chainWithIndex: <A, B>(f: (i: number, a: A) => Leaf<B>) => (as: NonEmptyArray<A>) => Leaf<B>
            export function flatMap<A, B>(ma: NonEmptyArray<A>, f: (a: A, i: number) => Leaf<B>): Leaf<B> {
              return pipe(ma, chainWithIndex((i, a) => f(a, i)))
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void PreservesOuterTypeParameterThroughConditionalKindMember()
    {
        const string source = """
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            interface URItoKind2<E, A> { Either: Either<E, A> }
            type Kind2<URI extends keyof URItoKind2<any, any>, E, A> =
              URI extends keyof URItoKind2<any, any> ? URItoKind2<E, A>[URI] : any
            interface Apply2C<F extends keyof URItoKind2<any, any>, E> {
              readonly ap: <A, B>(
                fab: Kind2<F, E, (a: A) => B>,
                fa: Kind2<F, E, A>
              ) => Kind2<F, E, B>
            }
            interface Semigroup<E> { readonly concat: (x: E, y: E) => E }
            declare function isLeft<E>(ma: Either<E, unknown>): ma is Left<E>
            declare function left<E, A = never>(e: E): Either<E, A>
            declare function right<E = never, A = never>(a: A): Either<E, A>
            export const validation = <E>(SE: Semigroup<E>): Apply2C<'Either', E> => ({
              ap: (fab, fa) =>
                isLeft(fab)
                  ? isLeft(fa)
                    ? left(SE.concat(fab.left, fa.left))
                    : fab
                  : isLeft(fa)
                  ? fa
                  : right(fab.right(fa.right))
            })
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void InfersFilterMapCallbackElementFromOuterGenericContext()
    {
        const string source = """
            interface HKT<F, A> { readonly _F: F; readonly _A: A }
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            interface Some<B> { readonly _tag: 'Some'; readonly value: B }
            interface None { readonly _tag: 'None' }
            type Option<B> = Some<B> | None
            interface Functor<F> {
              readonly map: <A, B>(fa: HKT<F, A>, f: (a: A) => B) => HKT<F, B>
            }
            interface Filterable<G> {
              readonly filterMap: <A, B>(fa: HKT<G, A>, f: (a: A) => Option<B>) => HKT<G, B>
            }
            interface Separated<A, B> { readonly left: A; readonly right: B }
            declare function pipe<A, B>(a: A, ab: (a: A) => B): B
            declare function separated<A, B>(left: A, right: B): Separated<A, B>
            declare function getLeft<E, A>(fa: Either<E, A>): Option<E>
            declare function getRight<E, A>(fa: Either<E, A>): Option<A>
            declare function filterMap<F, G>(F: Functor<F>, G: Filterable<G>):
              <A, B>(f: (a: A) => Option<B>) => (fga: HKT<F, HKT<G, A>>) => HKT<F, HKT<G, B>>
            export function partitionMap<F, G>(F: Functor<F>, G: Filterable<G>):
              <A, B, C>(f: (a: A) => Either<B, C>) =>
                (fga: HKT<F, HKT<G, A>>) => Separated<HKT<F, HKT<G, B>>, HKT<F, HKT<G, C>>> {
              const _filterMap = filterMap(F, G)
              return (f) => (fga) =>
                separated(
                  pipe(fga, _filterMap((a) => getLeft(f(a)))),
                  pipe(fga, _filterMap((a) => getRight(f(a))))
                )
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void ExcludesLeadingThisParameterFromCallableArity()
    {
        const string source = """
            declare const fn: Function;
            fn.apply(null, []);

            interface CallbackWithThis<T> {
              mapWithThis<U, This = undefined>(
                callback: (this: This, value: T) => U,
                thisArg?: This
              ): U[];
            }
            declare const values: CallbackWithThis<number>;
            const strings: string[] = values.mapWithThis((value) => value.toString());

            interface WithThis {
              method(this: { readonly tag: string }, value: number): void;
            }
            declare const receiver: WithThis;
            receiver.method(1);

            """;

        Assert.Empty(CompileCheck(source, strict: true));

        const string negativeSource = """
            interface WithThis {
              method(this: { readonly tag: string }, value: number): void;
            }
            declare const receiver: WithThis;
            receiver.method(1, 2);
            """;
        Assert.Equal([2554], CompileCheck(negativeSource, strict: true).Select(static diagnostic => diagnostic.Code));
    }

    [Fact]
    public void NarrowsIntersectionThroughGenericArrowPredicate()
    {
        const string source = """
            interface Pointed<F> { readonly URI: F; readonly of: <A>(a: A) => A }
            interface Monad<F> extends Pointed<F> { readonly chain: () => F }
            interface MonadThrow<M> extends Monad<M> { readonly throwError: <E>(e: E) => M }
            const isMonadThrow = <F>(I: any): I is MonadThrow<F> => typeof I.throwError === 'function'
            export function pipeable<F, I>(I: { readonly URI: F } & I): void {
              if (isMonadThrow<F>(I)) {
                const value: number = I.of(1)
                I.throwError('x')
                I.chain()
              }
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(
        string source,
        bool strict)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (strict)
        {
            compilerOptions["strict"] = true;
        }

        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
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


