using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AllowImportingTsExtensionsWaveTests
{
    [Fact]
    public void ReportsTsExtensionImportsUnlessOptionEnabled()
    {
        var defaultDiagnostics = CompileCheck(allowImportingTsExtensions: false);
        Assert.Equal([5097, 5097], defaultDiagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(
            defaultDiagnostics,
            static diagnostic => Assert.Equal(
                "An import path can only end with a '.ts' extension when 'allowImportingTsExtensions' is enabled.",
                diagnostic.Message));

        var enabledDiagnostics = CompileCheck(allowImportingTsExtensions: true);
        Assert.DoesNotContain(enabledDiagnostics, static diagnostic => diagnostic.Code == 5097);
    }

    [Fact]
    public void DoesNotRequireOptionForTypeOnlyOrSideEffectImports()
    {
        var diagnostics = CompileCheck(
            allowImportingTsExtensions: false,
            mainSource: """
                import type { base } from "./0.ts";
                import "./0.ts";
                export const value = 1;
                """);

        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code == 5097);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(
        bool allowImportingTsExtensions,
        string? mainSource = null)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["module"] = "commonjs",
                ["experimentalDecorators"] = true,
                ["allowImportingTsExtensions"] = allowImportingTsExtensions,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "2.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-ts-extensions", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "0.ts"), "export class base {}\nexport function foo() {}\n");
            File.WriteAllText(
                Path.Combine(directory, "2.ts"),
                mainSource ?? """
                    import { base } from "./0.ts";
                    import { foo } from "./0.ts";
                    export class C extends base {
                      constructor() { super(); void foo; }
                    }
                    """);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .Where(static diagnostic => diagnostic.FilePath.EndsWith("2.ts", StringComparison.Ordinal))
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
