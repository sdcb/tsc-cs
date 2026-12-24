using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5SyntaxGrammarRegressionTests
{
    [Fact]
    public void ReportsUnparenthesizedNullishCoalescingMixedWithLogicalOperators()
    {
        var diagnostics = CompileCheck("""
            declare const a: string | undefined;
            declare const b: string | undefined;
            declare const c: string | undefined;

            a ?? b || c;
            a || b ?? c;
            a ?? b && c;
            a && b ?? c;

            a ?? (b || c);
            (a ?? b) || c;
            (a || b) ?? c;
            a || (b ?? c);
            a ?? (b && c);
            (a ?? b) && c;
            (a && b) ?? c;
            a && (b ?? c);
            """);

        Assert.Equal(
            [(5, 1, 5076), (6, 1, 5076), (7, 6, 5076), (8, 1, 5076)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            [
                "'??' and '||' operations cannot be mixed without parentheses.",
                "'||' and '??' operations cannot be mixed without parentheses.",
                "'??' and '&&' operations cannot be mixed without parentheses.",
                "'&&' and '??' operations cannot be mixed without parentheses.",
            ],
            diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
    }

    [Fact]
    public void ReportsVoidTruthinessOnLogicalAndUnaryNotOperands()
    {
        var diagnostics = CompileCheck("""
            declare function f(): void;
            const a = f() && 1;
            const b = f() || 1;
            const c = !f();
            """);

        Assert.Equal(
            [(2, 11, 1345), (3, 11, 1345), (4, 12, 1345)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal("An expression of type 'void' cannot be tested for truthiness.", diagnostic.Message));
    }

    [Fact]
    public void ReportsLiteralNullArithmeticOperandsWithDedicatedValueDiagnostic()
    {
        var diagnostics = CompileCheck("""
            declare const a: number;
            const left = null ** a;
            const right = a ** null;
            """, strict: true);

        Assert.Equal(
            [(2, 14, 18050), (3, 20, 18050)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal("The value 'null' cannot be used here.", diagnostic.Message));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool strict = false)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = strict,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
                ["noEmit"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-syntax-grammar", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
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
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
