using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5DecoratorGrammarRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReportsDecoratorsOnTypeAliasInBothDecoratorModes(bool experimentalDecorators)
    {
        var diagnostics = CompileCheck("""
            declare function dec<T>(target: T): T;

            @dec
            type T = number;
            """, experimentalDecorators: experimentalDecorators);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 1, 1206), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Decorators are not valid here.", diagnostic.Message);
    }

    [Fact]
    public void ReportsDecoratorOnClassExpressionInLegacyDecoratorMode()
    {
        var diagnostics = CompileCheck("""
            var v = @decorate class C { static p = 1 };
            """, experimentalDecorators: true);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((1, 9, 1206), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Decorators are not valid here.", diagnostic.Message);
    }

    [Fact]
    public void AcceptsDecoratorOnClassExpressionInStandardDecoratorMode()
    {
        var diagnostics = CompileCheck("""
            declare function decorate(value: any): any;
            var v = @decorate class C { static p = 1 };
            """, experimentalDecorators: false);

        Assert.Empty(diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool experimentalDecorators)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = false,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
                ["noEmit"] = true,
                ["experimentalDecorators"] = experimentalDecorators,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-decorator-grammar", Guid.NewGuid().ToString("N"));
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
