using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace TypeScriptCS.StringUtil;

public readonly record struct DecodedJavaScriptString(byte[] Utf8Bytes, bool IsValid)
{
    public string Value => JsStringCodec.ToUtf16String(Utf8Bytes);
}

/// <summary>Decodes raw quoted JavaScript string source into the lossless WTF-8 value domain.</summary>
public static class JsStringLiteralDecoder
{
    public static DecodedJavaScriptString DecodeQuoted(ReadOnlySpan<byte> rawLiteral)
        => DecodeCore(rawLiteral, normalizeLineTerminators: false);

    public static DecodedJavaScriptString DecodeTemplate(ReadOnlySpan<byte> rawLiteral)
        => DecodeCore(rawLiteral, normalizeLineTerminators: true);

    private static DecodedJavaScriptString DecodeCore(ReadOnlySpan<byte> rawLiteral, bool normalizeLineTerminators)
    {
        if (rawLiteral.Length < 2 || rawLiteral[0] is not ((byte)'\'' or (byte)'"' or (byte)'`') || rawLiteral[^1] != rawLiteral[0])
        {
            return new DecodedJavaScriptString([], false);
        }

        var content = rawLiteral[1..^1];
        if (content.IndexOfAny((byte)'\\', (byte)'\r', (byte)'\n') < 0 && Utf8.IsValid(content))
        {
            return new DecodedJavaScriptString(
                JsStringCodec.CombineSurrogatePairsOwned(content.ToArray()),
                true);
        }

        var output = new List<byte>(rawLiteral.Length);
        var valid = true;
        var position = 1;
        var end = rawLiteral.Length - 1;
        while (position < end)
        {
            var current = rawLiteral[position];
            if (current != '\\')
            {
                if (current == '\r')
                {
                    if (normalizeLineTerminators)
                    {
                        output.Add((byte)'\n');
                        position += position + 1 < end && rawLiteral[position + 1] == '\n' ? 2 : 1;
                        continue;
                    }

                    valid = false;
                    position += position + 1 < end && rawLiteral[position + 1] == '\n' ? 2 : 1;
                    continue;
                }

                if (current == '\n')
                {
                    if (normalizeLineTerminators)
                    {
                        output.Add(current);
                    }
                    else
                    {
                        valid = false;
                    }

                    position++;
                    continue;
                }

                var rune = JsStringCodec.DecodeRune(rawLiteral[position..end], out var size);
                AppendRune(output, rune);
                position += size;
                continue;
            }

            position++;
            if (position >= end)
            {
                valid = false;
                break;
            }

            var escaped = rawLiteral[position++];
            switch (escaped)
            {
                case (byte)'n': output.Add((byte)'\n'); break;
                case (byte)'r': output.Add((byte)'\r'); break;
                case (byte)'t': output.Add((byte)'\t'); break;
                case (byte)'b': output.Add(0x08); break;
                case (byte)'f': output.Add(0x0C); break;
                case (byte)'v': output.Add(0x0B); break;
                case (byte)'\\': output.Add((byte)'\\'); break;
                case (byte)'\'': output.Add((byte)'\''); break;
                case (byte)'"': output.Add((byte)'"'); break;
                case (byte)'0':
                    if (position < end && rawLiteral[position] is >= (byte)'0' and <= (byte)'7')
                    {
                        position--;
                        AppendLegacyOctal(rawLiteral, ref position, end, output, ref valid);
                    }
                    else
                    {
                        output.Add(0);
                    }

                    break;
                case >= (byte)'1' and <= (byte)'7':
                    position--;
                    AppendLegacyOctal(rawLiteral, ref position, end, output, ref valid);
                    break;
                case (byte)'x':
                    if (!TryReadHex(rawLiteral, ref position, end, 2, out var byteValue))
                    {
                        valid = false;
                        AppendRune(output, 0xFFFD);
                    }
                    else
                    {
                        AppendRune(output, byteValue);
                    }

                    break;
                case (byte)'u':
                    AppendUnicodeEscape(rawLiteral, ref position, end, output, ref valid);
                    break;
                case (byte)'\r':
                    if (position < end && rawLiteral[position] == '\n')
                    {
                        position++;
                    }

                    break;
                case (byte)'\n':
                    break;
                case 0xE2 when position + 1 < end && rawLiteral[position] == 0x80 && rawLiteral[position + 1] is 0xA8 or 0xA9:
                    position += 2;
                    break;
                default:
                    var escapedRune = JsStringCodec.DecodeRune(rawLiteral[(position - 1)..end], out var escapedSize);
                    if (escapedSize > 1)
                    {
                        position += escapedSize - 1;
                    }

                    AppendRune(output, escapedRune);
                    break;
            }
        }

        return new DecodedJavaScriptString(JsStringCodec.CombineSurrogatePairsOwned(output.ToArray()), valid);
    }

    private static void AppendUnicodeEscape(ReadOnlySpan<byte> raw, ref int position, int end, List<byte> output, ref bool valid)
    {
        if (position < end && raw[position] == '{')
        {
            position++;
            var value = 0;
            var digits = 0;
            while (position < end && raw[position] != '}')
            {
                if (!TryHexDigit(raw[position], out var digit) || digits == 6)
                {
                    valid = false;
                    SkipToClosingBrace(raw, ref position, end);
                    AppendRune(output, 0xFFFD);
                    return;
                }

                value = (value << 4) | digit;
                digits++;
                position++;
            }

            if (position >= end || raw[position] != '}' || digits == 0 || value > 0x10FFFF)
            {
                valid = false;
                if (position < end)
                {
                    position++;
                }

                AppendRune(output, 0xFFFD);
                return;
            }

            position++;
            AppendRune(output, value);
            return;
        }

        if (!TryReadHex(raw, ref position, end, 4, out var codeUnit))
        {
            valid = false;
            AppendRune(output, 0xFFFD);
            return;
        }

        AppendRune(output, codeUnit);
    }

    private static void AppendLegacyOctal(ReadOnlySpan<byte> raw, ref int position, int end, List<byte> output, ref bool valid)
    {
        var value = 0;
        var digits = 0;
        while (position < end && digits < 3 && raw[position] is >= (byte)'0' and <= (byte)'7')
        {
            var next = value * 8 + raw[position] - '0';
            if (next > 255)
            {
                break;
            }

            value = next;
            digits++;
            position++;
        }

        if (digits == 0)
        {
            valid = false;
            AppendRune(output, 0xFFFD);
            return;
        }

        AppendRune(output, value);
    }

    private static bool TryReadHex(ReadOnlySpan<byte> raw, ref int position, int end, int count, out int value)
    {
        value = 0;
        if (position + count > end)
        {
            return false;
        }

        for (var i = 0; i < count; i++)
        {
            if (!TryHexDigit(raw[position + i], out var digit))
            {
                return false;
            }

            value = (value << 4) | digit;
        }

        position += count;
        return true;
    }

    private static bool TryHexDigit(byte value, out int digit)
    {
        if (value is >= (byte)'0' and <= (byte)'9') digit = value - '0';
        else if (value is >= (byte)'a' and <= (byte)'f') digit = value - 'a' + 10;
        else if (value is >= (byte)'A' and <= (byte)'F') digit = value - 'A' + 10;
        else
        {
            digit = 0;
            return false;
        }

        return true;
    }

    private static void SkipToClosingBrace(ReadOnlySpan<byte> raw, ref int position, int end)
    {
        while (position < end && raw[position] != '}')
        {
            position++;
        }

        if (position < end)
        {
            position++;
        }
    }

    private static void AppendRune(List<byte> output, int rune)
    {
        if ((uint)rune < 0x80)
        {
            output.Add((byte)rune);
            return;
        }

        Span<byte> encoded = stackalloc byte[4];
        var length = JsStringCodec.EncodeRune(encoded, rune);
        for (var i = 0; i < length; i++)
        {
            output.Add(encoded[i]);
        }
    }
}
