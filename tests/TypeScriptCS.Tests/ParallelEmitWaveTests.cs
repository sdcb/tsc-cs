using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ParallelEmitWaveTests
{
    [Fact]
    public void EmitsManyFilesWithDeterministicOrderAndCompleteArtifacts()
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-parallel-emit", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        try
        {
            var files = Enumerable.Range(0, 12).Select(index => $"src/f{index:00}.ts").Append("src/data.json").ToArray();
            var config = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = new Dictionary<string, object?>
                {
                    ["target"] = "es2022",
                    ["module"] = "commonjs",
                    ["rootDir"] = "src",
                    ["outDir"] = "out",
                    ["sourceMap"] = true,
                    ["declaration"] = true,
                    ["declarationMap"] = true,
                    ["resolveJsonModule"] = true,
                    ["strict"] = true,
                    ["skipLibCheck"] = true,
                    ["types"] = Array.Empty<string>(),
                },
                ["files"] = files,
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            for (var index = 0; index < 12; index++)
            {
                File.WriteAllText(
                    Path.Combine(directory, "src", $"f{index:00}.ts"),
                    $"export const value{index:00} = {index};\n");
            }

            File.WriteAllText(Path.Combine(directory, "src", "data.json"), "{\"value\":1}");

            var project = ProjectLoader.Load(directory);
            var first = Compiler.CompileProject(project);
            Assert.False(first.HasErrors, string.Join(Environment.NewLine, first.Diagnostics.Select(static diagnostic => diagnostic.Message)));

            var expected = new List<string>();
            for (var index = 0; index < 12; index++)
            {
                var baseName = $"f{index:00}";
                expected.Add(Path.Combine(directory, "out", baseName + ".js"));
                expected.Add(Path.Combine(directory, "out", baseName + ".js.map"));
                expected.Add(Path.Combine(directory, "out", baseName + ".d.ts"));
                expected.Add(Path.Combine(directory, "out", baseName + ".d.ts.map"));
            }

            expected.Add(Path.Combine(directory, "out", "data.json"));
            Assert.Equal(expected.Order(StringComparer.Ordinal), first.EmittedFiles.Order(StringComparer.Ordinal));
            Assert.Equal(first.EmittedFiles.Count, first.EmittedFiles.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            foreach (var path in expected)
            {
                Assert.True(File.Exists(path), path);
                if (path.EndsWith(".map", StringComparison.Ordinal))
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(path));
                    Assert.Equal(3, document.RootElement.GetProperty("version").GetInt32());
                }
            }

            Assert.EndsWith("\n", File.ReadAllText(expected[^1]));

            var second = Compiler.CompileProject(ProjectLoader.Load(directory));
            Assert.Equal(first.EmittedFiles, second.EmittedFiles);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
