using System.Text;
using TypeScriptCS.StringUtil;

namespace TypeScriptCS.Tests;

public sealed class JsStringLiteralDecoderTests
{
    [Fact]
    public void DecodesCommonUnicodeAndHexEscapes()
    {
        var raw = Encoding.UTF8.GetBytes("\"a\\n\\u4e16\\x21\\u{1F600}\"");

        var decoded = JsStringLiteralDecoder.DecodeQuoted(raw);

        Assert.True(decoded.IsValid);
        Assert.Equal("a\n世!😀", decoded.Value);
    }

    [Fact]
    public void PreservesLoneSurrogatesAndCombinesEscapedPairs()
    {
        var pair = JsStringLiteralDecoder.DecodeQuoted("\"\\uD83D\\uDE00\""u8);
        var lone = JsStringLiteralDecoder.DecodeQuoted("\"\\uD800\""u8);

        Assert.Equal("😀", pair.Value);
        Assert.Equal(1, lone.Value.Length);
        Assert.Equal('\uD800', lone.Value[0]);
    }

    [Fact]
    public void HandlesLegacyOctalAndLineContinuations()
    {
        var octal = JsStringLiteralDecoder.DecodeQuoted("\"\\101\\x42\""u8);
        var continued = JsStringLiteralDecoder.DecodeQuoted("\"line\\\r\nnext\""u8);

        Assert.Equal("AB", octal.Value);
        Assert.Equal("linenext", continued.Value);
        Assert.True(octal.IsValid);
        Assert.True(continued.IsValid);
    }

    [Fact]
    public void MarksMalformedEscapesInvalidAndUsesReplacementCharacter()
    {
        var decoded = JsStringLiteralDecoder.DecodeQuoted("\"\\xG1\""u8);

        Assert.False(decoded.IsValid);
        Assert.StartsWith("\uFFFD", decoded.Value, StringComparison.Ordinal);
    }
}
