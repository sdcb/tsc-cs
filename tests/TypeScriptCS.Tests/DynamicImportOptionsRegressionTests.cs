using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DynamicImportOptionsRegressionTests
{
    [Fact]
    public void DynamicImportSecondArgumentChecksImportCallOptionsContract()
    {
        AssertDiagnostic(
            "import(\"./dep\", { bad: 1 });",
            2353,
            "Object literal may only specify known properties, and 'bad' does not exist in type 'ImportCallOptions'.");
        AssertDiagnostic(
            "import(\"./dep\", 123);",
            2559,
            "Type '123' has no properties in common with type 'ImportCallOptions'.");
        AssertDiagnostic(
            "import(\"./dep\", null);",
            2322,
            "Type 'null' is not assignable to type 'ImportCallOptions | undefined'.");

        Assert.Empty(Compile("import(\"./dep\", { with: { type: \"json\" } });"));
        Assert.Empty(Compile("import(\"./dep\", undefined);"));
    }

    private static void AssertDiagnostic(string source, int code, string message)
    {
        var diagnostic = Assert.Single(Compile(source));
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
    }

    private static TypeScriptCS.Diagnostics.Diagnostic[] Compile(string source)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-dynamic-import-options",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "dep.ts"), "export const x = 1;\n");
            File.WriteAllText(Path.Combine(directory, "main.ts"), source + "\n");
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["compilerOptions"] = new Dictionary<string, object?>
                    {
                        ["noEmit"] = true,
                        ["strict"] = true,
                        ["target"] = "esnext",
                        ["module"] = "esnext",
                        ["moduleResolution"] = "bundler",
                    },
                    ["files"] = new[] { "main.ts" },
                }));
            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false)
                .Diagnostics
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
