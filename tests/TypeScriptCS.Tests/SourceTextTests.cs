using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SourceTextTests
{
    [Fact]
    public void BuildsLineMapForEveryEcmaScriptLineTerminator()
    {
        const string text = "a\r\nb\rc\nd\u2028e\u2029f";
        var source = SourceText.FromString(text);

        Assert.Equal(6, source.LineCount);
        Assert.Equal(0, source.GetLinePosition(0).Line);
        Assert.Equal(new LinePosition(1, 0), source.GetLinePosition(Encoding.UTF8.GetByteCount("a\r\n")));
        Assert.Equal(new LinePosition(2, 0), source.GetLinePosition(Encoding.UTF8.GetByteCount("a\r\nb\r")));
        Assert.Equal(new LinePosition(3, 0), source.GetLinePosition(Encoding.UTF8.GetByteCount("a\r\nb\rc\n")));
        Assert.Equal(new LinePosition(4, 0), source.GetLinePosition(Encoding.UTF8.GetByteCount("a\r\nb\rc\nd\u2028")));
        Assert.Equal(new LinePosition(5, 0), source.GetLinePosition(Encoding.UTF8.GetByteCount("a\r\nb\rc\nd\u2028e\u2029")));
    }

    [Fact]
    public void ReportsColumnsInUtf16CodeUnits()
    {
        var source = SourceText.FromString("x\n😀y");
        var yOffset = Encoding.UTF8.GetByteCount("x\n😀");

        Assert.Equal(new LinePosition(1, 2), source.GetLinePosition(yOffset));
        Assert.Equal(2, source.GetLineStart(1));
    }

    [Fact]
    public void DiagnosticBagSortsDeterministicallyAndRemovesExactDuplicates()
    {
        var source = SourceText.FromString("abc", "a.ts");
        var bag = new DiagnosticBag();
        bag.ReportError(source, new TextSpan(2, 1), 2000, "later");
        bag.ReportError(source, new TextSpan(0, 1), 2000, "first");
        bag.ReportError(source, new TextSpan(0, 1), 2000, "first");
        bag.Report(source, new TextSpan(1, 1), DiagnosticSeverity.Warning, 1000, "warning");

        bag.SortAndDeduplicate();

        Assert.Equal(3, bag.Count);
        Assert.Equal([0, 1, 2], bag.Diagnostics.Select(static diagnostic => diagnostic.Span.Start));
        Assert.True(bag.HasErrors);
        Assert.True(bag.HasWarnings);
    }
}
