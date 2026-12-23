using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AsyncReturnWave4Tests
{
    [Fact]
    public void ChecksAsyncBodiesAgainstAwaitedReturnTypeAndInfersPromise()
    {
        const string source = """
            async function explicit(): Promise<number> {
              return 1;
            }
            async function inferred() {
              return 1;
            }
            const explicitPromise: Promise<number> = explicit();
            const inferredPromise: Promise<number> = inferred();
            const callback: () => Promise<number> = async () => 1;
            const nested: () => () => Promise<number> = () => async () => 1;
            async function bad(): Promise<number> {
              return "wrong";
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("string", diagnostic.Message);
        Assert.Contains("number", diagnostic.Message);
    }

    [Fact]
    public void ChecksMissingReturnInContextuallyTypedAsyncBlock()
    {
        const string source = """
            const completes: () => Promise<number> = async () => {
              const value = 1;
            };
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2355, diagnostic.Code);
    }

    [Fact]
    public void ReportsNonPromiseAsyncAnnotationAndAcceptsPromiseReturns()
    {
        const string source = """
            async function invalidAnnotation(): number {
              return 1;
            }
            async function validPromiseReturn(): Promise<number> {
              return Promise.resolve(1);
            }
            const invalidCallback: () => Promise<number> = async () => "wrong";
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([1064, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void InfersArrayReturnTypesForAsyncAndSyncFunctions()
    {
        const string source = """
            async function inferredArray() {
              return [1];
            }
            function syncArray() {
              return ["x"];
            }
            const wrongAsync: Promise<string[]> = inferredArray();
            const goodAsync: Promise<number[]> = inferredArray();
            const wrongSync: number[] = syncArray();
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-async-return-wave4", Guid.NewGuid().ToString("N"));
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


