using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DeepParenthesisParsingWaveTests
{
    [Fact]
    public void ParsesDeepParenthesizedExpressionsWithoutStackOverflow()
    {
        var nested = new string('(', 1000) + "0" + new string(')', 1000);
        Assert.Empty(CompileCheck($"export const value = {nested};\n"));
    }

    [Fact]
    public void PreservesArrowAndOperatorSemanticsAroundParentheses()
    {
        Assert.Empty(CompileCheck("""
            const add = ((value: number): number => value + 1);
            export const result: number = ((add)(1)) * 3;
            export const arrow = (((value: number) => value * 2))(2);
            """));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-deep-parenthesis", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false).Diagnostics.ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
