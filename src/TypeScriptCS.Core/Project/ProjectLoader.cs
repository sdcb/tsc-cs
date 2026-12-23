using System.Text.Json;
using System.Text.RegularExpressions;

namespace TypeScriptCS.Project;

public static partial class ProjectLoader
{
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static CompilerProject Load(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var configPath = Directory.Exists(fullPath) ? Path.Combine(fullPath, "tsconfig.json") : fullPath;
        if (!File.Exists(configPath))
        {
            throw new FileNotFoundException($"Cannot find a tsconfig file at '{configPath}'.", configPath);
        }

        var projectDirectory = Path.GetDirectoryName(configPath)!;
        var effective = LoadEffectiveConfig(configPath, projectDirectory, []);
        var options = effective.Options;
        options.ConfigDirectory = projectDirectory;

        var literalFiles = effective.Files is null
            ? []
            : effective.Files
                .Select(file => ReplaceConfigDirTemplate(file, projectDirectory))
                .Select(file => Path.GetFullPath(Path.Combine(projectDirectory, file.Replace('/', Path.DirectorySeparatorChar))))
                .Where(File.Exists)
                .ToList();

        var discover = effective.Include is not null || effective.Files is null;
        var wildcardFiles = discover
            ? DiscoverSourceFiles(
                projectDirectory,
                effective.Include ?? (effective.Files is null ? null : []),
                effective.Exclude,
                options)
            : [];

        var sourceFiles = literalFiles
            .Concat(wildcardFiles)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToArray();

        return new CompilerProject
        {
            ConfigPath = configPath,
            Directory = projectDirectory,
            Options = options,
            SourceFiles = sourceFiles,
        };
    }

    private static IReadOnlyList<string> DiscoverSourceFiles(
        string projectDirectory,
        IReadOnlyList<string>? include,
        IReadOnlyList<string>? exclude,
        CompilerOptions options)
    {
        if (include is { Count: 0 })
        {
            return [];
        }

        var includePatterns = (include ?? ["**/*"])
            .Select(pattern => NormalizeIncludePattern(pattern, projectDirectory))
            .Select(pattern => ToAbsolutePattern(projectDirectory, pattern))
            .ToArray();
        var excludePatterns = BuildExcludePatterns(projectDirectory, exclude, options);
        var includeRegexes = includePatterns.Select(static pattern => GlobToRegex(pattern, isExclude: false)).ToArray();
        var excludeRegexes = excludePatterns.Select(static pattern => GlobToRegex(pattern, isExclude: true)).ToArray();

        var searchRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pattern in includePatterns)
        {
            var firstWildcard = pattern.IndexOfAny('*', '?');
            if (firstWildcard < 0)
            {
                var exactPath = Path.GetFullPath(ReplaceConfigDirTemplate(pattern.Replace('/', Path.DirectorySeparatorChar), projectDirectory));
                if (File.Exists(exactPath) &&
                    includeRegexes.Any(regex => regex.IsMatch(NormalizeAbsolutePattern(exactPath))) &&
                    !excludeRegexes.Any(regex => regex.IsMatch(NormalizeAbsolutePattern(exactPath))))
                {
                    files.Add(exactPath);
                }

                continue;
            }

            var prefix = firstWildcard >= 0 ? pattern[..firstWildcard] : pattern;
            var slash = prefix.LastIndexOf('/');
            var root = slash > 0
                ? prefix[..slash]
                : slash == 0
                    ? "/"
                    : Directory.GetCurrentDirectory();
            if (Directory.Exists(root))
            {
                searchRoots.Add(Path.GetFullPath(root));
            }
        }

        foreach (var root in searchRoots)
        {
            foreach (var file in EnumerateFilesPruned(root, includePatterns, excludeRegexes))
            {
                if ((!file.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) &&
                     !file.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) &&
                     !file.EndsWith(".mts", StringComparison.OrdinalIgnoreCase) &&
                     !file.EndsWith(".cts", StringComparison.OrdinalIgnoreCase)) ||
                    file.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
                    file.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
                    file.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var absolute = NormalizeAbsolutePattern(Path.GetFullPath(file));
                if (includeRegexes.Any(regex => regex.IsMatch(absolute)) &&
                    !excludeRegexes.Any(regex => regex.IsMatch(absolute)))
                {
                    files.Add(Path.GetFullPath(file));
                }
            }
        }

        return files.Order(StringComparer.Ordinal).ToArray();
    }

    private static IEnumerable<string> EnumerateFilesPruned(
        string root,
        IReadOnlyList<string> includePatterns,
        IReadOnlyList<Regex> excludeRegexes)
    {
        var directories = new Stack<string>();
        directories.Push(root);
        while (directories.Count > 0)
        {
            var directory = directories.Pop();
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                yield return file;
            }

            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                var name = Path.GetFileName(child);
                var absolute = NormalizeAbsolutePattern(Path.GetFullPath(child));
                if (excludeRegexes.Any(regex => regex.IsMatch(absolute)))
                {
                    continue;
                }

                if (name.StartsWith('.') || name is "node_modules" or "bower_components" or "jspm_packages")
                {
                    var marker = "/" + name;
                    var explicitlyIncluded = includePatterns.Any(pattern =>
                        pattern.Contains(marker + "/", StringComparison.OrdinalIgnoreCase) ||
                        pattern.EndsWith(marker, StringComparison.OrdinalIgnoreCase));
                    if (!explicitlyIncluded)
                    {
                        continue;
                    }
                }

                directories.Push(child);
            }
        }
    }

    private static IReadOnlyList<string> BuildExcludePatterns(
        string projectDirectory,
        IReadOnlyList<string>? exclude,
        CompilerOptions options)
    {
        IEnumerable<string> patterns;
        if (exclude is not null)
        {
            patterns = exclude;
        }
        else if (options.OutDir is not null || options.DeclarationDir is not null)
        {
            patterns = new[] { options.OutDir, options.DeclarationDir }
                .Where(static value => value is not null)
                .Select(static value => value!);
        }
        else
        {
            return [];
        }

        return patterns
            .Select(pattern => ReplaceConfigDirTemplate(pattern, projectDirectory))
            .Select(pattern => pattern.Replace('\\', '/'))
            .Select(pattern => ToAbsolutePattern(projectDirectory, pattern))
            .ToArray();
    }

    private static string NormalizeIncludePattern(string pattern, string projectDirectory)
    {
        var normalized = ReplaceConfigDirTemplate(pattern, projectDirectory)
            .Replace('\\', '/')
            .Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        if (!normalized.Contains('*') && !normalized.Contains('?'))
        {
            var trimmed = normalized.TrimEnd('/');
            var lastSlash = trimmed.LastIndexOf('/');
            var lastSegment = lastSlash >= 0 ? trimmed[(lastSlash + 1)..] : trimmed;
            if (normalized.Length == 0 ||
                normalized.EndsWith('/') ||
                (!lastSegment.Contains('.') && !trimmed.EndsWith(':')))
            {
                normalized = trimmed + "/**/*";
            }
        }
        else if (normalized.EndsWith("/**", StringComparison.Ordinal))
        {
            normalized += "/*";
        }

        return normalized;
    }

    private static string ReplaceConfigDirTemplate(string value, string projectDirectory) =>
        value.StartsWith("${configDir}", StringComparison.OrdinalIgnoreCase)
            ? projectDirectory.Replace('\\', '/') + value[12..]
            : value;

    private static string ToAbsolutePattern(string projectDirectory, string pattern)
    {
        var separated = pattern.Replace('\\', '/');
        if (Path.IsPathRooted(separated) ||
            (separated.Length >= 2 && char.IsLetter(separated[0]) && separated[1] == ':'))
        {
            return NormalizeAbsolutePattern(separated);
        }

        return NormalizeAbsolutePattern(projectDirectory.Replace('\\', '/') + "/" + separated);
    }

    private static string NormalizeAbsolutePattern(string path)
    {
        var normalized = path.Replace('\\', '/');
        var prefix = string.Empty;
        var remainder = normalized;
        if (remainder.StartsWith("//", StringComparison.Ordinal))
        {
            prefix = "//";
            remainder = remainder[2..];
        }
        else if (remainder.Length >= 3 && char.IsLetter(remainder[0]) && remainder[1] == ':' && remainder[2] == '/')
        {
            prefix = remainder[..3];
            remainder = remainder[3..];
        }
        else if (remainder.StartsWith('/'))
        {
            prefix = "/";
            remainder = remainder[1..];
        }

        var segments = new List<string>();
        foreach (var segment in remainder.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (segments.Count > 0 && segments[^1] != "..")
                {
                    segments.RemoveAt(segments.Count - 1);
                }
                else if (prefix.Length == 0)
                {
                    segments.Add(segment);
                }

                continue;
            }

            segments.Add(segment);
        }

        return prefix + string.Join('/', segments);
    }

    private static Regex GlobToRegex(string pattern, bool isExclude)
    {
        var builder = new System.Text.StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var current = pattern[i];
            if (current == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                i++;
                if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                {
                    i++;
                    builder.Append("(?:(?!(?:node_modules|bower_components|jspm_packages)(?:/|$)|\\.)[^/]+/)*");
                }
                else
                {
                    builder.Append(".*");
                }

                continue;
            }

            builder.Append(current switch
            {
                '*' => "[^/]*",
                '?' => "[^/]",
                _ => Regex.Escape(current.ToString()),
            });
        }

        if (isExclude)
        {
            builder.Append("(?:/.*)?");
        }

        builder.Append('$');
        return new Regex(builder.ToString(), RegexOptions.CultureInvariant);
    }

    private static string? ReadOptionalString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? ReadOptionalBoolean(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static IReadOnlyList<string> ReadStringArray(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return value.EnumerateArray()
            .Where(static item => item.ValueKind == JsonValueKind.String)
            .Select(static item => item.GetString()!)
            .ToArray();
    }
}
