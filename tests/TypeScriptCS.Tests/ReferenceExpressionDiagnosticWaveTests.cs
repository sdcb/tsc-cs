using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ReferenceExpressionDiagnosticWaveTests
{
    [Fact]
    public void ReportsInvalidAssignmentReferenceWithoutAssignabilityCascade()
    {
        var diagnostics = CompileCheck("""
            (foo()) = bar;
            """);

        Assert.Equal([2364, 2304, 2304], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal("The left-hand side of an assignment expression must be a variable or a property access.", diagnostics[0].Message);
    }

    [Fact]
    public void ReportsIncrementAndDecrementOperandsThatAreNotReferences()
    {
        var diagnostics = CompileCheck("""
            var x = 0;
            1++;
            (1)--;
            ++(1);
            (1 + 2)++;
            x++;
            (x)--;
            x[x++]++;
            """);

        Assert.Equal([2357, 2357, 2357, 2357], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(
            "The operand of an increment or decrement operator must be a variable or a property access.",
            diagnostic.Message));
    }

    [Fact]
    public void RejectsOptionalChainAssignmentTargets()
    {
        var diagnostics = CompileCheck("""
            declare let target: { value: number } | undefined;
            target?.value = 1;
            target?.value++;
            """);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == 2779);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == 2777);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code == 2322);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-reference-expression", Guid.NewGuid().ToString("N"));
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
