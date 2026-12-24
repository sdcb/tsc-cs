using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class LegacyParameterDecoratorDiagnosticsWaveTests
{
    [Fact]
    public void ReportsUndefinedPropertyKeyForConstructorParameterDecorator()
    {
        const string source = """
            declare function foo(target: Object, propertyKey: string | symbol, parameterIndex: number): void;
            class C {
                constructor(@foo prop: any) {}
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 18, 1239), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Unable to resolve signature of parameter decorator when called as an expression.\n" +
            "  Argument of type 'undefined' is not assignable to parameter of type 'string | symbol'.",
            diagnostic.Message);
    }

    [Fact]
    public void AcceptsConstructorParameterDecoratorThatAllowsUndefinedPropertyKey()
    {
        const string source = """
            declare function foo(target: Object, propertyKey: string | symbol | undefined, parameterIndex: number): void;
            declare function rest(...args: any[]): void;
            class C {
                constructor(@foo first: any, @rest second: any) {}
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["module"] = "commonjs",
                ["experimentalDecorators"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-legacy-parameter-decorator", Guid.NewGuid().ToString("N"));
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
