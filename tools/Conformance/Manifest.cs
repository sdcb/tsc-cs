using System.Text.Json;

namespace TypeScriptCS.Conformance;

internal sealed class ConformanceManifest
{
    public int SchemaVersion { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<ManifestCase> Cases { get; set; } = [];
}

internal sealed class ManifestCase
{
    public string Id { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Mode { get; set; } = "official";
    public string Cluster { get; set; } = "uncategorized";
    public List<string> Tags { get; set; } = [];
    public string? Notes { get; set; }
}

internal sealed class LoadedManifest
{
    public required string FullPath { get; init; }
    public required string Sha256 { get; init; }
    public required ConformanceManifest Manifest { get; init; }
    public required IReadOnlyDictionary<string, string> SourcePaths { get; init; }
}

internal static class ManifestLoader
{
    internal static LoadedManifest Load(string manifestPath, string typeScriptSubmoduleRoot)
    {
        var fullPath = Path.GetFullPath(manifestPath);
        if (!File.Exists(fullPath))
        {
            throw new ArgumentException($"Manifest not found: {fullPath}");
        }

        ConformanceManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ConformanceManifest>(
                File.ReadAllText(fullPath),
                JsonIo.Manifest);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"Failed to parse manifest {fullPath}: {exception.Message}", exception);
        }

        if (manifest is null)
        {
            throw new InvalidOperationException($"Manifest is empty: {fullPath}");
        }

        if (manifest.SchemaVersion != 1)
        {
            throw new InvalidOperationException(
                $"Unsupported manifest schemaVersion {manifest.SchemaVersion}; expected 1.");
        }

        if (manifest.Cases.Count == 0)
        {
            throw new InvalidOperationException("Manifest contains no cases.");
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var sourcePaths = new Dictionary<string, string>(StringComparer.Ordinal);
        var casesRoot = Path.GetFullPath(Path.Combine(typeScriptSubmoduleRoot, "tests", "cases"));
        foreach (var manifestCase in manifest.Cases)
        {
            if (string.IsNullOrWhiteSpace(manifestCase.Id))
            {
                throw new InvalidOperationException("Manifest case id must not be empty.");
            }

            if (!seenIds.Add(manifestCase.Id))
            {
                throw new InvalidOperationException($"Duplicate manifest case id '{manifestCase.Id}'.");
            }

            if (manifestCase.Mode is not ("check" or "official"))
            {
                throw new InvalidOperationException(
                    $"Case '{manifestCase.Id}' has invalid mode '{manifestCase.Mode}'; expected 'check' or 'official'.");
            }

            var normalizedSource = PathUtil.ToSlash(manifestCase.Source).TrimStart('/');
            if (!PathUtil.IsSafeRelativePath(normalizedSource))
            {
                throw new InvalidOperationException(
                    $"Case '{manifestCase.Id}' has unsafe source path '{manifestCase.Source}'.");
            }

            var fullSource = Path.GetFullPath(Path.Combine(typeScriptSubmoduleRoot, normalizedSource));
            var relativeToCases = Path.GetRelativePath(casesRoot, fullSource);
            if (relativeToCases.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativeToCases))
            {
                throw new InvalidOperationException(
                    $"Case '{manifestCase.Id}' source must be under the pinned TypeScript tests/cases tree: {normalizedSource}");
            }

            var firstSegment = relativeToCases.Replace('\\', '/').Split('/')[0];
            if (firstSegment is not ("compiler" or "conformance"))
            {
                throw new InvalidOperationException(
                    $"Case '{manifestCase.Id}' source must be in compiler or conformance suite: {normalizedSource}");
            }

            if (!File.Exists(fullSource))
            {
                throw new InvalidOperationException(
                    $"Case '{manifestCase.Id}' source file not found in pinned TypeScript submodule: {normalizedSource}");
            }

            if (!fullSource.EndsWith(".ts", StringComparison.Ordinal) &&
                !fullSource.EndsWith(".tsx", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Case '{manifestCase.Id}' source must have a .ts or .tsx extension: {normalizedSource}");
            }

            manifestCase.Source = normalizedSource;
            manifestCase.Cluster = string.IsNullOrWhiteSpace(manifestCase.Cluster)
                ? "uncategorized"
                : manifestCase.Cluster.Trim();
            manifestCase.Tags = manifestCase.Tags.Distinct(StringComparer.Ordinal).ToList();
            sourcePaths[manifestCase.Id] = fullSource;
        }

        return new LoadedManifest
        {
            FullPath = fullPath,
            Sha256 = PathUtil.FileSha256(fullPath),
            Manifest = manifest,
            SourcePaths = sourcePaths,
        };
    }
}
