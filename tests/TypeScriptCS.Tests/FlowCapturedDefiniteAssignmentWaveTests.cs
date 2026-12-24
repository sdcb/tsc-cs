using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FlowCapturedDefiniteAssignmentWaveTests
{
    [Fact]
    public void RetainsCapturedOuterBindingAcrossLogicalOrNarrowing()
    {
        const string source = """
            export default function factory<T>(useCaching = true): () => T {
              let instance: T;
              let previousPredicate: boolean;
              return () => {
                const currentPredicate = true;
                if (!useCaching || previousPredicate !== currentPredicate) {
                  if ((previousPredicate = currentPredicate)) {
                    instance = null!;
                  } else {
                    instance = null!;
                  }
                }
                return instance;
              };
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void RetainsCapturedOuterBindingAcrossNestedLogicalAlternatives()
    {
        const string source = """
            export default function factory(a: boolean, b: boolean, c: boolean): () => number {
              let value: number;
              return () => {
                if (a || (b && c)) {
                  value = 1;
                }
                return value;
              };
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<(int Line, int Code, string Message)> CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithLineCode(source, target: "es2020");
}
