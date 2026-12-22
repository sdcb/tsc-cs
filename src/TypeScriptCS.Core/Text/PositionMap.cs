using System.Buffers;
using System.Text;

namespace TypeScriptCS.Text;

/// <summary>
/// Bidirectional mapping between UTF-8 byte offsets used by typescript-go and UTF-16 code-unit
/// offsets used by JavaScript and TypeScript. Ported from pinned upstream internal/ast/positionmap.go.
/// </summary>
public sealed class PositionMap
{
    private readonly Entry[] _entries;

    private PositionMap(Entry[] entries)
    {
        _entries = entries;
        IsAsciiOnly = entries.Length == 0;
    }

    public static PositionMap Empty { get; } = new([]);

    public bool IsAsciiOnly { get; }

    public static PositionMap Compute(ReadOnlySpan<byte> text)
    {
        List<Entry>? entries = null;
        var delta = 0;
        var position = 0;
        while (position < text.Length)
        {
            var current = text[position];
            if (current < 0x80)
            {
                position++;
                continue;
            }

            var size = 1;
            var isSurrogateSentinel = current == 0xED &&
                                      position + 2 < text.Length &&
                                      text[position + 1] is >= 0xA0 and <= 0xBF &&
                                      text[position + 2] is >= 0x80 and <= 0xBF;
            var rune = 0xFFFD;
            if (isSurrogateSentinel)
            {
                size = 3;
                rune = 0xD000 | (text[position + 1] & 0x3F) << 6 | text[position + 2] & 0x3F;
            }
            else
            {
                var status = Rune.DecodeFromUtf8(text[position..], out var decoded, out var consumed);
                if (status == OperationStatus.Done)
                {
                    rune = decoded.Value;
                    size = consumed;
                }
            }

            var utf16Size = rune >= 0x10000 ? 2 : 1;
            delta += size - utf16Size;
            entries ??= [];
            entries.Add(new Entry(position + size, delta));
            position += size;
        }

        return entries is null ? Empty : new PositionMap(entries.ToArray());
    }

    public int Utf8ToUtf16(int utf8Offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(utf8Offset);
        if (IsAsciiOnly)
        {
            return utf8Offset;
        }

        var low = 0;
        var high = _entries.Length;
        while (low < high)
        {
            var middle = low + ((high - low) >> 1);
            if (_entries[middle].Utf8Position <= utf8Offset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low == 0 ? utf8Offset : utf8Offset - _entries[low - 1].Delta;
    }

    public int Utf16ToUtf8(int utf16Offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(utf16Offset);
        if (IsAsciiOnly)
        {
            return utf16Offset;
        }

        var low = 0;
        var high = _entries.Length;
        while (low < high)
        {
            var middle = low + ((high - low) >> 1);
            var entry = _entries[middle];
            if (entry.Utf8Position - entry.Delta <= utf16Offset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low == 0 ? utf16Offset : utf16Offset + _entries[low - 1].Delta;
    }

    private readonly record struct Entry(int Utf8Position, int Delta);
}
