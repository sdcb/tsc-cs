using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class PrimitivePropertyAlignmentTests
{
    [Fact]
    public void ResolvesNumberMethodThroughApparentWrapperType()
    {
        const string source = """
            const text: string = (1).toString();
            const flag: boolean = true.toString().length > 0;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void RejectsWrongPrimitiveMethodResultAndMissingMember()
    {
        const string source = """
            const wrong: boolean = (1).toString();
            const missing = (1).missingMember;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2339], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Type 'string' is not assignable to type 'boolean'.", diagnostics[0].Message);
        Assert.Contains("Property 'missingMember' does not exist on type '1'.", diagnostics[1].Message);
    }

    [Fact]
    public void ResolvesLocalWrapperInterfaceAugmentation()
    {
        const string source = """
            interface Number { extra(): boolean }
            const value: boolean = (1).extra();
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = """
            {
              "compilerOptions": {
                "target": "es2020",
                "strict": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """;
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-primitive-properties", Guid.NewGuid().ToString("N"));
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
