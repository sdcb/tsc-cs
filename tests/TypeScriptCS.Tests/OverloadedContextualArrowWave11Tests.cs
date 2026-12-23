using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class OverloadedContextualArrowWave11Tests
{
    [Fact]
    public void UsesMatchingGenericOverloadForContextuallyTypedArrowInitializer()
    {
        const string source = """
            interface HKT<F, A> { readonly _A: A }
            interface MonadThrow<F> {
              readonly of: <A>(a: A) => HKT<F, A>;
              readonly throwError: <E, A>(e: E) => HKT<F, A>;
            }
            interface Holder<F> {
              readonly fromPredicate: {
                <E, A, B extends A>(refinement: (a: A) => a is B, onFalse: (a: A) => E): (a: A) => HKT<F, B>;
                <E, A>(predicate: (a: A) => boolean, onFalse: (a: A) => E): (a: A) => HKT<F, A>;
              }
            }
            declare function build<F>(I: MonadThrow<F>): Holder<F> {
              const fromPredicate: Holder<F>["fromPredicate"] =
                <E, A>(predicate: (a: A) => boolean, onFalse: (a: A) => E) =>
                (a: A) => predicate(a) ? I.of(a) : I.throwError(onFalse(a));
              return { fromPredicate };
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-overloaded-arrow-wave11", Guid.NewGuid().ToString("N"));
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
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
