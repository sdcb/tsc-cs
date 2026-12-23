using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FpTsOverloadWave7Tests
{
    [Fact]
    public void InfersGenericArgumentFromMatchingIntersectionMember()
    {
        const string source = """
            type URI = 'Test'
            interface HKT<F, A> { readonly _URI: F; readonly _A: A }
            interface HKT2<F, E, A> extends HKT<F, A> { readonly _E: E }
            interface Functor<F> {
              map: <A, B>(fa: HKT<F, A>, f: (a: A) => B) => HKT<F, B>
            }
            interface Functor2<F extends URI> {
              map: <A, B>(fa: HKT2<F, A, A>, f: (a: A) => B) => HKT2<F, A, B>
            }
            interface Compactable<F> {
              compact: <A>(fa: HKT<F, Option<A>>) => HKT<F, A>
            }
            interface Option<A> { readonly value: A }
            declare function compact<F, G>(F: Functor<F>, G: Compactable<G>): HKT<F, HKT<G, string>>
            export function make<F, G>(F: Functor<F>, G: Compactable<G> & Functor<G>): HKT<F, HKT<G, string>> {
              return compact(F, G)
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesOuterUriThroughGenericOverloadFallback()
    {
        const string source = """
            type URI = 'Test'
            interface HKT2<F, E, A> { readonly _URI: F; readonly _E: E; readonly _A: A }
            interface Choice<F> {
              readonly left: <A, B, C>(x: HKT2<F, A, B>) => HKT2<F, A | C, B | C>
            }
            interface Choice2<F extends URI> {
              readonly left: <A, B, C>(x: HKT2<F, A, B>) => HKT2<F, A | C, B | C>
            }
            interface Category<F> { readonly id: <A>() => HKT2<F, A, A> }
            interface Category2<F extends URI> extends Category<F> {}
            declare function split<P extends URI>(P: Choice2<P>, C: Category2<P>): HKT2<P, 1, 2>
            declare function split<P>(P: Choice<P>, C: Category<P>): HKT2<P, 1, 2>
            export function wrapper<F>(P: Choice<F> & Category<F>, C: Category<F> & Choice<F>): HKT2<F, 1, 2> {
              return split(P, C)
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ContextualizesTupleArgumentsForOverloadedMapConstructor()
    {
        const string source = """
            export const singleton = <K, A>(k: K, a: A): Map<K, A> => new Map([[k, a]])
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-overload-wave7", Guid.NewGuid().ToString("N"));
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
