using System.Text;
using TypeScriptCS.StringUtil;

namespace TypeScriptCS.Tests;

public sealed class JsStringCodecTests
{
    [Fact]
    public void RoundTripsValidScalarsAndLoneSurrogates()
    {
        const string text = "a\uD800é😀\uDC00";

        var bytes = JsStringCodec.FromUtf16String(text);
        var restored = JsStringCodec.ToUtf16String(bytes);

        Assert.Equal(text, restored);
        Assert.Contains(Encoding.UTF8.GetBytes("a"), bytes);
        Assert.Equal(13, bytes.Length); // a(1) + sentinel(3) + e-acute(2) + emoji(4) + sentinel(3)
    }

    [Fact]
    public void CombinesAdjacentHighAndLowSurrogatesIntoOneUtf8Scalar()
    {
        var high = JsStringCodec.EncodeRune(0xD83D);
        var low = JsStringCodec.EncodeRune(0xDE00);
        byte[] joined = [.. high, .. low];

        Assert.Equal(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, JsStringCodec.CombineSurrogatePairs(joined));
        Assert.Equal("😀", JsStringCodec.ToUtf16String(joined));
    }

    [Fact]
    public void UsesUpstreamWtf8SentinelLayoutForSurrogates()
    {
        Assert.Equal(new byte[] { 0xED, 0xA0, 0x80 }, JsStringCodec.EncodeRune(0xD800));
        Assert.Equal(0xD800, JsStringCodec.DecodeRune(new byte[] { 0xED, 0xA0, 0x80 }, out var size));
        Assert.Equal(3, size);
    }
}
