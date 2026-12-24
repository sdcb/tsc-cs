using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FunctionExpandoRegressionTests
{
    [Fact]
    public void AllowsFunctionExpandoAssignmentAndTracksItsType()
    {
        const string source = """
            function f() {}
            f.bar = 1;
            const ok: number = f.bar;
            const bad: string = f.bar;
            """;

        var diagnostics = CompileCheck(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(4, diagnostic.Line);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'number' is not assignable to type 'string'.", diagnostic.Message, StringComparison.Ordinal);
    }

    private static (int Line, int Code, string Message)[] CompileCheck(string source)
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-function-expando", Guid.NewGuid().ToString("N"));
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
                    return (file.Source.GetLinePosition(diagnostic.Span.Start).Line + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
