using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NonNullEqualityNarrowingWaveTests
{
    [Fact]
    public void NarrowsNullableOperandWhenEqualComparedWithNonNullExpression()
    {
        var diagnostics = CompileCheck("""
            interface ElementLike { ownerDocument: { body: ElementLike }; }
            declare function getElement(): ElementLike;
            export function inspect(raw: ElementLike | null) {
                if (getElement() === raw) {
                    return raw.ownerDocument.body;
                }
                if (raw === getElement()) {
                    return raw.ownerDocument;
                }
                return raw;
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void DoesNotNarrowNullableOperandOnInequality()
    {
        var diagnostics = CompileCheck("""
            interface ElementLike { ownerDocument: ElementLike; }
            declare function getElement(): ElementLike;
            export function inspect(raw: ElementLike | null) {
                if (raw !== getElement()) {
                    return raw.ownerDocument;
                }
                return raw;
            }
            """);

        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 18047);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2020", sortByFile: false);
}
