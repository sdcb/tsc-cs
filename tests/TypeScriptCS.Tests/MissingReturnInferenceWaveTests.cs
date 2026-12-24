using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MissingReturnInferenceWaveTests
{
    [Fact]
    public void UnannotatedFunctionsInferUndefinedWithoutTs2366()
    {
        Assert.Empty(CompileCheck("""
            export function foo(y: number) {
              if (y > 0) return y;
              if (y < 0) return -y;
            }

            export const bar = (y: number) => {
              if (y > 0) return y;
            };

            export async function asyncFoo(y: number) {
              if (y > 0) return y;
            }
            """));
    }

    [Fact]
    public void ExplicitReturnTypesStillRequireAllPathsToReturn()
    {
        var diagnostics = CompileCheck("""
            export function missingValue(y: number): number {
              y++;
            }

            export function missingReturn(y: number): number {
              if (y > 0) return y;
              if (y < 0) return -y;
            }
            """);

        Assert.Equal([2355, 2366], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["module"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-missing-return-inference", Guid.NewGuid().ToString("N"));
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
