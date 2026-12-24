using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5DecoratorUsedBeforeDeclarationRegressionTests
{
    [Fact]
    public void ReportsDecoratorUseBeforeDeclarationAndDecoratedParameterImplicitAny()
    {
        // Provenance: heldout5/decorators/decoratorusedbeforedeclaration-05e97ac5
        // (tests/cases/compiler/decoratorUsedBeforeDeclaration.ts, directives stripped).
        const string source = """
            @lambda(Enum.No)
            @deco(Enum.No)
            class Greeter {
              @lambda(Enum.No)
              @deco(Enum.No)
              greeting: string;

              constructor(message: string) {
                this.greeting = message;
              }

              @lambda(Enum.No)
              @deco(Enum.No)
              greet() {
                return "Hello, " + this.greeting;
              }

              @lambda
              @deco
              greet1() {
                return "Hello, " + this.greeting;
              }

              greet2(@lambda(Enum.No) @deco(Enum.No) param) {
                return "Hello, " + this.greeting;
              }

              greet3(@lambda @deco param) {
                return "Hello, " + this.greeting;
              }
            }

            function deco(...args: any[]): any {}

            enum Enum {
              No = 0,
              Yes = 1,
            }

            const lambda = (...args: any[]): any => {};

            @lambda(Enum.No)
            @deco(Enum.No)
            class Greeter1 {
              @lambda(Enum.No)
              @deco(Enum.No)
              greeting: string;

              constructor(message: string) {
                this.greeting = message;
              }

              @lambda(Enum.No)
              @deco(Enum.No)
              greet() {
                return "Hello, " + this.greeting;
              }

              @lambda
              @deco
              greet1() {
                return "Hello, " + this.greeting;
              }

              greet2(@lambda(Enum.No) @deco(Enum.No) param) {
                return "Hello, " + this.greeting;
              }

              greet3(@lambda @deco param) {
                return "Hello, " + this.greeting;
              }
            }
            """;

        const string blockScoped = "Block-scoped variable 'lambda' used before its declaration.";
        const string unassigned = "Variable 'lambda' is used before being assigned.";
        const string enumBeforeDeclaration = "Enum 'Enum' used before its declaration.";
        const string propertyBeforeInitialization = "Property 'No' is used before its initialization.";
        const string implicitAny = "Parameter 'param' implicitly has an 'any' type.";

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            [
                (1, 2, 2448, blockScoped),
                (1, 2, 2454, unassigned),
                (1, 9, 2450, enumBeforeDeclaration),
                (2, 7, 2450, enumBeforeDeclaration),
                (4, 4, 2448, blockScoped),
                (4, 11, 2450, enumBeforeDeclaration),
                (4, 16, 2729, propertyBeforeInitialization),
                (5, 9, 2450, enumBeforeDeclaration),
                (5, 14, 2729, propertyBeforeInitialization),
                (12, 4, 2448, blockScoped),
                (12, 11, 2450, enumBeforeDeclaration),
                (13, 9, 2450, enumBeforeDeclaration),
                (18, 4, 2448, blockScoped),
                (24, 10, 7006, implicitAny),
                (24, 11, 2448, blockScoped),
                (24, 18, 2450, enumBeforeDeclaration),
                (24, 33, 2450, enumBeforeDeclaration),
                (28, 10, 7006, implicitAny),
                (28, 11, 2448, blockScoped),
                (65, 10, 7006, implicitAny),
                (69, 10, 7006, implicitAny),
            ],
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["experimentalDecorators"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
                ["noEmit"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-heldout-v5-decorator-use-before",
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

