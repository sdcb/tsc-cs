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

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2015", sortByFile: false);
}
