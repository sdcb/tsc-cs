using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class VoidFunctionReturnInferenceWaveTests
{
    [Fact]
    public void InfersVoidForFunctionsWithoutReturnValues()
    {
        var diagnostics = CompileCheck("""
            const empty = function () {};
            const bare = function () { return; };
            const undefinedValue = function () { return undefined; };
            const okEmpty: () => void = empty;
            const okBare: () => void = bare;
            const okUndefined: () => undefined = undefinedValue;
            const bad: () => number = empty;
            void okEmpty; void okBare; void okUndefined; void bad;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type '() => void' is not assignable to type '() => number'.", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("Type 'void' is not assignable to type 'number'.", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsCallableToConstructableMismatchChain()
    {
        var diagnostics = CompileCheck("""
            function factory(): { new (): number } {
                return function () { return; };
            }
            void factory;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal(
            "Type '() => void' is not assignable to type 'new () => number'.\n" +
            "  Type '() => void' provides no match for the signature 'new (): number'.",
            diagnostic.Message);
    }

    [Fact]
    public void MixedBareReturnIncludesUndefinedInInferredUnion()
    {
        var diagnostics = CompileCheck("""
            const mixed = function (flag: boolean) {
                if (flag) return 1;
                return;
            };
            const result = mixed(true);
            const ok: number | undefined = result;
            void ok;
            """);

        Assert.Empty(diagnostics);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-void-return-inference", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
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
