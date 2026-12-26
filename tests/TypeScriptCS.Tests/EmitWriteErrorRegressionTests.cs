using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class EmitWriteErrorRegressionTests
{
    [Fact]
    public void EmitDirectoryCreationFailureReportsTs5033()
    {
        var directory = CreateProject("""
            {"compilerOptions":{"outDir":"out"},"files":["main.ts"]}
            """,
            ("main.ts", "export const x = 1;\n"));
        try
        {
            File.WriteAllText(Path.Combine(directory, "out"), "not a directory");

            var result = Compiler.CompileProject(ProjectLoader.Load(directory));

            var diagnostic = Assert.Single(result.Diagnostics, static diagnostic => diagnostic.Code == 5033);
            Assert.Contains("out/main.js", diagnostic.Message.Replace('\\', '/'), StringComparison.Ordinal);
            Assert.False(result.EmitSkipped);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void MultiFileEmitContinuesAfterOneArtifactWriteFailure()
    {
        var directory = CreateProject("""
            {"compilerOptions":{"outDir":"out"},"files":["a.ts","z.ts"]}
            """,
            ("a.ts", "export const a = 1;\n"),
            ("z.ts", "export const z = 2;\n"));
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, "out", "a.js"));

            var result = Compiler.CompileProject(ProjectLoader.Load(directory));

            var diagnostic = Assert.Single(result.Diagnostics, static diagnostic => diagnostic.Code == 5033);
            Assert.Contains("out/a.js", diagnostic.Message.Replace('\\', '/'), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(directory, "out", "z.js")));
            Assert.Contains(
                result.EmittedFiles,
                path => path.EndsWith(Path.Combine("out", "z.js"), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateProject(string config, params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-emit-write-errors",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
        foreach (var (relativePath, content) in files)
        {
            File.WriteAllText(Path.Combine(directory, relativePath), content);
        }

        return directory;
    }
}
