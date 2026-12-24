using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ArgumentMissingPropertyDiagnosticWaveTests
{
    [Fact]
    public void ReportsMissingPropertyAsPrimaryArgumentDiagnostic()
    {
        var diagnostics = CompileCheck("""
            class A<T> { private a = ''; }
            class B<T> {}
            function acceptA<T>(a: A<T>) { void a; }
            function test<T>(x: A<T> | B<T>) {
              if (x instanceof B) {
                acceptA(x);
              }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2741, diagnostic.Code);
        Assert.Equal("Property 'a' is missing in type 'B<T>' but required in type 'A<unknown>'.", diagnostic.Message);
    }

    [Fact]
    public void ReportsMultipleMissingPropertiesAsPrimaryArgumentDiagnostic()
    {
        var diagnostics = CompileCheck("""
            interface Target { a: string; b: number; }
            declare const source: {};
            declare function consume(value: Target): void;
            consume(source);
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2739, diagnostic.Code);
        Assert.Contains("a, b", diagnostic.Message, StringComparison.Ordinal);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-argument-missing-property", Guid.NewGuid().ToString("N"));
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
