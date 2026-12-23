using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutParserWaveTests
{
    [Fact]
    public void ReportsCatchClauseTypeAnnotationAndInitializerGrammarErrors()
    {
        const string source = """
            try {} catch (e: Error) {}
            try {} catch (e: any) {}
            try {} catch (e: unknown) {}
            try {} catch (e = 1) {}
            """;

        var diagnostics = CompileCheck(source);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 1196);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 1197);
    }

    [Fact]
    public void ValidatesIndexSignatureKeysAndMissingValueAnnotations()
    {
        const string source = """
            interface Bad { [a: boolean] }
            interface BadLiteral { [a: "x" | "y"]: number }
            interface Missing { [a: string] }
            interface Good { [a: string]: number }
            type Key = string | number;
            interface AliasGood { [a: Key]: number }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Single(diagnostics, static diagnostic => diagnostic.Code == 1268);
        Assert.Single(diagnostics, static diagnostic => diagnostic.Code == 1337);
        Assert.Single(diagnostics, static diagnostic => diagnostic.Code == 1021);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-parser", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"compilerOptions":{"target":"es2022","noEmit":true,"skipDefaultLibCheck":true},"files":["index.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            return Compiler.CompileProject(ProjectLoader.Load(directory)).Diagnostics.ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
