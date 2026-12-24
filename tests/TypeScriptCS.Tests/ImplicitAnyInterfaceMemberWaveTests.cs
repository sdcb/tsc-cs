using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ImplicitAnyInterfaceMemberWaveTests
{
    [Fact]
    public void ReportsUntypedInterfacePropertyUnderStrictChecking()
    {
        const string source = """
            declare namespace JSX {
              interface ElementAttributesProperty {
                props;
                typed: string;
              }
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 5, 7008), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Member 'props' implicitly has an 'any' type.", diagnostic.Message);
    }

    [Fact]
    public void DoesNotReportUntypedInterfacePropertyWithoutNoImplicitAny()
    {
        const string source = """
            interface Shape { value; }
            """;

        Assert.Empty(CompileCheck(source, strict: false));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool strict = true)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = strict,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.d.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-implicit-any-interface", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.d.ts"), source);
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
