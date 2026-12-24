using System.Buffers;
using System.Text;

namespace TypeScriptCS.Text;

public sealed class SourceText
{
    private const int DirectUtf16ScanLength = 256;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
    private static int s_nextIdentityHashCode;
    private readonly byte[] _bytes;
    private int[]? _lineStarts;
    private PositionMap? _positionMap;

    private SourceText(string filePath, byte[] bytes)
    {
        FilePath = filePath;
        _bytes = bytes;
        IdentityHashCode = System.Threading.Interlocked.Increment(ref s_nextIdentityHashCode);
    }

    public string FilePath { get; }

    internal int IdentityHashCode { get; }

    public int Length => _bytes.Length;

    public ReadOnlySpan<byte> Bytes => _bytes;

    internal ReadOnlyMemory<byte> Memory => _bytes;

    public byte this[int index] => _bytes[index];

    /// <summary>
    /// Reads a file at its normalized full path and applies the pinned VFS byte decoding
    /// (UTF-8 BOM removal or BOM-marked UTF-16LE/BE conversion to UTF-8) before parsing.
    /// </summary>
    public static SourceText FromFile(string filePath) =>
        FromFile(filePath, Path.GetFullPath(filePath));

    internal static SourceText FromFile(string filePath, string normalizedPath) =>
        new(normalizedPath, SourceTextDecoder.DecodeOwnedBytes(File.ReadAllBytes(filePath)));

    /// <summary>
    /// Encodes a caller-provided host string directly as UTF-8. This does not apply the VFS
    /// BOM-decoding rules; use <see cref="FromFile"/> for bytes read from disk.
    /// </summary>
    public static SourceText FromString(string text, string filePath = "")
    {
        ArgumentNullException.ThrowIfNull(text);
        return new SourceText(filePath, Utf8.GetBytes(text));
    }

    /// <summary>
    /// Creates source text from bytes that are already in the compiler's source-byte domain.
    /// The bytes are preserved exactly; no VFS BOM decoding is applied.
    /// </summary>
    public static SourceText FromUtf8(ReadOnlySpan<byte> bytes, string filePath = "") => new(filePath, bytes.ToArray());

    internal static SourceText FromOwnedUtf8(byte[] bytes, string filePath = "") => new(filePath, bytes);

    public int LineCount => LineStarts.Length;

    public PositionMap PositionMap => Volatile.Read(ref _positionMap) ?? Interlocked.CompareExchange(
        ref _positionMap,
        PositionMap.Compute(_bytes),
        null) ?? _positionMap!;

    public int Utf8OffsetToUtf16Offset(int byteOffset) => PositionMap.Utf8ToUtf16(byteOffset);

    public int Utf16OffsetToUtf8Offset(int utf16Offset) => PositionMap.Utf16ToUtf8(utf16Offset);

    public ReadOnlySpan<byte> Slice(TextSpan span) => _bytes.AsSpan(span.Start, span.Length);

    public ReadOnlySpan<byte> Slice(int start, int length) => _bytes.AsSpan(start, length);

    public bool SpanEquals(TextSpan left, TextSpan right) => Slice(left).SequenceEqual(Slice(right));

    public string ToString(TextSpan span) => Utf8.GetString(_bytes.AsSpan(span.Start, span.Length));

    public string ToString(int start, int length) => Utf8.GetString(_bytes.AsSpan(start, length));

    public LinePosition GetLinePosition(int byteOffset)
    {
        byteOffset = Math.Clamp(byteOffset, 0, _bytes.Length);
        var lineStarts = LineStarts;
        var line = FindLine(lineStarts, byteOffset);
        var lineStart = lineStarts[line];
        var relativeOffset = byteOffset - lineStart;
        var character = relativeOffset <= DirectUtf16ScanLength
            ? CountUtf16CodeUnits(_bytes.AsSpan(lineStart, relativeOffset))
            : Utf8OffsetToUtf16Offset(byteOffset) - Utf8OffsetToUtf16Offset(lineStart);
        return new LinePosition(line, character);
    }

    public int GetLineStart(int line)
    {
        var lineStarts = LineStarts;
        if ((uint)line >= (uint)lineStarts.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(line));
        }

        return lineStarts[line];
    }

    private int[] LineStarts
    {
        get
        {
            var existing = Volatile.Read(ref _lineStarts);
            if (existing is not null)
            {
                return existing;
            }

            var starts = new List<int> { 0 };
            var bytes = _bytes;
            var position = 0;
            while (position < bytes.Length)
            {
                var offset = bytes.AsSpan(position).IndexOfAny((byte)'\r', (byte)'\n', (byte)0xE2);
                if (offset < 0)
                {
                    break;
                }

                position += offset;
                var current = bytes[position];
                if (current == '\r')
                {
                    if (position + 1 < bytes.Length && bytes[position + 1] == '\n')
                    {
                        position++;
                    }

                    starts.Add(++position);
                }
                else if (current == '\n')
                {
                    starts.Add(++position);
                }
                else if (position + 2 < bytes.Length && bytes[position + 1] == 0x80 && bytes[position + 2] is 0xA8 or 0xA9)
                {
                    position += 3;
                    starts.Add(position);
                }
                else
                {
                    position++;
                }
            }

            var computed = starts.ToArray();
            return Interlocked.CompareExchange(ref _lineStarts, computed, null) ?? computed;
        }
    }

    private static int FindLine(int[] lineStarts, int byteOffset)
    {
        var low = 0;
        var high = lineStarts.Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) >> 1);
            if (lineStarts[middle] <= byteOffset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return Math.Max(0, high);
    }

    private static int CountUtf16CodeUnits(ReadOnlySpan<byte> text)
    {
        var position = 0;
        var utf16Length = 0;
        while (position < text.Length)
        {
            var asciiLength = text[position..].IndexOfAnyInRange((byte)0x80, (byte)0xFF);
            if (asciiLength < 0)
            {
                return utf16Length + text.Length - position;
            }

            position += asciiLength;
            utf16Length += asciiLength;
            var current = text[position];
            if (current == 0xED &&
                position + 2 < text.Length &&
                text[position + 1] is >= 0xA0 and <= 0xBF &&
                text[position + 2] is >= 0x80 and <= 0xBF)
            {
                position += 3;
                utf16Length++;
                continue;
            }

            var status = Rune.DecodeFromUtf8(text[position..], out var decoded, out var consumed);
            if (status == OperationStatus.Done)
            {
                position += consumed;
                utf16Length += decoded.Value >= 0x10000 ? 2 : 1;
            }
            else
            {
                position++;
                utf16Length++;
            }
        }

        return utf16Length;
    }
}

public readonly record struct LinePosition(int Line, int Character);
