using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NestedNamespaceImportResolutionWaveTests
{
    [Fact]
    public void ReportsModuleHiddenByLocalDeclarationInsideNamespace()
    {
        var diagnostics = CompileCheck("""
            namespace Foo { export var x = "hello"; }
            namespace Bar {
              var Foo = 1;
              import F = Foo;
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2437, diagnostic.Code);
        Assert.Equal("Module 'Foo' is hidden by a local declaration with the same name.", diagnostic.Message);
    }

    [Fact]
    public void ResolvesVisibleOuterNamespacesAndReportsMissingNamespaces()
    {
        var diagnostics = CompileCheck("""
            namespace Foo { export var x = "hello"; }
            namespace Outer {
              import F = Foo;
              export const value = 1;
            }
            namespace Missing {
              import M = DoesNotExist;
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2503, diagnostic.Code);
        Assert.Equal("Cannot find namespace 'DoesNotExist'.", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["module"] = "commonjs",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-nested-namespace-import", Guid.NewGuid().ToString("N"));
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
