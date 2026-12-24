using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class LegacyAccessorDecoratorConflictWaveTests
{
    [Fact]
    public void ReportsOnlyWhenBothLegacyAccessorsOfSameNameAreDecorated()
    {
        const string source = """
            declare function dec1(target: any, key: string, descriptor: PropertyDescriptor): void;
            declare function dec2(target: any, key: string, descriptor: PropertyDescriptor): void;

            class OneDecorated {
              @dec1 get x() { return 0; }
              set x(value: number) {}
            }

            class BothGetThenSet {
              @dec1 get x() { return 0; }
              @dec2 set x(value: number) {}
            }

            class BothSetThenGet {
              @dec1 set x(value: number) {}
              @dec2 get x() { return 0; }
            }

            class SeparateStaticAndInstance {
              @dec1 static get x() { return 0; }
              @dec2 set x(value: number) {}
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([11, 16], diagnostics.Select(static diagnostic => diagnostic.Line));
        Assert.All(diagnostics, static diagnostic =>
        {
            Assert.Equal(1207, diagnostic.Code);
            Assert.Equal("Decorators cannot be applied to multiple get/set accessors of the same name.", diagnostic.Message);
        });
    }

    private static IReadOnlyList<(int Line, int Column, int Code, string Message)> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["experimentalDecorators"] = true,
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-accessor-decorator", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var file = result.Files.First(static candidate => candidate.Source.FilePath.EndsWith("index.ts", StringComparison.Ordinal));
            return result.Diagnostics
                .Where(static diagnostic => diagnostic.Code == 1207)
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .Select(diagnostic =>
                {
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
