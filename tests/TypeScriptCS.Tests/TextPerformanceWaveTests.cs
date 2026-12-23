using System.Text;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class TextPerformanceWaveTests
{
    [Fact]
    public void UnescapedLiteralFastPathPreservesValidAndMalformedUtf8()
    {
        var unicode = JsStringLiteralDecoder.DecodeQuoted("'日本語😀'"u8);
        var malformed = JsStringLiteralDecoder.DecodeQuoted(new byte[] { (byte)'\'', 0xE6, 0x97, (byte)'A', (byte)'\'' });

        Assert.True(unicode.IsValid);
        Assert.Equal(Encoding.UTF8.GetBytes("日本語😀"), unicode.Utf8Bytes);
        Assert.Equal("日本語😀", unicode.Value);
        Assert.True(malformed.IsValid);
        Assert.Equal(new byte[] { 0xEF, 0xBF, 0xBD, 0xEF, 0xBF, 0xBD, (byte)'A' }, malformed.Utf8Bytes);
        Assert.Equal("\uFFFD\uFFFDA", malformed.Value);
    }

    [Fact]
    public void FastPathPreservesWtf8SurrogatesAndCombinesAdjacentPairs()
    {
        var pair = JsStringLiteralDecoder.DecodeQuoted(new byte[]
        {
            (byte)'\'', 0xED, 0xA0, 0xBD, 0xED, 0xB8, 0x80, (byte)'\'',
        });
        var lone = JsStringLiteralDecoder.DecodeQuoted(new byte[]
        {
            (byte)'\'', 0xED, 0xA0, 0x80, (byte)'\'',
        });

        Assert.True(pair.IsValid);
        Assert.Equal(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, pair.Utf8Bytes);
        Assert.Equal("😀", pair.Value);
        Assert.True(lone.IsValid);
        Assert.Equal(new byte[] { 0xED, 0xA0, 0x80 }, lone.Utf8Bytes);
        Assert.Equal("\uD800", lone.Value);
    }

    [Fact]
    public void QuoteUsesExactLegacyEscapingWithAndWithoutEscapes()
    {
        Assert.Equal("\"plain-ascii\"", JsStringCodec.Quote("plain-ascii"));
        Assert.Equal("\"日本語\\ud83d\\ude00\"", JsStringCodec.Quote("日本語😀"));
        Assert.Equal(
            "\"a\\\"\\\\\\b\\f\\n\\r\\t\\u0001\\u001f\"",
            JsStringCodec.Quote("a\"\\\b\f\n\r\t\u0001\u001f"));
        Assert.Equal("\"\\ud800\\udc00\"", JsStringCodec.Quote("\uD800\uDC00"));
        Assert.Equal("\"é\u2028\"", JsStringCodec.Quote("é\u2028"));
    }

    [Fact]
    public void ValidUtf8ConversionMatchesCodecAndInvalidInputStillUsesReplacement()
    {
        var valid = Encoding.UTF8.GetBytes("日本語😀");
        var invalid = new byte[] { 0xE6, 0x97, (byte)'A' };

        Assert.Equal("日本語😀", JsStringCodec.ToUtf16String(valid));
        Assert.Equal("\uFFFD\uFFFDA", JsStringCodec.ToUtf16String(invalid));
    }

    [Fact]
    public void ShortLinePositionLookupMatchesPositionMapAtEveryByteOffset()
    {
        byte[] shortText =
        [
            (byte)'a', 0xC3, 0xA9, (byte)'b', 0xF0, 0x9F, 0x98, 0x80,
            (byte)'\r', (byte)'\n', (byte)'c', 0xED, 0xA0, 0x80, (byte)'d',
            0xE6, 0x97, (byte)'A', (byte)'\n', (byte)'z',
        ];
        var longText = new byte[320];
        Array.Fill(longText, (byte)'x');
        longText[250] = 0xC3;
        longText[251] = 0xA9;
        longText[270] = 0xF0;
        longText[271] = 0x9F;
        longText[272] = 0x98;
        longText[273] = 0x80;
        longText[300] = 0xED;
        longText[301] = 0xA0;
        longText[302] = 0x80;
        longText[310] = (byte)'\n';
        longText[311] = (byte)'q';

        AssertMatchesPositionMap(shortText);
        AssertMatchesPositionMap(longText);
    }

    private static void AssertMatchesPositionMap(byte[] bytes)
    {
        var source = SourceText.FromUtf8(bytes);
        var map = PositionMap.Compute(bytes);
        for (var offset = 0; offset <= bytes.Length; offset++)
        {
            var actual = source.GetLinePosition(offset);
            var lineStart = source.GetLineStart(actual.Line);
            var expectedCharacter = map.Utf8ToUtf16(offset) - map.Utf8ToUtf16(lineStart);

            Assert.Equal(expectedCharacter, actual.Character);
        }
    }
}
