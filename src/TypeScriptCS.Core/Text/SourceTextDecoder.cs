using System.Buffers.Binary;

namespace TypeScriptCS.Text;

/// <summary>
/// Decodes raw file bytes at the source-loading boundary before a <see cref="SourceText"/> is
/// created. Ported from pinned typescript-go internal/vfs/internal/internal.go:decodeBytes and
/// decodeUtf16.
/// </summary>
public static class SourceTextDecoder
{
    private const ushort ReplacementCharacter = 0xFFFD;

    /// <summary>
    /// Strips a leading UTF-8 BOM, converts BOM-marked UTF-16LE/BE input to UTF-8, and otherwise
    /// returns the bytes unchanged (including malformed UTF-8).
    /// </summary>
    public static byte[] DecodeBytes(ReadOnlySpan<byte> bytes) => DecodeBytesCore(bytes, ownedBytes: null);

    // Used by SourceText.FromFile after File.ReadAllBytes. Returning the owned array directly
    // for the common non-BOM case mirrors Go's zero-copy byte-to-string conversion in ReadFile.
    internal static byte[] DecodeOwnedBytes(byte[] bytes) => DecodeBytesCore(bytes, bytes);

    private static byte[] DecodeBytesCore(ReadOnlySpan<byte> bytes, byte[]? ownedBytes)
    {
        // Ported from internal/vfs/internal/internal.go:decodeBytes (pinned upstream
        // 89d5d5b2849a0db0957065889ca58536fa6d2e4a).
        if (bytes.Length >= 2)
        {
            if (bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return DecodeUtf16(bytes[2..], littleEndian: true);
            }

            if (bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return DecodeUtf16(bytes[2..], littleEndian: false);
            }
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return bytes[3..].ToArray();
        }

        return ownedBytes ?? bytes.ToArray();
    }

    // Ported from internal/vfs/internal/internal.go:decodeUtf16. Go allocates len(s)/2 uint16
    // units, so an odd trailing byte is ignored, and unicode/utf16.Decode replaces unpaired
    // surrogates with U+FFFD before encoding the rune sequence as UTF-8.
    private static byte[] DecodeUtf16(ReadOnlySpan<byte> bytes, bool littleEndian)
    {
        var unitCount = bytes.Length / 2;
        if (unitCount == 0)
        {
            return [];
        }

        var pairedBytes = bytes[..(unitCount * 2)];
        var output = new byte[CountUtf8Bytes(pairedBytes, littleEndian)];
        var outputPosition = 0;
        for (var unitIndex = 0; unitIndex < unitCount; unitIndex++)
        {
            var unit = ReadUnit(pairedBytes, unitIndex, littleEndian);
            if (IsHighSurrogate(unit) && unitIndex + 1 < unitCount)
            {
                var low = ReadUnit(pairedBytes, unitIndex + 1, littleEndian);
                if (IsLowSurrogate(low))
                {
                    var scalar = 0x10000 + ((unit - 0xD800) << 10) + (low - 0xDC00);
                    outputPosition += WriteUtf8Scalar(output.AsSpan(outputPosition), scalar);
                    unitIndex++;
                    continue;
                }
            }

            var rune = unit is >= 0xD800 and <= 0xDFFF ? ReplacementCharacter : unit;
            outputPosition += WriteUtf8Scalar(output.AsSpan(outputPosition), rune);
        }

        return output;
    }

    private static int CountUtf8Bytes(ReadOnlySpan<byte> bytes, bool littleEndian)
    {
        var unitCount = bytes.Length / 2;
        var byteCount = 0;
        for (var unitIndex = 0; unitIndex < unitCount; unitIndex++)
        {
            var unit = ReadUnit(bytes, unitIndex, littleEndian);
            if (unit < 0x80)
            {
                byteCount += 1;
            }
            else if (unit < 0x800)
            {
                byteCount += 2;
            }
            else if (IsHighSurrogate(unit) &&
                     unitIndex + 1 < unitCount &&
                     IsLowSurrogate(ReadUnit(bytes, unitIndex + 1, littleEndian)))
            {
                byteCount += 4;
                unitIndex++;
            }
            else
            {
                // BMP scalar values and U+FFFD replacements each occupy three UTF-8 bytes.
                byteCount += 3;
            }
        }

        return byteCount;
    }

    private static int WriteUtf8Scalar(Span<byte> destination, int scalar)
    {
        if (scalar < 0x80)
        {
            destination[0] = (byte)scalar;
            return 1;
        }

        if (scalar < 0x800)
        {
            destination[0] = (byte)(0xC0 | (scalar >> 6));
            destination[1] = (byte)(0x80 | (scalar & 0x3F));
            return 2;
        }

        if (scalar < 0x10000)
        {
            destination[0] = (byte)(0xE0 | (scalar >> 12));
            destination[1] = (byte)(0x80 | (scalar >> 6 & 0x3F));
            destination[2] = (byte)(0x80 | (scalar & 0x3F));
            return 3;
        }

        destination[0] = (byte)(0xF0 | (scalar >> 18));
        destination[1] = (byte)(0x80 | (scalar >> 12 & 0x3F));
        destination[2] = (byte)(0x80 | (scalar >> 6 & 0x3F));
        destination[3] = (byte)(0x80 | (scalar & 0x3F));
        return 4;
    }

    private static ushort ReadUnit(ReadOnlySpan<byte> bytes, int unitIndex, bool littleEndian)
    {
        var offset = unitIndex * 2;
        return littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset, 2));
    }

    private static bool IsHighSurrogate(ushort value) => value is >= 0xD800 and <= 0xDBFF;

    private static bool IsLowSurrogate(ushort value) => value is >= 0xDC00 and <= 0xDFFF;
}
