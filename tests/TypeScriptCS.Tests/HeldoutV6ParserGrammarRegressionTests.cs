using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6ParserGrammarRegressionTests
{
    [Fact]
    public void ReportsModifierOnExportAssignment()
    {
        var diagnostics = CompileCheck("""
            var x;
            export declare export = x;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 1, 1120), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("An export assignment cannot have modifiers.", diagnostic.Message);
    }

    [Fact]
    public void ReportsDuplicateExtendsClauseAndAcceptsSingleClause()
    {
        var diagnostics = CompileCheck("""
            class C {}
            class D extends C extends C {}
            class E extends C implements C {}
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 19, 1172), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("'extends' clause already seen.", diagnostic.Message);
    }

    [Fact]
    public void ReportsExpressionExpectedForIncompleteTaggedTemplateSubstitution()
    {
        var diagnostics = CompileCheck("""
            function f(x: TemplateStringsArray, y: string, z: string) {
            }

            // Incomplete call, not enough parameters.
            f `123qdawdrqw${ 1 }${
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((5, 23, 1109), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Expression expected.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v6-parser-grammar", Guid.NewGuid().ToString("N"));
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
