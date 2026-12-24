using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MethodBivarianceRegressionTests
{
    [Fact]
    public void UsesTargetMethodBivarianceWithoutRelaxingFunctionProperties()
    {
        const string source = """
            interface WithMethod {
              tx(input: unknown): unknown;
            }
            interface WithProperty {
              tx: (input: unknown) => unknown;
            }
            declare const generic: <T>(input: T) => T;
            const a: WithMethod = {tx: generic};
            const b: WithProperty = {tx: generic};
            const c: WithMethod = {tx: (input: string) => input};
            const d: WithProperty = {tx: (input: string) => input};
            """;

        var diagnostics = CompileCheck(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(11, diagnostic.Line);
        Assert.Equal(2322, diagnostic.Code);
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-method-bivariance", Guid.NewGuid().ToString("N"));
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
