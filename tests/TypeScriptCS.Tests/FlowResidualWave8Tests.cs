using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FlowResidualWave8Tests
{
    [Fact]
    public void PreservesInstanceofNarrowedTypeAcrossInstanceofPropertyCheck()
    {
        const string source = """
            interface Base {
              _zod: { pattern: RegExp | undefined };
            }
            declare const Base: {
              new (): Base;
              prototype: Base;
            };
            interface SchemaPart extends Base {
              _zod: { pattern: RegExp };
            }
            type Part = string | SchemaPart;

            function source(part: Part): string {
              if (part instanceof Base) {
                if (!part._zod.pattern) {
                  throw new Error("missing");
                }
                const pattern = part._zod.pattern instanceof RegExp
                  ? part._zod.pattern.source
                  : part._zod.pattern;
                return pattern.startsWith("^") ? pattern.slice(1) : pattern;
              }
              return String(part);
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesPropertyOwnerWhenRequiredPropertyInstanceofAlreadyMatches()
    {
        const string source = """
            interface Schema {
              pattern: RegExp;
              other: number;
            }
            function fallback(schema: Schema): number {
              if (schema.pattern instanceof RegExp) {
                return 0;
              }
              return schema.other;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-flow-residual-wave8", Guid.NewGuid().ToString("N"));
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
