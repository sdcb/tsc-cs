using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FloatingUiMethodBodyWaveTests
{
    [Fact]
    public void ContextualObjectMethodSeesLocalConstDeclarations()
    {
        const string source = """
            type Result = { a: number };
            type Context = { fn: (value: number) => Result };
            const value: Context = {
              fn(value) {
                const a = value + 1;
                return { a };
              },
            };
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ContextualObjectMethodDestructuringDefaultsStripUndefined()
    {
        const string source = """
            type Options = { a?: boolean; b?: number };
            type Context = { fn: (options: Options) => { a: boolean; b: number } };
            const value: Context = {
              fn({ a = false, b = 1 }) {
                return { a, b };
              },
            };
            """;

        Assert.Empty(CompileCheck(source, exactOptionalPropertyTypes: true));
    }

    [Fact]
    public void ConditionalEarlyReturnKeepsFollowingLocalsVisible()
    {
        const string source = """
            type Context = { fn: (input: string | undefined) => { a: number } };
            const value: Context = {
              fn(input) {
                if (input == null) {
                  return { a: 0 };
                }
                const a = input.length;
                return { a };
              },
            };
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void AsyncObjectMethodAwaitsAndReturnsContextualPromise()
    {
        const string source = """
            type MiddlewareReturn = {
              x?: number | undefined;
              reset?: boolean | undefined;
              data?: { [key: string]: any } | undefined;
            };
            type Middleware = {
              fn: (state: { x: number }) => MiddlewareReturn | Promise<MiddlewareReturn>;
            };
            const middleware: Middleware = {
              async fn(state) {
                const axis = 'x' as 'x' | 'y';
                const offset = 1;
                return {
                  [axis]: state.x + offset,
                  reset: true,
                };
              },
            };

            type AsyncContext = { fn: (value: number) => Promise<number> };
            const asyncValue: AsyncContext = {
              async fn(value) {
                const result = await Promise.resolve(value);
                return result + 1;
              },
            };
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void KeepsMethodBodyErrorsAndControlFlowMismatches()
    {
        const string source = """
            type Result = { a: number };
            type Context = { fn: (value: number) => Result };
            const inferred: Context = {
              fn(value) {
                const a: number = 'bad';
                return { a };
              },
            };
            const annotated: Context = {
              fn(value): Result {
                const a: number = 'bad';
                return { a };
              },
            };
            const mismatch: Context = {
              fn(value) {
                return { a: 'bad' };
              },
            };
            const missing: Context = {
              fn(value): Result {
                if (value > 0) {
                  return { a: 1 };
                }
              },
            };
            """;

        Assert.Equal(
            [(5, 11, 2322), (11, 11, 2322), (16, 3, 2322), (21, 14, 2366)],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool exactOptionalPropertyTypes = true)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["exactOptionalPropertyTypes"] = exactOptionalPropertyTypes,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-floating-methodbody-wave", Guid.NewGuid().ToString("N"));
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
