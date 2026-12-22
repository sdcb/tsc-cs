using System.Text;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class PositionMapTests
{
    [Fact]
    public void AsciiOffsetsRemainIdentical()
    {
        var map = PositionMap.Compute("plain ascii"u8);

        Assert.True(map.IsAsciiOnly);
        Assert.Equal(7, map.Utf8ToUtf16(7));
        Assert.Equal(7, map.Utf16ToUtf8(7));
    }

    [Fact]
    public void MapsMultibyteCharactersAndSurrogatePairsBidirectionally()
    {
        var bytes = Encoding.UTF8.GetBytes("aé😀b");
        var map = PositionMap.Compute(bytes);

        Assert.False(map.IsAsciiOnly);
        Assert.Equal(0, map.Utf8ToUtf16(0));
        Assert.Equal(1, map.Utf8ToUtf16(1));
        Assert.Equal(2, map.Utf8ToUtf16(3));
        Assert.Equal(4, map.Utf8ToUtf16(7));
        Assert.Equal(5, map.Utf8ToUtf16(8));
        Assert.Equal(0, map.Utf16ToUtf8(0));
        Assert.Equal(1, map.Utf16ToUtf8(1));
        Assert.Equal(3, map.Utf16ToUtf8(2));
        Assert.Equal(7, map.Utf16ToUtf8(4));
        Assert.Equal(8, map.Utf16ToUtf8(5));
    }

    [Fact]
    public void TreatsWtf8SurrogateSentinelAsOneUtf16CodeUnit()
    {
        byte[] bytes = [0xED, 0xA0, 0x80, (byte)'x'];
        var map = PositionMap.Compute(bytes);

        Assert.Equal(1, map.Utf8ToUtf16(3));
        Assert.Equal(3, map.Utf16ToUtf8(1));
        Assert.Equal(2, map.Utf8ToUtf16(4));
        Assert.Equal(4, map.Utf16ToUtf8(2));
    }

    [Fact]
    public void SourceTextDiagnosticColumnsUseUtf16Units()
    {
        var source = SourceText.FromString("x\né😀z");
        var zOffset = Encoding.UTF8.GetByteCount("x\né😀");

        Assert.Equal(new LinePosition(1, 3), source.GetLinePosition(zOffset));
        Assert.Equal(zOffset, source.Utf16OffsetToUtf8Offset(source.Utf8OffsetToUtf16Offset(zOffset)));
    }
}
