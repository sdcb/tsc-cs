using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FpTsOrderingWave5Tests
{
    [Fact]
    public void PreservesNegativeNumericLiteralsInOrderingContexts()
    {
        const string source = """
            export type Ordering = -1 | 0 | 1
            export const reverse = (o: Ordering): Ordering => (o === -1 ? 1 : o === 1 ? -1 : 0)
            interface Ord<A> { readonly compare: (first: A, second: A) => Ordering }
            export const NumberOrd: Ord<number> = {
              compare: (first, second) => (first < second ? -1 : first > second ? 1 : 0)
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void WidensLiteralUnfoldStateInsteadOfBindingTheZeroLiteral()
    {
        const string source = """
            type Option<A> = { readonly _tag: 'None' } | { readonly _tag: 'Some'; readonly value: A }
            declare const none: Option<never>
            declare const some: <A>(a: A) => Option<A>
            interface HKT<F, A> { readonly _F: F; readonly _A: A }
            interface Unfoldable<F> {
              unfold: <B, A>(b: B, f: (b: B) => Option<[A, B]>) => HKT<F, A>
            }
            declare const U: Unfoldable<'Test'>
            declare const kas: ReadonlyArray<readonly [string, number]>
            const len = kas.length
            export const result = U.unfold(0, (b) => (b < len ? some([kas[b], b + 1]) : none))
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


