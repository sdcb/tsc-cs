using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class EnumConditionTruthinessWaveTests
{
    [Fact]
    public void ReportsConstantEnumConditionsInConditionalAndIfExpressions()
    {
        var diagnostics = CompileCheck("""
            enum Nums { Zero = 0, One = 1 }
            const a = Nums.Zero ? "a" : "b";
            const b = Nums.One ? "a" : "b";
            if (Nums.Zero) { Nums; } else { Nums; }
            if (Nums.One) { Nums; } else { Nums; }

            enum Strs { Empty = "", A = "A" }
            const c = Strs.Empty ? "a" : "b";
            const d = Strs.A ? "a" : "b";
            if (Strs.Empty) { Strs; } else { Strs; }
            if (Strs.A) { Strs; } else { Strs; }
            """);

        Assert.Equal(8, diagnostics.Count);
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2845, diagnostic.Code));
        Assert.Equal(
            ["false", "true", "false", "true", "false", "true", "false", "true"],
            diagnostics.Select(static diagnostic => diagnostic.Message.Split('\'')[1]).ToArray());
    }

    [Fact]
    public void DoesNotReportUnknownEnumConditions()
    {
        var diagnostics = CompileCheck("""
            declare enum Dynamic { A }
            if (Dynamic.A) { void 0; }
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
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-enum-condition", Guid.NewGuid().ToString("N"));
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
