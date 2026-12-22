using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SyntaxKindAndScannerTests
{
    [Fact]
    public void MirrorsThePinnedUpstreamSyntaxKindOrderAndKeywordTable()
    {
        Assert.Equal(351, (int)SyntaxKind.Count);
        Assert.Equal(13, (int)SyntaxKind.RegularExpressionLiteral);
        Assert.Equal(15, (int)SyntaxKind.TemplateHead);
        Assert.Equal(17, (int)SyntaxKind.TemplateTail);
        Assert.Equal(264, (int)SyntaxKind.ClassDeclaration);
        Assert.Equal(267, (int)SyntaxKind.EnumDeclaration);
        Assert.Equal(268, (int)SyntaxKind.ModuleDeclaration);
        Assert.Equal(301, (int)SyntaxKind.ImportAttributes);
        Assert.Equal(307, (int)SyntaxKind.SourceFile);

        for (var kind = SyntaxFacts.FirstKeyword; kind <= SyntaxFacts.LastKeyword; kind++)
        {
            var text = kind.GetText();
            Assert.NotEmpty(text);
            Assert.Equal(kind, SyntaxFacts.GetKeywordKind(text));
            Assert.True(kind.IsKeyword());
        }

        Assert.Equal(85, SyntaxFacts.LastKeyword - SyntaxFacts.FirstKeyword + 1);
        Assert.Equal(SyntaxKind.AssertKeyword, SyntaxFacts.GetKeywordKind("assert"));
        Assert.Equal(SyntaxKind.AssertsKeyword, SyntaxFacts.GetKeywordKind("asserts"));
        Assert.Equal(SyntaxKind.GlobalKeyword, SyntaxFacts.GetKeywordKind("global"));
        Assert.Equal(SyntaxKind.DeferKeyword, SyntaxFacts.GetKeywordKind("defer"));
        Assert.Equal(SyntaxKind.IntrinsicKeyword, SyntaxFacts.GetKeywordKind("intrinsic"));
        Assert.Equal(SyntaxKind.RequireKeyword, SyntaxFacts.GetKeywordKind("require"));
        Assert.Equal(SyntaxKind.Identifier, SyntaxFacts.GetKeywordKind("notAKeyword"));
    }

    [Fact]
    public void ScannerRecognizesEveryKeywordFromTheSharedTable()
    {
        for (var kind = SyntaxFacts.FirstKeyword; kind <= SyntaxFacts.LastKeyword; kind++)
        {
            var diagnostics = new DiagnosticBag();
            var scanner = new Scanner(SourceText.FromString(kind.GetText()), diagnostics);
            scanner.NextToken();

            Assert.Empty(diagnostics.Diagnostics);
            Assert.Equal(kind, scanner.Token.Kind);
            Assert.Equal(kind.GetText(), SourceText.FromString(kind.GetText()).ToString(scanner.Token.Span));
        }
    }

    [Fact]
    public void ScannerSplitsTemplateSubstitutionsAndRescansMiddleAndTail()
    {
        var source = SourceText.FromString("`a${x + 1}b${y}c`");
        var diagnostics = new DiagnosticBag();
        var scanner = new Scanner(source, diagnostics);

        scanner.NextToken();
        Assert.Equal(SyntaxKind.TemplateHead, scanner.Token.Kind);
        Assert.Equal("`a${", source.ToString(scanner.Token.Span));
        scanner.NextToken();
        Assert.Equal(SyntaxKind.Identifier, scanner.Token.Kind);
        scanner.NextToken();
        Assert.Equal(SyntaxKind.PlusToken, scanner.Token.Kind);
        scanner.NextToken();
        Assert.Equal(SyntaxKind.NumericLiteral, scanner.Token.Kind);
        scanner.NextToken();
        Assert.Equal(SyntaxKind.CloseBraceToken, scanner.Token.Kind);

        Assert.Equal(SyntaxKind.TemplateMiddle, scanner.ReScanTemplateToken());
        Assert.Equal("}b${", source.ToString(scanner.Token.Span));
        scanner.NextToken();
        Assert.Equal(SyntaxKind.Identifier, scanner.Token.Kind);
        scanner.NextToken();
        Assert.Equal(SyntaxKind.CloseBraceToken, scanner.Token.Kind);
        Assert.Equal(SyntaxKind.TemplateTail, scanner.ReScanTemplateToken());
        Assert.Equal("}c`", source.ToString(scanner.Token.Span));
        scanner.NextToken();
        Assert.Equal(SyntaxKind.EndOfFileToken, scanner.Token.Kind);
        Assert.Empty(diagnostics.Diagnostics);
    }

    [Fact]
    public void ScannerHonorsEscapedTemplateDelimitersAndReportsUnterminatedTemplates()
    {
        var diagnostics = new DiagnosticBag();
        var escaped = SourceText.FromString("`literal \\${notSubstitution} \\` end`");
        var scanner = new Scanner(escaped, diagnostics);
        scanner.NextToken();
        Assert.Equal(SyntaxKind.NoSubstitutionTemplateLiteral, scanner.Token.Kind);
        scanner.NextToken();
        Assert.Equal(SyntaxKind.EndOfFileToken, scanner.Token.Kind);
        Assert.Empty(diagnostics.Diagnostics);

        var unterminated = SourceText.FromString("`open");
        var unterminatedDiagnostics = new DiagnosticBag();
        var unterminatedScanner = new Scanner(unterminated, unterminatedDiagnostics);
        unterminatedScanner.NextToken();
        Assert.Equal(SyntaxKind.NoSubstitutionTemplateLiteral, unterminatedScanner.Token.Kind);
        Assert.Contains(unterminatedDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1160);
    }

    [Fact]
    public void ScannerRescansRegexLiteralsAndRecoversBeforeTheNextLine()
    {
        var diagnostics = new DiagnosticBag();
        var source = SourceText.FromString("/a\\/b[\\/]c/gi");
        var scanner = new Scanner(source, diagnostics);
        scanner.NextToken();
        Assert.Equal(SyntaxKind.SlashToken, scanner.Token.Kind);

        Assert.Equal(SyntaxKind.RegularExpressionLiteral, scanner.ReScanSlashToken());
        Assert.Equal("/a\\/b[\\/]c/gi", source.ToString(scanner.Token.Span));
        scanner.NextToken();
        Assert.Equal(SyntaxKind.EndOfFileToken, scanner.Token.Kind);
        Assert.Empty(diagnostics.Diagnostics);

        var slashEqualsSource = SourceText.FromString("/=/");
        var slashEqualsScanner = new Scanner(slashEqualsSource, diagnostics);
        slashEqualsScanner.NextToken();
        Assert.Equal(SyntaxKind.SlashEqualsToken, slashEqualsScanner.Token.Kind);
        Assert.Equal(SyntaxKind.RegularExpressionLiteral, slashEqualsScanner.ReScanSlashToken());
        Assert.Equal("/=/", slashEqualsSource.ToString(slashEqualsScanner.Token.Span));

        var brokenSource = SourceText.FromString("/abc\nconst x = 1;");
        var brokenDiagnostics = new DiagnosticBag();
        var brokenScanner = new Scanner(brokenSource, brokenDiagnostics);
        brokenScanner.NextToken();
        Assert.Equal(SyntaxKind.RegularExpressionLiteral, brokenScanner.ReScanSlashToken());
        Assert.Equal("/abc", brokenSource.ToString(brokenScanner.Token.Span));
        Assert.Contains(brokenDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1161);
        brokenScanner.NextToken();
        Assert.Equal(SyntaxKind.ConstKeyword, brokenScanner.Token.Kind);
    }

    [Fact]
    public void ScannerSplitsLessThanAndMergesGreaterThanOnlyOnDemand()
    {
        var diagnostics = new DiagnosticBag();
        var greaterSource = SourceText.FromString("x >>= 2");
        var greaterScanner = new Scanner(greaterSource, diagnostics);
        greaterScanner.NextToken();
        greaterScanner.NextToken();
        Assert.Equal(SyntaxKind.GreaterThanToken, greaterScanner.Token.Kind);
        Assert.Equal(SyntaxKind.GreaterThanGreaterThanEqualsToken, greaterScanner.ReScanGreaterThanToken());
        Assert.Equal(">>=", greaterSource.ToString(greaterScanner.Token.Span));

        var lessSource = SourceText.FromString("<< 1");
        var lessScanner = new Scanner(lessSource, diagnostics);
        lessScanner.NextToken();
        Assert.Equal(SyntaxKind.LessThanLessThanToken, lessScanner.Token.Kind);
        Assert.Equal(SyntaxKind.LessThanToken, lessScanner.ReScanLessThanToken());
        lessScanner.NextToken();
        Assert.Equal(SyntaxKind.LessThanToken, lessScanner.Token.Kind);
    }

    [Fact]
    public void ScannerValidatesRegularExpressionFlagsOnlyWhenRequested()
    {
        var permissiveDiagnostics = new DiagnosticBag();
        var permissive = new Scanner(SourceText.FromString("/x/ggz"), permissiveDiagnostics);
        permissive.NextToken();
        Assert.Equal(SyntaxKind.RegularExpressionLiteral, permissive.ReScanSlashToken(reportErrors: false));
        Assert.Empty(permissiveDiagnostics.Diagnostics);

        var strictDiagnostics = new DiagnosticBag();
        var strict = new Scanner(SourceText.FromString("/x/ggz"), strictDiagnostics);
        strict.NextToken();
        Assert.Equal(SyntaxKind.RegularExpressionLiteral, strict.ReScanSlashToken(reportErrors: true));
        Assert.Contains(strictDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1500);
        Assert.Contains(strictDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1499);
    }
}
