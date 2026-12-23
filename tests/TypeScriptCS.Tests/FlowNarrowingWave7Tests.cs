using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FlowNarrowingWave7Tests
{
    [Fact]
    public void NarrowsInstanceofAliasInBothConditionalBranches()
    {
        const string source = """
            class ZodType {}
            function tuple(_paramsOrRest?: string | ZodType) {
              const hasRest = _paramsOrRest instanceof ZodType;
              const rest = hasRest ? _paramsOrRest : null;
              const accepted: ZodType | null = rest;
              return accepted;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NarrowsNegatedDisjunctionAliasOnEarlyReturnPath()
    {
        const string source = """
            interface ParsePayload { value: unknown; issues: unknown[] }
            declare function handle(left: ParsePayload, right: ParsePayload): number;
            function intersection(left: ParsePayload | Promise<ParsePayload>, right: ParsePayload | Promise<ParsePayload>) {
              const async = left instanceof Promise || right instanceof Promise;
              if (async) {
                return Promise.resolve();
              }
              return handle(left, right);
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NarrowsInstanceofAfterEarlyThrow()
    {
        const string source = """
            interface ParsePayload { value: unknown; issues: unknown[] }
            declare function run(): ParsePayload | Promise<ParsePayload>;
            function parse() {
              const result = run();
              if (result instanceof Promise) {
                throw new Error("async");
              }
              return result.issues;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-flow-narrowing-wave7", Guid.NewGuid().ToString("N"));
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
