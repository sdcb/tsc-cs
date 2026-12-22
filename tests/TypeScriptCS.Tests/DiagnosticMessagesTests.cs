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
}
