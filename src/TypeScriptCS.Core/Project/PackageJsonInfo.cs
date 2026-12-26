using System.Collections.Concurrent;
using System.Text.Json;

namespace TypeScriptCS.Project;

internal sealed class PackageJsonInfo
{
    public required string PackageDirectory { get; init; }

    public required string PackageJsonPath { get; init; }

    public bool Exists { get; init; }

    public JsonElement? Exports { get; init; }

    public JsonElement? Imports { get; init; }

    public JsonElement? TypesVersions { get; init; }

    public string? Name { get; init; }

    public string? Version { get; init; }

    public string? Type { get; init; }

    public string? Main { get; init; }

    public string? Types { get; init; }

    public string? Typings { get; init; }

    public bool HasActiveExports => IsTruthy(Exports);

    public static bool IsTruthy(JsonElement? value)
    {
        if (value is not { } element)
        {
            return false;
        }

        return element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False => false,
            JsonValueKind.True => true,
            JsonValueKind.String => !string.IsNullOrEmpty(element.GetString()),
            JsonValueKind.Number => element.TryGetDouble(out var number) && number != 0,
            _ => true,
        };
    }
}

internal sealed class PackageJsonLookup
{
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 1024,
    };

    private readonly ConcurrentDictionary<string, PackageJsonInfo> _cache = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _scopeTypeCache = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public PackageJsonInfo Get(string packageDirectory)
    {
        return GetNormalized(PathUtilities.GetFullPath(packageDirectory));
    }

    private PackageJsonInfo GetNormalized(string normalizedDirectory)
    {
        if (_cache.TryGetValue(normalizedDirectory, out var cached))
        {
            return cached;
        }

        var packageJsonPath = Path.Combine(normalizedDirectory, "package.json");
        PackageJsonInfo info;
        if (!File.Exists(packageJsonPath))
        {
            info = new PackageJsonInfo
            {
                PackageDirectory = normalizedDirectory,
                PackageJsonPath = packageJsonPath,
                Exists = false,
            };
        }
        else
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(packageJsonPath), ParseOptions);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    info = new PackageJsonInfo
                    {
                        PackageDirectory = normalizedDirectory,
                        PackageJsonPath = packageJsonPath,
                        Exists = true,
                    };
                    return _cache.GetOrAdd(normalizedDirectory, info);
                }

                info = new PackageJsonInfo
                {
                    PackageDirectory = normalizedDirectory,
                    PackageJsonPath = packageJsonPath,
                    Exists = true,
                    Name = ReadString(root, "name"),
                    Version = ReadString(root, "version"),
                    Type = ReadString(root, "type"),
                    Main = ReadString(root, "main"),
                    Types = ReadString(root, "types"),
                    Typings = ReadString(root, "typings"),
                    Exports = CloneIfPresent(root, "exports"),
                    Imports = CloneIfPresent(root, "imports"),
                    TypesVersions = CloneIfPresent(root, "typesVersions"),
                };
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                info = new PackageJsonInfo
                {
                    PackageDirectory = normalizedDirectory,
                    PackageJsonPath = packageJsonPath,
                    Exists = true,
                };
            }
        }

        return _cache.GetOrAdd(normalizedDirectory, info);
    }

    public PackageJsonInfo? GetScopeForDirectory(string directory)
    {
        var current = PathUtilities.GetFullPath(directory);
        while (!string.IsNullOrEmpty(current))
        {
            var info = GetNormalized(current);
            if (info.Exists)
            {
                return info;
            }

            var parent = Directory.GetParent(current)?.FullName;
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, PathComparison))
            {
                break;
            }

            current = parent;
        }

        return null;
    }

    public string? GetPackageScopeType(string filePath)
    {
        var directory = Path.GetDirectoryName(PathUtilities.GetFullPath(filePath));
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        if (_scopeTypeCache.TryGetValue(directory, out var cached))
        {
            return cached.Length == 0 ? null : cached;
        }

        var packageType = GetScopeForDirectory(directory)?.Type ?? string.Empty;
        packageType = _scopeTypeCache.GetOrAdd(directory, packageType);
        return packageType.Length == 0 ? null : packageType;
    }

    private static string? ReadString(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static JsonElement? CloneIfPresent(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) ? value.Clone() : null;

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
