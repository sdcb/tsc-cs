using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ForOfIterableElementWaveTests
{
    [Fact]
    public void ResolvesGenericIterableElementsAndContextuallyTypesCallbacks()
    {
        var diagnostics = CompileCheck("""
            interface Item { provider: number }
            declare const entries: IterableIterator<[string, Item[]]>;

            for (const [key, items] of entries) {
              const good: Item[] = items;
              items.filter(item => item.provider > 0).map(item => item.provider);
              const bad: string[] = items;
              void key; void good; void bad;
            }

            const strings = new Set<string>(["a", "b"]);
            for (const value of strings.values()) {
              const text: string = value;
              void text;
            }

            type Primitive = string | number | symbol | bigint | boolean | null | undefined;
            declare const primitives: Set<Primitive>;
            for (const key of primitives) {
              if (typeof key === "string" || typeof key === "number" || typeof key === "symbol") {
                const capture = () => {
                  const propertyKey: PropertyKey = key;
                  void propertyKey;
                };
                void capture;
              }
            }
            """);

        Assert.Equal([2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Item[]", diagnostics[0].Message, StringComparison.Ordinal);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["lib"] = new[] { "es2020" },
                ["module"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-forof-iterable", Guid.NewGuid().ToString("N"));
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
