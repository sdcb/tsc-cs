using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SemanticCliExitCodeTests
{
    [Fact]
    public void MapsDiagnosticsAndNoEmitOnErrorToMeasuredOracleExitCodes()
    {
        Assert.Equal(1, CompilerExitCodes.UsageOrConfigurationError);

        using var failing = TemporaryProject.Create(
            ("noEmit", """{"compilerOptions":{"noEmit":true},"files":["index.ts"]}"""),
            ("noEmitOnError", """{"compilerOptions":{"noEmitOnError":true,"outDir":"out"},"files":["index.ts"]}"""),
            ("both", """{"compilerOptions":{"noEmit":true,"noEmitOnError":true},"files":["index.ts"]}"""),
            ("clean", """{"compilerOptions":{"noEmit":true},"files":["index.ts"]}"""));
        foreach (var directory in new[] { "noEmit", "noEmitOnError", "both", "clean" })
        {
            File.WriteAllText(
                Path.Combine(failing.Directory, directory, "index.ts"),
                directory == "clean"
                    ? "export const value: number = 1;\n"
                    : "export const value: number = 'wrong';\n");
        }

        var noEmitProject = ProjectLoader.Load(Path.Combine(failing.Directory, "noEmit"));
        var noEmitResult = Compiler.CompileProject(noEmitProject);
        Assert.True(noEmitResult.HasErrors);
        Assert.Equal(CompilerExitCodes.Diagnostics, CompilerExitCodes.FromResult(noEmitResult, noEmitProject.Options));
        Assert.Equal(CompilerExitCodes.Diagnostics, CompilerExitCodes.FromResult(noEmitResult, noEmitProject.Options, emitRequested: false));

        var noEmitOnErrorProject = ProjectLoader.Load(Path.Combine(failing.Directory, "noEmitOnError"));
        var noEmitOnErrorResult = Compiler.CompileProject(noEmitOnErrorProject);
        Assert.True(noEmitOnErrorResult.HasErrors);
        Assert.Empty(noEmitOnErrorResult.EmittedFiles);
        Assert.Equal(CompilerExitCodes.DiagnosticsSuppressedOutput, CompilerExitCodes.FromResult(noEmitOnErrorResult, noEmitOnErrorProject.Options));
        Assert.Equal(CompilerExitCodes.Diagnostics, CompilerExitCodes.FromResult(noEmitOnErrorResult, noEmitOnErrorProject.Options, emitRequested: false));

        var bothProject = ProjectLoader.Load(Path.Combine(failing.Directory, "both"));
        var bothResult = Compiler.CompileProject(bothProject);
        Assert.Equal(CompilerExitCodes.Diagnostics, CompilerExitCodes.FromResult(bothResult, bothProject.Options));

        var cleanProject = ProjectLoader.Load(Path.Combine(failing.Directory, "clean"));
        var cleanResult = Compiler.CompileProject(cleanProject);
        Assert.False(cleanResult.HasErrors);
        Assert.Equal(CompilerExitCodes.Success, CompilerExitCodes.FromResult(cleanResult, cleanProject.Options));
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(params (string Directory, string Config)[] projects)
        {
            var root = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(root);
            foreach (var (directory, config) in projects)
            {
                var fullPath = Path.Combine(root, directory);
                System.IO.Directory.CreateDirectory(fullPath);
                File.WriteAllText(Path.Combine(fullPath, "tsconfig.json"), config);
            }

            return new TemporaryProject(root);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
