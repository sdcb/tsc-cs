using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class LexicalLetBindingDiagnosticsWaveTests
{
    [Fact]
    public void RejectsLetAsLexicalBindingName()
    {
        var diagnostics = CompileCheck("""
            const x = 50, let = 5;
            {
                const x = 10, let = 20;
            }
            """);

        Assert.Equal([1212, 2480, 1212, 2480], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal("Identifier expected. 'let' is a reserved word in strict mode.", diagnostics[0].Message);
        Assert.Equal("'let' is not allowed to be used as a name in 'let' or 'const' declarations.", diagnostics[1].Message);
    }

    [Fact]
    public void AllowsLetAsPropertyNameAndNormalLexicalBindings()
    {
        var diagnostics = CompileCheck("""
            const letter = 1;
            const object = { let: 2 };
            const { let: value } = object;
            void letter; void value;
            """);

        Assert.Empty(diagnostics);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-lexical-let", Guid.NewGuid().ToString("N"));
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
