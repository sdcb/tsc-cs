using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ConstructorTypeArgumentAndGeneratorReturnWaveTests
{
    [Fact]
    public void PreservesExplicitGenericMapArgumentsAndContextualizesForEachCallbacks()
    {
        const string source = """
            function build<K>() {
              const map = new Map<K, number>();
              const cache = new WeakMap<object, Map<K, number>>();
              const get = (x: object) => cache.get(x) || map;
              get({}).forEach((value, key) => {
                const count: number = value;
                const entryKey: K = key;
                void count; void entryKey;
              });
              const wrong: Map<string, number> = map;
              void wrong;
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'Map<K, number>' is not assignable to type 'Map<string, number>'.", diagnostic.Message);
    }

    [Fact]
    public void GeneratorReturnAnnotationsDoNotRequireExplicitReturnStatements()
    {
        const string source = """
            function* values(): IterableIterator<number> {
              yield 1;
            }
            const holder = {
              *items(): IterableIterator<string> {
                yield "ok";
              },
            };
            void values; void holder;
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-ctor-arg-generator", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
