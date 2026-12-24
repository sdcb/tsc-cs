using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MissingPropertyFlowWaveTests
{
    [Fact]
    public void KeepsReportingMissingPropertiesInConditionAndBranches()
    {
        const string source = """
            declare const C: { x: number };
            const y = C.missing ? C.missing : 0;
            if (C.missing) {
              const z = C.missing;
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2339, 2339, 2339, 2339], diagnostics.Select(static d => d.Code).ToArray());
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, sortByFile: false);
}

