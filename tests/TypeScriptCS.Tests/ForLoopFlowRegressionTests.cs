using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ForLoopFlowRegressionTests
{
    [Fact]
    public void MergesLoopCarriedAssignmentsBeforeNarrowingOrElseBranch()
    {
        const string source = """
            interface Rect { x: number; y: number; width: number; height: number; }
            export function collapse(rects: Rect[]) {
              const sorted = rects.slice().sort((a, b) => a.y - b.y);
              let previous: Rect | null = null;
              for (let i = 0; i < sorted.length; i++) {
                const rect = sorted[i];
                if (!previous || rect.y - previous.y > previous.height / 2) {
                  void rect;
                }
                previous = rect;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ReportsLoopEntryUnionInsteadOfInitializerNull()
    {
        const string source = """
            interface Rect { y: number; height: number; }
            export function inspect(rects: Rect[]) {
              let previous: Rect | null = null;
              for (let i = 0; i < rects.length; i++) {
                const invalid: string = previous;
                previous = rects[i];
                void invalid;
              }
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'Rect | null' is not assignable to type 'string'.", diagnostic.Message, StringComparison.Ordinal);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false);
}
