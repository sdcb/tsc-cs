using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5FlowTypeGuardRegressionTests
{
    [Fact]
    public void ReportsAssignmentsOfUnnarrowedCaptureInClassExpressionConstructors()
    {
        const string source = """
            declare var x: string | number;

            if (typeof x === "string") {
                let n = class {
                    constructor() {
                        let y: string = x;
                    }
                }
            }
            else {
                let m = class {
                    constructor() {
                        let y: number = x;
                    }
                }
            }
            """;

        Assert.Equal(
            [
                (6, 17, 2322, "Type 'string | number' is not assignable to type 'string'.\n  Type 'number' is not assignable to type 'string'."),
                (13, 17, 2322, "Type 'string | number' is not assignable to type 'number'.\n  Type 'string' is not assignable to type 'number'."),
            ],
            CompileCheck(source, "typeGuardInClass.ts"));
    }

    [Fact]
    public void ReportsUseBeforeDeclarationAndDefiniteAssignmentForDestructuredLet()
    {
        const string source = """
            a;
            let {a, b = a} = {a: '', b: 1};
            b;

            function test({c, d = c}: Record<string, number>) {}
            """;

        Assert.Equal(
            [
                (1, 1, 2448, "Block-scoped variable 'a' used before its declaration."),
                (1, 1, 2454, "Variable 'a' is used before being assigned."),
            ],
            CompileCheck(source, "useBeforeDeclaration_destructuring.ts"));
    }

    [Fact]
    public void KeepsAmbientTopLevelConstOutOfTheTemporalDeadZoneScope()
    {
        const string source = """
            let a: number;
            o ?? (a = 1);
            a.toString();
            declare const o: { x: number } | undefined;
            """;

        Assert.Equal(
            [
                (3, 1, 2454, "Variable 'a' is used before being assigned."),
            ],
            CompileCheck(source, "ambientUseBeforeDeclaration.ts"));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        string fileName)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { fileName },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-flow-typeguard", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, fileName), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var file = result.Files.First(candidate => candidate.Source.FilePath.EndsWith(fileName, StringComparison.Ordinal));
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

