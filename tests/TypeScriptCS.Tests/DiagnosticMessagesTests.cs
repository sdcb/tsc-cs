using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class DiagnosticMessagesTests
{
    [Fact]
    public void GeneratedCatalogMatchesPinnedUpstreamCountAndCanFormatMessages()
    {
        Assert.Equal(2130, DiagnosticMessages.Count);
        var unterminated = DiagnosticMessages.Get(1002);
        Assert.Equal(DiagnosticSeverity.Error, unterminated.Severity);
        Assert.Equal("Unterminated string literal.", unterminated.Message);
        Assert.Equal(
            "Type 'string' is not assignable to type 'number'.",
            DiagnosticMessages.Format(2322, "string", "number"));
    }

    [Fact]
    public void LiteralBracesAreEscapedOnlyForFormatting()
    {
        Assert.Equal(
            "Unexpected token. Did you mean `{'}'}` or `&rbrace;`?",
            DiagnosticMessages.Format(1381));
        Assert.Equal(
            "Unexpected token. Did you mean `{'>'}` or `&gt;`?",
            DiagnosticMessages.Format(1382));
        Assert.Equal(
            "To convert this file to an ECMAScript module, create a local package.json file with `{ \"type\": \"module\" }`.",
            DiagnosticMessages.Format(1483));
        Assert.Contains("`{'}'}`", DiagnosticMessages.Get(1381).Message);
    }
}
