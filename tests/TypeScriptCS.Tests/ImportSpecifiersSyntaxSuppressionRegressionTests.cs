using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ImportSpecifiersSyntaxSuppressionRegressionTests
{
    [Fact]
    public void SyntaxErrorInAnotherFileSuppressesTypeOnlyImportValueUse()
    {
        var diagnostics = Compile(
            ("mod.ts", "export type T = number;\nconst broken = ;\n"),
            ("good.ts", "import type { T } from \"./mod\";\nT;\n"));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(1109, diagnostic.Code);
        Assert.Equal("mod.ts", Path.GetFileName(diagnostic.FilePath));
        Assert.DoesNotContain(diagnostics, static item => item.Code == 1361);
    }

    [Fact]
    public void TypeOnlyImportStillRejectsValueUseWithoutSyntaxErrors()
    {
        var diagnostics = Compile(
            ("mod.ts", "export type T = number;\n"),
            ("good.ts", "import type { T } from \"./mod\";\nT;\n"));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(1361, diagnostic.Code);
        Assert.Equal("good.ts", Path.GetFileName(diagnostic.FilePath));
        Assert.Equal(
            "'T' cannot be used as a value because it was imported using 'import type'.",
            diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> Compile(params (string Path, string Source)[] files)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["module"] = "esnext",
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-import-specifiers-syntax", Guid.NewGuid().ToString("N"));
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
