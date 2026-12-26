using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ProjectLoaderNulPathRegressionTests
{
    [Fact]
    public void JsonEscapedNulOutDirDoesNotCrashNoEmitProject()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-tests",
            "nul-outdir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """
                {
                  "compilerOptions": {
                    "outDir": "bad\u0000dir",
                    "noEmit": true
                  },
                  "files": ["main.ts"]
                }
                """);
            File.WriteAllText(Path.Combine(directory, "main.ts"), "export const x = 1;");

            var result = Compiler.CompileProject(ProjectLoader.Load(directory));

            Assert.Empty(result.Diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ValidOutDirStillLoadsNoEmitProject()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-tests",
            "valid-outdir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """
                {
                  "compilerOptions": {
                    "outDir": "dist",
                    "noEmit": true
                  },
                  "files": ["main.ts"]
                }
                """);
            File.WriteAllText(Path.Combine(directory, "main.ts"), "export const x = 1;");

            var result = Compiler.CompileProject(ProjectLoader.Load(directory));

            Assert.Empty(result.Diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
