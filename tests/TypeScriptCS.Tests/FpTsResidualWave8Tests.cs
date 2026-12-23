using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FpTsResidualWave8Tests
{
    [Fact]
    public void PropagatesExpectedReturnTypeIntoPromiseConstructorArgument()
    {
        const string source = """
            type Task<A> = () => Promise<A>
            function wrap<A>(ma: Task<A>): Task<A> {
              return () => new Promise((resolve) => resolve(ma()))
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void InfersObjectLiteralTypeParameterWithWidenedPropertyLiterals()
    {
        const string source = """
            interface HKT<F, A> { readonly _URI: F; readonly _A: A }
            interface Foldable<F> {
              readonly reduce: <A, B>(fa: HKT<F, A>, b: B, f: (b: B, a: A) => B) => B
            }
            interface Acc<M> { readonly init: boolean; readonly acc: M }
            interface Monoid<M> { readonly empty: M; readonly concat: (x: M, y: M) => M }
            declare const F: Foldable<'F'>
            export const intercalate = <M>(M: Monoid<M>) => (middle: M, fm: HKT<'F', M>) => {
              const go = ({ init, acc }: Acc<M>, x: M): Acc<M> =>
                init ? { init: false, acc: x } : { init: false, acc: M.concat(M.concat(acc, middle), x) }
              return F.reduce(fm, { init: true, acc: M.empty }, go).acc
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void InfersReduceAccumulatorFromCallbackWhenEmptyArrayIsArgument()
    {
        const string source = """
            interface HKT<F, A> { readonly _URI: F; readonly _A: A }
            interface Foldable<F> {
              readonly reduce: <A, B>(fa: HKT<F, A>, b: B, f: (b: B, a: A) => B) => B
            }
            declare const F: Foldable<'F'>
            export const toReadonlyArray = <F>(F: Foldable<F>) =>
              <A>(fa: HKT<F, A>): ReadonlyArray<A> =>
                F.reduce(fa, [], (acc: Array<A>, a) => {
                  acc.push(a)
                  return acc
                })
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-wave8", Guid.NewGuid().ToString("N"));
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
