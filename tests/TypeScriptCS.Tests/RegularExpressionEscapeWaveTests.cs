using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class RegularExpressionEscapeWaveTests
{
    [Fact]
    public void ValidatesExtendedUnicodeEscapesInRegularExpressionLiterals()
    {
        var withUnicodeFlag = Parse("var x = /\\u{FFFFFFFF}/gu;");
        Assert.Equal([1198], withUnicodeFlag.Select(static diagnostic => diagnostic.Code).ToArray());

        var withoutUnicodeFlag = Parse("var x = /\\u{FFFFFFFF}/g;");
        Assert.Equal([1198, 1538], withoutUnicodeFlag.Select(static diagnostic => diagnostic.Code).ToArray());

        Assert.Empty(Parse("var x = /\\u{10FFFF}/u;"));
        Assert.Empty(Parse("var x = /\\\\u{FFFFFFFF}/u;"));
    }

    [Fact]
    public void PreservesPermissiveScannerContract()
    {
        var diagnostics = new DiagnosticBag();
        var scanner = new Scanner(SourceText.FromString("/\\u{FFFFFFFF}/u"), diagnostics);
        scanner.NextToken();
        Assert.Equal(SyntaxKind.RegularExpressionLiteral, scanner.ReScanSlashToken(reportErrors: false));
        Assert.Empty(diagnostics.Diagnostics);
    }

    private static IReadOnlyList<Diagnostic> Parse(string source)
    {
        var diagnostics = new DiagnosticBag();
        _ = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);
        return diagnostics.Diagnostics;
    }
}
