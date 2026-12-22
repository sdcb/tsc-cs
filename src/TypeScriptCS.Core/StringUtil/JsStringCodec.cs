using System.Buffers;
using System.Text;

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

    public static byte[] CombineSurrogatePairs(ReadOnlySpan<byte> text)
    {
        var containsLead = text.IndexOf(SurrogateLead) >= 0;
        if (!containsLead)
        {
            return text.ToArray();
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
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 0x20 || char.IsSurrogate(character))
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}
