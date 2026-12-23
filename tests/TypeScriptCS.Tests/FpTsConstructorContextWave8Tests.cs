using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FpTsConstructorContextWave8Tests
{
    [Fact]
    public void ContextualizesPromiseConstructorFromExpectedTaskReturn()
    {
        const string source = """
            type Task<A> = () => Promise<A>;
            export function delay(millis: number): <A>(ma: Task<A>) => Task<A> {
              return (ma) => () =>
                new Promise((resolve) => {
                  Promise.resolve().then(ma).then(resolve);
                });
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void PreservesOverloadedMapTupleContextWhenConstructorReturnsContext()
    {
        const string source = """
            export const singleton = <K, A>(k: K, a: A): Map<K, A> => new Map([[k, a]]);
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-constructor-context-wave8", Guid.NewGuid().ToString("N"));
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
