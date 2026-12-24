using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class InterfaceHeritageAssignabilityWaveTests
{
    [Fact]
    public void ReportsIncompatibleInterfaceHeritageWithContextualConstructorInstantiation()
    {
        const string source = """
            interface A {
              a2: new (x: number) => string[];
            }

            interface I extends A {
              a2: new <T, U>(x: T) => U[];
            }

            interface I2<T, U> extends A {
              a2: new (x: T) => U[];
            }

            namespace Models {
              class Base { foo = ""; }
              class Derived extends Base { bar = ""; }

              interface Factory {
                make: new (x: Base) => Derived;
              }

              interface BadFactory extends Factory {
                make: new <T extends Derived>(...x: T[]) => T;
              }
            }
            """;

        Assert.Equal(
            [
                (
                    9,
                    11,
                    2430,
                    "Interface 'I2<T, U>' incorrectly extends interface 'A'.\n" +
                    "  Types of property 'a2' are incompatible.\n" +
                    "    Type 'new (x: T) => U[]' is not assignable to type 'new (x: number) => string[]'.\n" +
                    "      Types of parameters 'x' and 'x' are incompatible.\n" +
                    "        Type 'number' is not assignable to type 'T'.\n" +
                    "          'T' could be instantiated with an arbitrary type which could be unrelated to 'number'."),
                (
                    21,
                    13,
                    2430,
                    "Interface 'BadFactory' incorrectly extends interface 'Factory'.\n" +
                    "  Types of property 'make' are incompatible.\n" +
                    "    Type 'new <T extends Derived>(...x: T[]) => T' is not assignable to type 'new (x: Base) => Derived'.\n" +
                    "      Types of parameters 'x' and 'x' are incompatible.\n" +
                    "        Property 'bar' is missing in type 'Base' but required in type 'Derived'."),
            ],
            CompileCheck(source));
    }

    private static IReadOnlyList<(int Line, int Column, int Code, string Message)> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
                ["noErrorTruncation"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-interface-heritage", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            var file = result.Files.First(static candidate => candidate.Source.FilePath.EndsWith("index.ts", StringComparison.Ordinal));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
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
