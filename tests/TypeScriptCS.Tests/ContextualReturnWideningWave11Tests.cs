using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ContextualReturnWideningWave11Tests
{
    [Fact]
    public void PreservesNonFreshLiteralUnionInInferredObjectLiteralProperty()
    {
        const string source = """
            type SyncParseReturnType<T> = { status: "valid" | "dirty"; value: T } | { status: "aborted" };
            type ParseReturnType<T> = SyncParseReturnType<T> | Promise<SyncParseReturnType<T>>;
            declare const parseStatus: { value: "valid" | "dirty" };
            declare const INVALID: { status: "aborted" };
            declare function doTransform(): any;
            class Impl<T> {
              _output!: T;
              inner(): Promise<SyncParseReturnType<T>> { return null!; }
              parse(): ParseReturnType<this["_output"]> {
                return this.inner().then((base) => {
                  if (base.status === "aborted") return INVALID;
                  return Promise.resolve(doTransform()).then((result) => ({
                    status: parseStatus.value,
                    value: result,
                  }));
                });
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-contextual-widening-wave11", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
