using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NamedTupleMemberResolutionWaveTests
{
    [Fact]
    public void ResolvesRequiredOptionalAndRestNamedTupleMembersToElementTypes()
    {
        const string source = """
            type Snapshot = [version: number, snap: unknown];
            declare const snapshot: Snapshot;
            const version: number = snapshot[0];
            const snap: unknown = snapshot[1];

            type Labeled = [label: string, ...values: number[]];
            declare const labeled: Labeled;
            const label: string = labeled[0];
            const firstValue: number = labeled[1];

            type OptionalNamed = [name: string, count?: number];
            const optional: OptionalNamed = ["ok"];
            const name: string = optional[0];
            const count: number | undefined = optional[1];
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<(int Line, int Code, string Message)> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-named-tuple", Guid.NewGuid().ToString("N"));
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
                    return (position.Line + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
