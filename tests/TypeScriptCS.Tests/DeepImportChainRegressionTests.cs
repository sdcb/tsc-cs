using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DeepImportChainRegressionTests
{
    [Fact]
    public void AnnotatedObjectImportChainDoesNotExhaustStack()
    {
        const int count = 128;
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        files["src/m000.ts"] = "export interface Node000 { id: number; }\nexport const node000: Node000 = { id: 0 };\n";
        for (var i = 1; i < count; i++)
        {
            var previous = i - 1;
            var name = $"Node{i:000}";
            files[$"src/m{i:000}.ts"] =
                $"import {{ node{previous:000} }} from './m{previous:000}';\n" +
                $"export interface {name} {{ id: number; previous: number; }}\n" +
                $"export const node{i:000}: {name} = {{ id: {i}, previous: node{previous:000}.id }};\n";
        }

        files["src/index.ts"] =
            $"import {{ node{count - 1:000} }} from './m{count - 1:000}';\n" +
            $"export const total: number = node{count - 1:000}.id + node{count - 1:000}.previous;\n";

        var diagnostics = Compile(files);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ImportingAnnotatedVariableStillChecksOwnerInitializer()
    {
        var diagnostics = Compile(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["src/dep.ts"] = """
                export interface Value { x: number; }
                export const value: Value = { x: "bad" };
                """,
            ["src/index.ts"] = """
                import { value } from "./dep";
                export const result: number = value.x;
                """,
        });

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("dep.ts", diagnostic.FilePath, StringComparison.OrdinalIgnoreCase);
    }

    private static TypeScriptCS.Diagnostics.Diagnostic[] Compile(
        IReadOnlyDictionary<string, string> files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-deep-import-chain",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var config = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = new Dictionary<string, object?>
                {
                    ["target"] = "es2022",
                    ["module"] = "esnext",
                    ["moduleResolution"] = "bundler",
                    ["lib"] = new[] { "es5" },
                    ["strict"] = true,
                    ["skipLibCheck"] = true,
                    ["noEmit"] = true,
                },
                ["files"] = files.Keys.OrderBy(static path => path, StringComparer.Ordinal).ToArray(),
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (path, content) in files)
            {
                var fullPath = Path.Combine(directory, path);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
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

