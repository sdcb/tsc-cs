using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class RealProjectNonStrictSpreadRegressionTests
{
    [Fact]
    public void AllowsUndefinedMapResultInSingleSpreadRestArgumentWhenStrictNullChecksDisabled()
    {
        var diagnostics = CompileCheck("""
            function collect<T>(map: Map<string, Map<string, T[]>>, key: string): T[] {
                const result: T[] = [];
                const nested = map.get(key);
                if (nested) {
                    result.push(...nested.get(key));
                }
                return result;
            }
            """);

        Assert.Empty(diagnostics);
    }

    private static TypeScriptCS.Diagnostics.Diagnostic[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2015", strict: false, sortByFile: false).ToArray();
}
