using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ContextualFlowOverloadWaveTests
{
    [Fact]
    public void PropagatesContextualFunctionReturnToNestedCallbackInBlockArrow()
    {
        const string source = """
            interface Issue { code: string }
            interface ErrorMap<T extends Issue = Issue> {
              (issue: T): string | undefined;
            }

            const error: () => ErrorMap = () => {
              return (issue) => issue.code;
            };
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PropagatesImportedGenericInterfaceReturnToNestedCallbackInBlockArrow()
    {
        const string errors = """
            export interface IssueBase { readonly code?: string }
            export interface InvalidIssue { readonly code: "invalid"; readonly input?: unknown }
            export type Issue = InvalidIssue;
            export type RawIssue<T extends IssueBase = Issue> = T extends any ? T & { readonly input?: unknown } : never;
            export interface ErrorMap<T extends IssueBase = Issue> {
              (issue: RawIssue<T>): string | undefined;
            }
            """;
        const string source = """
            import type * as errors from "./errors.js";
            const error: () => errors.ErrorMap = () => {
              return (issue) => issue.code;
            };
            """;

        Assert.Empty(CompileCheck(source, ("errors.ts", errors)));
    }

    [Fact]
    public void UsesPropagatedBlockArrowContextWhenCheckingNestedCallbackBody()
    {
        const string source = """
            interface Issue { code: string }
            const error: () => (issue: Issue) => string = () => {
              return (issue) => issue.missing;
            };
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal("Property 'missing' does not exist on type 'Issue'.", diagnostic.Message);
    }

    [Fact]
    public void KeepsImplicitAnyOnBlockArrowWithoutContext()
    {
        const string source = """
            const error = (issue) => {
              return issue;
            };
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(7006, diagnostic.Code);
        Assert.Contains("Parameter 'issue' implicitly has an 'any' type.", diagnostic.Message);
    }

    [Fact]
    public void FlowInfersGenericRestTupleAndCallableInterfaceOverloads()
    {
        const string source = """
            declare function flow<A extends ReadonlyArray<unknown>, B>(ab: (...a: A) => B): (...a: A) => B;
            declare function flow<A extends ReadonlyArray<unknown>, B, C>(ab: (...a: A) => B, bc: (b: B) => C): (...a: A) => C;
            declare function flow<A extends ReadonlyArray<unknown>, B, C, D>(ab: (...a: A) => B, bc: (b: B) => C, cd: (c: C) => D): (...a: A) => D;

            interface Endomorphism<A> { (a: A): A }
            declare const first: Endomorphism<number>;
            declare const second: Endomorphism<number>;
            const endomorphism = flow(first, second);
            const checkedEndomorphism: Endomorphism<number> = endomorphism;

            declare const parse: (a: number) => string;
            declare const check: (s: string) => boolean;
            const composed = flow(parse, check);
            const checkedComposition: (a: number) => boolean = composed;

            declare const combine: (a: number, b: string) => boolean;
            declare const serialize: (value: boolean) => string;
            const multi = flow(combine, serialize);
            const checkedMulti: (a: number, b: string) => string = multi;
            const calledMulti: string = multi(1, "value");

            declare const box: <X>(x: X) => { value: X };
            const lift = <A extends ReadonlyArray<unknown>, B>(f: (...a: A) => B): (...a: A) => { value: B } => {
              return flow(f, box);
            };
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void FlowRejectsIncompatiblePipeline()
    {
        const string source = """
            declare function flow<A extends ReadonlyArray<unknown>, B>(ab: (...a: A) => B): (...a: A) => B;
            declare function flow<A extends ReadonlyArray<unknown>, B, C>(ab: (...a: A) => B, bc: (b: B) => C): (...a: A) => C;
            declare function flow<A extends ReadonlyArray<unknown>, B, C, D>(ab: (...a: A) => B, bc: (b: B) => C, cd: (c: C) => D): (...a: A) => D;

            declare const parse: (a: number) => string;
            declare const bad: (s: number) => boolean;
            const composed = flow(parse, bad);
            """;

        Assert.NotEmpty(CompileCheck(source));
    }

    [Fact]
    public void PipeOverloadsContextuallyTypeChainedCallbacks()
    {
        const string source = """
            declare function pipe<A>(a: A): A;
            declare function pipe<A, B>(a: A, ab: (a: A) => B): B;
            declare function pipe<A, B, C>(a: A, ab: (a: A) => B, bc: (b: B) => C): C;
            declare function pipe<A, B, C, D>(a: A, ab: (a: A) => B, bc: (b: B) => C, cd: (c: C) => D): D;

            const value = pipe(1, (x) => x.toString(), (s) => s.length);
            const checked: number = value;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void UntypedNullishInitializersAreEvolvingAnyWhileCapturedUninitializedVariablesKeepImplicitAny()
    {
        const string source = """
            declare let cond: boolean;

            let topUndefined = undefined;
            topUndefined = 1;
            var topNull = null;
            topNull = "value";

            function f2() {
              let x = undefined;
              if (cond) x = 1;
              if (cond) x = "hello";
              const y = x;
            }
            function f3() {
              let x = null;
              if (cond) x = 1;
              if (cond) x = "hello";
              const y = x;
            }
            function f6() {
              var x = undefined;
              if (cond) x = 1;
              if (cond) x = "hello";
              const y = x;
            }
            function f7() {
              var x = null;
              if (cond) x = 1;
              if (cond) x = "hello";
              const y = x;
            }
            function f9() {
              let x;
              if (cond) x = 1;
              const y = x;
              function inner() { return x; }
            }
            function f10() {
              let x;
              if (cond) x = 1;
              const y = x;
              const inner = () => x;
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([7034, 7005, 7034, 7005], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            [
                "Variable 'x' implicitly has type 'any' in some locations where its type cannot be determined.",
                "Variable 'x' implicitly has an 'any' type.",
                "Variable 'x' implicitly has type 'any' in some locations where its type cannot be determined.",
                "Variable 'x' implicitly has an 'any' type.",
            ],
            diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
    }

    [Fact]
    public void ReportsConstructOnlyValuesCalledWithoutNew()
    {
        const string source = """
            declare var ctor: new () => string;
            ctor();
            declare var constructors: { new(): string }[];
            var item = constructors[1];
            item();
            new ctor();
            new item();
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2348, 2348], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(
            "Value of type 'new () => string' is not callable. Did you mean to include 'new'?",
            diagnostic.Message));
    }

    [Fact]
    public void FlowInfersGenericCompositionFromOuterReturnContext()
    {
        const string source = """
            declare function flow<A extends ReadonlyArray<unknown>, B>(ab: (...a: A) => B): (...a: A) => B;
            declare function flow<A extends ReadonlyArray<unknown>, B, C>(ab: (...a: A) => B, bc: (b: B) => C): (...a: A) => C;
            declare function flow<A extends ReadonlyArray<unknown>, B, C, D>(ab: (...a: A) => B, bc: (b: B) => C, cd: (c: C) => D): (...a: A) => D;

            interface HKT<F, A> { readonly _A: A }
            interface Pointed<F> { readonly of: <A>(a: A) => HKT<F, A> }
            interface Option<A> { readonly _tag: "Some"; readonly value: A }
            declare const some: <A>(a: A) => Option<A>;

            declare function lift<F>(F: Pointed<F>): <A>(a: A) => HKT<F, Option<A>> {
              return flow(some, F.of);
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source, params (string Path, string Content)[] additionalFiles)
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
            ["files"] = new[] { "index.ts" }.Concat(additionalFiles.Select(static file => file.Path)).ToArray(),
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-contextual-flow-overload-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            foreach (var (path, content) in additionalFiles)
            {
                File.WriteAllText(Path.Combine(directory, path), content);
            }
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
