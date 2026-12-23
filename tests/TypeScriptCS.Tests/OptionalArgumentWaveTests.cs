using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class OptionalArgumentWaveTests
{
    [Fact]
    public void AcceptsUnionWithUndefinedForOptionalObjectAndFunctionParameters()
    {
        const string source = """
            interface Options { value: number }
            declare function takeOptions(options?: Options): void;
            declare function takeCallback(callback?: () => void): void;
            declare const maybeOptions: Options | undefined;
            declare const maybeCallback: (() => void) | undefined;
            takeOptions(maybeOptions);
            takeCallback(maybeCallback);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void RejectsPresentUnionMemberIncompatibleWithOptionalParameter()
    {
        const string source = """
            declare function takeOptions(options?: { value: number }): void;
            declare const wrong: { value: string } | { value: number } | undefined;
            takeOptions(wrong);
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2345, diagnostic.Code);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-optional-arguments", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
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

