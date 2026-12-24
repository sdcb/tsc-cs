using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class GenericPrivateIndexedAccessWaveTests
{
    [Fact]
    public void RejectsPrivateIndexedMemberAccessOnTypeParametersAndUnionsContainingThem()
    {
        const string source = """
            class A {
              private a: number;
            }

            class B {
              private a: string;
            }

            type X<T extends A> = [T["a"], (T | B)["a"]];
            type Y<T extends A | B> = T["a"];
            type Z<T extends A & B> = T["a"];
            """;

        Assert.Equal(
            [
                (9, 24, 4105, "Private or protected member 'a' cannot be accessed on a type parameter."),
                (9, 32, 4105, "Private or protected member 'a' cannot be accessed on a type parameter."),
                (10, 27, 4105, "Private or protected member 'a' cannot be accessed on a type parameter."),
            ],
            CompileCheck(source));
    }

    private static IReadOnlyList<(int Line, int Column, int Code, string Message)> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-private-indexed", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            var file = result.Files.First(static candidate => candidate.Source.FilePath.EndsWith("index.ts", StringComparison.Ordinal));
            return result.Diagnostics
                .Where(static diagnostic => diagnostic.Code == 4105)
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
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
