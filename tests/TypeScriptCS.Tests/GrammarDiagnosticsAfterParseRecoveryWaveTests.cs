using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class GrammarDiagnosticsAfterParseRecoveryWaveTests
{
    [Fact]
    public void ReportsForOfTypeAnnotationAndUndefinedIterable()
    {
        var diagnostics = Compile(
            ("index.ts", """
                for (var a: number of missing) {
                }
                """));

        Assert.Equal(2, diagnostics.Count);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == 2483);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == 2304 && diagnostic.Message.Contains("'missing'", StringComparison.Ordinal));
    }

    [Fact]
    public void KeepsModuleResolutionDiagnosticsWhenAnotherFileHasSyntaxErrors()
    {
        var diagnostics = Compile(
            ("index.ts", """
                import value from "./missing";
                const broken: = value;
                """));

        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code is 1003 or 1110);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == 2307 && diagnostic.Message.Contains("'./missing'", StringComparison.Ordinal));
    }

    [Fact]
    public void ReportsNamespaceDefaultExportAndSpellingSuggestion()
    {
        var diagnostics = Compile(
            ("index.ts", """
                namespace Foo {
                  export default foo;
                }
                namespace Bar {
                  export default bar;
                }
                """));

        Assert.Equal([1319, 2552, 1319, 2552], diagnostics.Select(static diagnostic => diagnostic.Code));
        Assert.Equal("Cannot find name 'foo'. Did you mean 'Foo'?", diagnostics[1].Message);
        Assert.Equal("Cannot find name 'bar'. Did you mean 'Bar'?", diagnostics[3].Message);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> Compile(params (string Path, string Source)[] files)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-grammar-recovery", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, source) in files)
            {
                File.WriteAllText(Path.Combine(directory, relativePath), source);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
