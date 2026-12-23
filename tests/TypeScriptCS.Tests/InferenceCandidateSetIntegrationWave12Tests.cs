using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class InferenceCandidateSetIntegrationWave12Tests
{
    [Fact]
    public void UnionSourceInferencePreservesAnyAbsorptionSupertypePromotionAndLiteralUnion()
    {
        const string source = """
            interface Box<A> { readonly value: A }
            interface Wide { a: number }
            interface Narrow { a: number; b: string }
            declare function wrap<T>(cb: () => T): Box<T>;
            declare function wrapConsumer<T>(cb: () => T): (value: T) => void;
            declare const anyCallbacks: (() => any) | (() => { x: any });
            declare const superCallbacks: (() => Narrow) | (() => Wide);
            declare const literalCallbacks: (() => "a") | (() => "b");
            const anyResult = wrap(anyCallbacks);
            const superResult = wrap(superCallbacks);
            const literalResult = wrap(literalCallbacks);
            const literalConsumer = wrapConsumer(literalCallbacks);
            const anyCheck: Box<number> = anyResult;
            const superCheck: Box<Wide> = superResult;
            const literalCheck: Box<"a" | "b"> = literalResult;
            const literalUnionCheck: (value: "a" | "b") => void = literalConsumer;
            const narrowedSuperCheck: Box<Narrow> = superResult;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("is not assignable to type 'Box<Narrow>'", diagnostic.Message);
    }

    [Fact]
    public void UnionSourceInferenceRejectsIncompatibleCandidates()
    {
        const string source = """
            interface Box<A> { readonly value: A }
            declare function wrap<T>(cb: () => T): Box<T>;
            declare const incompatible: (() => { x: any }) | (() => (b: any) => { x: any; y: any });
            wrap(incompatible);
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2345, diagnostic.Code);
    }

    [Fact]
    public void ReturnTypePriorityCombinesUnionContextualCallExpressionCandidates()
    {
        const string source = """
            interface Box<A> { readonly value: A }
            declare function make<T>(): Box<T>;
            const source: Box<string> | Box<number> = make();
            const combined: Box<string | number> = source;
            """;

        // Provenance: pinned tsgo infers T = string | number from the union contextual
        // return type under InferencePriorityReturnType and then rejects the assignment to
        // Box<string> | Box<number>.
        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'Box<string | number>' is not assignable to type 'Box<number> | Box<string>'.", diagnostic.Message);
    }

    [Fact]
    public void ReturnTypePriorityCombinesUnionContextualNewExpressionCandidates()
    {
        const string source = """
            class Box<T> { value!: T }
            const classSource: Box<string> | Box<number> = new Box();
            const classCombined: Box<string | number> = classSource;
            declare const Ctor: new <T>() => Box<T>;
            const constructorSource: Box<string> | Box<number> = new Ctor();
            const constructorCombined: Box<string | number> = constructorSource;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal(2322, diagnostic.Code);
            Assert.Contains("Type 'Box<string | number>' is not assignable to type 'Box<number> | Box<string>'.", diagnostic.Message);
        });
    }

    [Fact]
    public void ReturnTypePriorityReducesUnionSubtypes()
    {
        const string source = """
            class Box<T> { value!: T }
            const source: Box<string> | Box<"a"> = new Box();
            const narrow: Box<"a"> = source;
            """;

        // UnionReductionSubtype collapses "a" into string before Box<T> is revealed.
        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'Box<string>' is not assignable to type 'Box<\"a\">'.", diagnostic.Message);
    }

    [Fact]
    public void ArgumentInferenceReplacesUnionCombinedProvisionalReturnCandidates()
    {
        const string source = """
            interface Monoid<A> { readonly empty: A }
            interface Ord<A> { compare(x: A, y: A): number }
            declare function fold(O: Ord<string>): <M>(M: Monoid<M>) => <A>(f: (a: A) => M) => M;
            declare function fold<M>(M: Monoid<M>): <A>(f: (a: A) => M) => M;
            function impl<M>(input: Ord<string> | Monoid<M>):
              | ((M: Monoid<M>) => <A>(f: (a: A) => M) => M)
              | (<A>(f: (a: A) => M) => M) {
              if ("compare" in input) {
                return (M: Monoid<M>) => (f: (a: any) => M) => M.empty;
              }
              return fold(input);
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-inference-candidates-wave12", Guid.NewGuid().ToString("N"));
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
