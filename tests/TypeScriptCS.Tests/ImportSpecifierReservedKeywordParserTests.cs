using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ImportSpecifierReservedKeywordParserTests
{
    [Fact]
    public void RejectsReservedKeywordsAsLocalImportNames()
    {
        const string source = """
            import { type import } from "./mod.js";
            import { type as export } from "./mod.js";
            import { type as as export } from "./mod.js";
            """;
        var diagnostics = new DiagnosticBag();
        _ = Parser.ParseSourceFile(SourceText.FromString(source, "f.ts"), diagnostics);

        Assert.Equal(
            [(1, 15, 1003), (2, 18, 1003), (3, 21, 1003)],
            diagnostics.Diagnostics.Select(diagnostic =>
            {
                var position = SourceText.FromString(source, "f.ts").GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code);
            }).ToArray());
    }

    [Fact]
    public void PreservesContextualAsAmbiguityAndRecovery()
    {
        const string source = """
            import { type as } from "./mod.js";
            import { type as as } from "./mod.js";
            import { type as as as as } from "./mod.js";
            """;
        var text = SourceText.FromString(source, "d.ts");
        var diagnostics = new DiagnosticBag();
        _ = Parser.ParseSourceFile(text, diagnostics);

        var diagnostic = Assert.Single(diagnostics.Diagnostics);
        Assert.Equal(1005, diagnostic.Code);
        var position = text.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal((3, 24), (position.Line + 1, position.Character + 1));
    }
}
