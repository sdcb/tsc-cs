using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NonNullableInferenceWave7Tests
{
    [Fact]
    public void InfersNullableArgumentBeforeApplyingNonNullableReturnMetadata()
    {
        const string source = """
            interface Box<T> { v: T }
            declare function fromNullable<A>(a: A): Box<NonNullable<A>>;
            declare const value: string | null | undefined;
            const text: Box<string> = fromNullable(value);
            const nullable: Box<string> = fromNullable(null as string | null);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void RejectsWrongInferredNonNullableResult()
    {
        const string source = """
            interface Box<T> { v: T }
            declare function fromNullable<A>(a: A): Box<NonNullable<A>>;
            declare const value: number | null;
            const wrong: Box<string> = fromNullable(value);
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Box<number>", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-nonnullable-inference-wave7", Guid.NewGuid().ToString("N"));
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
