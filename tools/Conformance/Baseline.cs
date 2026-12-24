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
                NormalizeProjectReferences(message.ToString().TrimEnd(), projectDirectory)));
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

            if (expectedBaseline && lineText.StartsWith("!!!", StringComparison.Ordinal))
            {
                // Global-only diagnostic baselines repeat the raw diagnostic in the
                // squiggle block with a leading "!!!". The leading raw diagnostics
                // above are authoritative; do not treat the duplicate as unparsed.
                Flush();
                continue;
            }

            var fileMatch = FileDiagnosticRegex.Match(lineText);
            if (fileMatch.Success)
            {
                Flush();
                file = NormalizeDiagnosticFilePath(fileMatch.Groups["file"].Value, projectDirectory, expectedBaseline);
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

    private static string NormalizeDiagnosticFilePath(string file, string? projectDirectory, bool expectedBaseline)
    {
        var trimmed = file.Trim();
        var normalized = trimmed.Replace('\\', '/');
        if (expectedBaseline && IsVirtualRootBaselinePath(trimmed, normalized))
        {
            normalized = normalized[1..];
        }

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

    private static bool IsVirtualRootBaselinePath(string trimmed, string normalized)
    {
        // Official fixture errors use one leading '/' for files in the virtual project root.
        // Strip only that canonical form; rooted Windows/UNC paths, drive-qualified paths,
        // parent traversal, and repeated or empty separators are left unchanged by this step.
        if (trimmed.Length <= 1 ||
            trimmed[0] != '/' ||
            normalized.StartsWith("//", StringComparison.Ordinal) ||
            normalized.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        var hasPathSegment = false;
        foreach (var segment in normalized[1..].Split('/'))
        {
            if (segment.Length == 0 || segment == "..")
            {
                return false;
            }

            if (segment != ".")
            {
                hasPathSegment = true;
            }
        }

        return hasPathSegment;
    }

    private static string NormalizeUnparsedLine(string line, string? projectDirectory)
    {
        return NormalizeProjectReferences(line, projectDirectory).TrimEnd();
    }

    private static string NormalizeProjectReferences(string text, string? projectDirectory)
    {
        if (string.IsNullOrEmpty(projectDirectory) || text.Length == 0)
        {
            return text;
        }

        // The oracle and candidate run in separate sandboxes. Replace both path spellings
        // so diagnostic messages mentioning the project path stay comparable and reproducible.
        var fullRoot = Path.GetFullPath(projectDirectory).TrimEnd('\\', '/');
        var result = text.Replace(fullRoot, "<project>", StringComparison.OrdinalIgnoreCase);
        result = result.Replace(fullRoot.Replace('\\', '/'), "<project>", StringComparison.OrdinalIgnoreCase);
        return result;
    }
}

internal sealed class EmitOutputBaseline
{
    public required string FileName { get; init; }
    public required string Text { get; init; }
    public required string Sha256 { get; init; }
    public string Kind { get; init; } = "emit";
}

internal sealed class EmitBaseline
{
    public required bool Exists { get; init; }
    public string? Path { get; init; }
    public string? RawSha256 { get; init; }
    public List<EmitOutputBaseline> Outputs { get; init; } = [];
    public bool HasDtsFileErrorsSection { get; init; }
    public bool HasNoCheckComparison { get; init; }
    public bool HasDuplicateOutputNames { get; init; }
    public bool LayoutValid { get; init; } = true;
    public string? LayoutDetail { get; init; }
    public List<string> SectionNames { get; init; } = [];
}

internal static class EmitBaselineLoader
{
    private static readonly Regex SectionHeaderRegex = new(
        @"^//// \[(?<name>.+)\]$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static EmitBaseline Load(string baselinePath, IReadOnlyList<ParsedTestUnit> units)
    {
        return LoadCore(baselinePath, units, mapBaseline: false);
    }

    internal static EmitBaseline LoadMapBaseline(string baselinePath)
    {
        return LoadCore(baselinePath, [], mapBaseline: true);
    }

    private static EmitBaseline LoadCore(
        string baselinePath,
        IReadOnlyList<ParsedTestUnit> units,
        bool mapBaseline)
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
        var tokens = FindTokens(text, mapBaseline);
        var headers = tokens.Where(static token => token.Name is not null).ToList();
        var outputs = new List<EmitOutputBaseline>();
        var hasDtsErrors = headers.Any(static header => header.Name == "DtsFileErrors");
        var layoutValid = true;
        string? layoutDetail = null;
        var hasNoCheckComparison = false;

        if (mapBaseline)
        {
            for (var index = 0; index < tokens.Count; index++)
            {
                var token = tokens[index];
                if (token.Name is null || token.Name == "DtsFileErrors")
                {
                    continue;
                }

                var nextLineStart = index + 1 < tokens.Count ? tokens[index + 1].LineStart : text.Length;
                var content = text[token.ContentStart..nextLineStart].TrimEnd('\n');
                outputs.Add(new EmitOutputBaseline
                {
                    FileName = token.Name,
                    Text = content,
                    Sha256 = PathUtil.Sha256Hex(Encoding.UTF8.GetBytes(content)),
                    Kind = "map",
                });
            }
        }
        else
        {
            var expectedSourceCount = units.Count;
            var seenSourceHeaders = 0;
            for (var index = 0; index < tokens.Count; index++)
            {
                var token = tokens[index];
                if (token.IsMarker)
                {
                    if (token.MarkerText?.StartsWith("!!!! File ", StringComparison.Ordinal) == true)
                    {
                        hasNoCheckComparison = true;
                    }

                    break;
                }

                if (token.Name is null)
                {
                    continue;
                }

                if (seenSourceHeaders < expectedSourceCount)
                {
                    var expectedName = GetUnitBaseName(units[seenSourceHeaders].Name);
                    if (!string.Equals(token.Name, expectedName, StringComparison.Ordinal))
                    {
                        layoutValid = false;
                        layoutDetail = $"source section {seenSourceHeaders + 1} is '{token.Name}', expected '{expectedName}'";
                        break;
                    }

                    seenSourceHeaders++;
                    continue;
                }

                if (token.Name == "DtsFileErrors")
                {
                    hasDtsErrors = true;
                    break;
                }

                var next = index + 1 < tokens.Count ? tokens[index + 1] : null;
                var contentEnd = next?.LineStart ?? text.Length;
                var content = text[token.ContentStart..contentEnd];
                if (next is not null &&
                    (next.IsMarker ||
                     next.Name == "DtsFileErrors" ||
                     (IsJavaScriptOutput(token.Name) && next.Name is not null && IsDeclarationOutput(next.Name))) &&
                    content.EndsWith("\n\n", StringComparison.Ordinal))
                {
                    content = content[..^2];
                }

                outputs.Add(new EmitOutputBaseline
                {
                    FileName = token.Name,
                    Text = content,
                    Sha256 = PathUtil.Sha256Hex(Encoding.UTF8.GetBytes(content)),
                    Kind = "emit",
                });
            }

            if (layoutValid && seenSourceHeaders != expectedSourceCount)
            {
                layoutValid = false;
                layoutDetail = $"expected {expectedSourceCount} source sections, found {seenSourceHeaders}";
            }
        }

        var duplicateOutput = outputs
            .GroupBy(static output => output.FileName, StringComparer.Ordinal)
            .Any(static group => group.Count() > 1);

        return new EmitBaseline
        {
            Exists = true,
            Path = baselinePath,
            RawSha256 = rawSha,
            Outputs = outputs,
            HasDtsFileErrorsSection = hasDtsErrors,
            HasNoCheckComparison = hasNoCheckComparison,
            HasDuplicateOutputNames = duplicateOutput,
            LayoutValid = layoutValid,
            LayoutDetail = layoutDetail,
            SectionNames = headers.Select(static header => header.Name!).ToList(),
        };
    }

    private static string GetUnitBaseName(string unitName)
    {
        var normalized = unitName.Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        return slash < 0 ? normalized : normalized[(slash + 1)..];
    }

    private static bool IsJavaScriptOutput(string fileName) =>
        fileName.EndsWith(".js", StringComparison.Ordinal) ||
        fileName.EndsWith(".jsx", StringComparison.Ordinal) ||
        fileName.EndsWith(".mjs", StringComparison.Ordinal) ||
        fileName.EndsWith(".cjs", StringComparison.Ordinal);

    private static bool IsDeclarationOutput(string fileName) =>
        fileName.EndsWith(".d.ts", StringComparison.Ordinal) ||
        fileName.EndsWith(".d.mts", StringComparison.Ordinal) ||
        fileName.EndsWith(".d.cts", StringComparison.Ordinal);

    private static List<BaselineToken> FindTokens(string text, bool mapBaseline)
    {
        var result = new List<BaselineToken>();
        var position = 0;
        while (position < text.Length)
        {
            var newline = text.IndexOf('\n', position);
            var lineEnd = newline >= 0 ? newline : text.Length;
            var line = text[position..lineEnd];
            var contentStart = newline >= 0 ? newline + 1 : text.Length;
            var match = SectionHeaderRegex.Match(line);
            if (match.Success)
            {
                result.Add(new BaselineToken(match.Groups["name"].Value, false, null, position, contentStart));
            }
            else if (mapBaseline && line.StartsWith("//// https://", StringComparison.Ordinal))
            {
                result.Add(new BaselineToken(null, true, line, position, contentStart));
            }
            else if (!mapBaseline && line.StartsWith("!!!! File ", StringComparison.Ordinal))
            {
                result.Add(new BaselineToken(null, true, line, position, contentStart));
            }
            else if (!mapBaseline && line.StartsWith("//# sourceMappingURL=", StringComparison.Ordinal))
            {
                // The official JS emit baseline does not insert a separator between
                // declaration outputs. A declaration-map sourceMappingURL has no
                // trailing newline, so the next "//// [name]" header can be glued
                // directly onto this line. Split it out without dropping either
                // section's bytes.
                var gluedHeaderIndex = line.IndexOf("//// [", StringComparison.Ordinal);
                if (gluedHeaderIndex > 0)
                {
                    var gluedMatch = SectionHeaderRegex.Match(line[gluedHeaderIndex..]);
                    if (gluedMatch.Success)
                    {
                        result.Add(new BaselineToken(
                            gluedMatch.Groups["name"].Value,
                            false,
                            null,
                            position + gluedHeaderIndex,
                            contentStart));
                    }
                }
            }

            if (newline < 0)
            {
                break;
            }

            position = newline + 1;
        }

        return result;
    }

    private sealed record BaselineToken(
        string? Name,
        bool IsMarker,
        string? MarkerText,
        int LineStart,
        int ContentStart);
}
