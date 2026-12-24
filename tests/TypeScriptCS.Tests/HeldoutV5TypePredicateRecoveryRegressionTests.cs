using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5TypePredicateRecoveryRegressionTests
{
    [Fact]
    public void RecoversMalformedReturnTypePredicatesAndTypeMemberListsLikePinnedParser()
    {
        const string source = """
            function hasTypeGuardTypeInsideTypeGuardType(x): x is x is A {
                return true;
            }

            function hasMissingTypeInTypeGuardType(x): x is {
                return true;
            }

            interface I2 {
                [index: number]: p1 is C;
            }

            function b3(): A | b is A {
                return true;
            }
            """;

        Assert.Equal(
            [
                (1, 57, 1144, "'{' or ';' expected."),
                (1, 60, 1434, "Unexpected keyword or identifier."),
                (6, 5, 1131, "Property or signature expected."),
                (7, 1, 1128, "Declaration or statement expected."),
                (10, 25, 1005, "';' expected."),
                (11, 1, 1128, "Declaration or statement expected."),
                (13, 22, 1144, "'{' or ';' expected."),
                (13, 25, 1434, "Unexpected keyword or identifier."),
            ],
            CompileParseDiagnostics(source, "typeGuardFunctionRecovery.ts"));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileParseDiagnostics(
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-type-predicate-recovery", Guid.NewGuid().ToString("N"));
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

