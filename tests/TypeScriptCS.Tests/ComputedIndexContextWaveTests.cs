using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ComputedIndexContextWaveTests
{
    [Fact]
    public void ContextualNumberIndexAcceptsNumericAndNonLiteralComputedProperties()
    {
        var diagnostics = CompileCheck("""
            interface I<T> { [n: number]: T; }
            interface J<T> { [s: string]: T; }
            declare function foo<T>(obj: I<T>): T;
            declare function g<T>(obj: J<T>): T;

            foo({
                0: () => {},
                ["hi" + "bye"]: true,
                [0 + 1]: 0,
                [+"hi"]: [0]
            });
            g({ p: "" });
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ExplicitUnknownPropertyStillReportsExcessProperty()
    {
        var diagnostics = CompileCheck("""
            interface I<T> { [n: number]: T; }
            declare function foo<T>(obj: I<T>): T;
            foo({ hibye: true });
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2353, diagnostic.Code);
        Assert.Contains("hibye", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NumericIndexChecksPropertyValueType()
    {
        var diagnostics = CompileCheck("""
            interface I { [n: number]: number; }
            const value: I = { 0: "wrong" };
            """);

        Assert.NotEmpty(diagnostics);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code is 2322 or 2353);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2015", strict: null, sortByFile: false);
}
