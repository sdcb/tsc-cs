using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DecoratorSemanticWaveTests
{
    [Fact]
    public void ReportsClassDecoratorArityErrors()
    {
        var diagnostics = CompileCheck("""
            @(() => {})
            @((a: any) => {})
            @((a: any, b: any) => {})
            @((a: any, b: any, c: any) => {})
            @((a: any, b: any, c: any, ...d: any[]) => {})
            class C1 {}
            """);

        Assert.Equal(
            [(1, 2, 1238), (4, 1, 1238), (5, 1, 1238)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Unable to resolve signature of class decorator when called as an expression.\n" +
            "  The runtime will invoke the decorator with 2 arguments, but the decorator expects 0.",
            diagnostics[0].Message);
        Assert.Contains("but the decorator expects 3.", diagnostics[1].Message);
        Assert.Contains("but the decorator expects at least 3.", diagnostics[2].Message);
    }

    [Fact]
    public void AcceptsPrivateStaticFieldAccessThroughThisInStaticBlock()
    {
        var diagnostics = CompileCheck("""
            declare let dec: any;

            @dec
            class D {
                static #field1 = 0;
                static {
                    this.#field1;
                    this.#field1 = 1;
                }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PreservesGenericEnvironmentAndReturnContextInNestedFunctions()
    {
        var diagnostics = CompileCheck("""
            export {};
            function boundMethodLogger<This, Args extends any[], Return>(source: string, bound = true) {
                return function loggedDecorator(
                    target: (this: This, ...args: Args) => Return,
                    context: ClassMethodDecoratorContext<This, (this: This, ...args: Args) => Return>
                ): ((this: This, ...args: Args) => Return) {
                    return function (this, ...args) {
                        return target.apply(this, args);
                    };
                };
            }
            """);

        Assert.Empty(diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        using var project = TemporaryProject.Create(config, ("index.ts", source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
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

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-decorator-semantic-wave", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
