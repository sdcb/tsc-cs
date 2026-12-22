using System.Text;
using TypeScriptCS.Emit;

namespace TypeScriptCS.Tests;

public sealed class CodeWriterTests
{
    [Fact]
    public void WritesAsciiAndUnicodeUtf8WithoutChangingContent()
    {
        var writer = new CodeWriter();
        writer.Indent();
        writer.WriteUtf8("const caf"u8);
        writer.WriteUtf8(Encoding.UTF8.GetBytes("é = '世界 😀';\n"));
        writer.WriteUtf8("next"u8);

        Assert.Equal("    const café = '世界 😀';\n    next", writer.ToString());
        Assert.Equal(1, writer.CurrentLine);
        Assert.Equal(8, writer.NextWriteColumn);
    }

    [Fact]
    public void PreSizingPreservesWriterStateAndCapacity()
    {
        var writer = new CodeWriter();
        writer.EnsureCapacity(64 * 1024);
        writer.Write("header");
        writer.WriteLine();
        writer.WriteUtf8("body"u8);

        Assert.Equal("header\nbody", writer.ToString());
        Assert.Equal(1, writer.CurrentLine);
        Assert.Equal(4, writer.NextWriteColumn);
    }
}
