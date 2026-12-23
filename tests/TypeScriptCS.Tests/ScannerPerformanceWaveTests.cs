using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ScannerPerformanceWaveTests
{
    [Fact]
    public void OperatorPeekFastPathsPreserveLongestMatchAndNearMisses()
    {
        AssertTokens(
            "... . ?. ?.0 ?? ??= ?",
            (SyntaxKind.DotDotDotToken, "..."),
            (SyntaxKind.DotToken, "."),
            (SyntaxKind.QuestionDotToken, "?."),
            (SyntaxKind.QuestionToken, "?"),
            (SyntaxKind.NumericLiteral, ".0"),
            (SyntaxKind.QuestionQuestionToken, "??"),
            (SyntaxKind.QuestionQuestionEqualsToken, "??="),
            (SyntaxKind.QuestionToken, "?"));

        AssertTokens(
            "= == === => ! != !== < <= << <<= <<< >",
            (SyntaxKind.EqualsToken, "="),
            (SyntaxKind.EqualsEqualsToken, "=="),
            (SyntaxKind.EqualsEqualsEqualsToken, "==="),
            (SyntaxKind.EqualsGreaterThanToken, "=>"),
            (SyntaxKind.ExclamationToken, "!"),
            (SyntaxKind.ExclamationEqualsToken, "!="),
            (SyntaxKind.ExclamationEqualsEqualsToken, "!=="),
            (SyntaxKind.LessThanToken, "<"),
            (SyntaxKind.LessThanEqualsToken, "<="),
            (SyntaxKind.LessThanLessThanToken, "<<"),
            (SyntaxKind.LessThanLessThanEqualsToken, "<<="),
            (SyntaxKind.LessThanLessThanToken, "<<"),
            (SyntaxKind.LessThanToken, "<"),
            (SyntaxKind.GreaterThanToken, ">"));

        AssertTokens(
            "+ ++ += - -- -= * ** **= *= / /= % %= & && &&= &= | || ||= |= ^ ^= ~ @ : ; , . { } ( ) [ ]",
            (SyntaxKind.PlusToken, "+"),
            (SyntaxKind.PlusPlusToken, "++"),
            (SyntaxKind.PlusEqualsToken, "+="),
            (SyntaxKind.MinusToken, "-"),
            (SyntaxKind.MinusMinusToken, "--"),
            (SyntaxKind.MinusEqualsToken, "-="),
            (SyntaxKind.AsteriskToken, "*"),
            (SyntaxKind.AsteriskAsteriskToken, "**"),
            (SyntaxKind.AsteriskAsteriskEqualsToken, "**="),
            (SyntaxKind.AsteriskEqualsToken, "*="),
            (SyntaxKind.SlashToken, "/"),
            (SyntaxKind.SlashEqualsToken, "/="),
            (SyntaxKind.PercentToken, "%"),
            (SyntaxKind.PercentEqualsToken, "%="),
            (SyntaxKind.AmpersandToken, "&"),
            (SyntaxKind.AmpersandAmpersandToken, "&&"),
            (SyntaxKind.AmpersandAmpersandEqualsToken, "&&="),
            (SyntaxKind.AmpersandEqualsToken, "&="),
            (SyntaxKind.BarToken, "|"),
            (SyntaxKind.BarBarToken, "||"),
            (SyntaxKind.BarBarEqualsToken, "||="),
            (SyntaxKind.BarEqualsToken, "|="),
            (SyntaxKind.CaretToken, "^"),
            (SyntaxKind.CaretEqualsToken, "^="),
            (SyntaxKind.TildeToken, "~"),
            (SyntaxKind.AtToken, "@"),
            (SyntaxKind.ColonToken, ":"),
            (SyntaxKind.SemicolonToken, ";"),
            (SyntaxKind.CommaToken, ","),
            (SyntaxKind.DotToken, "."),
            (SyntaxKind.OpenBraceToken, "{"),
            (SyntaxKind.CloseBraceToken, "}"),
            (SyntaxKind.OpenParenToken, "("),
            (SyntaxKind.CloseParenToken, ")"),
            (SyntaxKind.OpenBracketToken, "["),
            (SyntaxKind.CloseBracketToken, "]"));
    }

    [Fact]
    public void TriviaFastPathsPreserveBomCommentsLineBreaksAndMalformedPrefixes()
    {
        var prefix = "\uFEFF \t// first\u2028/* block\r\nline */\u00A0\u2029";
        var (source, tokens, diagnostics) = Scan(prefix + "x");
        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(2, tokens.Count);
        Assert.Equal(SyntaxKind.Identifier, tokens[0].Kind);
        Assert.Equal("x", source.ToString(tokens[0].Span));
        Assert.Equal(0, tokens[0].FullStart);
        Assert.Equal(Encoding.UTF8.GetByteCount(prefix), tokens[0].Start);
        Assert.True(tokens[0].PrecedingLineBreak);

        var (shebangSource, shebangTokens, shebangDiagnostics) = Scan("#!/usr/bin/env node\nx");
        Assert.Empty(shebangDiagnostics.Diagnostics);
        Assert.Equal("x", shebangSource.ToString(shebangTokens[0].Span));
        Assert.True(shebangTokens[0].PrecedingLineBreak);

        var malformedBom = new byte[] { 0xEF, 0xBB, (byte)'x' };
        var (_, malformedTokens, malformedDiagnostics) = ScanBytes(malformedBom);
        Assert.Equal(
            [SyntaxKind.Unknown, SyntaxKind.Unknown, SyntaxKind.Identifier, SyntaxKind.EndOfFileToken],
            malformedTokens.Select(static token => token.Kind));
        Assert.Equal([1127, 1127], malformedDiagnostics.Diagnostics.Select(static diagnostic => diagnostic.Code));
        Assert.Equal(new TextSpan(0, 1), malformedDiagnostics.Diagnostics[0].Span);
        Assert.Equal(new TextSpan(1, 1), malformedDiagnostics.Diagnostics[1].Span);

        var (_, commentTokens, commentDiagnostics) = ScanBytes([(byte)'/', (byte)'/', 0xE2, 0x80]);
        Assert.Empty(commentDiagnostics.Diagnostics);
        Assert.Equal(SyntaxKind.EndOfFileToken, Assert.Single(commentTokens).Kind);
    }

    [Fact]
    public void StringTemplateAndNumberFastPathsPreserveEscapesMetricsAndSeparators()
    {
        var text = "'日本語😀' \"a\\x41\\u0042\\u{43}\" 'bad\\x1' 'bad\\1' 'bad\\8' 'unterminated\nnext";
        var (source, tokens, diagnostics) = Scan(text);
        Assert.Equal(
            [
                SyntaxKind.StringLiteral,
                SyntaxKind.StringLiteral,
                SyntaxKind.StringLiteral,
                SyntaxKind.StringLiteral,
                SyntaxKind.StringLiteral,
                SyntaxKind.StringLiteral,
                SyntaxKind.Identifier,
                SyntaxKind.EndOfFileToken,
            ],
            tokens.Select(static token => token.Kind));
        Assert.Equal("'日本語😀'", source.ToString(tokens[0].Span));
        Assert.Equal("\"a\\x41\\u0042\\u{43}\"", source.ToString(tokens[1].Span));
        Assert.Equal([1125, 1487, 1488, 1002], diagnostics.Diagnostics.Select(static diagnostic => diagnostic.Code));

        var hexStart = ByteIndex(text, "'bad\\x1'");
        Assert.Equal(new TextSpan(hexStart + 7, 1), diagnostics.Diagnostics[0].Span);
        Assert.Equal(new TextSpan(ByteIndex(text, "'bad\\1'") + 4, 2), diagnostics.Diagnostics[1].Span);
        Assert.Equal(new TextSpan(ByteIndex(text, "'bad\\8'") + 4, 2), diagnostics.Diagnostics[2].Span);
        var unterminatedStart = ByteIndex(text, "'unterminated");
        Assert.Equal(
            new TextSpan(unterminatedStart, Encoding.UTF8.GetByteCount("'unterminated")),
            diagnostics.Diagnostics[3].Span);

        byte[] wtf8String = [(byte)'\'', 0xED, 0xA0, 0x80, 0xED, 0xB8, 0x80, (byte)'\''];
        var (_, wtf8Tokens, wtf8Diagnostics) = ScanBytes(wtf8String);
        Assert.Empty(wtf8Diagnostics.Diagnostics);
        Assert.Equal(SyntaxKind.StringLiteral, wtf8Tokens[0].Kind);
        Assert.Equal(wtf8String.Length, wtf8Tokens[0].End);

        var templateText = "`u\u2028v${x}w`";
        var templateSource = SourceText.FromString(templateText);
        var templateDiagnostics = new DiagnosticBag();
        var templateScanner = new Scanner(templateSource, templateDiagnostics);
        templateScanner.NextToken();
        Assert.Equal(SyntaxKind.TemplateHead, templateScanner.Token.Kind);
        Assert.Equal("`u\u2028v${", templateSource.ToString(templateScanner.Token.Span));
        templateScanner.NextToken();
        Assert.Equal(SyntaxKind.Identifier, templateScanner.Token.Kind);
        templateScanner.NextToken();
        Assert.Equal(SyntaxKind.CloseBraceToken, templateScanner.Token.Kind);
        Assert.Equal(SyntaxKind.TemplateTail, templateScanner.ReScanTemplateToken());
        Assert.Equal("}w`", templateSource.ToString(templateScanner.Token.Span));
        Assert.Empty(templateDiagnostics.Diagnostics);

        var numberText = "1_000 1__0 1_ 0x1_f 0b10_10 0o7_7 1e1_0 1foo";
        var (numberSource, numberTokens, numberDiagnostics) = Scan(numberText);
        Assert.Equal(
            [
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.Identifier,
                SyntaxKind.EndOfFileToken,
            ],
            numberTokens.Select(static token => token.Kind));
        Assert.Equal("1", numberSource.ToString(numberTokens[7].Span));
        Assert.Equal("foo", numberSource.ToString(numberTokens[8].Span));
        Assert.Equal([6189, 6188, 1351], numberDiagnostics.Diagnostics.Select(static diagnostic => diagnostic.Code));
        Assert.Equal(new TextSpan(ByteIndex(numberText, "1__0") + 2, 1), numberDiagnostics.Diagnostics[0].Span);
        Assert.Equal(new TextSpan(ByteIndex(numberText, "1_ 0x") + 1, 1), numberDiagnostics.Diagnostics[1].Span);
        Assert.Equal(new TextSpan(ByteIndex(numberText, "foo"), 3), numberDiagnostics.Diagnostics[2].Span);
    }

    [Fact]
    public void IdentifierFastPathsPreserveUnicodePartsAndRejectMalformedUtf8AndWtf8()
    {
        var validPrefix = Encoding.UTF8.GetBytes("café 变量 π e\u0301 a\u200Cb ℘ ");
        var bytes = new byte[validPrefix.Length + 8];
        Buffer.BlockCopy(validPrefix, 0, bytes, 0, validPrefix.Length);
        bytes[validPrefix.Length] = (byte)'a';
        bytes[validPrefix.Length + 1] = 0xED;
        bytes[validPrefix.Length + 2] = 0xA0;
        bytes[validPrefix.Length + 3] = 0x80;
        bytes[validPrefix.Length + 4] = 0xFF;
        bytes[validPrefix.Length + 5] = 0xE2;
        bytes[validPrefix.Length + 6] = 0x80;
        bytes[validPrefix.Length + 7] = 0x8A;

        var (source, tokens, diagnostics) = ScanBytes(bytes);
        Assert.Equal(
            [
                SyntaxKind.Identifier,
                SyntaxKind.Identifier,
                SyntaxKind.Identifier,
                SyntaxKind.Identifier,
                SyntaxKind.Identifier,
                SyntaxKind.Identifier,
                SyntaxKind.Identifier,
                SyntaxKind.Unknown,
                SyntaxKind.Unknown,
                SyntaxKind.Unknown,
                SyntaxKind.Unknown,
                SyntaxKind.EndOfFileToken,
            ],
            tokens.Select(static token => token.Kind));
        Assert.Equal("e\u0301", source.ToString(tokens[3].Span));
        Assert.Equal("a\u200Cb", source.ToString(tokens[4].Span));
        Assert.Equal("℘", source.ToString(tokens[5].Span));
        Assert.Equal("a", source.ToString(tokens[6].Span));
        Assert.Equal([1127, 1127, 1127, 1127], diagnostics.Diagnostics.Select(static diagnostic => diagnostic.Code));
        Assert.Equal(
            [validPrefix.Length + 1, validPrefix.Length + 2, validPrefix.Length + 3, validPrefix.Length + 4],
            diagnostics.Diagnostics.Select(static diagnostic => diagnostic.Span.Start));
        Assert.All(diagnostics.Diagnostics, static diagnostic => Assert.Equal(1, diagnostic.Span.Length));
        Assert.Equal(bytes.Length, tokens[^1].Start);
    }

    [Fact]
    public void JsxFastPathsPreserveTextKindsDiagnosticsAndAttributeSurface()
    {
        var prefix = Encoding.UTF8.GetBytes(" \t\r\n世界😀 > } ");
        var mixed = new byte[prefix.Length + 8];
        Buffer.BlockCopy(prefix, 0, mixed, 0, prefix.Length);
        mixed[prefix.Length] = 0xED;
        mixed[prefix.Length + 1] = 0xA0;
        mixed[prefix.Length + 2] = 0x80;
        mixed[prefix.Length + 3] = 0xFF;
        mixed[prefix.Length + 4] = 0xE2;
        mixed[prefix.Length + 5] = 0x80;
        mixed[prefix.Length + 6] = (byte)'<';

        foreach (var allowMultiline in new[] { true, false })
        {
            var source = SourceText.FromUtf8(mixed.AsSpan(0, prefix.Length + 7));
            var diagnostics = new DiagnosticBag();
            var scanner = new Scanner(source, diagnostics, isJsx: true);
            Assert.Equal(SyntaxKind.JsxText, scanner.ScanJsxToken(allowMultiline));
            Assert.Equal(0, scanner.Token.FullStart);
            Assert.Equal(0, scanner.Token.Start);
            Assert.Equal(prefix.Length + 6, scanner.Token.End);
            Assert.Equal(SyntaxKind.LessThanToken, scanner.ScanJsxToken(allowMultiline));
            Assert.Equal(SyntaxKind.EndOfFileToken, scanner.ScanJsxToken(allowMultiline));
            Assert.Equal([1382, 1381], diagnostics.Diagnostics.Select(static diagnostic => diagnostic.Code));
            Assert.Equal(prefix.Length - 4, diagnostics.Diagnostics[0].Span.Start);
            Assert.Equal(prefix.Length - 2, diagnostics.Diagnostics[1].Span.Start);
        }

        var whitespaceDiagnostics = new DiagnosticBag();
        var whitespaceScanner = new Scanner(SourceText.FromString(" \t\n "), whitespaceDiagnostics, isJsx: true);
        Assert.Equal(SyntaxKind.JsxTextAllWhiteSpaces, whitespaceScanner.ScanJsxToken(allowMultilineJsxText: true));
        Assert.Equal(SyntaxKind.EndOfFileToken, whitespaceScanner.ScanJsxToken(allowMultilineJsxText: true));
        Assert.Empty(whitespaceDiagnostics.Diagnostics);

        var singleLineDiagnostics = new DiagnosticBag();
        var singleLineSource = SourceText.FromString("a\nb");
        var singleLineScanner = new Scanner(singleLineSource, singleLineDiagnostics, isJsx: true);
        Assert.Equal(SyntaxKind.JsxText, singleLineScanner.ScanJsxToken(allowMultilineJsxText: false));
        Assert.Equal("a", singleLineSource.ToString(singleLineScanner.Token.Span));
        Assert.Equal(SyntaxKind.JsxText, singleLineScanner.ScanJsxToken(allowMultilineJsxText: false));
        Assert.Equal("\nb", singleLineSource.ToString(singleLineScanner.Token.Span));
        Assert.Equal(SyntaxKind.EndOfFileToken, singleLineScanner.ScanJsxToken(allowMultilineJsxText: false));
        Assert.Empty(singleLineDiagnostics.Diagnostics);

        var identifierDiagnostics = new DiagnosticBag();
        var identifierSource = SourceText.FromString("data-test-id");
        var identifierScanner = new Scanner(identifierSource, identifierDiagnostics, isJsx: true);
        identifierScanner.NextToken();
        Assert.Equal("data", identifierSource.ToString(identifierScanner.Token.Span));
        Assert.Equal(SyntaxKind.Identifier, identifierScanner.ScanJsxIdentifier());
        Assert.Equal("data-test-id", identifierSource.ToString(identifierScanner.Token.Span));
        Assert.Equal(12, identifierScanner.Token.End);
        Assert.Empty(identifierDiagnostics.Diagnostics);

        var attributeDiagnostics = new DiagnosticBag();
        var attributeSource = SourceText.FromString("\n  \"raw\nvalue\" tail");
        var attributeScanner = new Scanner(attributeSource, attributeDiagnostics, isJsx: true);
        Assert.Equal(SyntaxKind.StringLiteral, attributeScanner.ScanJsxAttributeValue());
        Assert.Equal(0, attributeScanner.Token.FullStart);
        Assert.Equal(3, attributeScanner.Token.Start);
        Assert.Equal(14, attributeScanner.Token.End);
        Assert.Equal("\"raw\nvalue\"", attributeSource.ToString(attributeScanner.Token.Span));
        Assert.Empty(attributeDiagnostics.Diagnostics);

        var unterminatedDiagnostics = new DiagnosticBag();
        var unterminatedSource = SourceText.FromString("'abc\n");
        var unterminatedScanner = new Scanner(unterminatedSource, unterminatedDiagnostics, isJsx: true);
        Assert.Equal(SyntaxKind.StringLiteral, unterminatedScanner.ScanJsxAttributeValue());
        Assert.Equal(5, unterminatedScanner.Token.End);
        var unterminated = Assert.Single(unterminatedDiagnostics.Diagnostics);
        Assert.Equal(1002, unterminated.Code);
        Assert.Equal(new TextSpan(0, 5), unterminated.Span);
    }

    private static void AssertTokens(string text, params (SyntaxKind Kind, string TokenText)[] expected)
    {
        var (source, tokens, diagnostics) = Scan(text);
        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(expected.Length + 1, tokens.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(expected[index].Kind, tokens[index].Kind);
            Assert.Equal(expected[index].TokenText, source.ToString(tokens[index].Span));
            Assert.False(tokens[index].PrecedingLineBreak);
        }

        Assert.Equal(SyntaxKind.EndOfFileToken, tokens[^1].Kind);
    }

    private static (SourceText Source, List<Token> Tokens, DiagnosticBag Diagnostics) Scan(string text)
    {
        var source = SourceText.FromString(text);
        var diagnostics = new DiagnosticBag();
        var scanner = new Scanner(source, diagnostics);
        var tokens = new List<Token>();
        do
        {
            scanner.NextToken();
            tokens.Add(scanner.Token);
        }
        while (scanner.Token.Kind != SyntaxKind.EndOfFileToken);

        return (source, tokens, diagnostics);
    }

    private static (SourceText Source, List<Token> Tokens, DiagnosticBag Diagnostics) ScanBytes(byte[] bytes)
    {
        var source = SourceText.FromUtf8(bytes);
        var diagnostics = new DiagnosticBag();
        var scanner = new Scanner(source, diagnostics);
        var tokens = new List<Token>();
        do
        {
            scanner.NextToken();
            tokens.Add(scanner.Token);
        }
        while (scanner.Token.Kind != SyntaxKind.EndOfFileToken);

        return (source, tokens, diagnostics);
    }

    private static int ByteIndex(string text, string value) =>
        Encoding.UTF8.GetByteCount(text[..text.IndexOf(value, StringComparison.Ordinal)]);
}
