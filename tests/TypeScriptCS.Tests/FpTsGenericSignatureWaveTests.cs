using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FpTsGenericSignatureWaveTests
{
    [Fact]
    public void InstantiatesGenericSourceSignatureInContextOfTarget()
    {
        const string source = """
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            type Box<A> = { readonly value: A }

            declare const reordered: <X, Y>(a: X) => Either<Y, X>
            export const target: <E, A>(a: A) => Either<E, A> = reordered

            declare function identity<T>(x: T): T
            export const box: <A>(value: Box<A>) => Box<A> = identity
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void SubstitutesTypePredicateAssertedTypeThroughGenericSignatureMapping()
    {
        const string source = """
            interface NonEmptyArray<A> extends Array<A> {
              0: A
            }

            declare function isNonEmptySource<A>(as: Array<A>): as is NonEmptyArray<A>
            export const isNonEmpty: <B>(as: Array<B>) => as is NonEmptyArray<B> = isNonEmptySource
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void RelatesInstantiatedGenericIntersectionAliases()
    {
        const string source = """
            type ReadonlyNonEmptyArray<A> = readonly A[] & { readonly 0: A }

            declare function head<A>(as: ReadonlyNonEmptyArray<A>): A
            export function getHead<A>(as: ReadonlyNonEmptyArray<A>): A {
              return head(as)
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void SubstitutesGenericCallbackAgainstFixedOuterTypeParameter()
    {
        const string source = """
            interface HKT<F, A> { readonly _F: F; readonly _A: A }
            interface Functor<F> {
              map: <A, B>(fa: HKT<F, A>, f: (a: A) => B) => HKT<F, B>
            }
            interface Compactable<F> {
              compact: <A>(fa: HKT<F, Option<A>>) => HKT<F, A>
            }
            interface None { readonly _tag: 'None' }
            interface Some<A> { readonly _tag: 'Some'; readonly value: A }
            type Option<A> = None | Some<A>

            export function make<F, G>(
              F: Functor<F>,
              G: Compactable<G>
            ): <A>(fa: HKT<F, HKT<G, Option<A>>>) => HKT<F, HKT<G, A>> {
              return (fga) => F.map(fga, G.compact)
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(
        string source,
        bool strict)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (strict)
        {
            compilerOptions["strict"] = true;
        }

        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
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
