using System.Text;
using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class CheckerDeepRecursionWaveTests
{
    [Fact]
    public void ChecksDeeplyParenthesizedExpressionsWithoutStackOverflow()
    {
        const int depth = 5000;
        var source = "declare const value: number;\nconst result = " +
            new string('(', depth) + "value" + new string(')', depth) + ";\n";

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ChecksDeepSimpleUnaryChainsWithoutStackOverflow()
    {
        const int depth = 5000;
        var source = "declare const value: unknown;\nconst result = " +
            new string('!', depth) + "value;\n";

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ChecksDeepLeftAssociativeBinaryChainsWithoutStackOverflow()
    {
        const int depth = 5000;
        var source = "declare const value: number;\nconst result = " +
            string.Join(" + ", Enumerable.Repeat("value", depth)) + ";\n";

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ChecksLongLogicalOrChainsWithoutExponentialFlowWork()
    {
        const int depth = 300;
        var source = "declare const value: any;\nconst result = " +
            string.Join(" || ", Enumerable.Repeat("value", depth)) + ";\n";

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ChecksDeepPropertyAccessChainsWithoutStackOverflow()
    {
        const int depth = 1000;
        var source = "declare const value: any;\nconst result = value" +
            string.Concat(Enumerable.Repeat(".prop", depth)) + ";\n";

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ChecksDeepCallChainsWithoutStackOverflow()
    {
        const int depth = 1000;
        var source = "declare const value: any;\nconst result = value" +
            string.Concat(Enumerable.Repeat("()", depth)) + ";\n";

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ChecksAndEmitsDeepNestedIfBlocksWithoutLosingLaterGrammarDiagnostics()
    {
        const int depth = 1200;
        var source = new StringBuilder("let value = 0;\n");
        for (var index = 0; index < depth; index++)
        {
            source.Append("if (true) {\n");
        }

        source.Append("value = 1;\n");
        source.Append('}', depth);
        source.Append("\ninterface any {}\n");

        var result = Compile(source.ToString(), emit: true);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2427, diagnostic.Code);
        Assert.NotEmpty(result.EmittedFiles);
    }

    private static (int Code, string Message)[] CompileCheck(string source) =>
        Compile(source, emit: false).Diagnostics
            .Select(static diagnostic => (diagnostic.Code, diagnostic.Message))
            .ToArray();

    private static CompilationResult Compile(string source, bool emit)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2018",
                ["strict"] = true,
                ["noEmit"] = !emit,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-checker-deep-recursion", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            return Compiler.CompileProject(ProjectLoader.Load(directory), emit);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
