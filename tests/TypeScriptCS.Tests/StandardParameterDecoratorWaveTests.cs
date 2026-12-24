using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class StandardParameterDecoratorWaveTests
{
    [Fact]
    public void RejectsParameterDecoratorsWithoutExperimentalDecorators()
    {
        var diagnostics = CompileCheck("""
            declare var dec: any;
            export class C {
                @dec x: any;
                constructor(@dec x: any) {}
            }
            """, experimentalDecorators: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(1206, diagnostic.Code);
        Assert.Equal("Decorators are not valid here.", diagnostic.Message);
    }

    [Fact]
    public void AcceptsConstructorParameterDecoratorsWithExperimentalDecorators()
    {
        var diagnostics = CompileCheck("""
            declare var dec: any;
            export class C {
                @dec x: any;
                constructor(@dec x: any) {}
            }
            """, experimentalDecorators: true);

        Assert.Empty(diagnostics);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source, bool experimentalDecorators)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["module"] = "commonjs",
                ["experimentalDecorators"] = experimentalDecorators,
                ["noTypesAndSymbols"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-standard-parameter-decorator", Guid.NewGuid().ToString("N"));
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
