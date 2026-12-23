using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AwaitUnwrapWaveTests
{
    [Fact]
    public void AwaitUnwrapsPromiseTypeArgumentsWithoutLosingDiagnostics()
    {
        const string source = """
            declare const value: Promise<number>;
            declare const nested: Promise<Promise<string>>;
            async function run() {
              const number: number = await value;
              const text: string = await nested;
              const wrong: string = await value;
            }
            """;

        var diagnostics = CompileCheck(source);
        var mismatch = Assert.Single(diagnostics);
        Assert.Equal(2322, mismatch.Code);
        Assert.Contains("number", mismatch.Message);
        Assert.Contains("string", mismatch.Message);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-await-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"compilerOptions":{"target":"es2022","module":"esnext","noEmit":true,"skipDefaultLibCheck":true,"strict":true},"files":["index.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false).Diagnostics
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
