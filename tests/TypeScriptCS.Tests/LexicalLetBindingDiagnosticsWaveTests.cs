using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class LexicalLetBindingDiagnosticsWaveTests
{
    [Fact]
    public void RejectsLetAsLexicalBindingName()
    {
        var diagnostics = CompileCheck("""
            const x = 50, let = 5;
            {
                const x = 10, let = 20;
            }
            """);

        Assert.Equal([1212, 2480, 1212, 2480], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal("Identifier expected. 'let' is a reserved word in strict mode.", diagnostics[0].Message);
        Assert.Equal("'let' is not allowed to be used as a name in 'let' or 'const' declarations.", diagnostics[1].Message);
    }

    [Fact]
    public void AllowsLetAsPropertyNameAndNormalLexicalBindings()
    {
        var diagnostics = CompileCheck("""
            const letter = 1;
            const object = { let: 2 };
            const { let: value } = object;
            void letter; void value;
            """);

        Assert.Empty(diagnostics);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2015", strict: null, sortByFile: false);
}
