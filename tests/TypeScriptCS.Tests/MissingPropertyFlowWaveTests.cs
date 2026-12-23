using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MissingPropertyFlowWaveTests
{
    [Fact]
    public void KeepsReportingMissingPropertiesInConditionAndBranches()
    {
        const string source = """
            declare const C: { x: number };
            const y = C.missing ? C.missing : 0;
            if (C.missing) {
              const z = C.missing;
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2339, 2339, 2339, 2339], diagnostics.Select(static d => d.Code).ToArray());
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-missing-property-flow", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static d => d.FilePath, StringComparer.Ordinal)
                .ThenBy(static d => d.Span.Start)
                .ThenBy(static d => d.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

