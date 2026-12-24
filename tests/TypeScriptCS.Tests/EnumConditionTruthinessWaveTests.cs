using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class EnumConditionTruthinessWaveTests
{
    [Fact]
    public void ReportsConstantEnumConditionsInConditionalAndIfExpressions()
    {
        var diagnostics = CompileCheck("""
            enum Nums { Zero = 0, One = 1 }
            const a = Nums.Zero ? "a" : "b";
            const b = Nums.One ? "a" : "b";
            if (Nums.Zero) { Nums; } else { Nums; }
            if (Nums.One) { Nums; } else { Nums; }

            enum Strs { Empty = "", A = "A" }
            const c = Strs.Empty ? "a" : "b";
            const d = Strs.A ? "a" : "b";
            if (Strs.Empty) { Strs; } else { Strs; }
            if (Strs.A) { Strs; } else { Strs; }
            """);

        Assert.Equal(8, diagnostics.Count);
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2845, diagnostic.Code));
        Assert.Equal(
            ["false", "true", "false", "true", "false", "true", "false", "true"],
            diagnostics.Select(static diagnostic => diagnostic.Message.Split('\'')[1]).ToArray());
    }

    [Fact]
    public void DoesNotReportUnknownEnumConditions()
    {
        var diagnostics = CompileCheck("""
            declare enum Dynamic { A }
            if (Dynamic.A) { void 0; }
            """);

        Assert.Empty(diagnostics);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2015", sortByFile: false);
}
