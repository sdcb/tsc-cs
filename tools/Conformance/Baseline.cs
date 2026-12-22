using System.Text;
using System.Text.RegularExpressions;

namespace TypeScriptCS.Conformance;

internal sealed record DiagnosticRecord(
    string? File,
    int? Line,
    int? Column,
    string Category,
    int Code,
    string Message)
{
    internal string ToDisplayString()
    {
        var message = Message.Replace("\n", "\n    ", StringComparison.Ordinal);
        if (File is null)
        {
            return $"{Category} TS{Code}: {message}";
        }

        return $"{File}({Line ?? 0},{Column ?? 0}): {Category} TS{Code}: {message}";
    }
}

internal sealed class DiagnosticParseResult
{
    public List<DiagnosticRecord> Diagnostics { get; } = [];
    public List<string> UnparsedOutput { get; } = [];
}

internal static class DiagnosticTextParser
{
    private static readonly Regex FileDiagnosticRegex = new(
        @"^(?<file>.+)\((?<line>\d+),(?<column>\d+)\): (?<category>error|warning|message) TS(?<code>\d+): (?<message>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex GlobalDiagnosticRegex = new(
        @"^(?<category>error|warning|message) TS(?<code>\d+): (?<message>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static DiagnosticParseResult ParseExpected(string text)
    {
        var normalized = PathUtil.NormalizeTextLineEndings(text);
        return ParseCore(normalized, projectDirectory: null, expectedBaseline: true, channel: null);
    }

    internal static DiagnosticParseResult ParseProcessOutput(string stdout, string stderr, string projectDirectory)
    {
        var result = new DiagnosticParseResult();
        Merge(result, ParseCore(PathUtil.NormalizeTextLineEndings(stdout), projectDirectory, false, "stdout"));
        Merge(result, ParseCore(PathUtil.NormalizeTextLineEndings(stderr), projectDirectory, false, "stderr"));
        return result;
    }

    internal static List<DiagnosticRecord> SortCanonical(IEnumerable<DiagnosticRecord> diagnostics)
    {
        var list = diagnostics.ToList();
        list.Sort(static (left, right) =>
        {
            var comparison = string.Compare(left.File ?? string.Empty, right.File ?? string.Empty, StringComparison.Ordinal);
            if (comparison != 0) return comparison;
            comparison = Nullable.Compare(left.Line, right.Line);
            if (comparison != 0) return comparison;
            comparison = Nullable.Compare(left.Column, right.Column);
            if (comparison != 0) return comparison;
            comparison = string.Compare(left.Category, right.Category, StringComparison.Ordinal);
            if (comparison != 0) return comparison;
            comparison = left.Code.CompareTo(right.Code);
            if (comparison != 0) return comparison;
            return string.Compare(left.Message, right.Message, StringComparison.Ordinal);
        });
        return list;
    }

    internal static bool SequencesEqual(IReadOnlyList<DiagnosticRecord> left, IReadOnlyList<DiagnosticRecord> right) =>
        SortCanonical(left).SequenceEqual(SortCanonical(right));

    internal static string FormatDiagnostics(IEnumerable<DiagnosticRecord> diagnostics)
    {
        var list = SortCanonical(diagnostics);
        if (list.Count == 0)
        {
            return "<none>";
        }

        return PathUtil.Truncate(
            string.Join("\n", list.Select(static diagnostic => diagnostic.ToDisplayString())),
            12000);
    }

    private static DiagnosticParseResult ParseCore(
        string normalizedText,
        string? projectDirectory,
        bool expectedBaseline,
        string? channel)
    {
        var result = new DiagnosticParseResult();
        string? file = null;
        int? line = null;
        int? column = null;
        string? category = null;
        var code = 0;
        StringBuilder? message = null;

        void Flush()
        {
            if (message is null || category is null)
            {
                return;
            }

            result.Diagnostics.Add(new DiagnosticRecord(
                file,
                line,
                column,
                category,
                code,
                message.ToString().TrimEnd()));
            file = null;
            line = null;
            column = null;
            category = null;
            code = 0;
            message = null;
        }

        var lines = normalizedText.Split('\n');
        foreach (var rawLine in lines)
        {
            var lineText = rawLine.TrimEnd();
            if (expectedBaseline && lineText.StartsWith("====", StringComparison.Ordinal))
            {
                break;
            }

            var fileMatch = FileDiagnosticRegex.Match(lineText);
            if (fileMatch.Success)
            {
                Flush();
                file = NormalizeDiagnosticFilePath(fileMatch.Groups["file"].Value, projectDirectory);
                line = int.Parse(fileMatch.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture);
                column = int.Parse(fileMatch.Groups["column"].Value, System.Globalization.CultureInfo.InvariantCulture);
                category = fileMatch.Groups["category"].Value.ToLowerInvariant();
                code = int.Parse(fileMatch.Groups["code"].Value, System.Globalization.CultureInfo.InvariantCulture);
                message = new StringBuilder(fileMatch.Groups["message"].Value);
                continue;
            }

            var globalMatch = GlobalDiagnosticRegex.Match(lineText);
            if (globalMatch.Success)
            {
                Flush();
                file = null;
                line = null;
                column = null;
                category = globalMatch.Groups["category"].Value.ToLowerInvariant();
                code = int.Parse(globalMatch.Groups["code"].Value, System.Globalization.CultureInfo.InvariantCulture);
                message = new StringBuilder(globalMatch.Groups["message"].Value);
                continue;
            }

            if (message is not null && lineText.Length > 0 && char.IsWhiteSpace(lineText[0]))
            {
                message.Append('\n').Append(lineText);
                continue;
            }

            Flush();
            if (lineText.Length == 0)
            {
                continue;
            }

            if (expectedBaseline)
            {
                result.UnparsedOutput.Add($"baseline: {lineText}");
            }
            else
            {
                var normalizedLine = NormalizeUnparsedLine(lineText, projectDirectory);
                result.UnparsedOutput.Add(channel is null ? normalizedLine : $"{channel}: {normalizedLine}");
            }
        }

        Flush();
        return result;
    }

    private static void Merge(DiagnosticParseResult target, DiagnosticParseResult source)
    {
        target.Diagnostics.AddRange(source.Diagnostics);
        target.UnparsedOutput.AddRange(source.UnparsedOutput);
    }

    private static string NormalizeDiagnosticFilePath(string file, string? projectDirectory)
    {
        var normalized = file.Trim().Replace('\\', '/');
        if (!string.IsNullOrEmpty(projectDirectory))
        {
            var root = Path.GetFullPath(projectDirectory).Replace('\\', '/').TrimEnd('/');
            if (normalized.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized[(root.Length + 1)..];
            }
        }

        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized;
    }

    private static string NormalizeUnparsedLine(string line, string? projectDirectory)
    {
        if (string.IsNullOrEmpty(projectDirectory))
        {
            return line.TrimEnd();
        }

        var fullRoot = Path.GetFullPath(projectDirectory).TrimEnd('\\', '/');
        var result = line.Replace(fullRoot, "<project>", StringComparison.OrdinalIgnoreCase);
        result = result.Replace(fullRoot.Replace('\\', '/'), "<project>", StringComparison.OrdinalIgnoreCase);
        return result.TrimEnd();
    }
}

internal sealed class EmitOutputBaseline
{
    public required string FileName { get; init; }
    public required string Text { get; init; }
    public required string Sha256 { get; init; }
}

internal sealed class EmitBaseline
{
    public required bool Exists { get; init; }
    public string? Path { get; init; }
    public string? RawSha256 { get; init; }
    public List<EmitOutputBaseline> Outputs { get; init; } = [];
    public bool HasDtsFileErrorsSection { get; init; }
    public List<string> SectionNames { get; init; } = [];
}

internal static class EmitBaselineLoader
{
    private static readonly Regex SectionHeaderRegex = new(
        @"^//// \[(?<name>.+)\]$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static EmitBaseline Load(string baselinePath, string sourceFileName)
    {
        if (!File.Exists(baselinePath))
        {
            return new EmitBaseline { Exists = false, Path = baselinePath };
        }

        var rawSha = PathUtil.FileSha256(baselinePath);
        var bytes = File.ReadAllBytes(baselinePath);
        var offset = TextSourceReader.HasUtf8Bom(bytes) ? 3 : 0;
        var rawText = Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        var text = PathUtil.NormalizeTextLineEndings(rawText);
        var headers = FindSectionHeaders(text);
        var stem = Path.GetFileNameWithoutExtension(sourceFileName);
        var expectedJsName = stem + ".js";
        var expectedDtsName = stem + ".d.ts";
        var outputs = new List<EmitOutputBaseline>();
        var hasDtsErrors = headers.Any(static header => header.Name == "DtsFileErrors");

        for (var index = 0; index < headers.Count; index++)
        {
            var header = headers[index];
            (string Name, int LineStart, int ContentStart)? next = index + 1 < headers.Count ? headers[index + 1] : null;
            if (header.Name != expectedJsName && header.Name != expectedDtsName)
            {
                continue;
            }

            var contentStart = header.ContentStart;
            var contentEnd = next?.LineStart ?? text.Length;
            var content = text[contentStart..contentEnd];
            if (next is not null &&
                (next.Value.Name == "DtsFileErrors" ||
                 (header.Name == expectedJsName && next.Value.Name == expectedDtsName)) &&
                content.EndsWith("\n\n", StringComparison.Ordinal))
            {
                content = content[..^2];
            }

            outputs.Add(new EmitOutputBaseline
            {
                FileName = header.Name,
                Text = content,
                Sha256 = PathUtil.Sha256Hex(Encoding.UTF8.GetBytes(content)),
            });
        }

        return new EmitBaseline
        {
            Exists = true,
            Path = baselinePath,
            RawSha256 = rawSha,
            Outputs = outputs,
            HasDtsFileErrorsSection = hasDtsErrors,
            SectionNames = headers.Select(static header => header.Name).ToList(),
        };
    }

    private static List<(string Name, int LineStart, int ContentStart)> FindSectionHeaders(string text)
    {
        var result = new List<(string Name, int LineStart, int ContentStart)>();
        var position = 0;
        while (position < text.Length)
        {
            var newline = text.IndexOf('\n', position);
            var lineEnd = newline >= 0 ? newline : text.Length;
            var line = text[position..lineEnd];
            var match = SectionHeaderRegex.Match(line);
            if (match.Success)
            {
                var contentStart = newline >= 0 ? newline + 1 : text.Length;
                result.Add((match.Groups["name"].Value, position, contentStart));
            }

            if (newline < 0)
            {
                break;
            }

            position = newline + 1;
        }

        return result;
    }
}
