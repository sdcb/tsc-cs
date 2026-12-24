using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class StrictPropertyInitializationWaveTests
{
    [Fact]
    public void AllowsUninitializedFieldsWhoseTypeIncludesUndefinedButStillReportsRequiredFields()
    {
        const string source = """
            class OptionalField {
              cache: Set<string> | undefined;
            }
            class RequiredField {
              value: string;
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2564, diagnostic.Code);
        Assert.Contains("value", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2022");
}

