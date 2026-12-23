using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TypeRepresentationWave8Tests
{
    [Fact]
    public void RelatesRestArrayParametersByElementType()
    {
        const string source = """
            type GenericFunction = <M>(mask: M) => number;
            const anyRest = (...args: any[]) => 1;
            const assigned: GenericFunction = anyRest;
            const narrowRest: GenericFunction = (...args: number[]) => 1;
            type RestTarget = (...args: any[]) => number;
            const concreteSource: RestTarget = (mask: { value: number }) => mask.value;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'M' is not assignable to type 'number'.", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["noEmit"] = true,
                ["strict"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-types-wave8", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
