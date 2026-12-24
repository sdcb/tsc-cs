using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class StringIndexSignatureErrorWaveTests
{
    [Fact]
    public void ReportsCompatibleIndexSignatureFailureChainsForGenericClass()
    {
        const string source = """
            // Derived type indexer must be subtype of base type indexer

            interface Base { foo: string; }
            interface Derived extends Base { bar: string; }
            interface Derived2 extends Derived { baz: string; }

            declare var a: A;
            declare var b1: { [x: string]: string; };
            a = b1; // error
            b1 = a; // error

            namespace Generics {
                class A<T extends Derived> {
                    [x: string]: T;
                }
                
                function foo<T extends Derived>() {
                    var a!: A<T>;
                    var b!: { [x: string]: string; };
                    a = b; // error
                    b = a; // error
                }
            }
            """ + "\n";

        var diagnostics = CompileCheck(source);
        var line20 = Assert.Single(diagnostics, static diagnostic => diagnostic.Line == 20);
        Assert.Equal(2322, line20.Code);
        Assert.Equal(
            "Type '{ [x: string]: string; }' is not assignable to type 'A<T>'.\n" +
            "  'string' index signatures are incompatible.\n" +
            "    Type 'string' is not assignable to type 'T'.\n" +
            "      'T' could be instantiated with an arbitrary type which could be unrelated to 'string'.",
            line20.Message);

        var line21 = Assert.Single(diagnostics, static diagnostic => diagnostic.Line == 21);
        Assert.Equal(2322, line21.Code);
        Assert.Equal(
            "Type 'A<T>' is not assignable to type '{ [x: string]: string; }'.\n" +
            "  'string' index signatures are incompatible.\n" +
            "    Type 'T' is not assignable to type 'string'.\n" +
            "      Type 'Derived' is not assignable to type 'string'.",
            line21.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2018",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-string-index-error", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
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
