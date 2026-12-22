using System.Text.RegularExpressions;

namespace TypeScriptCS.Conformance;

internal sealed class OfficialInventoryInfo
{
    public required int TotalCases { get; init; }
    public required IReadOnlyDictionary<string, int> BySuite { get; init; }
    public required IReadOnlyDictionary<string, int> ByExtension { get; init; }
    public required IReadOnlyDictionary<string, int> StaticClassification { get; init; }
    public required IReadOnlyDictionary<string, int> DirectiveCaseCounts { get; init; }
    public required IReadOnlyList<string> SourceRoots { get; init; }
}

internal sealed class ManifestInventoryInfo
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required string Sha256 { get; init; }
    public required int CaseCount { get; init; }
    public required int FoundInOfficialInventory { get; init; }
    public required IReadOnlyList<string> MissingSources { get; init; }
}

internal sealed class InventoryReport
{
    public int SchemaVersion { get; init; } = 1;
    public string Kind { get; init; } = "typescriptcs-conformance-inventory";
    public required string GeneratedAtUtc { get; init; }
    public required ProvenanceInfo Upstream { get; init; }
    public required OfficialInventoryInfo Official { get; init; }
    public required ManifestInventoryInfo Manifest { get; init; }
}

internal static class InventoryBuilder
{
    private static readonly Regex CaseExtensionRegex = new(
        @"\.tsx?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static InventoryReport Build(ProvenanceInfo provenance, LoadedManifest manifest)
    {
        var typeScriptRoot = provenance.TypeScriptSubmoduleRoot;
        var suites = new[] { "compiler", "conformance" };
        var bySuite = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var byExtension = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var classifications = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var directiveCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var discoveredSources = new HashSet<string>(StringComparer.Ordinal);
        var sourceRoots = new List<string>();
        var total = 0;

        foreach (var suite in suites)
        {
            var suiteRelative = $"tests/cases/{suite}";
            var suiteRoot = Path.Combine(typeScriptRoot, "tests", "cases", suite);
            sourceRoots.Add(suiteRelative);
            if (!Directory.Exists(suiteRoot))
            {
                throw new InvalidOperationException($"Official test suite directory not found: {suiteRoot}");
            }

            var files = Directory.EnumerateFiles(suiteRoot, "*", SearchOption.AllDirectories)
                .Where(path => CaseExtensionRegex.IsMatch(Path.GetFileName(path)))
                .Order(StringComparer.Ordinal)
                .ToArray();
            bySuite[suite] = files.Length;
            total += files.Length;

            foreach (var file in files)
            {
                var relative = PathUtil.ToSlash(Path.GetRelativePath(typeScriptRoot, file));
                discoveredSources.Add(relative);
                var extension = Path.GetExtension(file).ToLowerInvariant();
                byExtension[extension] = byExtension.GetValueOrDefault(extension) + 1;

                var text = TextSourceReader.ReadUtf8(file);
                var directives = OfficialTestParser.ScanDirectives(text);
                foreach (var directiveName in directives.Select(static directive => directive.Name).Distinct(StringComparer.Ordinal))
                {
                    directiveCounts[directiveName] = directiveCounts.GetValueOrDefault(directiveName) + 1;
                }

                var classification = Classify(file, directives);
                classifications[classification] = classifications.GetValueOrDefault(classification) + 1;
            }
        }

        var missing = manifest.Manifest.Cases
            .Where(manifestCase => !discoveredSources.Contains(manifestCase.Source))
            .Select(static manifestCase => manifestCase.Source)
            .Order(StringComparer.Ordinal)
            .ToList();
        var found = manifest.Manifest.Cases.Count - missing.Count;

        return new InventoryReport
        {
            GeneratedAtUtc = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            Upstream = provenance,
            Official = new OfficialInventoryInfo
            {
                TotalCases = total,
                BySuite = new Dictionary<string, int>(bySuite, StringComparer.Ordinal),
                ByExtension = new Dictionary<string, int>(byExtension, StringComparer.Ordinal),
                StaticClassification = new Dictionary<string, int>(classifications, StringComparer.Ordinal),
                DirectiveCaseCounts = new Dictionary<string, int>(directiveCounts, StringComparer.Ordinal),
                SourceRoots = sourceRoots,
            },
            Manifest = new ManifestInventoryInfo
            {
                Name = manifest.Manifest.Name,
                Path = PathUtil.ToSlash(manifest.FullPath),
                Sha256 = manifest.Sha256,
                CaseCount = manifest.Manifest.Cases.Count,
                FoundInOfficialInventory = found,
                MissingSources = missing,
            },
        };
    }

    private static string Classify(string fullPath, IReadOnlyList<RawDirective> directives)
    {
        if (fullPath.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase))
        {
            return "tsx";
        }

        if (directives.Any(static directive => OptionCatalog.LayoutDirectiveNames.Contains(directive.Name)))
        {
            return "structuralLayoutDirective";
        }

        if (directives.Any(static directive => directive.Name == "filename"))
        {
            return "multiFileUnits";
        }

        if (directives.Any(static directive => !OptionCatalog.KnownDirectiveNames.Contains(directive.Name)))
        {
            return "unsupportedDirective";
        }

        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var directive in directives)
        {
            var value = directive.Value.Trim();
            if (value.EndsWith(';'))
            {
                value = value[..^1];
            }

            settings[directive.Name] = value;
        }

        if (UsesRemovedOption(settings))
        {
            return "containsRemovedOracleOption";
        }

        return "candidateReadySingleFileStatic";
    }

    private static bool UsesRemovedOption(IReadOnlyDictionary<string, string> settings)
    {
        if (settings.TryGetValue("target", out var target) &&
            target.Split(',', StringSplitOptions.TrimEntries)
                .Any(static value => value.ToLowerInvariant() is "es5" or "es3"))
        {
            return true;
        }

        if (settings.TryGetValue("module", out var module) &&
            module.Split(',', StringSplitOptions.TrimEntries)
                .Any(static value => value.ToLowerInvariant() is "amd" or "umd" or "system"))
        {
            return true;
        }

        return settings.TryGetValue("moduleresolution", out var resolution) &&
               resolution.Split(',', StringSplitOptions.TrimEntries)
                   .Any(static value => value.ToLowerInvariant() is "classic" or "node" or "node10");
    }
}
