using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DeclaredAndArrayMemberRegressionTests
{
    [Fact]
    public void ArrayTypesExposeObjectPrototypeMembers()
    {
        var diagnostics = CompileCheck("""
            declare const values: Array<string>;
            const constructor = values.constructor;
            const text = values.toString();
            const missing = values.notAnArrayMember;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 24, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    [Fact]
    public void AmbientNamespaceVariablesAreConsideredAssigned()
    {
        var diagnostics = CompileCheck("""
            namespace Outer {
                export interface A { foo: string; }
                namespace Inner {
                    declare var value: A;
                    var result = value.foo;
                }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ConstructorEqualityNarrowsPrimitiveAndArrayUnion()
    {
        var diagnostics = CompileCheck("""
            let value: string | number | boolean | any[] | symbol | bigint;
            if (value.constructor === String) {
                const text: string = value;
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 5, 2454), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-declared-array-regression", Guid.NewGuid().ToString("N"));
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
