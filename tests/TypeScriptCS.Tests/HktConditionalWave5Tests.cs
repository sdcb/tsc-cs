using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HktConditionalWave5Tests
{
    [Fact]
    public void PreservesUriWhenGenericCallReturnsConstrainedHktOverload()
    {
        const string source = """
            interface HKT<URI, A> { readonly _URI: URI; readonly _A: A }
            interface HKT2<URI, E, A> extends HKT<URI, A> { readonly _E: E }
            interface Category<F> { readonly id: <A>() => HKT2<F, A, A> }
            interface Choice<F> {
              readonly left: <A, B, C>(pab: HKT2<F, A, B>) => HKT2<F, A | C, B | C>
            }
            interface Either<E, A> { readonly left: E; readonly right: A }
            declare function split<P>(P: Choice<P>, C: Category<P>):
              <A, B, C, D>(pab: HKT2<P, A, B>, pcd: HKT2<P, C, D>) => HKT2<P, Either<A, C>, Either<B, D>>
            export function splitChoice<F>(F: Category<F> & Choice<F>):
              <A, B, C, D>(pab: HKT2<F, A, B>, pcd: HKT2<F, C, D>) => HKT2<F, Either<A, C>, Either<B, D>> {
              return split(F, F)
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ContextuallyNarrowsEitherCompactableWithoutUnknownRightValue()
    {
        const string source = """
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            interface None { readonly _tag: 'None' }
            interface Some<A> { readonly _tag: 'Some'; readonly value: A }
            type Option<A> = None | Some<A>
            interface Monoid<A> { readonly empty: A; readonly concat: (x: A, y: A) => A }
            interface Compactable2C<F, E> {
              readonly compact: <A>(fa: Either<E, Option<A>>) => Either<E, A>
            }
            declare const URI: 'Either'
            declare function left<E = never, A = never>(e: E): Either<E, A>
            declare function right<E = never, A = never>(a: A): Either<E, A>
            declare function isLeft<E>(ma: Either<E, unknown>): ma is Left<E>
            export const getCompactable = <E>(M: Monoid<E>): Compactable2C<'Either', E> => {
              const empty = left(M.empty)
              return {
                compact: (ma) => (isLeft(ma) ? ma : ma.right._tag === 'None' ? empty : right(ma.right.value))
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void UsesGenericDefaultsForOmittedTypesWithoutConstrainingBodies()
    {
        const string source = """
            declare function make<A = string>(): A
            declare function keep<A = string>(value: A): A
            export const usesDefault: string = make()
            export const preservesExplicitUnknown: unknown = keep(undefined as unknown)
            export function rejectsDefaultAsConstraint<A = never>(value: A): number {
              return value
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void InfersFromUnionShapedConditionalPattern()
    {
        const string source = """
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            type Unwrap<T> = T extends Either<infer E, infer A> ? [E, A] : never
            declare const value: Unwrap<Either<string, number>>
            export const pair: [string, number] = value
            export const wrong: [string, boolean] = value
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void RejectsActualHktArgumentAndUriMismatches()
    {
        const string source = """
            interface HKT<URI, A> { readonly _URI: URI; readonly _A: A }
            declare const numberBox: HKT<'Box', number>
            declare function requiresString<F>(value: HKT<F, string>): void
            requiresString(numberBox)
            const badUri: HKT<'Other', number> = numberBox
            declare function takesConcrete(value: HKT<'Box', number>): void
            takesConcrete({ _URI: 'Box', _A: 'wrong' })
            """;

        var diagnostics = CompileCheck(source);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 2345);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2020",
                "strict": true,
                "noEmit": true,
                "skipDefaultLibCheck": true,
                "types": []
              },
              "files": ["index.ts"]
            }
            """;
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-hkt-wave5", Guid.NewGuid().ToString("N"));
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


