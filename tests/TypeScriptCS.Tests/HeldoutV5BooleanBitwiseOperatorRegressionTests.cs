using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5BooleanBitwiseOperatorRegressionTests
{
    [Fact]
    public void ReportsTs2447ForBooleanBitwiseOperatorsAtOperatorToken()
    {
        const string source = """
            declare var b: boolean;
            var amp = b & b;
            var caret = b ^ b;
            var pipe = b | b;
            """;

        Assert.Equal(
            [
                (2, 13, 2447, "&", "The '&' operator is not allowed for boolean types. Consider using '&&' instead."),
                (3, 15, 2447, "^", "The '^' operator is not allowed for boolean types. Consider using '!==' instead."),
                (4, 14, 2447, "|", "The '|' operator is not allowed for boolean types. Consider using '||' instead."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void TreatsBooleanLiteralsBooleanUnionsAndCommentedOperatorsAsBooleanLike()
    {
        const string source = """
            declare var both: true | false;
            declare var yes: true;
            declare var no: false;
            var a = both & true;
            var b = yes /* left */ ^ /* right */ no;
            var c = (true) | (false);
            """;

        Assert.Equal(
            [
                (4, 14, 2447, "&", "The '&' operator is not allowed for boolean types. Consider using '&&' instead."),
                (5, 24, 2447, "^", "The '^' operator is not allowed for boolean types. Consider using '!==' instead."),
                (6, 16, 2447, "|", "The '|' operator is not allowed for boolean types. Consider using '||' instead."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void KeepsArithmeticOperandDiagnosticsWhenOnlyOneBitwiseOperandIsBoolean()
    {
        const string source = """
            declare var b: boolean;
            declare var n: number;
            var a = b & n;
            var c = n | b;
            """;

        Assert.Equal(
            [
                (3, 9, 2362, "b", "The left-hand side of an arithmetic operation must be of type 'any', 'number', 'bigint' or an enum type."),
                (4, 13, 2363, "b", "The right-hand side of an arithmetic operation must be of type 'any', 'number', 'bigint' or an enum type."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void ReportsTs2447ForBooleanBitwiseCompoundAssignments()
    {
        const string source = """
            var a = true;
            var b = 1;
            a ^= a;
            b ^= b;
            a &= a;
            a |= a;
            """;

        Assert.Equal(
            [
                (3, 3, 2447, "^=", "The '^=' operator is not allowed for boolean types. Consider using '!==' instead."),
                (5, 3, 2447, "&=", "The '&=' operator is not allowed for boolean types. Consider using '&&' instead."),
                (6, 3, 2447, "|=", "The '|=' operator is not allowed for boolean types. Consider using '||' instead."),
            ],
            CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string SpanText, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
                ["noEmit"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-heldout-v5-boolean-bitwise",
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
                    return (
                        Line: position.Line + 1,
                        Column: position.Character + 1,
                        diagnostic.Code,
                        SpanText: file.Source.ToString(diagnostic.Span),
                        diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

