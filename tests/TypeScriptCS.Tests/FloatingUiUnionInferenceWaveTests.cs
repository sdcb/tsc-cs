using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FloatingUiUnionInferenceWaveTests
{
    [Fact]
    public void ArrayFromUnionIterableAndArrayLikeKeepsWiderElementCandidate()
    {
        const string source = """
            interface ExactRect {
              x: number;
              y: number;
              toJSON(): unknown;
            }
            interface LooseRect {
              x: number;
              y: number;
            }
            interface ExactRectList {
              readonly length: number;
              readonly [index: number]: ExactRect;
              [Symbol.iterator](): Iterator<ExactRect>;
            }
            declare const values: ExactRectList | LooseRect[];
            const array = Array.from(values);
            const widened: LooseRect = array[0];
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void UnionTargetIterableOrArrayLikeMergesCandidatesAcrossEverySourcePair()
    {
        const string source = """
            interface ExactRect {
              x: number;
              toJSON(): unknown;
            }
            interface LooseRect {
              x: number;
            }
            interface ExactRectList {
              readonly length: number;
              readonly [index: number]: ExactRect;
              [Symbol.iterator](): Iterator<ExactRect>;
            }
            declare function choose<T>(input: Iterable<T> | ArrayLike<T>): T;
            declare const input: ExactRectList | LooseRect[];
            const chosen = choose(input);
            const widened: LooseRect = chosen;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void UnionTargetCandidatesStillRejectNarrowedAssignmentsAndArrays()
    {
        const string source = """
            interface ExactRect {
              x: number;
              toJSON(): unknown;
            }
            interface LooseRect {
              x: number;
            }
            interface ExactRectList {
              readonly length: number;
              readonly [index: number]: ExactRect;
              [Symbol.iterator](): Iterator<ExactRect>;
            }
            declare const values: ExactRectList | LooseRect[];
            const array = Array.from(values);
            const exactElement: ExactRect = array[0];
            const strictArrayLike: ArrayLike<ExactRect> = values;
            declare function choose<T>(input: Iterable<T> | ArrayLike<T>): T;
            const chosen = choose(values);
            const exactChosen: ExactRect = chosen;
            const wrongChosen: number = chosen;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2741, 2322, 2741, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains(diagnostics, static diagnostic =>
            diagnostic.Code == 2741 && diagnostic.Message.Contains("'LooseRect'", StringComparison.Ordinal));
    }

    [Fact]
    public void UnionTargetMergesCandidatesAcrossGenericMembers()
    {
        const string source = """
            interface ExactRect {
              x: number;
              toJSON(): unknown;
            }
            interface LooseRect {
              x: number;
            }
            declare function choose<T>(input: { a: T } | { b: T }): T;
            declare const input: { a: ExactRect } | { b: LooseRect };
            const value = choose(input);
            const widened: LooseRect = value;
            const narrowed: ExactRect = value;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2741, diagnostic.Code);
        Assert.Contains("'LooseRect'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnionTargetMatchedStructuralSourceDoesNotFeedNakedVariable()
    {
        const string source = """
            interface ExactRect {
              x: number;
              toJSON(): unknown;
            }
            interface LooseRect {
              x: number;
            }
            interface Holder<T> {
              item: T;
            }
            interface Box<T> {
              value: T;
            }
            declare function unwrapHolder<T>(input: T | Holder<T>): T;
            declare function unwrapBox<T>(input: T | Box<T>): T;
            declare const holder: ExactRect | Holder<LooseRect>;
            declare const boxed: Box<string> | string;
            const unwrappedHolder = unwrapHolder(holder);
            const widenedHolder: LooseRect = unwrappedHolder;
            const narrowedHolder: ExactRect = unwrappedHolder;
            const unwrappedBox = unwrapBox(boxed);
            const text: string = unwrappedBox;
            const wrong: number = unwrappedBox;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2741, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Type 'string' is not assignable to type 'number'.", diagnostics[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ContextualReturnUnionOfTypeParametersAllowsArgumentInferenceToOverride()
    {
        const string source = """
            type Outcome<E, A> = { tag: "Left"; left: E } | { tag: "Right"; right: A };
            type Thunk<E, A> = () => Promise<Outcome<E, A>>;
            declare function combineW<E1, A, E2, B, E3>(
              acquire: Thunk<E1, A>,
              use: (a: A) => Thunk<E2, B>,
              release: (a: A, e: Outcome<E2, B>) => Thunk<E3, void>
            ): Thunk<E1 | E2 | E3, B>;
            function outer<R1, E1, A, R2, E2, B, R3, E3>(
              acquire: (r: R1) => Thunk<E1, A>,
              use: (a: A) => (r: R2) => Thunk<E2, B>,
              release: (a: A, e: Outcome<E2, B>) => (r: R3) => Thunk<E3, void>
            ): (r: R1 & R2 & R3) => Thunk<E1 | E2 | E3, B> {
              return (r) =>
                combineW(
                  acquire(r),
                  (a) => use(a)(r),
                  (a, e) => release(a, e)(r)
                );
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ContextualReturnAliasUnionSurvivesPromiseCallbackInference()
    {
        const string source = """
            interface Valid<T> { status: "valid"; value: T; }
            interface DirtyState<T> { status: "dirty"; value: T; }
            interface Aborted { status: "aborted"; }
            declare const aborted: Aborted;
            type SyncResult<T = any> = Valid<T> | DirtyState<T> | Aborted;
            type AsyncResult<T> = Promise<SyncResult<T>>;
            type ParseResult<T> = SyncResult<T> | AsyncResult<T>;
            interface ParserWithOutput<Output = any> {
              output: Output;
              parse(input: any): ParseResult<Output>;
            }
            type AnyParser = ParserWithOutput<any>;
            interface WrapperConfig<Value extends AnyParser> { valueParser: Value; }
            class Wrapper<Value extends AnyParser = AnyParser> {
              config!: WrapperConfig<Value>;
              output!: Set<Value["output"]>;
              parse(input: any): ParseResult<this["output"]> {
                const status = { value: "aborted" as "aborted" | "dirty" | "valid" };
                function finalize(elements: SyncResult<any>[]) {
                  const parsedSet = new Set();
                  for (const element of elements) {
                    if (element.status === "aborted") return aborted;
                    parsedSet.add(element.value);
                  }
                  return { status: status.value, value: parsedSet };
                }
                const valueParser = this.config.valueParser;
                const elements = [1, 2].map((item, i) => valueParser.parse(item));
                if (input) {
                  return Promise.all(elements).then((elements) => finalize(elements));
                } else {
                  return finalize(elements as SyncResult[]);
                }
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2019",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-floating-union-inference", Guid.NewGuid().ToString("N"));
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
