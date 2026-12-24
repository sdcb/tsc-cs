using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class WorkMetricsTests
{
    [Fact]
    public void CountsModulesStatementsSymbolsDiagnosticsAndEmittedFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """{"compilerOptions":{"target":"es2022","noEmit":true,"skipLibCheck":true},"files":["index.ts"]}""");
            File.WriteAllText(
                Path.Combine(directory, "index.ts"),
                "interface Box { value: string; }\ndeclare const item: Box;\n");

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var metrics = CompilationWorkMetrics.FromResult(result);

            Assert.Equal(1, metrics.Modules);
            Assert.Equal(2, metrics.TopLevelStatements);
            Assert.True(metrics.TypeSymbols >= 1);
            Assert.True(metrics.ValueSymbols >= 1);
            Assert.Equal(0, metrics.Diagnostics);
            Assert.Equal(0, metrics.EmittedFiles);
            Assert.StartsWith("work modules=1 ", metrics.Format(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
