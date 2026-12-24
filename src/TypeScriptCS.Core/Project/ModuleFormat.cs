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
    private static readonly JsonDocumentOptions PackageJsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static ModuleFormat GetImpliedNodeFormatForFile(string filePath, string? packageJsonType)
    {
        if (HasExtension(filePath, ".d.mts", ".mts", ".mjs"))
        {
            return ModuleFormat.EsModule;
        }

        if (HasExtension(filePath, ".d.cts", ".cts", ".cjs"))
        {
            return ModuleFormat.CommonJs;
        }

        if (HasExtension(filePath, ".d.ts", ".ts", ".tsx", ".js", ".jsx"))
        {
            return string.Equals(packageJsonType, "module", StringComparison.Ordinal)
                ? ModuleFormat.EsModule
                : ModuleFormat.CommonJs;
        }

        return ModuleFormat.None;
    }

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
                    return document.RootElement.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
                        ? type.GetString()
                        : null;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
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

    public static ModuleFormat GetEmitModuleFormatOfFile(CompilerOptions options, string filePath)
    {
        var packageJsonType = GetEffectivePackageJsonType(options, filePath);
        var implied = GetImpliedNodeFormatForFile(filePath, packageJsonType);
        var moduleKind = options.Module;
        if (IsNodeModuleKind(moduleKind))
        {
            return implied;
        }

        if (implied == ModuleFormat.CommonJs &&
            (string.Equals(packageJsonType, "commonjs", StringComparison.Ordinal) || HasExtension(filePath, ".cjs", ".cts")))
        {
            return ModuleFormat.CommonJs;
        }

        if (implied == ModuleFormat.EsModule &&
            (string.Equals(packageJsonType, "module", StringComparison.Ordinal) || HasExtension(filePath, ".mjs", ".mts")))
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

    public static string GetJavaScriptEmitModuleKind(CompilerOptions options, string filePath)
    {
        var moduleKind = options.Module;
        if (IsNodeModuleKind(moduleKind))
        {
            var emitFormat = GetEmitModuleFormatOfFile(options, filePath);
            if (emitFormat == ModuleFormat.None)
            {
                emitFormat = GetImpliedNodeFormatForFile(filePath);
            }

            return emitFormat == ModuleFormat.EsModule ? "esnext" : "commonjs";
        }

        var emitFormatForFile = GetEmitModuleFormatOfFile(options, filePath);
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

    private static string? GetEffectivePackageJsonType(CompilerOptions options, string filePath)
    {
        var resolutionKind = options.EffectiveModuleResolutionKind;
        var inNodeModules = filePath.Contains(
            $"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}",
            StringComparison.OrdinalIgnoreCase);
        if (resolutionKind is not ("node16" or "nodenext") && !inNodeModules)
        {
            return null;
        }

        if (HasExtension(filePath, ".mts", ".cts", ".mjs", ".cjs"))
        {
            return null;
        }

        return GetPackageScopeType(filePath);
    }

    public static bool IsNodeModuleKind(string moduleKind) =>
        moduleKind is "node16" or "node18" or "node20" or "nodenext";

    public static bool SupportsImportAttributes(string moduleKind) =>
        moduleKind is "esnext" or "node18" or "node20" or "nodenext" or "preserve";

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

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
