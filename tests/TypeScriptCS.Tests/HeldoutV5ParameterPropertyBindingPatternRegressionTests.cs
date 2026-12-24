using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5ParameterPropertyBindingPatternRegressionTests
{
    [Fact]
    public void ReportsParameterPropertiesDeclaredWithArrayAndObjectBindingPatterns()
    {
        const string source = """
            class C1 {
                constructor(public [x, y, z]: string[]) {
                }
            }

            type TupleType1 =[string, number, boolean];
            class C2 {
                constructor(public [x, y, z]: TupleType1) {
                }
            }

            type ObjType1 = { x: number; y: string; z: boolean }
            class C3 {
                constructor(public { x, y, z }: ObjType1) {
                }
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            new (int Line, int Column, int Code, string Message)[]
            {
                (2, 17, 1187, "A parameter property may not be declared using a binding pattern."),
                (8, 17, 1187, "A parameter property may not be declared using a binding pattern."),
                (14, 17, 1187, "A parameter property may not be declared using a binding pattern."),
            },
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2024",
                ["module"] = "commonjs",
                ["declaration"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });

        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-parameter-property", Guid.NewGuid().ToString("N"));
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

