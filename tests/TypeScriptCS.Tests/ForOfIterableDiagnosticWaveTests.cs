using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ForOfIterableDiagnosticWaveTests
{
    [Fact]
    public void ReportsNonIterablePrimitiveForOfOperand()
    {
        var diagnostics = CompileCheck("""
            for (const value of 0) { void value; }
            for (const value of true) { void value; }
            """);

        Assert.Equal([2488, 2488], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal("Type '0' must have a '[Symbol.iterator]()' method that returns an iterator.", diagnostics[0].Message);
    }

    [Fact]
    public void AcceptsStringLiteralAndArrayForOfOperands()
    {
        var diagnostics = CompileCheck("""
            for (const ch of "ab") { ch.toUpperCase(); }
            for (const n of [1, 2, 3]) { const x: number = n; void x; }
            """);

        Assert.Empty(diagnostics);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2015", sortByFile: false);
}
