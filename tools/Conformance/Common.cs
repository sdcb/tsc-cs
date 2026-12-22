using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TypeScriptCS.Conformance;

internal static class JsonIo
{
    internal static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    internal static readonly JsonSerializerOptions Indented = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static readonly JsonSerializerOptions CaseInsensitiveRead = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    internal static readonly JsonSerializerOptions Manifest = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static void WriteJson<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(value, Indented), Utf8NoBom);
    }

    internal static void WriteText(string path, string text)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, text, Utf8NoBom);
    }
}

internal static class PathUtil
{
    internal static string ToSlash(string value) => value.Replace('\\', '/');

    internal static string NormalizeTextLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    internal static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static string Sha256Hex(string text) => Sha256Hex(Encoding.UTF8.GetBytes(text));

    internal static string FileSha256(string path) => Sha256Hex(File.ReadAllBytes(path));

    internal static string SanitizeComponent(string value, int maxLength = 90)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var current in value)
        {
            builder.Append(char.IsLetterOrDigit(current) || current is '.' or '_' or '-' ? current : '_');
        }

        var sanitized = builder.ToString().Trim('.');
        if (sanitized.Length == 0)
        {
            sanitized = "case";
        }

        if (sanitized.Length <= maxLength)
        {
            return sanitized;
        }

        var suffix = Sha256Hex(value)[..10];
        return sanitized[..(maxLength - suffix.Length - 1)] + "-" + suffix;
    }

    internal static bool IsSafeRelativePath(string value, bool allowCurrentDirectory = false)
    {
        if (string.IsNullOrWhiteSpace(value) || Path.IsPathRooted(value) || value.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        var normalized = value.Replace('\\', '/');
        if (normalized.StartsWith('/', StringComparison.Ordinal))
        {
            return false;
        }

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(static part => part == ".."))
        {
            return false;
        }

        return allowCurrentDirectory || parts.Any(static part => part != ".");
    }

    internal static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength] + $"\n... <truncated {value.Length - maxLength} chars>";
    }

    internal static string FormatInvariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
}

internal static class TextSourceReader
{
    internal static bool HasUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    internal static string ReadUtf8(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var offset = HasUtf8Bom(bytes) ? 3 : 0;
        return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
    }
}
