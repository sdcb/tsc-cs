using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ForOfIterableDiagnosticWaveTests
{
    [Fact]
    public void ReportsNonIterablePrimitiveForOfOperand()
    {
        var diagnostics = CompileCheck("""
            for (const value of 0) { void value; }
            for (const value of true) { void value; }
            """);

        Assert.Equal([2488, 2488], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal("Type '0' must have a '[Symbol.iterator]()' method that returns an iterator.", diagnostics[0].Message);
    }

    [Fact]
    public void AcceptsStringLiteralAndArrayForOfOperands()
    {
        var diagnostics = CompileCheck("""
            for (const ch of "ab") { ch.toUpperCase(); }
            for (const n of [1, 2, 3]) { const x: number = n; void x; }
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-forof-iterable", Guid.NewGuid().ToString("N"));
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
