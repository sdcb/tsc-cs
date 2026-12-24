using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class RealProjectNonStrictSpreadRegressionTests
{
    [Fact]
    public void AllowsUndefinedMapResultInSingleSpreadRestArgumentWhenStrictNullChecksDisabled()
    {
        var diagnostics = CompileCheck("""
            function collect<T>(map: Map<string, Map<string, T[]>>, key: string): T[] {
                const result: T[] = [];
                const nested = map.get(key);
                if (nested) {
                    result.push(...nested.get(key));
                }
                return result;
            }
            """);

        Assert.Empty(diagnostics);
    }

    private static TypeScriptCS.Diagnostics.Diagnostic[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = false,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-real-nonstrict-spread", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics.ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
