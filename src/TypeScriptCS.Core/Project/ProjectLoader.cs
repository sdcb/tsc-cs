using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Project;

public static partial class ProjectLoader
{
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 1024,
    };

    public static CompilerProject Load(string path) => Load(path, applyCommandLine: null);

    public static CompilerProject Load(string path, Action<CompilerOptions>? applyCommandLine)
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
        // Provenance: pinned typescript-go internal/execute/tsc.go and
        // tsoptions/tsconfigparsing.go merge command-line options before file-spec discovery
        // so outDir/declarationDir/allowJs/resolveJsonModule affect the selected root set.
        applyCommandLine?.Invoke(options);

        var configDiagnostics = effective.Diagnostics
            .Distinct()
            .ToList();
        var missingFileDiagnostics = new List<Diagnostic>();
        var literalFiles = new List<string>();
        var inclusionReasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (effective.Files is not null)
        {
            foreach (var file in effective.Files)
            {
                var substituted = ReplaceConfigDirTemplate(file, projectDirectory);
                string fullFilePath;
                try
                {
                    fullFilePath = Path.GetFullPath(
                        Path.Combine(projectDirectory, substituted.Replace('/', Path.DirectorySeparatorChar)));
                }
                catch (Exception exception) when (
                    exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    fullFilePath = CombinePathText(projectDirectory, substituted);
                }

                if (fullFilePath.IndexOf('\0') < 0 && File.Exists(fullFilePath))
                {
                    fullFilePath = NormalizeExistingPathCasing(fullFilePath);
                    literalFiles.Add(fullFilePath);
                    inclusionReasons.TryAdd(fullFilePath, "Part of 'files' list in tsconfig.json");
                }
                else
                {
                    var message = DiagnosticMessages.Format(6053, fullFilePath.Replace('\\', '/'));
                    message += "\n  The file is in the program because:\n    Part of 'files' list in tsconfig.json";
                    missingFileDiagnostics.Add(new Diagnostic(
                        string.Empty,
                        default,
                        DiagnosticSeverity.Error,
                        6053,
                        message));
                }
            }
        }

        if (missingFileDiagnostics.Count > 0)
        {
            foreach (var diagnostic in missingFileDiagnostics
                         .GroupBy(static diagnostic => diagnostic.Message, StringComparer.Ordinal)
                         .Select(static group => group.First())
                         .OrderBy(static diagnostic => diagnostic.Message, StringComparer.Ordinal))
            {
                configDiagnostics.Add(diagnostic);
            }
        }

        var discover = !effective.ConfigParseFailed &&
            (effective.DiscoveryInclude is not null || effective.Files is null);
        var wildcardFiles = discover
            ? DiscoverSourceFiles(
                projectDirectory,
                effective.DiscoveryInclude ?? (effective.Files is null ? null : []),
                effective.DiscoveryExclude,
                options,
                literalFiles)
            : [];

        IReadOnlyList<string> typeDirectiveFiles = options.HasExplicitTypes
            ? ResolveTypeDirectiveFiles(options, projectDirectory, configDiagnostics)
            : [];

        var discoveredSourceFiles = literalFiles
            .Concat(wildcardFiles)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToArray();

        if (discoveredSourceFiles.Length == 0 && !effective.HasFiles && !effective.HasReferences)
        {
            // Provenance: pinned typescript-go internal/tsoptions/tsconfigparsing.go
            // shouldReportNoInputFiles/canJsonReportNoInputFiles.
            var includeSpecs = FormatJsonStringArray(
                effective.Include ?? (effective.ConfigParseFailed || effective.Files is null ? ["**/*"] : []));
            var reportedExclude = effective.Exclude;
            if (reportedExclude is null &&
                (options.OutDir is not null || options.DeclarationDir is not null))
            {
                reportedExclude = new[] { options.OutDir, options.DeclarationDir }
                    .Where(static value => value is not null)
                    .Select(static value => value!.Replace('\\', '/'))
                    .ToArray();
            }

            var excludeSpecs = FormatJsonStringArray(reportedExclude ?? []);
            configDiagnostics.Add(new Diagnostic(
                string.Empty,
                default,
                DiagnosticSeverity.Error,
                18003,
                DiagnosticMessages.Format(
                    18003,
                    configPath.Replace('\\', '/'),
                    includeSpecs,
                    excludeSpecs)));
        }

        var sourceFiles = discoveredSourceFiles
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
            FileInclusionReasons = inclusionReasons,
            TypeDirectiveFiles = typeDirectiveFiles.ToHashSet(StringComparer.OrdinalIgnoreCase),
            ConfigDiagnostics = configDiagnostics,
        };
    }

    // Mirrors internal/module/resolver.go ResolveTypeReferenceDirective and
    // internal/core/compileroptions.go GetEffectiveTypeRoots in the pinned oracle.
    private static IReadOnlyList<string> ResolveTypeDirectiveFiles(
        CompilerOptions options,
        string projectDirectory,
        List<Diagnostic> diagnostics)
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
            else if (resolved is null &&
                     options.Types is { } explicitTypes &&
                     explicitTypes.Contains(name, StringComparer.Ordinal) &&
                     name != "*")
            {
                diagnostics.Add(new Diagnostic(
                    string.Empty,
                    default,
                    DiagnosticSeverity.Error,
                    2688,
                    DiagnosticMessages.Format(2688, name) +
                    $"\n  The file is in the program because:\n    Entry point of type library '{name}' specified in compilerOptions"));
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
        if (allowExports && options.EffectiveResolvePackageJsonExports)
        {
            var rootInfo = packages.Get(packageDirectory);
            if (rootInfo.Exists && rootInfo.HasActiveExports && rootInfo.Exports is { } rootExports)
            {
                var exported = ResolveExportsTarget(
                    packageDirectory,
                    rootExports,
                    string.IsNullOrEmpty(rest) ? "." : "./" + rest,
                    CreateTypeDirectiveExportConditions(options));
                return exported;
            }
        }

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
                return ResolveExportsTarget(
                    fullDirectory,
                    exports,
                    ".",
                    CreateTypeDirectiveExportConditions(options));
            }

            if (ResolveTypesVersionsTarget(fullDirectory, info) is { } versionedTarget)
            {
                return versionedTarget;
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

    private static string? ResolveTypesVersionsTarget(string packageDirectory, PackageJsonInfo info)
    {
        if (info.TypesVersions is not { } typesVersions ||
            typesVersions.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        JsonElement? selected = null;
        foreach (var versionProperty in typesVersions.EnumerateObject())
        {
            if (versionProperty.Name == "*" ||
                ModuleResolver.IsApplicableTypesVersionRange(versionProperty.Name))
            {
                selected = versionProperty.Value;
                break;
            }
        }

        if (selected is not { } paths || paths.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var packageFile = info.Typings ?? info.Types ?? info.Main ?? "index";
        var rest = NormalizeTypeVersionsRest(packageFile);
        JsonElement? matched = null;
        var matchedStar = string.Empty;
        var bestPrefix = -1;
        foreach (var pathProperty in paths.EnumerateObject())
        {
            if (string.Equals(pathProperty.Name, rest, StringComparison.Ordinal))
            {
                matched = pathProperty.Value;
                matchedStar = string.Empty;
                break;
            }

            var starIndex = pathProperty.Name.IndexOf('*');
            if (starIndex < 0 || pathProperty.Name.IndexOf('*', starIndex + 1) >= 0)
            {
                continue;
            }

            var prefix = pathProperty.Name[..starIndex];
            var suffix = pathProperty.Name[(starIndex + 1)..];
            if (rest.StartsWith(prefix, StringComparison.Ordinal) &&
                rest.EndsWith(suffix, StringComparison.Ordinal) &&
                rest.Length >= prefix.Length + suffix.Length &&
                prefix.Length > bestPrefix)
            {
                bestPrefix = prefix.Length;
                matched = pathProperty.Value;
                matchedStar = rest[prefix.Length..(rest.Length - suffix.Length)];
            }
        }

        if (matched is not { } substitutions || substitutions.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var substitution in substitutions.EnumerateArray())
        {
            if (substitution.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var target = substitution.GetString() ?? string.Empty;
            target = ReplaceFirstStar(target, matchedStar);
            var resolved = ResolvePackageJsonDeclarationTarget(packageDirectory, target);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return null;
    }

    private static string NormalizeTypeVersionsRest(string packageFile)
    {
        var normalized = packageFile.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized.Length == 0 ? "index" : normalized.TrimStart('/');
    }

    private static string ReplaceFirstStar(string value, string replacement)
    {
        var index = value.IndexOf('*');
        return index < 0
            ? value
            : string.Concat(value.AsSpan(0, index), replacement, value.AsSpan(index + 1));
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
        var subpathForValidation = subpath.StartsWith("./", StringComparison.Ordinal) ? subpath[2..] : subpath;
        if (subpath != "." && ContainsForbiddenExportSegment(subpathForValidation))
        {
            return null;
        }

        if (subpath == ".")
        {
            if (IsExportsSubpathMap(exports))
            {
                return exports.TryGetProperty(".", out var rootExport)
                    ? ResolveExportsValue(packageDirectory, rootExport, conditions).Path
                    : null;
            }

            return ResolveExportsValue(packageDirectory, exports, conditions).Path;
        }

        if (!IsExportsSubpathMap(exports))
        {
            return null;
        }

        if (exports.TryGetProperty(subpath, out var mapped))
        {
            return ResolveExportsValue(packageDirectory, mapped, conditions).Path;
        }

        var patterns = new List<JsonProperty>();
        foreach (var property in exports.EnumerateObject())
        {
            var star = property.Name.IndexOf('*');
            if (star < 0)
            {
                if (property.Name.EndsWith('/'))
                {
                    patterns.Add(property);
                }

                continue;
            }

            if (property.Name.IndexOf('*', star + 1) >= 0)
            {
                continue;
            }

            patterns.Add(property);
        }

        patterns.Sort(static (left, right) =>
            ModuleResolver.CompareExportPatternKeys(left.Name, right.Name));
        foreach (var property in patterns)
        {
            var star = property.Name.IndexOf('*');
            if (star < 0)
            {
                var prefixKey = property.Name;
                if (subpath.StartsWith(prefixKey, StringComparison.Ordinal))
                {
                    var remainder = subpath[prefixKey.Length..];
                    return ResolveExportsValue(
                        packageDirectory,
                        property.Value,
                        conditions,
                        remainder,
                        appendMatch: true).Path;
                }

                continue;
            }

            var prefix = property.Name[..star];
            var suffix = property.Name[(star + 1)..];
            if (subpath.StartsWith(prefix, StringComparison.Ordinal) &&
                subpath.EndsWith(suffix, StringComparison.Ordinal) &&
                subpath.Length >= prefix.Length + suffix.Length)
            {
                var matched = subpath[prefix.Length..(subpath.Length - suffix.Length)];
                return ResolveExportsValue(packageDirectory, property.Value, conditions, matched, appendMatch: false).Path;
            }
        }

        return null;
    }

    private readonly record struct ExportsTargetResolution(string? Path, bool Blocked)
    {
        public static ExportsTargetResolution Continue => new(null, false);

        public static ExportsTargetResolution ExplicitNull => new(null, true);

        public bool ShouldStop => Path is not null || Blocked;
    }

    private static ExportsTargetResolution ResolveExportsValue(
        string packageDirectory,
        JsonElement value,
        IReadOnlySet<string> conditions,
        string? patternMatch = null,
        bool appendMatch = false)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var target = value.GetString();
                if (string.IsNullOrEmpty(target) ||
                    !IsValidExportsTargetTemplate(target) ||
                    (patternMatch is not null && ContainsForbiddenExportSegment(patternMatch)))
                {
                    return ExportsTargetResolution.Continue;
                }

                if (patternMatch is not null)
                {
                    target = appendMatch
                        ? target + patternMatch
                        : target.Replace("*", patternMatch, StringComparison.Ordinal);
                }

                var path = ResolvePackageJsonDeclarationTarget(
                    packageDirectory,
                    target,
                    allowDirectoryIndexFallback: false,
                    allowExtensionlessTarget: false);
                return path is null
                    ? ExportsTargetResolution.Continue
                    : new ExportsTargetResolution(path, false);
            case JsonValueKind.Null:
                return ExportsTargetResolution.ExplicitNull;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    var resolved = ResolveExportsValue(packageDirectory, item, conditions, patternMatch, appendMatch);
                    if (resolved.ShouldStop)
                    {
                        return resolved;
                    }
                }

                return ExportsTargetResolution.Continue;
            case JsonValueKind.Object:
                if (IsExportsSubpathMap(value))
                {
                    return value.TryGetProperty(".", out var nestedRoot)
                        ? ResolveExportsValue(packageDirectory, nestedRoot, conditions, patternMatch, appendMatch)
                        : ExportsTargetResolution.Continue;
                }

                foreach (var property in value.EnumerateObject())
                {
                    if (ExportsConditionMatches(property.Name, conditions))
                    {
                        var resolved = ResolveExportsValue(packageDirectory, property.Value, conditions, patternMatch, appendMatch);
                        if (resolved.ShouldStop)
                        {
                            return resolved;
                        }
                    }
                }

                return ExportsTargetResolution.Continue;
            default:
                return ExportsTargetResolution.Continue;
        }
    }

    private static bool ExportsConditionMatches(string condition, IReadOnlySet<string> conditions)
    {
        if (condition == "default" || conditions.Contains(condition))
        {
            return true;
        }

        return conditions.Contains("types") &&
               condition.StartsWith("types@", StringComparison.Ordinal) &&
               ModuleResolver.IsApplicableTypesVersionRange(condition["types@".Length..]);
    }

    private static bool IsValidExportsTargetTemplate(string target)
    {
        if (!target.StartsWith("./", StringComparison.Ordinal))
        {
            return false;
        }

        return !ContainsForbiddenExportSegment(target[2..]);
    }

    private static bool ContainsForbiddenExportSegment(string value)
    {
        foreach (var segment in value.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or ".." or "node_modules")
            {
                return true;
            }
        }

        return false;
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

    private static string? ResolvePackageJsonDeclarationTarget(
        string packageDirectory,
        string? target,
        bool allowDirectoryIndexFallback = true,
        bool allowExtensionlessTarget = true)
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

        var extension = Path.GetExtension(candidate);
        if (string.IsNullOrEmpty(extension))
        {
            if (!allowExtensionlessTarget)
            {
                return null;
            }

            foreach (var implementationExtension in new[] { ".ts", ".tsx" })
            {
                var implementation = candidate + implementationExtension;
                if (File.Exists(implementation))
                {
                    return Path.GetFullPath(implementation);
                }
            }

            var directDeclaration = ResolveDeclarationFile(candidate);
            if (directDeclaration is not null)
            {
                return directDeclaration;
            }

            if (!allowDirectoryIndexFallback || !Directory.Exists(candidate))
            {
                return null;
            }

            var indexBase = Path.Combine(candidate, "index");
            foreach (var indexExtension in new[] { ".ts", ".tsx", ".d.ts" })
            {
                var indexed = indexBase + indexExtension;
                if (File.Exists(indexed))
                {
                    return Path.GetFullPath(indexed);
                }
            }

            return null;
        }

        var declaration = ResolveDeclarationFile(candidate);
        if (declaration is not null)
        {
            return declaration;
        }

        if (File.Exists(candidate) && IsImplementationTypeScriptFile(candidate))
        {
            return Path.GetFullPath(candidate);
        }

        if (!IsDeclarationFilePath(candidate))
        {
            var extensionless = candidate[..^extension.Length];
            foreach (var implementationExtension in extension.Equals(".mjs", StringComparison.OrdinalIgnoreCase)
                         ? new[] { ".mts" }
                         : extension.Equals(".cjs", StringComparison.OrdinalIgnoreCase)
                             ? new[] { ".cts" }
                             : new[] { ".ts", ".tsx" })
            {
                var implementation = extensionless + implementationExtension;
                if (File.Exists(implementation))
                {
                    return Path.GetFullPath(implementation);
                }
            }
        }

        return null;
    }

    private static bool IsImplementationTypeScriptFile(string path) =>
        !IsDeclarationFilePath(path) &&
        (path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
         path.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ||
         path.EndsWith(".mts", StringComparison.OrdinalIgnoreCase) ||
         path.EndsWith(".cts", StringComparison.OrdinalIgnoreCase));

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
                ? new[] { ".d.mts" }
                : extension.Equals(".cjs", StringComparison.OrdinalIgnoreCase)
                    ? new[] { ".d.cts" }
                    : new[] { ".d.ts" };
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

    private static string NormalizeExistingPathCasing(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!OperatingSystem.IsWindows())
        {
            return fullPath;
        }

        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            return fullPath;
        }

        var current = root;
        foreach (var segment in fullPath[root.Length..]
                     .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(current, segment);
            string? actual = null;
            if (Directory.Exists(candidate))
            {
                actual = Directory.EnumerateDirectories(current, segment).FirstOrDefault();
            }
            else if (File.Exists(candidate))
            {
                actual = Directory.EnumerateFiles(current, segment).FirstOrDefault();
            }

            current = actual ?? candidate;
        }

        return current;
    }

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
        CompilerOptions options,
        IReadOnlyList<string> literalFiles)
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
        var jsonIncludeRegexes = options.EffectiveResolveJsonModule
            ? includePatterns
                .Where(static pattern => pattern.EndsWith(".json", StringComparison.Ordinal))
                .Select(static pattern => GlobToRegex(pattern, isExclude: false))
                .ToArray()
            : [];
        var excludeRegexes = excludePatterns.Select(static pattern => GlobToRegex(pattern, isExclude: true)).ToArray();

        var searchRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var jsonFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pattern in includePatterns)
        {
            var firstWildcard = pattern.IndexOfAny('*', '?');
            if (firstWildcard < 0)
            {
                string exactPath;
                try
                {
                    exactPath = Path.GetFullPath(ReplaceConfigDirTemplate(
                        pattern.Replace('/', Path.DirectorySeparatorChar),
                        projectDirectory));
                }
                catch (Exception exception) when (
                    exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                if (File.Exists(exactPath) &&
                    includeRegexes.Any(regex => regex.IsMatch(NormalizeAbsolutePattern(exactPath))) &&
                    !excludeRegexes.Any(regex => regex.IsMatch(NormalizeAbsolutePattern(exactPath))))
                {
                    exactPath = NormalizeExistingPathCasing(exactPath);
                    if (exactPath.EndsWith(".json", StringComparison.Ordinal))
                    {
                        if (jsonIncludeRegexes.Any(regex => regex.IsMatch(NormalizeAbsolutePattern(exactPath))))
                        {
                            jsonFiles.Add(exactPath);
                        }
                    }
                    else
                    {
                        files.Add(exactPath);
                    }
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
                searchRoots.Add(NormalizeExistingPathCasing(Path.GetFullPath(root)));
            }
        }

        foreach (var root in searchRoots)
        {
            foreach (var file in EnumerateFilesPruned(root, includePatterns, excludeRegexes))
            {
                if (file.EndsWith(".json", StringComparison.Ordinal))
                {
                    var jsonAbsolute = NormalizeAbsolutePattern(Path.GetFullPath(file));
                    if (jsonIncludeRegexes.Any(regex => regex.IsMatch(jsonAbsolute)) &&
                        !excludeRegexes.Any(regex => regex.IsMatch(jsonAbsolute)))
                    {
                        jsonFiles.Add(Path.GetFullPath(file));
                    }

                    continue;
                }

                if ((!file.EndsWith(".ts", StringComparison.Ordinal) &&
                     !file.EndsWith(".tsx", StringComparison.Ordinal) &&
                     !file.EndsWith(".mts", StringComparison.Ordinal) &&
                     !file.EndsWith(".cts", StringComparison.Ordinal) &&
                     !(options.AllowJs &&
                       (file.EndsWith(".js", StringComparison.Ordinal) ||
                        file.EndsWith(".jsx", StringComparison.Ordinal) ||
                        file.EndsWith(".mjs", StringComparison.Ordinal) ||
                        file.EndsWith(".cjs", StringComparison.Ordinal)))))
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

        var prioritized = ApplyExtensionPriority(files, literalFiles, options);
        return jsonFiles.Count == 0
            ? prioritized
            : prioritized
                .Concat(jsonFiles)
                .Distinct(StringComparer.FromComparison(PathComparison))
                .Order(StringComparer.Ordinal)
                .ToArray();
    }

    // Provenance: pinned typescript-go internal/tsoptions/tsconfigparsing.go
    // getFileNamesFromConfigSpecs, hasFileWithHigherPriorityExtension, and
    // removeWildcardFilesWithLowerPriorityExtension.
    private static readonly string[] RemovableSourceExtensions =
    [
        ".d.ts", ".d.mts", ".d.cts", ".mjs", ".mts", ".cjs", ".cts",
        ".ts", ".js", ".tsx", ".jsx", ".json",
    ];

    private static IReadOnlyList<string> ApplyExtensionPriority(
        IEnumerable<string> discoveredFiles,
        IReadOnlyList<string> literalFiles,
        CompilerOptions options)
    {
        var extensionGroups = GetDiscoveryExtensionGroups(options);
        var pathComparer = StringComparer.FromComparison(PathComparison);
        var literalMap = new Dictionary<string, string>(pathComparer);
        foreach (var literalFile in literalFiles)
        {
            literalMap[literalFile] = literalFile;
        }

        var wildcardFiles = new Dictionary<string, string>(pathComparer);

        // ReadDirectory returns ordinal-sorted paths on the file systems used by the
        // oracle. Preserve that order because extension-priority removal is order-sensitive.
        foreach (var file in discoveredFiles.Order(StringComparer.Ordinal))
        {
            if (HasFileWithHigherPriorityExtension(
                    file,
                    extensionGroups,
                    candidate => literalMap.ContainsKey(candidate) || wildcardFiles.ContainsKey(candidate)))
            {
                continue;
            }

            RemoveWildcardFilesWithLowerPriorityExtension(file, wildcardFiles, extensionGroups);
            if (!literalMap.ContainsKey(file) && !wildcardFiles.ContainsKey(file))
            {
                wildcardFiles[file] = file;
            }
        }

        return wildcardFiles.Values.Order(StringComparer.Ordinal).ToArray();
    }

    private static string[][] GetDiscoveryExtensionGroups(CompilerOptions options)
    {
        // Provenance: pinned typescript-go internal/tsoptions/tsconfigparsing.go
        // GetSupportedExtensions / GetSupportedExtensionsWithJsonIfResolveJsonModule.
        var groups = new List<string[]>(4);
        if (options.AllowJs)
        {
            groups.Add([".ts", ".tsx", ".d.ts", ".js", ".jsx"]);
            groups.Add([".cts", ".d.cts", ".cjs"]);
            groups.Add([".mts", ".d.mts", ".mjs"]);
        }
        else
        {
            groups.Add([".ts", ".tsx", ".d.ts"]);
            groups.Add([".cts", ".d.cts"]);
            groups.Add([".mts", ".d.mts"]);
        }

        return groups.ToArray();
    }

    private static bool HasFileWithHigherPriorityExtension(
        string file,
        IReadOnlyList<string[]> extensionGroups,
        Func<string, bool> hasFile)
    {
        var extensionGroup = new List<string>();
        foreach (var group in extensionGroups)
        {
            if (group.Any(extension => FileExtensionIs(file, extension)))
            {
                extensionGroup.AddRange(group);
            }
        }

        foreach (var extension in extensionGroup)
        {
            if (FileExtensionIs(file, extension) &&
                !(extension == ".ts" && file.EndsWith(".d.ts", StringComparison.Ordinal)))
            {
                return false;
            }

            if (hasFile(ChangeExtension(file, extension)))
            {
                return true;
            }
        }

        return false;
    }

    private static void RemoveWildcardFilesWithLowerPriorityExtension(
        string file,
        Dictionary<string, string> wildcardFiles,
        IReadOnlyList<string[]> extensionGroups)
    {
        var extensionGroup = new List<string>();
        foreach (var group in extensionGroups)
        {
            if (group.Any(extension => FileExtensionIs(file, extension)))
            {
                extensionGroup.AddRange(group);
            }
        }

        for (var index = extensionGroup.Count - 1; index >= 0; index--)
        {
            var extension = extensionGroup[index];
            if (FileExtensionIs(file, extension))
            {
                return;
            }

            wildcardFiles.Remove(ChangeExtension(file, extension));
        }
    }

    private static bool FileExtensionIs(string path, string extension) =>
        path.Length > extension.Length && path.EndsWith(extension, StringComparison.Ordinal);

    private static string ChangeExtension(string path, string newExtension)
    {
        foreach (var extension in RemovableSourceExtensions)
        {
            if (FileExtensionIs(path, extension))
            {
                return path[..^extension.Length] + newExtension;
            }
        }

        return path + newExtension;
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
            .Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        if (normalized.Length == 0 || normalized is "." or "./")
        {
            return "**/*";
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

    private static string ReplaceConfigDirTemplate(string value, string projectDirectory)
    {
        if (!value.StartsWith("${configDir}", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        // Provenance: pinned typescript-go internal/tsoptions/tsconfigparsing.go
        // startsWithConfigDirTemplate gates case-insensitively, while the replacement of
        // '${configDir}' with './' is case-sensitive and preserves adjacent suffix text.
        var substituted = value.StartsWith("${configDir}", StringComparison.Ordinal)
            ? "./" + value[12..]
            : value;
        return Path.Combine(projectDirectory, substituted.Replace('/', Path.DirectorySeparatorChar))
            .Replace('\\', '/');
    }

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
        // Provenance: pinned typescript-go internal/vfs/vfsmatch/vfsmatch.go. A `?`
        // consumes one Unicode scalar rather than one UTF-16 code unit, include wildcards
        // do not take a leading dot in a path segment, exclude matching may traverse hidden
        // and package directories, and matching follows the host case sensitivity.
        const string RuneAtom = "(?:[\\uD800-\\uDBFF][\\uDC00-\\uDFFF]|[^/\\uD800-\\uDFFF])";
        var builder = new System.Text.StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var current = pattern[i];
            var isSegmentStart = i == 0 || pattern[i - 1] == '/';
            var hasDoubleStar = current == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*';
            var isWholeSegment = isSegmentStart && hasDoubleStar &&
                                 (i + 2 == pattern.Length || (i + 2 < pattern.Length && pattern[i + 2] == '/'));
            if (hasDoubleStar && isWholeSegment)
            {
                i++;
                if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                {
                    i++;
                    builder.Append(isExclude
                        ? "(?:[^/]+/)*"
                        : "(?:(?!(?:node_modules|bower_components|jspm_packages)(?:/|$)|\\.)" + RuneAtom + "+/)*");
                }
                else
                {
                    builder.Append(".*");
                }

                continue;
            }

            if (!isExclude && current is '*' or '?' && (i == 0 || pattern[i - 1] == '/'))
            {
                builder.Append("(?!\\.)");
            }

            builder.Append(current switch
            {
                '*' => RuneAtom + "*",
                '?' => RuneAtom,
                _ => Regex.Escape(current.ToString()),
            });
        }

        if (isExclude)
        {
            builder.Append("(?:/.*)?");
        }

        builder.Append('$');
        var options = RegexOptions.CultureInvariant |
            (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None);
        return new Regex(builder.ToString(), options);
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

    private static string FormatJsonStringArray(IReadOnlyList<string> values)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var value in values)
            {
                writer.WriteStringValue(value);
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
