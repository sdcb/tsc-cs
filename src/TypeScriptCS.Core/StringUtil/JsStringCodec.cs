using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace TypeScriptCS.StringUtil;

/// <summary>
/// Lossless JavaScript-string byte codec ported from pinned typescript-go stringutil.
/// Lone UTF-16 surrogates are represented as three-byte WTF-8 sentinels inside owned byte strings.
/// </summary>
public static class JsStringCodec
{
    private const byte SurrogateLead = 0xED;
    private const int SurrogateLeadBits = 0xD000;

    public static int DecodeRune(ReadOnlySpan<byte> text, out int utf8Length)
    {
        if (text.Length >= 3 && text[0] == SurrogateLead && text[1] is >= 0xA0 and <= 0xBF && text[2] is >= 0x80 and <= 0xBF)
        {
            utf8Length = 3;
            return SurrogateLeadBits | (text[1] & 0x3F) << 6 | text[2] & 0x3F;
        }

        if (!text.IsEmpty && text[0] < 0x80)
        {
            utf8Length = 1;
            return text[0];
        }

        var status = Rune.DecodeFromUtf8(text, out var rune, out var consumed);
        if (status != OperationStatus.Done)
        {
            utf8Length = 1;
            return 0xFFFD;
        }

        utf8Length = consumed;
        return rune.Value;
    }

    public static int EncodeRune(Span<byte> destination, int rune)
    {
        if (rune is >= 0xD800 and <= 0xDFFF)
        {
            if (destination.Length < 3)
            {
                throw new ArgumentException("Destination is too small for a surrogate sentinel.", nameof(destination));
            }

            destination[0] = SurrogateLead;
            destination[1] = (byte)(0x80 | rune >> 6 & 0x3F);
            destination[2] = (byte)(0x80 | rune & 0x3F);
            return 3;
        }

        if (!Rune.TryCreate(rune, out var scalar))
        {
            scalar = Rune.ReplacementChar;
        }

        return scalar.EncodeToUtf8(destination);
    }

    public static byte[] EncodeRune(int rune)
    {
        Span<byte> buffer = stackalloc byte[4];
        var length = EncodeRune(buffer, rune);
        return buffer[..length].ToArray();
    }

    public static byte[] CombineSurrogatePairs(ReadOnlySpan<byte> text) =>
        CombineSurrogatePairsOwned(text.ToArray());

    internal static byte[] CombineSurrogatePairsOwned(byte[] text)
    {
        var containsLead = text.AsSpan().IndexOf(SurrogateLead) >= 0;
        if (!containsLead)
        {
            return text;
        }

        var output = new List<byte>(text.Length);
        var position = 0;
        Span<byte> encoded = stackalloc byte[4];
        while (position < text.Length)
        {
            var first = DecodeRune(text[position..], out var firstSize);
            if (first is >= 0xD800 and <= 0xDBFF && position + firstSize < text.Length)
            {
                var second = DecodeRune(text[(position + firstSize)..], out var secondSize);
                if (second is >= 0xDC00 and <= 0xDFFF)
                {
                    var scalar = 0x10000 + ((first - 0xD800) << 10) + (second - 0xDC00);
                    var encodedLength = EncodeRune(encoded, scalar);
                    for (var i = 0; i < encodedLength; i++)
                    {
                        output.Add(encoded[i]);
                    }

                    position += firstSize + secondSize;
                    continue;
                }
            }

            for (var i = 0; i < firstSize; i++)
            {
                output.Add(text[position + i]);
            }

            position += firstSize;
        }

        return output.ToArray();
    }

    public static string ToUtf16String(ReadOnlySpan<byte> text)
    {
        if (Utf8.IsValid(text))
        {
            return Encoding.UTF8.GetString(text);
        }

        var builder = new StringBuilder(text.Length);
        var position = 0;
        while (position < text.Length)
        {
            var rune = DecodeRune(text[position..], out var size);
            position += size;
            if (rune <= 0xFFFF)
            {
                builder.Append((char)rune);
            }
            else
            {
                var scalar = rune - 0x10000;
                builder.Append((char)(0xD800 + (scalar >> 10)));
                builder.Append((char)(0xDC00 + (scalar & 0x3FF)));
            }
        }

        return builder.ToString();
    }

    public static byte[] FromUtf16String(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var output = new List<byte>(text.Length);
        Span<byte> encoded = stackalloc byte[4];
        for (var i = 0; i < text.Length; i++)
        {
            var unit = text[i];
            if (char.IsHighSurrogate(unit) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                var scalar = 0x10000 + ((unit - 0xD800) << 10) + (text[i + 1] - 0xDC00);
                var length = EncodeRune(encoded, scalar);
                for (var j = 0; j < length; j++)
                {
                    output.Add(encoded[j]);
                }

                i++;
            }
            else
            {
                var length = EncodeRune(encoded, unit);
                for (var j = 0; j < length; j++)
                {
                    output.Add(encoded[j]);
                }
            }
        }

        return output.ToArray();
    }

    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var length = 2;
        var requiresEscaping = false;
        foreach (var character in value)
        {
            switch (character)
            {
                case '"':
                case '\\':
                case '\b':
                case '\f':
                case '\n':
                case '\r':
                case '\t':
                    length += 2;
                    requiresEscaping = true;
                    break;
                default:
                    if (character < 0x20 || char.IsSurrogate(character))
                    {
                        length += 6;
                        requiresEscaping = true;
                    }
                    else
                    {
                        length++;
                    }

                    break;
            }
        }

        if (!requiresEscaping)
        {
            return string.Concat("\"", value, "\"");
        }

        if (length <= 256)
        {
            Span<char> destination = stackalloc char[length];
            WriteQuoted(destination, value);
            return new string(destination);
        }

        return string.Create(length, value, static (destination, source) => WriteQuoted(destination, source));
    }

    private static void WriteQuoted(Span<char> destination, string value)
    {
        var position = 0;
        destination[position++] = '"';
        foreach (var character in value)
        {
            switch (character)
            {
                case '"':
                    destination[position++] = '\\';
                    destination[position++] = '"';
                    break;
                case '\\':
                    destination[position++] = '\\';
                    destination[position++] = '\\';
                    break;
                case '\b':
                    destination[position++] = '\\';
                    destination[position++] = 'b';
                    break;
                case '\f':
                    destination[position++] = '\\';
                    destination[position++] = 'f';
                    break;
                case '\n':
                    destination[position++] = '\\';
                    destination[position++] = 'n';
                    break;
                case '\r':
                    destination[position++] = '\\';
                    destination[position++] = 'r';
                    break;
                case '\t':
                    destination[position++] = '\\';
                    destination[position++] = 't';
                    break;
                default:
                    if (character < 0x20 || char.IsSurrogate(character))
                    {
                        destination[position++] = '\\';
                        destination[position++] = 'u';
                        destination[position++] = HexDigits[(character >> 12) & 0xF];
                        destination[position++] = HexDigits[(character >> 8) & 0xF];
                        destination[position++] = HexDigits[(character >> 4) & 0xF];
                        destination[position++] = HexDigits[character & 0xF];
                    }
                    else
                    {
                        destination[position++] = character;
                    }

                    break;
            }
        }

        destination[position] = '"';
    }

    private const string HexDigits = "0123456789abcdef";
}
