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

    [Fact]
    public void JsonEscapedNulConfigPathsReportDiagnosticsWithoutCrash()
    {
        var rootDir = CompileProject("""
            {"compilerOptions":{"rootDir":"bad\u0000dir","noEmit":true},"files":["main.ts"]}
            """);
        var rootDiagnostic = Assert.Single(rootDir.Diagnostics, static diagnostic => diagnostic.Code == 6059);
        Assert.Contains("bad\0dir", rootDiagnostic.Message, StringComparison.Ordinal);

        var extends = LoadProject("""
            {"extends":"./base\u0000.json","compilerOptions":{"noEmit":true},"files":["main.ts"]}
            """);
        var extendsDiagnostic = Assert.Single(extends.ConfigDiagnostics, static diagnostic => diagnostic.Code == 5083);
        Assert.Contains("base\0.json", extendsDiagnostic.Message, StringComparison.Ordinal);

        var files = LoadProject("""
            {"compilerOptions":{"noEmit":true},"files":["main\u0000.ts"]}
            """);
        var fileDiagnostic = Assert.Single(files.ConfigDiagnostics, static diagnostic => diagnostic.Code == 6053);
        Assert.Contains("main\0.ts", fileDiagnostic.Message, StringComparison.Ordinal);

        var include = LoadProject("""
            {"compilerOptions":{"noEmit":true},"include":["main\u0000.ts"]}
            """);
        Assert.Contains(include.ConfigDiagnostics, static diagnostic => diagnostic.Code == 18003);
    }

    [Fact]
    public void JsonEscapedNulEmitPathsReportTs5033AndContinueWritableOutputs()
    {
        var outDirectory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-tests",
            "nul-out-emit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDirectory);
        try
        {
            File.WriteAllText(
                Path.Combine(outDirectory, "tsconfig.json"),
                """{"compilerOptions":{"outDir":"bad\u0000dir"},"files":["main.ts"]}""");
            File.WriteAllText(Path.Combine(outDirectory, "main.ts"), "export const x = 1;\n");

            var result = Compiler.CompileProject(ProjectLoader.Load(outDirectory));

            var diagnostic = Assert.Single(result.Diagnostics, static diagnostic => diagnostic.Code == 5033);
            Assert.Contains("invalid argument", diagnostic.Message, StringComparison.Ordinal);
            Assert.Empty(result.EmittedFiles);
        }
        finally
        {
            Directory.Delete(outDirectory, recursive: true);
        }

        var declarationDirectory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-tests",
            "nul-declaration-emit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(declarationDirectory);
        try
        {
            File.WriteAllText(
                Path.Combine(declarationDirectory, "tsconfig.json"),
                """{"compilerOptions":{"outDir":"dist","declaration":true,"declarationDir":"bad\u0000dir"},"files":["main.ts"]}""");
            File.WriteAllText(Path.Combine(declarationDirectory, "main.ts"), "export const x = 1;\n");

            var result = Compiler.CompileProject(ProjectLoader.Load(declarationDirectory));

            Assert.Single(result.Diagnostics, static diagnostic => diagnostic.Code == 5033);
            Assert.True(File.Exists(Path.Combine(declarationDirectory, "dist", "main.js")));
        }
        finally
        {
            Directory.Delete(declarationDirectory, recursive: true);
        }
    }

    [Fact]
    public void JsonEscapedNulRootDirStillEmitsWritableOutput()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-tests",
            "nul-root-emit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """{"compilerOptions":{"rootDir":"bad\u0000dir","target":"esnext","module":"esnext"},"files":["main.ts"]}""");
            File.WriteAllText(Path.Combine(directory, "main.ts"), "export const x = 1;\n");

            var result = Compiler.CompileProject(ProjectLoader.Load(directory));

            Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 6059);
            Assert.True(File.Exists(Path.Combine(directory, "main.js")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static CompilerProject LoadProject(string config)
    {
        var directory = CreateProject(config);
        try
        {
            return ProjectLoader.Load(directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static CompilationResult CompileProject(string config)
    {
        var directory = CreateProject(config);
        try
        {
            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateProject(string config)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-tests",
            "nul-config-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
        File.WriteAllText(Path.Combine(directory, "main.ts"), "export const x = 1;\n");
        return directory;
    }
}
