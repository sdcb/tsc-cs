using System.Text;

namespace TypeScriptCS.Text;

public sealed class SourceText
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
    private readonly byte[] _bytes;

    private SourceText(string filePath, byte[] bytes)
    {
        FilePath = filePath;
        _bytes = bytes;
    }

    public string FilePath { get; }

    public int Length => _bytes.Length;

    public ReadOnlySpan<byte> Bytes => _bytes;

    internal ReadOnlyMemory<byte> Memory => _bytes;

    public byte this[int index] => _bytes[index];

    public static SourceText FromFile(string filePath) => new(Path.GetFullPath(filePath), File.ReadAllBytes(filePath));

    public static SourceText FromString(string text, string filePath = "")
    {
        ArgumentNullException.ThrowIfNull(text);
        return new SourceText(filePath, Utf8.GetBytes(text));
    }

    public ReadOnlySpan<byte> Slice(TextSpan span) => _bytes.AsSpan(span.Start, span.Length);

    public ReadOnlySpan<byte> Slice(int start, int length) => _bytes.AsSpan(start, length);

    public string ToString(TextSpan span) => Utf8.GetString(_bytes.AsSpan(span.Start, span.Length));

    public string ToString(int start, int length) => Utf8.GetString(_bytes.AsSpan(start, length));

    public LinePosition GetLinePosition(int byteOffset)
    {
        byteOffset = Math.Clamp(byteOffset, 0, _bytes.Length);
        var line = 0;
        var lineStart = 0;
        for (var i = 0; i < byteOffset; i++)
        {
            if (_bytes[i] != (byte)'\n')
            {
                continue;
            }

            line++;
            lineStart = i + 1;
        }

        var character = Utf8.GetCharCount(_bytes, lineStart, byteOffset - lineStart);
        return new LinePosition(line, character);
    }
}

public readonly record struct LinePosition(int Line, int Character);
