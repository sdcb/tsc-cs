using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MappedUnionCompatibilityRegressionTests
{
    [Fact]
    public void RelatesPrimitivesToStructuralApparentTypesButNotIndexSignatures()
    {
        var diagnostics = CompileCheck("""
            const hasLength: { length: number } = "abc";
            const numberMethod: { toFixed(digits?: number): string } = 12;
            const badLength: { length: string } = "abc";
            const badIndex: { [key: string]: any } = "abc";
            declare const values: unknown[];
            const arrayLength: { length: number } = values;
            const badArrayLength: { length: string } = values;
            """);

        Assert.Equal([3, 4, 7], diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    [Fact]
    public void PreservesOptionalPropertiesThroughGenericRecursiveMappedConditional()
    {
        var diagnostics = CompileCheck("""
            interface Metadata {
              id?: string | undefined;
              title?: string | undefined;
              description?: string | undefined;
              [k: string]: unknown;
            }
            interface GlobalMeta extends Metadata {}
            interface Schema { _zod: { output: any; input: any } }
            type Replace<Meta, S extends Schema> = Meta extends object
              ? { [K in keyof Meta]: Replace<Meta[K], S> }
              : Meta;
            declare function add<S extends Schema>(schema: S, meta: Replace<GlobalMeta, S>): void;
            declare const schema: Schema;
            add(schema, { description: "x" });
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ResolvesConditionalOutputAliasThroughReentrantGenericInheritance()
    {
        var diagnostics = CompileCheck("""
            type output<T> = T extends { _zod: { output: any } } ? Required<T["_zod"]>["output"] : unknown;
            interface BaseInternals { def: any }
            interface Internals<O = unknown> extends BaseInternals { output: O; }
            interface ZType<O = unknown, I = unknown, Int extends Internals<O> = Internals<O>> { _zod: Int; }
            interface Core<T extends Internals<any> = Internals<any>> extends ZType<any, any, T> {}
            interface ArrayInternals<T = ZType> extends BaseInternals { output: output<T>[]; }
            interface Base<O = unknown, I = unknown, Int extends Internals<O> = Internals<O>> { _zod: Int; }
            interface Mid<Int extends Internals<any> = Internals<any>> extends Base<any, any, Int> {
              check(value: Check<output<this>>): void;
            }
            interface CoreArray<T = ZType> extends Core<ArrayInternals<T>> {}
            interface FinalArray<T = ZType> extends Mid<ArrayInternals<T>>, CoreArray<T> {}
            interface HasLength { length: number }
            interface Check<in T = never> { _zod: { check(payload: T): void } }
            interface CheckMin<T extends HasLength = HasLength> extends Check<T> {
              _zod: { check(payload: T): void };
            }
            declare const value: FinalArray;
            declare const check: CheckMin<HasLength>;
            value.check(check);
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PreservesUserInterfaceOverloadsAndBindsThisInsideConditionalAliases()
    {
        var diagnostics = CompileCheck("""
            type input<T> = T extends { _zod: { input: any } } ? Required<T["_zod"]>["input"] : unknown;
            type output<T> = T extends { _zod: { output: any } } ? Required<T["_zod"]>["output"] : unknown;
            interface Z {
              _zod: { input: string; output: number };
              prefault(def: () => input<this>): this;
              prefault(def: input<this>): this;
              check(...checks: (string | ((x: output<this>) => void))[]): this;
            }
            declare const z: Z;
            z.prefault(1);
            z.prefault(() => "x");
            z.check("a", (x) => { const n: number = x; void n; });
            z.check("a", (x: string) => { void x; });
            """);

        Assert.Equal([10, 13], diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.Equal([2769, 2345], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void HonorsExplicitInAndOutVarianceAnnotations()
    {
        var diagnostics = CompileCheck("""
            interface Consumer<in T> { run(value: T): void }
            interface Producer<out T> { get(): T }
            declare const narrowConsumer: Consumer<string>;
            declare let wideConsumer: Consumer<unknown>;
            wideConsumer = narrowConsumer;
            declare const wideProducer: Producer<unknown>;
            declare let narrowProducer: Producer<string>;
            narrowProducer = wideProducer;
            declare const narrowConsumerAgain: Consumer<string>;
            declare let wideConsumerAgain: Consumer<unknown>;
            wideConsumerAgain = narrowConsumerAgain;
            declare const wideSource: Consumer<unknown>;
            declare let narrowTarget: Consumer<string>;
            narrowTarget = wideSource;
            """);

        Assert.Equal([5, 8, 11], diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    [Fact]
    public void ContextuallyChecksConditionalObjectSpreadsAgainstUnionTargets()
    {
        var diagnostics = CompileCheck("""
            interface IssueBase {
              readonly code?: string;
              readonly input?: unknown;
              readonly path: PropertyKey[];
              readonly message: string;
            }
            interface IssueA extends IssueBase { readonly code: "a"; readonly a: number }
            interface IssueB extends IssueBase { readonly code: "b"; readonly b: string }
            type Issue = IssueA | IssueB;
            type Identity<T> = T;
            type Flatten<T> = Identity<{ [k in keyof T]: T[k] }>;
            type OmitZ<T, K extends keyof T> = Pick<T, Exclude<keyof T, K>>;
            type InexactPartial<T> = { [P in keyof T]?: T[P] | undefined };
            type MakePartial<T, K extends keyof T> = OmitZ<T, K> & InexactPartial<Pick<T, K>>;
            type RawIssue<T extends Issue> = T extends any
              ? Flatten<MakePartial<T, "message" | "path"> & { readonly input?: unknown; readonly inst?: unknown; readonly continue?: boolean | undefined } & Record<string, any>>
              : never;
            declare const push: (...items: RawIssue<Issue>[]) => void;
            declare const flag: boolean;
            push({
              ...(flag ? { code: "a", a: 1 } : { code: "b", b: "x" }),
              message: "ok",
              path: [],
            });
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PreservesGenericConstructSignatureInNoMatchDiagnostic()
    {
        var diagnostics = CompileCheck("""
            interface Pair<T, U> { one: T; two?: U }
            declare const value: Pair<number, string>;
            declare let target: { new <Tnumber>(param: Tnumber): any };
            target = value;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("provides no match for the signature 'new <Tnumber>(param: Tnumber): any'.", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("new (param: any): any", diagnostic.Message, StringComparison.Ordinal);
    }

    private sealed record CheckedDiagnostic(int Line, int Column, int Code, string Message);

    private static IReadOnlyList<CheckedDiagnostic> CompileCheck(string source)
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

        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-mapped-union-compat", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return new CheckedDiagnostic(
                        position.Line + 1,
                        position.Character + 1,
                        diagnostic.Code,
                        diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
