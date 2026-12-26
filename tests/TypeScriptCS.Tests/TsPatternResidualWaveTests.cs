using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TsPatternResidualWaveTests
{
    [Fact]
    public void BundledNamespaceFunctionsKeepResolvedSignatures()
    {
        Assert.Empty(CompileCheck("""
            const keys: (string | symbol)[] = Reflect.ownKeys({});
            const allMatch: boolean = keys.every((key) => {
              const typed: string | symbol = key;
              return typed !== null;
            });
            const extensible: boolean = Reflect.isExtensible({});
            """));

        Assert.Equal([2322, 2339], Codes(CompileCheck("""
            Reflect.ownKeys({}).every((key) => {
              const wrong: string = key;
              return wrong.length > 0;
            });
            Reflect.missing();
            """)));
    }

    [Fact]
    public void ReadonlyArraysRelateToConcatArray()
    {
        Assert.Empty(CompileCheck("""
            declare const readonlyStrings: readonly string[];
            declare const mutableStrings: string[];
            const viaConcatArray: ConcatArray<string> = readonlyStrings;
            const concatenated: string[] = mutableStrings.concat(readonlyStrings);
            """));

        // Preserving both Array.concat overloads matches tsgo's generic overload-set failure
        // (TS2769) instead of the former single-signature TS2345 diagnostic.
        Assert.Equal([2769, 2322], Codes(CompileCheck("""
            declare const readonlyNumbers: readonly number[];
            declare const mutableStrings: string[];
            mutableStrings.concat(readonlyNumbers);
            const wrong: ConcatArray<string> = readonlyNumbers;
            """)));
    }

    [Fact]
    public void NestedThisDiscriminantsNarrowPropertyUnions()
    {
        Assert.Empty(CompileCheck("""
            type State<output> =
              | { matched: true; value: output }
              | { matched: false; value: undefined };

            class MatchExpression<input, output> {
              constructor(private input: input, private state: State<output>) {}

              otherwise(handler: () => output): output {
                if (this.state.matched) return this.state.value;
                return handler();
              }
            }
            """));

        Assert.Equal([2322], Codes(CompileCheck("""
            type State<output> =
              | { matched: true; value: output }
              | { matched: false; value: undefined };

            class MatchExpression<output> {
              constructor(private state: State<output>) {}
              read(): output {
                return this.state.value;
              }
            }
            """)));
    }

    [Fact]
    public void TerminatingBodiesDoNotRequireReturnStatements()
    {
        Assert.Empty(CompileCheck("""
            function fail(): never {
              throw new Error('failed');
            }

            function stringOrThrow(ok: boolean): string {
              if (ok) return 'ok';
              throw new Error('failed');
            }
            """));

        Assert.Equal([2355, 2366], Codes(CompileCheck("""
            function missing(): number {}
            function partial(ok: boolean): number {
              if (ok) return 1;
            }
            """)));
    }

    [Fact]
    public void TupleLengthAndUnknownTypeofNarrowElementAccess()
    {
        Assert.Empty(CompileCheck("""
            type Pattern<input> = { readonly raw: input } | string | number;

            function inspect<input, const pkey extends Pattern<input>>(
              ...args: [patternKey?: pkey, patternValue?: unknown]
            ) {
              if (args.length === 1) {
                args[0]?.toString();
              }
              if (args.length === 0) {
                const absent: undefined = args[0];
              }
              const maybeString: string | undefined =
                typeof args[0] === 'string' ? args[0] : undefined;
            }

            declare const input: unknown;
            const narrowed: string = typeof input === 'string' ? input : '';
            """));

        Assert.Equal([2322, 2322], Codes(CompileCheck("""
            function optional(...args: [value?: string]) {
              if (args.length === 0) {
                const impossible: string = args[0];
              }
            }

            declare const input: unknown;
            const wrongKind: string = typeof input === 'number' ? input : '';
            """)));
    }

    [Fact]
    public void ObjectLiteralMethodsUseContextAndObjectsInheritObjectMembers()
    {
        Assert.Empty(CompileCheck("""
            declare const marker: unique symbol;
            interface PatternMatcher {
              [marker](): { match: <I>(value: I | unknown) => { matched: boolean } };
            }
            declare function contextual<T>(value: T): T;
            function selectImpl(): PatternMatcher {
              return contextual({
                [marker]() {
                  return { match: (value) => ({ matched: value !== null }) };
                },
              });
            }
            interface Plain { readonly value: unknown }
            declare const plain: Plain;
            plain.toString();
            plain.valueOf();
            """));

        Assert.Equal([2322, 2339], Codes(CompileCheck("""
            declare const marker: unique symbol;
            interface PatternMatcher {
              [marker](): { match: <I>(value: I | unknown) => { matched: boolean } };
            }
            declare function contextual<T>(value: T): T;
            function selectBad(): PatternMatcher {
              return contextual({
                [marker]() {
                  return {
                    match: (value) => {
                      const text: string = value;
                      return { matched: text === '' };
                    },
                  };
                },
              });
            }
            interface Plain { readonly value: unknown }
            declare const plain: Plain;
            plain.missing;
            """)));
    }

    [Fact]
    public void StringMatchRetainsBothLibraryOverloadsWithoutBreakingReduce()
    {
        Assert.Empty(CompileCheck("""
            const symbolTag = Symbol.iterator;
            function matchUnion(expr: string | RegExp) {
              return 'abc'.match(expr);
            }
            function matchGeneric<input, const expr extends string | RegExp>(expr: expr) {
              return 'abc'.match(expr);
            }
            const replaced: string = 'a_b'.replace(/[_-]/g, (character) =>
              character === '_' ? '-' : '+'
            );
            const pieces: string[] = 'a_b'.split('_');
            declare const values: readonly string[];
            const joined: string[] = values.reduce<string[]>(
              (accumulator, value) => accumulator.concat(value),
              []
            );
            """));

        Assert.Equal([2769], Codes(CompileCheck("""
            const symbolTag = Symbol.iterator;
            function matchBad<expr extends number>(expr: expr) {
              return 'abc'.match(expr);
            }
            """)));
    }

    [Fact]
    public void UnannotatedImplementationsDoNotLeakCalleeTypeParameters()
    {
        Assert.Empty(CompileCheck("""
            declare const marker: unique symbol;
            interface AnyMatcher {
              [marker](): { match: <I>(value: I | unknown) => { matched: boolean } };
            }
            interface GuardMatcher extends AnyMatcher { readonly guard: true }
            type Chainable<p, omitted extends string = never> = p & { readonly omitted?: omitted };
            declare function chainable<p extends AnyMatcher>(pattern: p): Chainable<p>;
            declare function whenPredicate<p extends AnyMatcher>(pattern: p): p;
            function shape(pattern: unknown) {
              return chainable(whenPredicate(pattern as GuardMatcher));
            }
            """));

        Assert.Equal([2322], Codes(CompileCheck("""
            function explicitBad(): number {
              return 'wrong';
            }
            """)));
    }

    [Fact]
    public void DeferredAliasArgumentsDeferUnreachableRecursiveBranches()
    {
        const string helpers = """
            type UnionToIntersection<u> =
              (u extends any ? (k: u) => void : never) extends (k: infer intersection) => void
                ? intersection
                : never;
            type IsUnion<a> = [a] extends [UnionToIntersection<a>] ? false : true;
            type IsMatching<a, b> = true extends IsUnion<a> | IsUnion<b>
              ? true extends (
                  b extends any ? (a extends any ? IsMatching<a, b> : never) : never
                )
                ? true
                : false
              : unknown extends b
              ? true
              : false;
            """;

        Assert.Empty(CompileCheck(helpers + """
            type Deferred<p> = p extends any ? IsMatching<unknown, Deferred<never>> : never;
            type Result = Deferred<string>;
            """));

        Assert.Equal([2322], Codes(CompileCheck(helpers + """
            type NumberIsUnion = IsUnion<number>;
            const result: NumberIsUnion = true;
            """)));
    }

    [Fact]
    public void LogicalOperatorsTreatUnreachableRightOperandsAsUnreachable()
    {
        Assert.Empty(CompileCheck("""
            interface Effect<T> { run(): T }
            declare const effect: Effect<string>;
            declare const nullish: null;
            const keptEffect: Effect<string> = effect || null;
            const keptNull: null = nullish && effect;
            const onlyRight: number = effect && 1;
            const fallback: number = nullish || 1;
            """));

        Assert.Equal([2322, 2322], Codes(CompileCheck("""
            interface Effect<T> { run(): T }
            declare const effect: Effect<string>;
            declare const maybe: Effect<string> | null;
            const badOr: Effect<string> = maybe || null;
            const badAnd: Effect<string> = maybe && effect;
            """)));
    }

    [Fact]
    public void AnyAssignmentsAndConstructsRemainAny()
    {
        Assert.Empty(CompileCheck("""
            class Base {
              create() {
                const Constructor: any = this.constructor;
                return new Constructor({ value: 1 });
              }
            }
            """));

        Assert.Equal([2345], Codes(CompileCheck("""
            declare const ctor: new (value: number) => { value: string };
            const result: { value: string } = new ctor('wrong');
            """)));
    }

    private static int[] Codes(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Select(static diagnostic => diagnostic.Code).ToArray();

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["skipLibCheck"] = true,
                ["noEmit"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-ts-pattern-residual-wave",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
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
