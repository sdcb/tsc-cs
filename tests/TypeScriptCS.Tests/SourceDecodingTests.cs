using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SourceDecodingTests
{
    public static TheoryData<string, byte[]> EmptyFileCases => new()
    {
        { "zero bytes", [] },
        { "UTF-8 BOM only", [0xEF, 0xBB, 0xBF] },
        { "UTF-16LE BOM only", [0xFF, 0xFE] },
        { "UTF-16BE BOM only", [0xFE, 0xFF] },
        { "UTF-16LE BOM with one trailing byte", [0xFF, 0xFE, 0x61] },
        { "UTF-16BE BOM with one trailing byte", [0xFE, 0xFF, 0x61] },
    };

    [Fact]
    public void FromFileStripsUtf8BomBeforeByteOffsetsAreAssigned()
    {
        // Upstream vfstest.TestBOM expects ReadFile to return the payload without the BOM.
        const string text = "const x = 1;";
        var payload = Encoding.UTF8.GetBytes(text);
        byte[] fileBytes = [0xEF, 0xBB, 0xBF, .. payload];

        var source = LoadFile(fileBytes);

        Assert.Equal(payload, source.Bytes.ToArray());
        Assert.Equal(payload.Length, source.Length);

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(source, diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var first = Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements));
        Assert.Equal(0, first.Span.Start);
        Assert.Equal(new TextSpan(6, 1), first.DeclarationList.Declarations[0].Name.Span);
        Assert.Equal(new LinePosition(0, 6), source.GetLinePosition(6));
    }

    [Fact]
    public void FromFileDecodesUtf16LittleEndianBomToUtf8()
    {
        // Upstream vfstest.TestBOM (LittleEndian) uses the same payload.
        const string text = "hello, world";
        var source = LoadFile(Utf16WithBom(text, littleEndian: true));

        Assert.Equal(Encoding.UTF8.GetBytes(text), source.Bytes.ToArray());
        Assert.Equal(text.Length, source.Length);
    }

    [Fact]
    public void FromFileDecodesUtf16BigEndianBomAndSupplementaryCharactersToUtf8()
    {
        // Upstream vfstest.TestBOM (BigEndian) exercises BOM-based byte order selection;
        // Go utf16.Decode emits one four-byte UTF-8 scalar for a valid surrogate pair.
        const string text = "aé中😀";
        var source = LoadFile(Utf16WithBom(text, littleEndian: false));

        Assert.Equal(
            [0x61, 0xC3, 0xA9, 0xE4, 0xB8, 0xAD, 0xF0, 0x9F, 0x98, 0x80],
            source.Bytes.ToArray());
    }

    [Fact]
    public void FromFileReplacesUnpairedUtf16SurrogatesAndIgnoresOddTrailingByte()
    {
        // Go utf16.Decode maps each unpaired surrogate to U+FFFD. decodeUtf16 allocates
        // len(s)/2 uint16 units, so binary.Read ignores an odd trailing byte.
        byte[] units =
        [
            0x00, 0xD8, // lone high surrogate
            0x41, 0x00, // A
            0x00, 0xDC, // lone low surrogate
            0x3D, 0xD8, 0x00, 0xDE, // valid U+1F600 surrogate pair
            0x00, 0xD8, 0x42, 0x00, // high surrogate followed by a non-low unit
            0x7A, // odd trailing byte, dropped
        ];
        byte[] fileBytes = [0xFF, 0xFE, .. units];

        var source = LoadFile(fileBytes);

        Assert.Equal(
            [
                0xEF, 0xBF, 0xBD,
                0x41,
                0xEF, 0xBF, 0xBD,
                0xF0, 0x9F, 0x98, 0x80,
                0xEF, 0xBF, 0xBD, 0x42,
            ],
            source.Bytes.ToArray());
    }

    [Fact]
    public void FromFilePreservesMalformedNonBomBytesExactly()
    {
        // decodeBytes returns a non-BOM Go string as-is. It does not validate or normalize
        // malformed UTF-8 and only recognizes BOM bytes at the beginning of the file.
        byte[] raw = [0x61, 0xFF, 0x62, 0xC3, 0x28, 0xED, 0xA0, 0x80, 0x00, 0xEF, 0xBB, 0xBF, 0xFE, 0x61];

        var source = LoadFile(raw);

        Assert.Equal(raw, source.Bytes.ToArray());
        Assert.Equal(raw.Length, source.Length);
        Assert.Equal((byte)0x61, source[0]);
        Assert.Equal((byte)0xEF, source[9]);
        Assert.Equal((byte)0xBF, source[11]);
    }

    [Theory]
    [MemberData(nameof(EmptyFileCases))]
    public void FromFileDecodesEmptyAndBomOnlyInputsToEmpty(string _, byte[] fileBytes)
    {
        var source = LoadFile(fileBytes);

        Assert.Equal(0, source.Length);
        Assert.Empty(source.Bytes.ToArray());
        Assert.Equal(1, source.LineCount);
        Assert.Equal(new LinePosition(0, 0), source.GetLinePosition(0));
    }

    [Fact]
    public void FromFileDecodesUtf16BeforeComputingAstAndLineOffsets()
    {
        const string text = "const 𝒜 = 'é';\r\nconst x = 1;";
        var expectedBytes = Encoding.UTF8.GetBytes(text);
        var source = LoadFile(Utf16WithBom(text, littleEndian: false));

        Assert.Equal(expectedBytes, source.Bytes.ToArray());
        Assert.Equal(6, Encoding.UTF8.GetByteCount("const "));
        Assert.Equal(Encoding.UTF8.GetByteCount("const 𝒜 = 'é';\r\n"), source.GetLineStart(1));

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(source, diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(2, file.Statements.Count);

        var first = Assert.IsType<VariableStatementSyntax>(file.Statements[0]);
        var firstDeclaration = first.DeclarationList.Declarations[0];
        Assert.Equal(0, first.Span.Start);
        Assert.Equal(new TextSpan(6, 4), firstDeclaration.Name.Span);
        Assert.Equal(new LinePosition(0, 6), source.GetLinePosition(firstDeclaration.Name.Span.Start));
        Assert.Equal(new LinePosition(0, 8), source.GetLinePosition(firstDeclaration.Name.Span.End));

        var second = Assert.IsType<VariableStatementSyntax>(file.Statements[1]);
        Assert.Equal(source.GetLineStart(1), second.Span.Start);
        Assert.Equal(new LinePosition(1, 0), source.GetLinePosition(second.Span.Start));
    }

    [Fact]
    public void ExplicitInMemoryFactoriesKeepTheirExistingEncodingContracts()
    {
        const string hostText = "\uFEFFcafé";
        var hostSource = SourceText.FromString(hostText);
        Assert.Equal(Encoding.UTF8.GetBytes(hostText), hostSource.Bytes.ToArray());
        Assert.Equal(8, hostSource.Length);

        var loneSurrogateSource = SourceText.FromString("\uD800");
        Assert.Equal(new byte[] { 0xEF, 0xBF, 0xBD }, loneSurrogateSource.Bytes.ToArray());

        byte[] alreadyDecoded = [0xEF, 0xBB, 0xBF, (byte)'x'];
        var explicitSource = SourceText.FromUtf8(alreadyDecoded);
        Assert.Equal(alreadyDecoded, explicitSource.Bytes.ToArray());
    }

    private static SourceText LoadFile(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"typescriptcs-source-decoding-{Guid.NewGuid():N}.ts");
        File.WriteAllBytes(path, bytes);
        try
        {
            return SourceText.FromFile(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] Utf16WithBom(string text, bool littleEndian)
    {
        var encoding = new UnicodeEncoding(bigEndian: !littleEndian, byteOrderMark: false, throwOnInvalidBytes: false);
        var payload = encoding.GetBytes(text);
        byte[] result = new byte[payload.Length + 2];
        result[0] = littleEndian ? (byte)0xFF : (byte)0xFE;
        result[1] = littleEndian ? (byte)0xFE : (byte)0xFF;
        payload.CopyTo(result, 2);
        return result;
    }
}
