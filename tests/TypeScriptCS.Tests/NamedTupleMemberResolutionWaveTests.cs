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
            const tupleName: string = optional[0];
            const count: number | undefined = optional[1];
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<(int Line, int Code, string Message)> CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithLineCode(source, target: "es2020");
}
