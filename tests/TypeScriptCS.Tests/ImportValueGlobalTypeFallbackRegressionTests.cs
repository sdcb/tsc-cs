using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ImportValueGlobalTypeFallbackRegressionTests
{
    [Fact]
    public void ValueOnlyImportFallsBackToGlobalType()
    {
        var diagnostics = Compile(
            ["es2022", "dom"],
            ("a.ts", "export const Text = Symbol('Text');"),
            ("b.ts", "import { Text } from './a'; declare const node: Node; const text = node as Text; void Text; void text;"));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ValueOnlyImportWithoutGlobalTypeStillReportsTS2749()
    {
        var diagnostics = Compile(
            ["es2022"],
            ("a.ts", "export const NotAType = Symbol('NotAType');"),
            ("b.ts", "import { NotAType } from './a'; declare const value: NotAType; void NotAType; void value;"));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2749, diagnostic.Code);
        Assert.Contains("'NotAType' refers to a value", diagnostic.Message, StringComparison.Ordinal);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> Compile(
        string[] lib,
        params (string Path, string Content)[] files)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["lib"] = lib,
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-import-global-type", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var file in files)
            {
                File.WriteAllText(Path.Combine(directory, file.Path), file.Content);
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
            System.IO.Directory.Delete(directory, recursive: true);
        }
    }
}
