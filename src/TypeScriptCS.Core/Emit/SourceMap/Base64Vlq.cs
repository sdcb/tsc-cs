using System.Text;

namespace TypeScriptCS.Emit.SourceMap;

public static class Base64Vlq
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

    public static void Append(StringBuilder builder, int value)
    {
        long vlq = value < 0 ? -(long)value * 2 + 1 : (long)value * 2;
        do
        {
            var digit = (int)(vlq & 31);
            vlq >>= 5;
            if (vlq > 0)
            {
                digit |= 32;
            }

            builder.Append(Alphabet[digit]);
        }
        while (vlq > 0);
    }

    public static IReadOnlyList<int> Decode(string encoded)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        var result = new List<int>();
        var value = 0;
        var shift = 0;
        foreach (var character in encoded)
        {
            var digit = DecodeDigit(character);
            value |= (digit & 31) << shift;
            if ((digit & 32) != 0)
            {
                shift += 5;
                if (shift > 30)
                {
                    throw new FormatException("VLQ value exceeds the supported 32-bit range.");
                }

                continue;
            }

            var negative = (value & 1) != 0;
            var magnitude = value >> 1;
            result.Add(negative ? -magnitude : magnitude);
            value = 0;
            shift = 0;
        }

        if (shift != 0)
        {
            throw new FormatException("Truncated VLQ value.");
        }

        return result;
    }

    private static int DecodeDigit(char character)
    {
        if (character is >= 'A' and <= 'Z')
        {
            return character - 'A';
        }

        if (character is >= 'a' and <= 'z')
        {
            return character - 'a' + 26;
        }

        if (character is >= '0' and <= '9')
        {
            return character - '0' + 52;
        }

        return character switch
        {
            '+' => 62,
            '/' => 63,
            _ => throw new FormatException($"Invalid base64 VLQ character '{character}'."),
        };
    }
}
