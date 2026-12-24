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

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-nonnull-equality", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
