using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class OptionalTupleRegressionTests
{
    [Fact]
    public void PreservesAliasesAndReportsMissingRequiredOptionalTupleElements()
    {
        const string source = """
            type T1 = [number, string, boolean];
            type T2 = [number, string, boolean?];
            type T3 = [number, string?, boolean?];
            type T4 = [number?, string?, boolean?];
            type Bad = [number, string?, boolean];

            function check(t1: T1, t2: T2, t3: T3, t4: T4) {
              t1 = t2;
              t1 = t3;
              t1 = t4;
              t2 = t3;
              t2 = t4;
              t3 = t4;
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([5, 8, 9, 10, 11, 12, 13], diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.Equal([1257, 2322, 2322, 2322, 2322, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Type 'T2' is not assignable to type 'T1'.", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.Contains("Source provides no match for required element at position 2 in target.", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.Contains("Source provides no match for required element at position 0 in target.", diagnostics[6].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AllowsRestElementAfterOptionalTupleElement()
    {
        const string source = """
            type Valid = [number?, ...string[]];
            declare const valid: Valid;
            void valid;
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-optional-tuple", Guid.NewGuid().ToString("N"));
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
