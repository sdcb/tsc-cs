using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NoLibAwaitPromiseRegressionTests
{
    private const string CoreGlobals = """
        interface Array<T> {}
        interface Boolean {}
        interface CallableFunction {}
        interface Function {}
        interface IArguments {}
        interface NewableFunction {}
        interface Number {}
        interface Object {}
        interface RegExp {}
        interface String {}
        """;

    [Fact]
    public void NoLibAwaitDoesNotUnwrapModuleLocalPromiseWithoutThen()
    {
        const string source = """
            interface Promise<T> { value: T; }
            declare const p: Promise<number>;
            const x: number = await p;
            export {};
            """;

        var diagnostics = Compile(source);
        var mismatch = Assert.Single(diagnostics);
        Assert.Equal(2322, mismatch.Code);
        Assert.Equal("Type 'Promise<number>' is not assignable to type 'number'.", mismatch.Message);
    }

    [Fact]
    public void NoLibAwaitStillUnwrapsStructuralThenablePromise()
    {
        const string source = """
            interface Promise<T> {
              value: T;
              then(callback: (value: T) => void): void;
            }
            declare const p: Promise<number>;
            const x: number = await p;
            export {};
            """;

        Assert.Empty(Compile(source));
    }

    private static TypeScriptCS.Diagnostics.Diagnostic[] Compile(string source)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-nolib-await",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["compilerOptions"] = new Dictionary<string, object?>
                    {
                        ["noEmit"] = true,
                        ["strict"] = true,
                        ["target"] = "es2022",
                        ["module"] = "esnext",
                        ["noLib"] = true,
                    },
                    ["files"] = new[] { "globals.d.ts", "index.ts" },
                }));
            File.WriteAllText(Path.Combine(directory, "globals.d.ts"), CoreGlobals + "\n");
            File.WriteAllText(Path.Combine(directory, "index.ts"), source + "\n");
            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false)
                .Diagnostics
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
