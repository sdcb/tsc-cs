using System.Text.Json;

namespace TypeScriptCS.Project;

public enum ModuleFormat
{
    None,
    CommonJs,
    EsModule,
}

/// <summary>
/// File-format and option helpers mirroring the pinned typescript-go rules for node16/node18/
/// node20/nodenext/preserve module kinds and package.json "type" scopes.
/// </summary>
public static class ModuleFormatHelpers
{
    internal static readonly string NodeModulesPathSegment =
        $"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}";

    private static readonly JsonDocumentOptions PackageJsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 1024,
    };

    public static ModuleFormat GetImpliedNodeFormatForFile(string filePath, string? packageJsonType)
    {
        if (EndsWithIgnoreCase(filePath, ".mts") || EndsWithIgnoreCase(filePath, ".mjs"))
        {
            return ModuleFormat.EsModule;
        }

        if (EndsWithIgnoreCase(filePath, ".cts") || EndsWithIgnoreCase(filePath, ".cjs"))
        {
            return ModuleFormat.CommonJs;
        }

        if (EndsWithIgnoreCase(filePath, ".ts") ||
            EndsWithIgnoreCase(filePath, ".tsx") ||
            EndsWithIgnoreCase(filePath, ".js") ||
            EndsWithIgnoreCase(filePath, ".jsx"))
        {
            return string.Equals(packageJsonType, "module", StringComparison.Ordinal)
                ? ModuleFormat.EsModule
                : ModuleFormat.CommonJs;
        }

        return ModuleFormat.None;
    }

    internal static bool RequiresPackageJsonTypeForFile(string filePath) =>
        EndsWithIgnoreCase(filePath, ".ts") ||
        EndsWithIgnoreCase(filePath, ".tsx") ||
        EndsWithIgnoreCase(filePath, ".js") ||
        EndsWithIgnoreCase(filePath, ".jsx");

    public static ModuleFormat GetImpliedNodeFormatForFile(string filePath) =>
        GetImpliedNodeFormatForFile(filePath, GetPackageScopeType(filePath));

    public static string? GetPackageScopeType(string filePath)
    {
        var directory = Path.GetDirectoryName(PathUtilities.GetFullPath(filePath));
        while (!string.IsNullOrEmpty(directory))
        {
            var packageJsonPath = Path.Combine(directory, "package.json");
            if (File.Exists(packageJsonPath))
            {
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllBytes(packageJsonPath), PackageJsonOptions);
                    var root = document.RootElement;
                    return root.ValueKind == JsonValueKind.Object &&
                           root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
                        ? type.GetString()
                        : null;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
                {
                    return null;
                }
            }

            var parent = Directory.GetParent(directory)?.FullName;
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, directory, PathComparison))
            {
                break;
            }

            directory = parent;
        }

        return null;
    }

    public static ModuleFormat GetEmitModuleFormatOfFile(CompilerOptions options, string filePath) =>
        GetEmitModuleFormatOfFile(options, filePath, packageLookup: null);

    internal static ModuleFormat GetEmitModuleFormatOfFile(
        CompilerOptions options,
        string filePath,
        PackageJsonLookup? packageLookup)
    {
        var packageJsonType = GetEffectivePackageJsonType(options, filePath, packageLookup);
        var implied = GetImpliedNodeFormatForFile(filePath, packageJsonType);
        var moduleKind = options.Module;
        if (IsNodeModuleKind(moduleKind))
        {
            return implied;
        }

        if (implied == ModuleFormat.CommonJs &&
            (string.Equals(packageJsonType, "commonjs", StringComparison.Ordinal) ||
             EndsWithIgnoreCase(filePath, ".cjs") ||
             EndsWithIgnoreCase(filePath, ".cts")))
        {
            return ModuleFormat.CommonJs;
        }

        if (implied == ModuleFormat.EsModule &&
            (string.Equals(packageJsonType, "module", StringComparison.Ordinal) ||
             EndsWithIgnoreCase(filePath, ".mjs") ||
             EndsWithIgnoreCase(filePath, ".mts")))
        {
            return ModuleFormat.EsModule;
        }

        return ModuleFormat.None;
    }

    public static ModuleFormat GetResolutionModeForFile(CompilerOptions options, string filePath)
    {
        var resolutionKind = options.EffectiveModuleResolutionKind;
        if (resolutionKind is "node16" or "nodenext")
        {
            return GetImpliedNodeFormatForFile(filePath);
        }

        return ModuleFormat.None;
    }

    public static string GetJavaScriptEmitModuleKind(CompilerOptions options, string filePath) =>
        GetJavaScriptEmitModuleKind(options, filePath, packageLookup: null);

    internal static string GetJavaScriptEmitModuleKind(
        CompilerOptions options,
        string filePath,
        PackageJsonLookup? packageLookup)
    {
        var moduleKind = options.Module;
        if (IsNodeModuleKind(moduleKind))
        {
            var emitFormat = GetEmitModuleFormatOfFile(options, filePath, packageLookup);
            if (emitFormat == ModuleFormat.None)
            {
                var packageType = packageLookup is null
                    ? GetPackageScopeType(filePath)
                    : packageLookup.GetPackageScopeType(filePath);
                emitFormat = GetImpliedNodeFormatForFile(filePath, packageType);
            }

            return emitFormat == ModuleFormat.EsModule ? "esnext" : "commonjs";
        }

        var emitFormatForFile = GetEmitModuleFormatOfFile(options, filePath, packageLookup);
        if (emitFormatForFile == ModuleFormat.CommonJs)
        {
            return "commonjs";
        }

        if (emitFormatForFile == ModuleFormat.EsModule)
        {
            return "esnext";
        }

        if (moduleKind == "preserve")
        {
            return "esnext";
        }

        return moduleKind;
    }

    private static string? GetEffectivePackageJsonType(
        CompilerOptions options,
        string filePath,
        PackageJsonLookup? packageLookup)
    {
        var resolutionKind = options.EffectiveModuleResolutionKind;
        var inNodeModules = filePath.Contains(
            NodeModulesPathSegment,
            StringComparison.OrdinalIgnoreCase);
        if (resolutionKind is not ("node16" or "nodenext") && !inNodeModules)
        {
            return null;
        }

        if (EndsWithIgnoreCase(filePath, ".mts") ||
            EndsWithIgnoreCase(filePath, ".cts") ||
            EndsWithIgnoreCase(filePath, ".mjs") ||
            EndsWithIgnoreCase(filePath, ".cjs"))
        {
            return null;
        }

        return packageLookup is null
            ? GetPackageScopeType(filePath)
            : packageLookup.GetPackageScopeType(filePath);
    }

    public static bool IsNodeModuleKind(string moduleKind) =>
        moduleKind is "node16" or "node18" or "node20" or "nodenext";

    public static bool SupportsImportAttributes(string moduleKind) =>
        moduleKind is "esnext" or "node18" or "node20" or "nodenext" or "preserve";

    public static bool HasExtension(string path, string extension) =>
        path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    public static bool HasExtension(string path, params string[] extensions)
    {
        foreach (var extension in extensions)
        {
            if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EndsWithIgnoreCase(string path, string extension) =>
        path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
