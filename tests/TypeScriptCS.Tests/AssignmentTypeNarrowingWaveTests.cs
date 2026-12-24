using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AssignmentTypeNarrowingWaveTests
{
    [Fact]
    public void AssignmentDestructuringUsesDeclaredTypesAndUpdatesFlow()
    {
        const string source = """
            function test() {
                let x: string | number | boolean | RegExp;
                x = "";
                [x] = [true];
                const asBoolean: boolean = x;
                [x = ""] = [1];
                const asStringOrNumber: string | number = x;
                ({ x } = { x: true });
                const asBooleanAgain: boolean = x;
                ({ y: x } = { y: 1 });
                const asNumber: number = x;
                ({ x = "" } = { x: true });
                const asStringOrBoolean: string | boolean = x;
                ({ y: x = /a/ } = { y: 1 });
                const asNumberOrRegExp: number | RegExp = x;
                void asBoolean;
                void asStringOrNumber;
                void asBooleanAgain;
                void asNumber;
                void asStringOrBoolean;
                void asNumberOrRegExp;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ReportsTopLevelUninitializedArrayReadInForOf()
    {
        const string source = """
            let a: string[];
            let x: string;
            for (x of a) {
                x;
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 11, 2454), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Variable 'a' is used before being assigned.", diagnostic.Message);
    }

    [Fact]
    public void TopLevelAnnotatedUnionNarrowsToCompatibleArrayInitializer()
    {
        const string source = """
            type AOrArrA<T> = T | T[];
            const arr: AOrArrA<{ x?: "ok" }> = [{ x: "ok" }];
            arr.push({ x: "ok" });
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-assignment-type-narrowing", Guid.NewGuid().ToString("N"));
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
