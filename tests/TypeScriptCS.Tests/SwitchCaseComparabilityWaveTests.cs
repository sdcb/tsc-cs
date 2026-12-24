using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SwitchCaseComparabilityWaveTests
{
    [Fact]
    public void ReportsIncomparableTemplateAndPrimitiveCases()
    {
        var diagnostics = CompileCheck("""
            declare const discriminator: "abc0abc";
            switch (discriminator) {
              case "abc":
              case "123":
              case "abc0abc":
                break;
            }

            declare const value: string;
            switch (value) {
              case 1:
                break;
              case "ok":
                break;
            }
            """);

        Assert.Equal([2678, 2678, 2678], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            "Type '\"abc\"' is not comparable to type '\"abc0abc\"'.",
            diagnostics[0].Message);
    }

    [Fact]
    public void AllowsComparableLiteralUnionAndEnumCases()
    {
        Assert.Empty(CompileCheck("""
            enum Mode { A, B }
            declare const mode: Mode;
            switch (mode) {
              case Mode.A:
              case Mode.B:
                break;
            }

            declare const literal: "a" | "b";
            switch (literal) {
              case "a":
              case "b":
                break;
            }
            """));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["module"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-switch-comparability", Guid.NewGuid().ToString("N"));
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
