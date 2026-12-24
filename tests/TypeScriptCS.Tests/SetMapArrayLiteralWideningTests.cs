using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SetMapArrayLiteralWideningTests
{
    [Fact]
    public void WidensArrayLiteralElementsDuringSetAndMapConstruction()
    {
        var diagnostics = CompileCheck("""
            const sides = new Set(["left", "top"]);
            sides.add("right");

            const entries = new Map([["a", 1], ["b", 2]]);
            entries.set("c", 3);

            const numbers = new Set([1, 2]);
            numbers.add(3);

            const numericKeys = new Map([[1, "a"], [2, "b"]]);
            numericKeys.set(3, "c");
            """);

        Assert.Empty(diagnostics);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["lib"] = new[] { "es2020" },
                ["module"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-set-map-literal-widening", Guid.NewGuid().ToString("N"));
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

