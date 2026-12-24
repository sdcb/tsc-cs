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

        var hasRootFiles = literalFiles.Count > 0 || wildcardFiles.Count > 0;
        IReadOnlyList<string> typeDirectiveFiles = options.HasExplicitTypes && hasRootFiles
            ? ResolveTypeDirectiveFiles(options, projectDirectory)
            : [];

        var sourceFiles = literalFiles
            .Concat(wildcardFiles)
            .Concat(typeDirectiveFiles)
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

    // Mirrors internal/module/resolver.go ResolveTypeReferenceDirective and
    // internal/core/compileroptions.go GetEffectiveTypeRoots in the pinned oracle.
    private static IReadOnlyList<string> ResolveTypeDirectiveFiles(
        CompilerOptions options,
        string projectDirectory)
    {
        var typeRoots = GetEffectiveTypeRoots(options, projectDirectory);
        var requestedNames = ExpandTypeDirectiveNames(options, typeRoots);
        if (requestedNames.Count == 0)
        {
            return [];
        }

        var packages = new PackageJsonLookup();
        var resolvedFiles = new List<string>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in requestedNames)
        {
            var resolved = ResolveTypeDirective(name, typeRoots, options, projectDirectory, packages);
            if (resolved is not null && seenFiles.Add(resolved))
            {
                resolvedFiles.Add(resolved);
            }
        }

        return resolvedFiles;
    }

    private static IReadOnlyList<string> GetEffectiveTypeRoots(CompilerOptions options, string projectDirectory)
    {
        if (options.HasExplicitTypeRoots)
        {
            return options.TypeRoots;
        }

        var result = new List<string>();
        foreach (var directory in EnumerateAncestorDirectories(projectDirectory))
        {
            result.Add(Path.Combine(directory, "node_modules", "@types"));
        }

        return result;
    }

    private static IReadOnlyList<string> ExpandTypeDirectiveNames(
        CompilerOptions options,
        IReadOnlyList<string> typeRoots)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        List<string>? wildcardNames = null;
        foreach (var typeName in options.Types)
        {
            if (string.Equals(typeName, "*", StringComparison.Ordinal))
            {
                wildcardNames ??= DiscoverWildcardTypeDirectiveNames(typeRoots);
                foreach (var wildcardName in wildcardNames)
                {
                    if (seen.Add(wildcardName))
                    {
                        names.Add(wildcardName);
                    }
                }

                continue;
            }

            if (!string.IsNullOrEmpty(typeName) && seen.Add(typeName))
            {
                names.Add(typeName);
            }
        }

        return names;
    }

    private static List<string> DiscoverWildcardTypeDirectiveNames(IReadOnlyList<string> typeRoots)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var typeRoot in typeRoots)
        {
            if (string.IsNullOrEmpty(typeRoot) || !Directory.Exists(typeRoot))
            {
                continue;
            }

            string[] children;
            try
            {
                children = Directory.EnumerateDirectories(typeRoot).Order(StringComparer.Ordinal).ToArray();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (string.IsNullOrEmpty(name) || name.StartsWith('.') || !seen.Add(name))
                {
                    continue;
                }

                result.Add(name);
            }
        }

        return result;
    }

    private static string? ResolveTypeDirective(
        string name,
        IReadOnlyList<string> typeRoots,
        CompilerOptions options,
        string projectDirectory,
        PackageJsonLookup packages)
    {
        foreach (var typeRoot in typeRoots)
        {
            if (string.IsNullOrEmpty(typeRoot) || !Directory.Exists(typeRoot))
            {
                continue;
            }

            var candidate = CombineTypeRootCandidate(typeRoot, name);
            if (candidate is null)
            {
                continue;
            }

            if (options.HasExplicitTypeRoots)
            {
                var resolvedFile = ResolveDeclarationFile(candidate);
                if (resolvedFile is not null)
                {
                    return resolvedFile;
                }
            }

            // Primary lookup matches the oracle's package.json typings/types/main and
            // index.d.ts order first, then falls back to package exports for packages that
            // only expose declaration types through an exports map.
            var resolvedPackage = ResolvePackageDirectory(candidate, options, packages, allowExports: false)
                ?? ResolvePackageDirectory(candidate, options, packages, allowExports: true);
            if (resolvedPackage is not null)
            {
                return resolvedPackage;
            }
        }

        // Explicit typeRoots replace the default node_modules lookup for automatic type directives.
        if (options.HasExplicitTypeRoots)
        {
            return null;
        }

        if (IsPathLikeTypeDirectiveName(name))
        {
            string relativeCandidate;
            try
            {
                relativeCandidate = Path.IsPathRooted(name)
                    ? Path.GetFullPath(name)
                    : Path.GetFullPath(Path.Combine(projectDirectory, NormalizeSeparators(name)));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }

            return ResolveDeclarationFile(relativeCandidate) ??
                   ResolvePackageDirectory(relativeCandidate, options, packages, allowExports: true);
        }

        foreach (var directory in EnumerateAncestorDirectories(projectDirectory))
        {
            if (string.Equals(Path.GetFileName(directory), "node_modules", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var nodeModules = Path.Combine(directory, "node_modules");
            if (!Directory.Exists(nodeModules))
            {
                continue;
            }

            var resolved = ResolveTypeFromNodeModules(nodeModules, name, options, packages);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return null;
    }

    private static string? ResolveTypeFromNodeModules(
        string nodeModulesDirectory,
        string name,
        CompilerOptions options,
        PackageJsonLookup packages)
    {
        if (!TrySplitTypePackageName(name, out var packageName, out var rest))
        {
            return null;
        }

        var packageDirectory = Path.Combine(nodeModulesDirectory, NormalizeSeparators(packageName));
        var resolved = ResolveNodeModulesPackage(packageDirectory, rest, options, packages, allowExports: true);
        if (resolved is not null)
        {
            return resolved;
        }

        var atTypesDirectory = Path.Combine(nodeModulesDirectory, "@types");
        if (!Directory.Exists(atTypesDirectory))
        {
            return null;
        }

        var mangledName = MangleScopedPackageName(name);
        if (!TrySplitTypePackageName(mangledName, out var mangledPackageName, out var mangledRest))
        {
            return null;
        }

        var typesPackageDirectory = Path.Combine(atTypesDirectory, NormalizeSeparators(mangledPackageName));
        return ResolveNodeModulesPackage(typesPackageDirectory, mangledRest, options, packages, allowExports: true);
    }

    private static string? ResolveNodeModulesPackage(
        string packageDirectory,
        string rest,
        CompilerOptions options,
        PackageJsonLookup packages,
        bool allowExports)
    {
        if (string.IsNullOrEmpty(rest))
        {
            return ResolveDeclarationFile(packageDirectory) ??
                   ResolvePackageDirectory(packageDirectory, options, packages, allowExports);
        }

        string candidate;
        try
        {
            candidate = Path.GetFullPath(Path.Combine(packageDirectory, NormalizeSeparators(rest)));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (allowExports && options.EffectiveResolvePackageJsonExports)
        {
            var info = packages.Get(packageDirectory);
            if (info.Exists && info.HasActiveExports && info.Exports is { } exports && PackageJsonInfo.IsTruthy(exports))
            {
                var exported = ResolveExportsTarget(
                    packageDirectory,
                    exports,
                    "./" + rest,
                    CreateTypeDirectiveExportConditions(options));
                if (exported is not null)
                {
                    return exported;
                }
            }
        }

        return ResolveDeclarationFile(candidate) ??
               ResolvePackageDirectory(candidate, options, packages, allowExports);
    }

    private static string? ResolvePackageDirectory(
        string packageDirectory,
        CompilerOptions options,
        PackageJsonLookup packages,
        bool allowExports)
    {
        string fullDirectory;
        try
        {
            fullDirectory = Path.GetFullPath(packageDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (!Directory.Exists(fullDirectory))
        {
            return null;
        }

        var info = packages.Get(fullDirectory);
        if (info.Exists)
        {
            if (allowExports &&
                options.EffectiveResolvePackageJsonExports &&
                info.HasActiveExports &&
                info.Exports is { } exports &&
                PackageJsonInfo.IsTruthy(exports))
            {
                var exported = ResolveExportsTarget(
                    fullDirectory,
                    exports,
                    ".",
                    CreateTypeDirectiveExportConditions(options));
                if (exported is not null)
                {
                    return exported;
                }
            }

            foreach (var field in new[] { info.Typings, info.Types, info.Main })
            {
                var resolved = ResolvePackageJsonDeclarationTarget(fullDirectory, field);
                if (resolved is not null)
                {
                    return resolved;
                }
            }
        }

        return ResolveDeclarationFile(Path.Combine(fullDirectory, "index"));
    }

    private static IReadOnlySet<string> CreateTypeDirectiveExportConditions(CompilerOptions options)
    {
        var conditions = new HashSet<string>(StringComparer.Ordinal) { "types" };
        var resolution = options.EffectiveModuleResolutionKind;
        if (resolution == "bundler")
        {
            conditions.Add("import");
        }
        else if (resolution is "node16" or "nodenext")
        {
            conditions.Add("require");
            conditions.Add("node");
        }
        else
        {
            conditions.Add("require");
        }

        foreach (var condition in options.CustomConditions)
        {
            if (!string.IsNullOrEmpty(condition))
            {
                conditions.Add(condition);
            }
        }

        return conditions;
    }

    private static string? ResolveExportsTarget(
        string packageDirectory,
        JsonElement exports,
        string subpath,
        IReadOnlySet<string> conditions)
    {
        if (subpath == ".")
        {
            if (IsExportsSubpathMap(exports))
            {
                return exports.TryGetProperty(".", out var rootExport)
                    ? ResolveExportsValue(packageDirectory, rootExport, conditions)
                    : null;
            }

            return ResolveExportsValue(packageDirectory, exports, conditions);
        }

        if (!IsExportsSubpathMap(exports))
        {
            return null;
        }

        if (exports.TryGetProperty(subpath, out var mapped))
        {
            return ResolveExportsValue(packageDirectory, mapped, conditions);
        }

        foreach (var property in exports.EnumerateObject())
        {
            var star = property.Name.IndexOf('*');
            if (star < 0 || property.Name.IndexOf('*', star + 1) >= 0)
            {
                continue;
            }

            var prefix = property.Name[..star];
            var suffix = property.Name[(star + 1)..];
            if (subpath.StartsWith(prefix, StringComparison.Ordinal) &&
                subpath.EndsWith(suffix, StringComparison.Ordinal) &&
                subpath.Length >= prefix.Length + suffix.Length)
            {
                var matched = subpath[prefix.Length..(subpath.Length - suffix.Length)];
                return ResolveExportsValue(packageDirectory, property.Value, conditions, matched);
            }
        }

        return null;
    }

    private static string? ResolveExportsValue(
        string packageDirectory,
        JsonElement value,
        IReadOnlySet<string> conditions,
        string? patternMatch = null)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var target = value.GetString();
                if (string.IsNullOrEmpty(target))
                {
                    return null;
                }

                if (patternMatch is not null)
                {
                    target = target.Replace("*", patternMatch, StringComparison.Ordinal);
                }

                return ResolvePackageJsonDeclarationTarget(packageDirectory, target);
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    var resolved = ResolveExportsValue(packageDirectory, item, conditions, patternMatch);
                    if (resolved is not null)
                    {
                        return resolved;
                    }
                }

                return null;
            case JsonValueKind.Object:
                if (IsExportsSubpathMap(value))
                {
                    return value.TryGetProperty(".", out var nestedRoot)
                        ? ResolveExportsValue(packageDirectory, nestedRoot, conditions, patternMatch)
                        : null;
                }

                foreach (var property in value.EnumerateObject())
                {
                    if (property.Name == "default" || conditions.Contains(property.Name))
                    {
                        var resolved = ResolveExportsValue(packageDirectory, property.Value, conditions, patternMatch);
                        if (resolved is not null)
                        {
                            return resolved;
                        }
                    }
                }

                return null;
            default:
                return null;
        }
    }

    private static bool IsExportsSubpathMap(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var property in value.EnumerateObject())
        {
            if (property.Name.StartsWith('.'))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ResolvePackageJsonDeclarationTarget(string packageDirectory, string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        string candidate;
        try
        {
            candidate = Path.GetFullPath(Path.Combine(packageDirectory, NormalizeSeparators(target)));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        return ResolveDeclarationFile(candidate);
    }

    private static string? ResolveDeclarationFile(string candidate)
    {
        string normalized;
        try
        {
            normalized = Path.GetFullPath(candidate);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (IsDeclarationFilePath(normalized))
        {
            return File.Exists(normalized) ? normalized : null;
        }

        var extension = Path.GetExtension(normalized);
        if (string.IsNullOrEmpty(extension) ||
            extension.Equals(".js", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".jsx", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".mjs", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".cjs", StringComparison.OrdinalIgnoreCase))
        {
            var withoutExtension = extension.Length == 0 ? normalized : normalized[..^extension.Length];
            var declarationExtensions = extension.Equals(".mjs", StringComparison.OrdinalIgnoreCase)
                ? new[] { ".d.mts", ".d.ts" }
                : extension.Equals(".cjs", StringComparison.OrdinalIgnoreCase)
                    ? new[] { ".d.cts", ".d.ts" }
                    : new[] { ".d.ts", ".d.mts", ".d.cts" };
            foreach (var declarationExtension in declarationExtensions)
            {
                var declarationPath = withoutExtension + declarationExtension;
                if (File.Exists(declarationPath))
                {
                    return Path.GetFullPath(declarationPath);
                }
            }
        }
        else if (extension.Equals(".ts", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".tsx", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".mts", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".cts", StringComparison.OrdinalIgnoreCase))
        {
            var withoutExtension = normalized[..^extension.Length];
            var declarationExtension = extension.Equals(".mts", StringComparison.OrdinalIgnoreCase)
                ? ".d.mts"
                : extension.Equals(".cts", StringComparison.OrdinalIgnoreCase)
                    ? ".d.cts"
                    : ".d.ts";
            var declarationPath = withoutExtension + declarationExtension;
            if (File.Exists(declarationPath))
            {
                return Path.GetFullPath(declarationPath);
            }
        }

        return null;
    }

    private static bool IsDeclarationFilePath(string path) =>
        path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase);

    private static string? CombineTypeRootCandidate(string typeRoot, string name)
    {
        var lookupName = GetTypeRootLookupName(typeRoot, name);
        try
        {
            return Path.GetFullPath(Path.Combine(typeRoot, NormalizeSeparators(lookupName)));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string GetTypeRootLookupName(string typeRoot, string name)
    {
        var normalizedRoot = typeRoot.Replace('\\', '/').TrimEnd('/');
        return normalizedRoot.EndsWith("/node_modules/@types", StringComparison.OrdinalIgnoreCase)
            ? MangleScopedPackageName(name)
            : name;
    }

    private static bool TrySplitTypePackageName(string name, out string packageName, out string rest)
    {
        packageName = string.Empty;
        rest = string.Empty;
        var normalized = name.Replace('\\', '/').TrimEnd('/');
        if (string.IsNullOrEmpty(normalized) ||
            normalized.StartsWith('.') ||
            normalized.StartsWith('/') ||
            (normalized.Length >= 2 && normalized[1] == ':'))
        {
            return false;
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(static segment => segment is "." or ".."))
        {
            return false;
        }

        var packageSegmentCount = segments[0].StartsWith('@') ? 2 : 1;
        if (segments.Length < packageSegmentCount ||
            (segments[0].StartsWith('@') && (segments[0].Length <= 1 || segments[1].Length == 0)))
        {
            return false;
        }

        packageName = string.Join('/', segments.Take(packageSegmentCount));
        rest = string.Join('/', segments.Skip(packageSegmentCount));
        return true;
    }

    private static bool IsPathLikeTypeDirectiveName(string name) =>
        name.StartsWith('.') ||
        name.Contains('\\') ||
        Path.IsPathRooted(name) ||
        (name.Length >= 2 && char.IsLetter(name[0]) && name[1] == ':');

    private static string MangleScopedPackageName(string name)
    {
        if (!name.StartsWith('@'))
        {
            return name;
        }

        var slash = name.IndexOf('/');
        return slash < 0 ? name : name[1..slash] + "__" + name[(slash + 1)..];
    }

    private static string NormalizeSeparators(string path) =>
        path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

    private static IEnumerable<string> EnumerateAncestorDirectories(string projectDirectory)
    {
        var current = Path.GetFullPath(projectDirectory);
        while (!string.IsNullOrEmpty(current))
        {
            yield return current;
            var parent = Directory.GetParent(current)?.FullName;
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, PathComparison))
            {
                yield break;
            }

            current = parent;
        }
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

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
        var includeDeclarations = includePatterns.Any(static pattern =>
            pattern.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
            pattern.EndsWith(".mts", StringComparison.OrdinalIgnoreCase) ||
            pattern.EndsWith(".cts", StringComparison.OrdinalIgnoreCase) ||
            pattern.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase));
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
                     !file.EndsWith(".cts", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (!includeDeclarations && IsDeclarationFilePath(file))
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
