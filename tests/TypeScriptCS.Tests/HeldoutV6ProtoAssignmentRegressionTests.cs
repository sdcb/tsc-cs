using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6ProtoAssignmentRegressionTests
{
    [Fact]
    public void ScriptNumberInterfaceMergesWithLibraryPrototypeAndKeepsExplicitMembers()
    {
        var diagnostics = CompileCheck("""
            interface Number extends Comparable<number> {
                compareTo(other: number);
            }

            Number.prototype.compareTo = function (other: number) {
                return this.valueOf() == other;
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((1, 26, 2304), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Cannot find name 'Comparable'.", diagnostic.Message);
    }

    [Fact]
    public void ScriptNumberInterfaceSeesBothLibraryAndAugmentedMembers()
    {
        var diagnostics = CompileCheck("""
            interface Number {
                compareTo(other: number): boolean;
            }

            declare const value: Number;
            const numeric: number = value.valueOf();
            const compared: boolean = Number.prototype.compareTo(1);
            void numeric;
            void compared;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ModuleLocalNumberInterfaceDoesNotAugmentLibraryPrototype()
    {
        var diagnostics = CompileCheck("""
            export {};
            interface Number {
                compareTo(other: number): boolean;
            }

            Number.prototype.compareTo = function (other: number) {
                return this.valueOf() == other;
            };
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((6, 18, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'compareTo' does not exist on type 'Number'.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = false,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-heldout-v6-proto-assignment",
            Guid.NewGuid().ToString("N"));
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

