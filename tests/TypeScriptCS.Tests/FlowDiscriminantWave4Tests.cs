using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FlowDiscriminantWave4Tests
{
    [Fact]
    public void PreservesFalseNarrowingAfterWhileLoop()
    {
        const string source = """
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            declare function step<A, B>(value: A): Either<A, B>

            function tailRec<A, B>(startWith: A): B {
              let ab: Either<A, B> = step(startWith)
              while (ab._tag === 'Left') {
                ab = step(ab.left)
              }
              return ab.right
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void KeepsBreakAndOrdinaryBranchUnionsUntouchedByWhileExitNarrowing()
    {
        const string source = """
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            declare function step<A, B>(value: A): Either<A, B>
            declare const flag: boolean
            declare const union: Either<string, number>

            function breaksFromLeft(startWith: string): number {
              let ab: Either<string, number> = step(startWith)
              while (ab._tag === 'Left') {
                break
              }
              return ab.right
            }

            function mergesOrdinaryBranches(): number {
              let ab: Either<string, number> = union
              if (flag) {
                ab = step('next')
              } else {
                ab = { _tag: 'Right', right: 1 }
              }
              return ab.right
            }
            """;

        Assert.Equal([2339, 2339], Codes(CompileCheck(source)));
    }

    [Fact]
    public void CapturesOuterPredicateNarrowingInNestedArrowCallbacks()
    {
        const string source = """
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            interface Both<E, A> { readonly _tag: 'Both'; readonly left: E; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            type These<E, A> = Either<E, A> | Both<E, A>

            declare const isLeftEither: <E, A>(value: Either<E, A>) => value is Left<E>
            declare const isLeftThese: <E, A>(value: These<E, A>) => value is Left<E>
            declare const isRightThese: <E, A>(value: These<E, A>) => value is Right<A>
            declare function mapAsync<T, U>(value: T, f: (value: T) => U): Promise<U>
            declare function mapValue<T, U>(value: T, f: (value: T) => U): U

            namespace _ {
              export const isLeft = <E, A>(value: Either<E, A>): value is Left<E> => value._tag === 'Left'
            }

            function appendRight<E>(ebs: Either<E, number[]>): Promise<Either<E, number[]>> {
              if (isLeftEither(ebs)) {
                return Promise.resolve(ebs)
              }
              return mapAsync(1, (value) => {
                ebs.right.push(value)
                return ebs
              })
            }

            function appendRightViaNamespace<E>(ebs: Either<E, number[]>): Promise<Either<E, number[]>> {
              if (_.isLeft(ebs)) {
                return Promise.resolve(ebs)
              }
              return mapAsync(1, (value) => {
                ebs.right.push(value)
                return ebs
              })
            }

            function describeThese<E, A>(ta: These<E, A>): E | A | string {
              return isLeftThese(ta)
                ? 'left'
                : isRightThese(ta)
                ? 'right'
                : mapValue('x', (prefix) => `${prefix}:${ta.left}:${ta.right}`)
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void DoesNotCaptureWrongBranchOrMutableBindingsInNestedArrows()
    {
        const string source = """
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            declare const isLeft: <E, A>(value: Either<E, A>) => value is Left<E>

            function wrongBranch<E, A>(value: Either<E, A>) {
              if (isLeft(value)) {
                return () => value.right
              }
              return () => value.left
            }

            function mutableBinding<E, A>(value: Either<E, A>) {
              let current: Either<E, A> = value
              if (isLeft(current)) {
                const f = () => current.right
                current = value
                return f
              }
              return () => current.left
            }

            function functionDeclaration<E, A>(value: Either<E, A>) {
              if (isLeft(value)) {
                function inner() { return value.right }
                return inner
              }
              return () => value.left
            }
            """;

        Assert.Equal([2339, 2339, 2339, 2339, 2339, 2339], Codes(CompileCheck(source)));
    }

    [Fact]
    public void MarksAssignmentExecutedInShortCircuitWhileConditionAsDefinite()
    {
        const string source = """
            interface Next<T> { readonly done: boolean; readonly value: T }
            declare function next(): Next<number>
            declare function predicate(value: number): boolean

            function some(): boolean {
              let e: Next<number>
              let found = false
              while (!found && !(e = next()).done) {
                found = predicate(e.value)
              }
              return found
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void KeepsPossiblySkippedShortCircuitAssignmentsUnassigned()
    {
        const string source = """
            interface Next<T> { readonly done: boolean; readonly value: T }
            declare function next(): Next<number>
            declare function predicate(value: number): boolean
            declare const flag: boolean
            declare function consume(value: Next<number>): boolean

            function afterLoop(): boolean {
              let e: Next<number>
              let found = false
              while (!found && !(e = next()).done) {
                found = predicate(e.value)
              }
              return consume(e)
            }

            function skippedElse(): boolean {
              let e: Next<number>
              if (flag && !(e = next()).done) {
                return predicate(e.value)
              }
              return consume(e)
            }
            """;

        Assert.Equal([2454, 2454], Codes(CompileCheck(source)));
    }

    [Fact]
    public void CapturesPredicateNarrowingForExplicitGenericCallCallbackParameter()
    {
        const string source = """
            interface Chain<F> {
              readonly chain: <A, B>(ma: F, f: (a: A) => B) => F
            }
            interface MonadThrow<F> extends Chain<F> {
              readonly throwError: <E, A>(e: E) => F
            }
            declare const isMonadThrow: <F>(I: any) => I is MonadThrow<F>

            function pipeable<F, I>(I: { readonly URI: F } & I) {
              if (isMonadThrow<F>(I)) {
                const filterOrElse: (ma: F) => F = <A>(ma: F) =>
                  I.chain(ma, (a) => I.throwError(a))
                return { filterOrElse }
              }
              return {}
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void LeavesUnguardedGenericCallbackParameterWithoutContextualType()
    {
        const string source = """
            interface Chain<F> {
              readonly chain: <A, B>(ma: F, f: (a: A) => B) => F
            }
            interface MonadThrow<F> extends Chain<F> {
              readonly throwError: <E, A>(e: E) => F
            }
            declare const isMonadThrow: <F>(I: any) => I is MonadThrow<F>

            function unguarded<F, I>(I: { readonly URI: F } & I) {
              const filterOrElse = <A>(ma: F) =>
                I.chain(ma, (a) => I.throwError(a))
              return { filterOrElse }
            }
            """;

        Assert.Equal([2339, 7006, 2339], Codes(CompileCheck(source)));
    }

    private static int[] Codes(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Select(static diagnostic => diagnostic.Code).ToArray();

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-flow-discriminant-wave4", Guid.NewGuid().ToString("N"));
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

