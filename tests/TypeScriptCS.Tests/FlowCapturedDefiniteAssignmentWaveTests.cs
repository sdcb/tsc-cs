using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FlowCapturedDefiniteAssignmentWaveTests
{
    [Fact]
    public void RetainsCapturedOuterBindingAcrossLogicalOrNarrowing()
    {
        const string source = """
            export default function factory<T>(useCaching = true): () => T {
              let instance: T;
              let previousPredicate: boolean;
              return () => {
                const currentPredicate = true;
                if (!useCaching || previousPredicate !== currentPredicate) {
                  if ((previousPredicate = currentPredicate)) {
                    instance = null!;
                  } else {
                    instance = null!;
                  }
                }
                return instance;
              };
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void RetainsCapturedOuterBindingAcrossNestedLogicalAlternatives()
    {
        const string source = """
            export default function factory(a: boolean, b: boolean, c: boolean): () => number {
              let value: number;
              return () => {
                if (a || (b && c)) {
                  value = 1;
                }
                return value;
              };
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<(int Line, int Code, string Message)> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-captured-flow", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            var file = result.Files.First(static candidate => candidate.Source.FilePath.EndsWith("index.ts", StringComparison.Ordinal));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
