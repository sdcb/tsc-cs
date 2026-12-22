using System.Text;
using System.Text.RegularExpressions;

namespace TypeScriptCS.Conformance;

internal sealed record RawDirective(int LineNumber, string Name, string Value);

internal sealed class ParsedTestUnit
{
    public required string Name { get; init; }
    public required string Content { get; init; }
}

internal sealed class ParsedTestContainer
{
    public required string SourcePath { get; init; }
    public required string RawText { get; init; }
    public required string RawSha256 { get; init; }
    public required IReadOnlyList<ParsedTestUnit> Units { get; init; }
    public required IReadOnlyList<RawDirective> Directives { get; init; }
    public required IReadOnlyDictionary<string, string> CompilerSettings { get; init; }
    public required IReadOnlyDictionary<string, string> GlobalOptions { get; init; }
    public required bool HasStructuralDirective { get; init; }
    public required bool HadCodeBeforeFirstFilename { get; init; }
    public required int StrippedDirectiveLineCount { get; init; }
}

internal static partial class OfficialTestParser
{
    private static readonly Regex OptionLineRegex = new(
        @"^(?://)\s*@(\w+)\s*:\s*([^\r\n]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex OptionSearchRegex = new(
        @"(?m)^//\s*@(\w+)\s*:\s*([^\r\n]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> StructuralDirectiveNames = new(StringComparer.Ordinal)
    {
        "filename",
        "currentdirectory",
        "symlink",
        "link",
    };

    internal static ParsedTestContainer Parse(string sourcePath)
    {
        var rawText = TextSourceReader.ReadUtf8(sourcePath);
        var normalized = PathUtil.NormalizeTextLineEndings(rawText);
        var lines = normalized.Split('\n');
        var directives = new List<RawDirective>();
        var units = new List<ParsedTestUnit>();
        var globalOptions = new Dictionary<string, string>(StringComparer.Ordinal);
        var currentContent = new StringBuilder();
        var currentFileName = string.Empty;
        var strippedDirectiveLines = 0;
        var hasSeenFile = false;
        var hadCodeBeforeFirstFilename = false;

        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var line = lines[lineIndex];
            var match = OptionLineRegex.Match(line);
            if (match.Success)
            {
                var name = match.Groups[1].Value.ToLowerInvariant();
                var value = match.Groups[2].Value.Trim();
                directives.Add(new RawDirective(lineIndex + 1, name, value));
                strippedDirectiveLines++;

                if (name == "filename")
                {
                    if (currentFileName.Length > 0)
                    {
                        units.Add(new ParsedTestUnit
                        {
                            Name = currentFileName,
                            Content = currentContent.ToString(),
                        });
                    }
                    else if (HasCodeOutsideComments(currentContent.ToString()))
                    {
                        hadCodeBeforeFirstFilename = true;
                    }

                    currentContent.Clear();
                    currentFileName = value;
                    hasSeenFile = true;
                }
                else if (name == "currentdirectory")
                {
                    globalOptions[name] = value;
                }
                else
                {
                    globalOptions[name] = value;
                }

                continue;
            }

            if (currentContent.Length != 0)
            {
                currentContent.Append('\n');
            }

            currentContent.Append(line);
        }

        if (!hasSeenFile && currentFileName.Length == 0)
        {
            currentFileName = Path.GetFileName(sourcePath);
        }

        if (hasSeenFile || currentFileName.Length > 0)
        {
            units.Add(new ParsedTestUnit
            {
                Name = currentFileName,
                Content = currentContent.ToString(),
            });
        }

        var settings = ExtractCompilerSettings(rawText);
        var structural = directives.Any(directive => StructuralDirectiveNames.Contains(directive.Name));
        return new ParsedTestContainer
        {
            SourcePath = sourcePath,
            RawText = rawText,
            RawSha256 = PathUtil.FileSha256(sourcePath),
            Units = units,
            Directives = directives,
            CompilerSettings = settings,
            GlobalOptions = globalOptions,
            HasStructuralDirective = structural,
            HadCodeBeforeFirstFilename = hadCodeBeforeFirstFilename,
            StrippedDirectiveLineCount = strippedDirectiveLines,
        };
    }

    internal static IReadOnlyList<RawDirective> ScanDirectives(string text)
    {
        var normalized = PathUtil.NormalizeTextLineEndings(text);
        var lines = normalized.Split('\n');
        var result = new List<RawDirective>();
        for (var index = 0; index < lines.Length; index++)
        {
            var match = OptionLineRegex.Match(lines[index]);
            if (match.Success)
            {
                result.Add(new RawDirective(
                    index + 1,
                    match.Groups[1].Value.ToLowerInvariant(),
                    match.Groups[2].Value.Trim()));
            }
        }

        return result;
    }

    private static Dictionary<string, string> ExtractCompilerSettings(string rawText)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in OptionSearchRegex.Matches(rawText))
        {
            var name = match.Groups[1].Value.ToLowerInvariant();
            if (StructuralDirectiveNames.Contains(name))
            {
                continue;
            }

            var value = match.Groups[2].Value.Trim();
            if (value.EndsWith(';'))
            {
                value = value[..^1];
            }

            settings[name] = value;
        }

        return settings;
    }

    private static bool HasCodeOutsideComments(string text)
    {
        var index = 0;
        if (text.StartsWith("#!", StringComparison.Ordinal))
        {
            var newline = text.IndexOf('\n');
            index = newline < 0 ? text.Length : newline + 1;
        }

        while (index < text.Length)
        {
            var current = text[index];
            if (char.IsWhiteSpace(current))
            {
                index++;
                continue;
            }

            if (current == '/' && index + 1 < text.Length)
            {
                if (text[index + 1] == '/')
                {
                    var newline = text.IndexOf('\n', index + 2);
                    index = newline < 0 ? text.Length : newline + 1;
                    continue;
                }

                if (text[index + 1] == '*')
                {
                    var end = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
                    index = end < 0 ? text.Length : end + 2;
                    continue;
                }
            }

            return true;
        }

        return false;
    }
}
