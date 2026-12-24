using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ForLoopFlowRegressionTests
{
    [Fact]
    public void MergesLoopCarriedAssignmentsBeforeNarrowingOrElseBranch()
    {
        const string source = """
            interface Rect { x: number; y: number; width: number; height: number; }
            export function collapse(rects: Rect[]) {
              const sorted = rects.slice().sort((a, b) => a.y - b.y);
              let previous: Rect | null = null;
              for (let i = 0; i < sorted.length; i++) {
                const rect = sorted[i];
                if (!previous || rect.y - previous.y > previous.height / 2) {
                  void rect;
                }
                previous = rect;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ReportsLoopEntryUnionInsteadOfInitializerNull()
    {
        const string source = """
            interface Rect { y: number; height: number; }
            export function inspect(rects: Rect[]) {
              let previous: Rect | null = null;
              for (let i = 0; i < rects.length; i++) {
                const invalid: string = previous;
                previous = rects[i];
                void invalid;
              }
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'Rect | null' is not assignable to type 'string'.", diagnostic.Message, StringComparison.Ordinal);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-for-loop-flow", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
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
