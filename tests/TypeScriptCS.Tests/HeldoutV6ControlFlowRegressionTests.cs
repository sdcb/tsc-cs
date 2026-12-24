using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6ControlFlowRegressionTests
{
    [Fact]
    public void TypeofObjectNarrowingOfUnknownRetainsNullUntilTruthinessCheck()
    {
        var diagnostics = CompileCheck("""
            function foo(x: unknown) {
                if (typeof x === 'object') {
                    x.toString();
                }
                if (typeof x === 'object' && x) {
                    x.toString();
                }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 9, 18047), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("'x' is possibly 'null'.", diagnostic.Message);
    }

    [Fact]
    public void ClearedNullBranchRemainsExcludedFromUnknownTypeofObjectNarrowing()
    {
        var diagnostics = CompileCheck("""
            declare function recordEvery<K extends PropertyKey, T>(record: Record<K, T>): void;
            function match(value: unknown) {
                if (value === null || typeof value !== 'object' || Array.isArray(value)) {
                    return;
                }
                recordEvery(value);
            }
            function keepUndefined(value: unknown) {
                if (value !== null) {
                    const object: object = value;
                }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((10, 15, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("Type '{} | undefined' is not assignable to type 'object'.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v6-control-flow", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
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
