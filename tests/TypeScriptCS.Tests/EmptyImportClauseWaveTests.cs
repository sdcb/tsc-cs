using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class EmptyImportClauseWaveTests
{
    [Fact]
    public void DistinguishesEmptyImportClauseFromBareSideEffectImport()
    {
        var diagnostics = CompileCheck("""
            import {} from 'module-not-existed';
            import 'side-effect-missing';
            export const value = 1;
            """ + "\n");

        Assert.Contains(diagnostics, static diagnostic =>
            diagnostic.Code == 2307 && diagnostic.Message.Contains("module-not-existed", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static diagnostic =>
            diagnostic.Code == 2882 && diagnostic.Message.Contains("side-effect-missing", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, static diagnostic =>
            diagnostic.Code == 2882 && diagnostic.Message.Contains("module-not-existed", StringComparison.Ordinal));
    }

    private static (int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2018",
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["noUncheckedSideEffectImports"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-empty-import-clause", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .Select(static diagnostic => (diagnostic.Code, diagnostic.Message))
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
