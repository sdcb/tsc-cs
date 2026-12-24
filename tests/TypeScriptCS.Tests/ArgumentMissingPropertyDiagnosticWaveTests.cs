using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ArgumentMissingPropertyDiagnosticWaveTests
{
    [Fact]
    public void ReportsMissingPropertyAsPrimaryArgumentDiagnostic()
    {
        var diagnostics = CompileCheck("""
            class A<T> { private a = ''; }
            class B<T> {}
            function acceptA<T>(a: A<T>) { void a; }
            function test<T>(x: A<T> | B<T>) {
              if (x instanceof B) {
                acceptA(x);
              }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2741, diagnostic.Code);
        Assert.Equal("Property 'a' is missing in type 'B<T>' but required in type 'A<unknown>'.", diagnostic.Message);
    }

    [Fact]
    public void ReportsMultipleMissingPropertiesAsPrimaryArgumentDiagnostic()
    {
        var diagnostics = CompileCheck("""
            interface Target { a: string; b: number; }
            declare const source: {};
            declare function consume(value: Target): void;
            consume(source);
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2739, diagnostic.Code);
        Assert.Contains("a, b", diagnostic.Message, StringComparison.Ordinal);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2015", strict: null, sortByFile: false);
}
