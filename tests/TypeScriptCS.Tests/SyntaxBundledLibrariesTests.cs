using TypeScriptCS.Bundled;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Tests;

public sealed class SyntaxBundledLibrariesTests
{
    [Fact]
    public void ParsesEveryPinnedBundledDeclarationFileWithoutSyntaxDiagnostics()
    {
        var totalStatements = 0;
        foreach (var name in BundledLibs.Names)
        {
            var diagnostics = new DiagnosticBag();
            var file = Parser.ParseSourceFile(BundledLibs.GetSourceText(name), diagnostics);
            Assert.True(
                diagnostics.Diagnostics.Count == 0,
                $"{name} produced: {string.Join("; ", diagnostics.Diagnostics.Take(5).Select(static diagnostic => $"{diagnostic.Code} {diagnostic.Message}"))}");
            totalStatements += file.Statements.Count;
        }

        Assert.True(totalStatements > 4000, $"Expected the full standard library syntax tree, found only {totalStatements} top-level statements.");
    }
}
