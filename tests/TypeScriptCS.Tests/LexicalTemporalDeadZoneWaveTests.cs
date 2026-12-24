using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class LexicalTemporalDeadZoneWaveTests
{
    [Fact]
    public void ReportsImmediateBlockScopedUseBeforeDeclaration()
    {
        var diagnostics = CompileCheck("""
            interface Foo { bar: any; }
            const bar: { [id: string]: number } = {};
            const callback = (foo: Foo) => {
                bar[id]++;
                const id = foo.bar;
            };
            void callback;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2448, diagnostic.Code);
        Assert.Equal("Block-scoped variable 'id' used before its declaration.", diagnostic.Message);
    }

    [Fact]
    public void AllowsForwardReferenceFromDeferredClosure()
    {
        var diagnostics = CompileCheck("""
            const read = () => value;
            const value = 1;
            void read;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsLexicalUseBeforeDeclarationInNestedEagerBlock()
    {
        var diagnostics = CompileCheck("""
            function f() {
                {
                    value;
                }
                const value = 1;
                return value;
            }
            void f;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2448, diagnostic.Code);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-lexical-tdz", Guid.NewGuid().ToString("N"));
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
