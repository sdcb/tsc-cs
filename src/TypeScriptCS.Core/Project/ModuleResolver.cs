using System.Text.Json;

namespace TypeScriptCS.Project;

public sealed record ResolvedModule(string FilePath, bool IsDeclarationFile, bool MappedFromJavaScript);

/// <summary>Resolves relative and node_modules TypeScript module specifiers.</summary>
public sealed class ModuleResolver
{
    private readonly CompilerOptions _options;
    private static readonly string[] TypeScriptExtensions =
    [
        ".ts",
        ".tsx",
        ".mts",
        ".cts",
        ".d.ts",
        ".d.mts",
        ".d.cts",
    ];

    private static readonly JsonDocumentOptions PackageJsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static ModuleResolver Default { get; } = new();

    public ModuleResolver(CompilerOptions? options = null)
    {
        _options = options ?? new CompilerOptions();
    }

    public ResolvedModule? Resolve(string containingFile, string specifier)
    {
        if (string.IsNullOrWhiteSpace(specifier))
        {
            return null;
        }

        if (IsRelativeSpecifier(specifier))
        {
            return ResolveRelative(containingFile, specifier);
        }

        return specifier.StartsWith('#') ? ResolvePackageImport(containingFile, specifier) : ResolvePackage(containingFile, specifier);
    }

    private static ResolvedModule? ResolvePackageImport(string containingFile, string specifier)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(containingFile));
        while (!string.IsNullOrEmpty(directory))
        {
            var packageJsonPath = Path.Combine(directory, "package.json");
            if (File.Exists(packageJsonPath))
            {
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllBytes(packageJsonPath), PackageJsonOptions);
                    if (document.RootElement.TryGetProperty("imports", out var imports) && imports.ValueKind == JsonValueKind.Object)
                    {
                        var target = TryResolveImportTarget(imports, specifier);
                        return target is null ? null : TryResolvePackageTarget(directory, target);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
                {
                    return null;
                }

                return null;
            }

            directory = Directory.GetParent(directory)?.FullName;
        }

        return null;
    }

    private static string? TryResolveImportTarget(JsonElement imports, string specifier)
    {
        if (imports.TryGetProperty(specifier, out var exact))
        {
            return SelectConditionalTarget(exact);
        }

        string? bestTarget = null;
        var bestPrefixLength = -1;
        foreach (var property in imports.EnumerateObject())
        {
            var star = property.Name.IndexOf('*');
            if (star < 0)
            {
                continue;
            }

            var prefix = property.Name[..star];
            var suffix = property.Name[(star + 1)..];
            if (!specifier.StartsWith(prefix, StringComparison.Ordinal) ||
                !specifier.EndsWith(suffix, StringComparison.Ordinal) ||
                specifier.Length < prefix.Length + suffix.Length ||
                prefix.Length <= bestPrefixLength)
            {
                continue;
            }

            var selected = SelectConditionalTarget(property.Value);
            if (selected is null)
            {
                continue;
            }

            var captured = specifier[prefix.Length..(specifier.Length - suffix.Length)];
            bestPrefixLength = prefix.Length;
            bestTarget = selected.Replace("*", captured, StringComparison.Ordinal);
        }

        return bestTarget;
    }

    private static ResolvedModule? ResolveRelative(string containingFile, string specifier)
    {
        string basePath;
        try
        {
            var containingDirectory = Path.GetDirectoryName(Path.GetFullPath(containingFile));
            if (containingDirectory is null)
            {
                return null;
            }

            basePath = Path.GetFullPath(Path.Combine(containingDirectory, NormalizeSeparators(specifier)));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        return TryResolvePath(basePath);
    }

    private ResolvedModule? ResolvePackage(string containingFile, string specifier)
    {
        if (specifier.StartsWith("node:", StringComparison.OrdinalIgnoreCase) || specifier.Contains('\\'))
        {
            return null;
        }

        if (TryResolveConfiguredPath(specifier) is { } configured)
        {
            return configured;
        }

        var normalized = specifier;
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(static segment => segment is "." or ".."))
        {
            return null;
        }

        var packageSegmentCount = segments[0].StartsWith('@') ? 2 : 1;
        if (segments.Length < packageSegmentCount || segments[0].StartsWith('@') && segments[0].Length == 1)
        {
            return null;
        }

        var packageName = string.Join('/', segments.Take(packageSegmentCount));
        var subpath = string.Join('/', segments.Skip(packageSegmentCount));
        var directory = Path.GetDirectoryName(Path.GetFullPath(containingFile));
        while (!string.IsNullOrEmpty(directory))
        {
            var packageDirectory = Path.GetFullPath(Path.Combine(directory, "node_modules", NormalizeSeparators(packageName)));
            if (Directory.Exists(packageDirectory))
            {
                var resolved = ResolvePackageInDirectory(packageDirectory, subpath);
                if (resolved is not null)
                {
                    return resolved;
                }
            }

            var parent = Directory.GetParent(directory)?.FullName;
            if (string.Equals(parent, directory, PathComparison))
            {
                break;
            }

            directory = parent;
        }

        return null;
    }

    private ResolvedModule? TryResolveConfiguredPath(string specifier)
    {
        if (_options.Paths.Count == 0)
        {
            return null;
        }

        var baseDirectory = _options.BaseUrl ?? _options.ConfigDirectory;
        if (string.IsNullOrEmpty(baseDirectory))
        {
            return null;
        }

        foreach (var mapping in _options.Paths)
        {
            string? captured = null;
            var starIndex = mapping.Key.IndexOf('*');
            if (starIndex < 0)
            {
                if (!string.Equals(mapping.Key, specifier, StringComparison.Ordinal))
                {
                    continue;
                }
            }
            else
            {
                var prefix = mapping.Key[..starIndex];
                var suffix = mapping.Key[(starIndex + 1)..];
                if (!specifier.StartsWith(prefix, StringComparison.Ordinal) ||
                    !specifier.EndsWith(suffix, StringComparison.Ordinal) ||
                    specifier.Length < prefix.Length + suffix.Length)
                {
                    continue;
                }

                captured = specifier[prefix.Length..(specifier.Length - suffix.Length)];
            }

            foreach (var targetTemplate in mapping.Value)
            {
                var target = captured is null ? targetTemplate : targetTemplate.Replace("*", captured, StringComparison.Ordinal);
                string candidate;
                try
                {
                    candidate = Path.GetFullPath(Path.Combine(baseDirectory, NormalizeSeparators(target)));
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                if (TryResolvePath(candidate) is { } resolved)
                {
                    return resolved;
                }
            }
        }

        return null;
    }

    private static ResolvedModule? ResolvePackageInDirectory(string packageDirectory, string subpath)
    {
        var packageJsonPath = Path.Combine(packageDirectory, "package.json");
        JsonDocument? packageJson = null;
        try
        {
            if (File.Exists(packageJsonPath))
            {
                packageJson = JsonDocument.Parse(File.ReadAllBytes(packageJsonPath), PackageJsonOptions);
                var root = packageJson.RootElement;

                if (!string.IsNullOrEmpty(subpath))
                {
                    var subpathTarget = TryResolveExportedTarget(root, "./" + subpath);
                    var subpathResult = subpathTarget is null ? null : TryResolvePackageTarget(packageDirectory, subpathTarget);
                    if (subpathResult is not null)
                    {
                        return subpathResult;
                    }

                    var directSubpath = TryResolvePathWithin(packageDirectory, subpath);
                    if (directSubpath is not null)
                    {
                        return directSubpath;
                    }
                }
                else
                {
                    var exportedTarget = TryResolveExportedTarget(root, ".");
                    var exported = exportedTarget is null ? null : TryResolvePackageTarget(packageDirectory, exportedTarget);
                    if (exported is not null)
                    {
                        return exported;
                    }

                    foreach (var field in new[] { "types", "typings" })
                    {
                        if (root.TryGetProperty(field, out var typesValue) && typesValue.ValueKind == JsonValueKind.String)
                        {
                            var typesResult = TryResolvePackageTarget(packageDirectory, typesValue.GetString());
                            if (typesResult is not null)
                            {
                                return typesResult;
                            }
                        }
                    }

                    if (root.TryGetProperty("main", out var mainValue) && mainValue.ValueKind == JsonValueKind.String)
                    {
                        var mainResult = TryResolvePackageTarget(packageDirectory, mainValue.GetString());
                        if (mainResult is not null)
                        {
                            return mainResult;
                        }
                    }
                }
            }

            if (!string.IsNullOrEmpty(subpath))
            {
                return TryResolvePathWithin(packageDirectory, subpath);
            }

            return TryResolvePath(Path.Combine(packageDirectory, "index"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
        finally
        {
            packageJson?.Dispose();
        }
    }

    private static string? TryResolveExportedTarget(JsonElement packageJson, string subpath)
    {
        if (!packageJson.TryGetProperty("exports", out var exports) || exports.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (exports.ValueKind == JsonValueKind.String)
        {
            return subpath == "." ? exports.GetString() : null;
        }

        if (exports.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (exports.TryGetProperty(subpath, out var exact))
        {
            return SelectConditionalTarget(exact);
        }

        // A root condition map has keys such as import/default rather than subpath keys.
        if (subpath == "." && !exports.EnumerateObject().Any(static property => property.Name.StartsWith('.')))
        {
            return SelectConditionalTarget(exports);
        }

        return null;
    }

    private static string? SelectConditionalTarget(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var condition in new[] { "types", "import", "require", "node", "default" })
        {
            if (value.TryGetProperty(condition, out var conditional) && SelectConditionalTarget(conditional) is { } target)
            {
                return target;
            }
        }

        return null;
    }

    private static ResolvedModule? TryResolvePackageTarget(string packageDirectory, string? target)
    {
        if (string.IsNullOrEmpty(target) || Path.IsPathRooted(target))
        {
            return null;
        }

        return TryResolvePathWithin(packageDirectory, target);
    }

    private static ResolvedModule? TryResolvePathWithin(string packageDirectory, string relativePath)
    {
        string candidate;
        try
        {
            candidate = Path.GetFullPath(Path.Combine(packageDirectory, NormalizeSeparators(relativePath)));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        return IsWithinDirectory(packageDirectory, candidate) ? TryResolvePath(candidate) : null;
    }

    private static ResolvedModule? TryResolvePath(string basePath)
    {
        var extension = Path.GetExtension(basePath).ToLowerInvariant();
        if (extension.Length > 0)
        {
            if (IsTypeScriptSourceExtension(extension))
            {
                return TryFile(basePath, mappedFromJavaScript: false);
            }

            var mappedExtensions = GetJavaScriptMappedExtensions(extension);
            if (mappedExtensions is not null)
            {
                var withoutExtension = basePath[..^extension.Length];
                foreach (var mappedExtension in mappedExtensions)
                {
                    var resolved = TryFile(withoutExtension + mappedExtension, mappedFromJavaScript: true);
                    if (resolved is not null)
                    {
                        return resolved;
                    }
                }

                return null;
            }
        }

        var exact = TryFile(basePath, mappedFromJavaScript: false);
        if (exact is not null)
        {
            return exact;
        }

        foreach (var candidateExtension in TypeScriptExtensions)
        {
            var resolved = TryFile(basePath + candidateExtension, mappedFromJavaScript: false);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        if (!Directory.Exists(basePath))
        {
            return null;
        }

        foreach (var candidateExtension in TypeScriptExtensions)
        {
            var resolved = TryFile(Path.Combine(basePath, "index" + candidateExtension), mappedFromJavaScript: false);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return null;
    }

    private static bool IsRelativeSpecifier(string specifier) =>
        specifier is "." or ".." ||
        specifier.StartsWith("./", StringComparison.Ordinal) ||
        specifier.StartsWith("../", StringComparison.Ordinal) ||
        specifier.StartsWith(".\\", StringComparison.Ordinal) ||
        specifier.StartsWith("..\\", StringComparison.Ordinal);

    private static bool IsTypeScriptSourceExtension(string extension) =>
        extension is ".ts" or ".tsx" or ".mts" or ".cts";

    private static string[]? GetJavaScriptMappedExtensions(string extension) => extension switch
    {
        ".js" => [".ts", ".tsx", ".d.ts"],
        ".jsx" => [".tsx", ".ts", ".d.ts"],
        ".mjs" => [".mts", ".d.mts"],
        ".cjs" => [".cts", ".d.cts"],
        _ => null,
    };

    private static ResolvedModule? TryFile(string path, bool mappedFromJavaScript)
    {
        if (!File.Exists(path) || !HasTypeScriptExtension(path))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(path);
        return new ResolvedModule(fullPath, IsDeclarationFile(fullPath), mappedFromJavaScript);
    }

    private static bool HasTypeScriptExtension(string path) =>
        TypeScriptExtensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    private static bool IsDeclarationFile(string path) =>
        path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeSeparators(string path) => path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

    private static bool IsWithinDirectory(string directory, string candidate)
    {
        var normalizedDirectory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var normalizedCandidate = Path.GetFullPath(candidate);
        return normalizedCandidate.StartsWith(normalizedDirectory, PathComparison);
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
