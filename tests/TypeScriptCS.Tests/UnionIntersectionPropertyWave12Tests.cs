using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class UnionIntersectionPropertyWave12Tests
{
    [Fact]
    public void IntersectionPropertyAccessCombinesConstituentPropertyTypes()
    {
        const string source = """
            type Left = { x: { a: number } }
            type Right = { x: { b: string } }
            declare const value: Left & Right
            const combined: { a: number; b: string } = value.x
            const left: { a: number } = value.x
            const right: { b: string } = value.x
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void UnionPropertyReadAggregatesOptionalityAndReadonlyMetadata()
    {
        const string source = """
            interface Left { x?: { a: number }; readonly y: string }
            interface Right { x?: { b: string }; readonly y: string }
            declare const value: Left | Right
            const x: { a: number } | { b: string } | undefined = value.x
            const y: string = value.y
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void UnionIndexSignatureSatisfiesMissingPropertyWhileIncompleteUnionStillReports()
    {
        const string source = """
            interface HasX { x: string }
            interface Indexed { [key: string]: string | number }
            interface OnlyY { y: number }
            declare const indexed: HasX | Indexed
            const fromIndex: string | number = indexed.x
            declare const incomplete: HasX | OnlyY
            const missing = incomplete.x
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("Property 'x' does not exist on type 'HasX | OnlyY'.", diagnostic.Message);
        Assert.Contains("Property 'x' does not exist on type 'OnlyY'.", diagnostic.Message);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2022",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["index.ts"]
            }
            """;
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-union-property-wave12", Guid.NewGuid().ToString("N"));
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
