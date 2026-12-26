using System.Text.Json;

namespace TypeScriptCS.Project;

public sealed record ResolvedModule(string FilePath, bool IsDeclarationFile, bool MappedFromJavaScript)
{
    public bool IsJsonFile { get; init; }

    public bool ResolvedUsingTsExtension { get; init; }
}

/// <summary>
/// Resolves TypeScript module specifiers following the pinned typescript-go node16/nodenext/
/// bundler resolution rules (internal/module/resolver.go), including package.json exports,
/// imports, patterns, conditional targets, self-name references, and @types fallbacks.
/// </summary>
public sealed class ModuleResolver
{
    private static readonly string[] ExtensionsToRemove =
    [
        ".d.ts",
        ".d.mts",
        ".d.cts",
        ".mjs",
        ".mts",
        ".cjs",
        ".cts",
        ".ts",
        ".js",
        ".tsx",
        ".jsx",
        ".json",
    ];

    private readonly CompilerOptions _options;
    private readonly PackageJsonLookup _packages = new();

    public static ModuleResolver Default { get; } = new();

    public ModuleResolver(CompilerOptions? options = null)
    {
        _options = options ?? new CompilerOptions();
    }

    internal static int CompareExportPatternKeys(string left, string right) =>
        ResolutionState.ComparePatternKeys(left, right);

    internal static bool IsApplicableTypesVersionRange(string range) =>
        ResolutionState.IsApplicableVersionRange(range);

    public ResolvedModule? Resolve(
        string containingFile,
        string specifier,
        ModuleFormat resolutionMode = ModuleFormat.None)
    {
        if (string.IsNullOrWhiteSpace(specifier))
        {
            return null;
        }

        string fullContainingFile;
        try
        {
            fullContainingFile = PathUtilities.GetFullPath(containingFile);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var containingDirectory = Path.GetDirectoryName(fullContainingFile);
        if (string.IsNullOrEmpty(containingDirectory))
        {
            return null;
        }

        var state = resolutionMode == ModuleFormat.None
            ? CreateState(fullContainingFile, containingDirectory)
            : CreateState(fullContainingFile, explicitResolutionMode: true, resolutionMode);
        var result = state.ResolveNodeLike(specifier, containingDirectory, 0);
        return result.Status == ResolutionStatus.Found ? result.Module : null;
    }

    /// <summary>
    /// Resolves a source-file triple-slash <c>types</c> reference directive using the pinned
    /// oracle's <c>ResolveTypeReferenceDirective</c> search order: effective typeRoots first,
    /// then node_modules (including @types) from the containing directory upward.
    /// </summary>
    internal ResolvedModule? ResolveTypeReferenceDirective(
        string containingFile,
        string typeName,
        ModuleFormat resolutionMode = ModuleFormat.None)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return null;
        }

        string fullContainingFile;
        try
        {
            fullContainingFile = PathUtilities.GetFullPath(containingFile);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var containingDirectory = Path.GetDirectoryName(fullContainingFile);
        if (string.IsNullOrEmpty(containingDirectory))
        {
            return null;
        }

        if (resolutionMode == ModuleFormat.None)
        {
            resolutionMode = GetDefaultResolutionModeForFile(fullContainingFile);
        }

        var state = CreateState(fullContainingFile, explicitResolutionMode: true, resolutionMode);
        var result = state.ResolveTypeReferenceDirective(typeName, containingDirectory);
        return result.Status == ResolutionStatus.Found ? result.Module : null;
    }

    public ModuleFormat GetFileModuleFormat(string filePath)
    {
        var resolutionKind = _options.EffectiveModuleResolutionKind;
        // Package scope only affects .ts/.tsx/.js/.jsx files (see
        // GetImpliedNodeFormatForFile); avoid package.json lookups for .mts/.cts/.mjs/.cjs.
        var needsPackageScope = ModuleFormatHelpers.RequiresPackageJsonTypeForFile(filePath) &&
            (resolutionKind is "node16" or "nodenext" ||
             filePath.Contains(
                 ModuleFormatHelpers.NodeModulesPathSegment,
                 StringComparison.OrdinalIgnoreCase));
        var packageType = needsPackageScope ? _packages.GetPackageScopeType(filePath) : null;
        return ModuleFormatHelpers.GetImpliedNodeFormatForFile(filePath, packageType);
    }

    internal string GetJavaScriptEmitModuleKind(string filePath) =>
        ModuleFormatHelpers.GetJavaScriptEmitModuleKind(_options, filePath, _packages);

    private ResolutionState CreateState(string containingFile, string containingDirectory) =>
        CreateState(containingFile, explicitResolutionMode: false, ModuleFormat.None);

    private ResolutionState CreateState(
        string containingFile,
        bool explicitResolutionMode,
        ModuleFormat requestedResolutionMode)
    {
        var resolutionKind = _options.EffectiveModuleResolutionKind;
        ModuleFormat resolutionMode;
        var esmMode = false;
        if (resolutionKind is "node16" or "nodenext")
        {
            if (explicitResolutionMode)
            {
                resolutionMode = requestedResolutionMode == ModuleFormat.None
                    ? ModuleFormat.CommonJs
                    : requestedResolutionMode;
            }
            else
            {
                var packageType = ModuleFormatHelpers.RequiresPackageJsonTypeForFile(containingFile)
                    ? _packages.GetPackageScopeType(containingFile)
                    : null;
                resolutionMode = ModuleFormatHelpers.GetImpliedNodeFormatForFile(containingFile, packageType);
                if (resolutionMode == ModuleFormat.None)
                {
                    resolutionMode = ModuleFormat.CommonJs;
                }
            }

            esmMode = resolutionMode == ModuleFormat.EsModule;
        }
        else
        {
            // GetConditions converts ResolutionModeNone to ESNext for bundler resolution.
            resolutionMode = explicitResolutionMode
                ? requestedResolutionMode == ModuleFormat.None && resolutionKind == "bundler"
                    ? ModuleFormat.EsModule
                    : requestedResolutionMode
                : ModuleFormat.EsModule;
        }

        var conditions = new List<string>
        {
            resolutionMode == ModuleFormat.EsModule ? "import" : "require",
            "types",
        };
        if (resolutionKind != "bundler")
        {
            conditions.Add("node");
        }

        conditions.AddRange(_options.CustomConditions);

        var resolveExports = _options.EffectiveResolvePackageJsonExports;
        var resolveImports = _options.EffectiveResolvePackageJsonImports;
        return new ResolutionState(
            this,
            conditions,
            esmMode,
            resolveExports,
            resolveImports,
            selfName: true,
            exportsPatternTrailers: true,
            importsPatternRoot: resolutionKind != "node16" && resolveImports,
            includeJson: _options.EffectiveResolveJsonModule);
    }

    private bool ImportSyntaxAffectsModuleResolution() =>
        _options.EffectiveModuleResolutionKind is "node16" or "nodenext" ||
        _options.EffectiveResolvePackageJsonExports ||
        _options.EffectiveResolvePackageJsonImports;

    private string? GetPackageScopeTypeForFormat(string filePath)
    {
        var resolutionKind = _options.EffectiveModuleResolutionKind;
        var inNodeModules = filePath.Contains(
            ModuleFormatHelpers.NodeModulesPathSegment,
            StringComparison.OrdinalIgnoreCase);
        if (resolutionKind is not ("node16" or "nodenext") && !inNodeModules)
        {
            return null;
        }

        if (ModuleFormatHelpers.HasExtension(filePath, ".mts", ".cts", ".mjs", ".cjs"))
        {
            return null;
        }

        return _packages.GetPackageScopeType(filePath);
    }

    // Mirrors getDefaultResolutionModeForFile in the pinned oracle's compiler/fileloader.go.
    private ModuleFormat GetDefaultResolutionModeForFile(string filePath)
    {
        if (!ImportSyntaxAffectsModuleResolution())
        {
            return ModuleFormat.None;
        }

        if (ModuleFormatHelpers.IsNodeModuleKind(_options.Module))
        {
            return GetFileModuleFormat(filePath);
        }

        var packageType = GetPackageScopeTypeForFormat(filePath);
        var implied = ModuleFormatHelpers.GetImpliedNodeFormatForFile(filePath, packageType);
        if (implied == ModuleFormat.CommonJs &&
            (string.Equals(packageType, "commonjs", StringComparison.Ordinal) ||
             ModuleFormatHelpers.HasExtension(filePath, ".cjs", ".cts")))
        {
            return ModuleFormat.CommonJs;
        }

        if (implied == ModuleFormat.EsModule &&
            (string.Equals(packageType, "module", StringComparison.Ordinal) ||
             ModuleFormatHelpers.HasExtension(filePath, ".mjs", ".mts")))
        {
            return ModuleFormat.EsModule;
        }

        return ModuleFormat.None;
    }

    private static bool IsRelativeSpecifier(string specifier) =>
        specifier is "." or ".." ||
        specifier.StartsWith("./", StringComparison.Ordinal) ||
        specifier.StartsWith("../", StringComparison.Ordinal) ||
        specifier.StartsWith(".\\", StringComparison.Ordinal) ||
        specifier.StartsWith("..\\", StringComparison.Ordinal);

    private static string NormalizeSeparators(string path) =>
        path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

    private static string ReplaceFirst(string value, string search, string replacement)
    {
        var index = value.IndexOf(search, StringComparison.Ordinal);
        return index < 0 ? value : string.Concat(value.AsSpan(0, index), replacement, value.AsSpan(index + search.Length));
    }

    private static string MangleScopedPackageName(string packageName)
    {
        if (packageName.StartsWith('@'))
        {
            var slash = packageName.IndexOf('/');
            return slash < 0
                ? packageName
                : packageName[1..slash] + "__" + packageName[(slash + 1)..];
        }

        return packageName;
    }

    private static bool TrySplitPackageName(string moduleName, out string packageName, out string rest)
    {
        packageName = string.Empty;
        rest = string.Empty;
        if (string.IsNullOrEmpty(moduleName))
        {
            return false;
        }

        // Provenance: pinned typescript-go internal/module/util.go ParsePackageName.
        // Package names preserve the subpath verbatim; filesystem candidates perform
        // dot/empty-segment normalization later, while exports keys retain trailing slashes.
        var separator = moduleName.IndexOf('/');
        if (moduleName[0] == '@')
        {
            var offset = separator + 1;
            separator = offset < moduleName.Length
                ? moduleName.IndexOf('/', offset)
                : -1;
        }

        if (separator == -1)
        {
            packageName = moduleName;
            return packageName.Length > 0;
        }

        packageName = moduleName[..separator];
        rest = moduleName[(separator + 1)..];
        return packageName.Length > 0;
    }

    private enum ResolutionStatus
    {
        Continue,
        Blocked,
        Found,
    }

    private readonly record struct ResolveResult(ResolutionStatus Status, ResolvedModule? Module = null)
    {
        public static ResolveResult Continue { get; } = new(ResolutionStatus.Continue);

        public static ResolveResult Blocked { get; } = new(ResolutionStatus.Blocked);

        public static ResolveResult Found(ResolvedModule module) => new(ResolutionStatus.Found, module);

        public bool ContinueSearching => Status == ResolutionStatus.Continue;
    }

    private sealed class ResolutionState
    {
        private readonly ModuleResolver _resolver;
        private readonly List<string> _conditions;
        private readonly bool _esmMode;
        private readonly bool _resolveExports;
        private readonly bool _resolveImports;
        private readonly bool _selfName;
        private readonly bool _exportsPatternTrailers;
        private readonly bool _importsPatternRoot;
        private readonly bool _includeJson;
        private readonly HashSet<string> _activeImportLookups = new(StringComparer.Ordinal);

        public ResolutionState(
            ModuleResolver resolver,
            List<string> conditions,
            bool esmMode,
            bool resolveExports,
            bool resolveImports,
            bool selfName,
            bool exportsPatternTrailers,
            bool importsPatternRoot,
            bool includeJson)
        {
            _resolver = resolver;
            _conditions = conditions;
            _esmMode = esmMode;
            _resolveExports = resolveExports;
            _resolveImports = resolveImports;
            _selfName = selfName;
            _exportsPatternTrailers = exportsPatternTrailers;
            _importsPatternRoot = importsPatternRoot;
            _includeJson = includeJson;
        }

        private CompilerOptions Options => _resolver._options;

        private PackageJsonLookup Packages => _resolver._packages;

        public ResolveResult ResolveNodeLike(string name, string containingDirectory, int depth)
        {
            if (depth > 4096 || name.Length == 0)
            {
                return ResolveResult.Continue;
            }

            if (!IsRelativeSpecifier(name))
            {
                if (Options.Paths.Count > 0)
                {
                    var configured = TryResolveConfiguredPath(name, containingDirectory);
                    if (!configured.ContinueSearching)
                    {
                        return configured;
                    }
                }

                if (_resolveImports && name.StartsWith('#'))
                {
                    var lookupKey = containingDirectory + "\0" + name;
                    if (!_activeImportLookups.Add(lookupKey))
                    {
                        return ResolveResult.Continue;
                    }

                    ResolveResult imported;
                    try
                    {
                        imported = LoadModuleFromImports(name, containingDirectory, depth);
                    }
                    finally
                    {
                        _activeImportLookups.Remove(lookupKey);
                    }

                    if (!imported.ContinueSearching)
                    {
                        return imported;
                    }
                }

                if (_selfName)
                {
                    var self = LoadModuleFromSelfName(name, containingDirectory, depth);
                    if (!self.ContinueSearching)
                    {
                        return self;
                    }
                }

                if (name.Contains(':'))
                {
                    return ResolveResult.Continue;
                }

                var packageResult = LoadModuleFromNearestNodeModulesDirectory(name, containingDirectory, depth);
                if (!packageResult.ContinueSearching || !Options.HasExplicitTypeRoots)
                {
                    return packageResult;
                }

                return LoadModuleFromTypeRoots(name);
            }

            return LoadRelativeModuleWithRootDirs(name, containingDirectory);
        }

        private ResolveResult LoadRelativeModuleWithRootDirs(string name, string containingDirectory)
        {
            var candidate = NormalizePathForCjsResolution(containingDirectory, name);
            if (Options.RootDirs.Count == 0)
            {
                return LoadModuleByRelativeName(candidate, considerPackageJson: true, esmMode: _esmMode);
            }

            var pathComparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            var containingPath = Path.GetFullPath(containingDirectory);
            var fullCandidate = Path.GetFullPath(candidate);
            string? matchedRoot = null;
            foreach (var configuredRoot in Options.RootDirs)
            {
                var root = ResolveRootDirPath(configuredRoot, containingDirectory);
                if (root is null)
                {
                    continue;
                }

                var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                    Path.DirectorySeparatorChar;
                if ((containingPath.StartsWith(rootPrefix, pathComparison) ||
                     string.Equals(containingPath, root, pathComparison)) &&
                    (matchedRoot is null || root.Length > matchedRoot.Length))
                {
                    matchedRoot = root;
                }
            }

            if (matchedRoot is null)
            {
                return LoadModuleByRelativeName(candidate, considerPackageJson: true, esmMode: _esmMode);
            }

            var relativePath = Path.GetRelativePath(matchedRoot, fullCandidate);
            var primary = LoadModuleByRelativeName(fullCandidate, considerPackageJson: true, esmMode: _esmMode);
            if (!primary.ContinueSearching)
            {
                return primary;
            }

            foreach (var configuredRoot in Options.RootDirs)
            {
                var root = ResolveRootDirPath(configuredRoot, containingDirectory);
                if (root is null || string.Equals(root, matchedRoot, pathComparison))
                {
                    continue;
                }

                string alternateCandidate;
                try
                {
                    alternateCandidate = Path.GetFullPath(Path.Combine(root, relativePath));
                }
                catch (Exception exception) when (
                    exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                var alternate = LoadModuleByRelativeName(
                    alternateCandidate,
                    considerPackageJson: true,
                    esmMode: _esmMode);
                if (!alternate.ContinueSearching)
                {
                    return alternate;
                }
            }

            return ResolveResult.Continue;
        }

        private string? ResolveRootDirPath(string configuredRoot, string containingDirectory)
        {
            try
            {
                if (Path.IsPathRooted(configuredRoot))
                {
                    return Path.GetFullPath(configuredRoot);
                }

                var baseDirectory = !string.IsNullOrEmpty(Options.ConfigDirectory)
                    ? Options.ConfigDirectory
                    : containingDirectory;
                return Path.GetFullPath(Path.Combine(baseDirectory, configuredRoot));
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }

        public ResolveResult ResolveTypeReferenceDirective(string typeName, string containingDirectory)
        {
            foreach (var typeRoot in GetEffectiveTypeRoots(containingDirectory))
            {
                if (string.IsNullOrEmpty(typeRoot) || !Directory.Exists(typeRoot))
                {
                    continue;
                }

                var lookupName = typeRoot.Replace('\\', '/').TrimEnd('/')
                    .EndsWith("/node_modules/@types", StringComparison.OrdinalIgnoreCase)
                    ? MangleScopedPackageName(typeName)
                    : typeName;
                string candidate;
                try
                {
                    candidate = Path.GetFullPath(Path.Combine(typeRoot, NormalizeSeparators(lookupName)));
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                if (Options.HasExplicitTypeRoots)
                {
                    var fromFile = LoadModuleFromFile(candidate, _esmMode, declarationOnly: true);
                    if (!fromFile.ContinueSearching)
                    {
                        return fromFile;
                    }
                }

                var fromDirectory = LoadNodeModuleFromDirectory(candidate, Packages.Get(candidate), _esmMode);
                if (!fromDirectory.ContinueSearching)
                {
                    return fromDirectory;
                }
            }

            if (IsRelativeSpecifier(typeName) || Path.IsPathRooted(typeName))
            {
                var relativeCandidate = NormalizePathForCjsResolution(containingDirectory, typeName);
                return LoadModuleByRelativeName(relativeCandidate, considerPackageJson: true, esmMode: _esmMode);
            }

            return LoadModuleFromNearestNodeModulesDirectory(typeName, containingDirectory, 0);
        }

        private IReadOnlyList<string> GetEffectiveTypeRoots(string containingDirectory)
        {
            if (Options.HasExplicitTypeRoots)
            {
                return Options.TypeRoots;
            }

            var baseDirectory = Options.ConfigDirectory;
            if (string.IsNullOrEmpty(baseDirectory))
            {
                baseDirectory = containingDirectory;
            }

            var result = new List<string>();
            string current;
            try
            {
                current = Path.GetFullPath(baseDirectory);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return result;
            }

            while (!string.IsNullOrEmpty(current))
            {
                result.Add(Path.Combine(current, "node_modules", "@types"));
                var parent = Directory.GetParent(current)?.FullName;
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, PathComparison))
                {
                    break;
                }

                current = parent;
            }

            return result;
        }

        private ResolveResult LoadModuleFromTypeRoots(string moduleName)
        {
            foreach (var typeRoot in Options.TypeRoots)
            {
                if (string.IsNullOrEmpty(typeRoot) || !Directory.Exists(typeRoot))
                {
                    continue;
                }

                var lookupName = typeRoot.Replace('\\', '/').TrimEnd('/')
                    .EndsWith("/node_modules/@types", StringComparison.OrdinalIgnoreCase)
                    ? MangleScopedPackageName(moduleName)
                    : moduleName;
                string candidate;
                try
                {
                    candidate = Path.GetFullPath(Path.Combine(typeRoot, NormalizeSeparators(lookupName)));
                }
                catch (Exception exception) when (
                    exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                var fromFile = LoadModuleFromFile(candidate, esmMode: false, declarationOnly: true);
                if (!fromFile.ContinueSearching)
                {
                    return fromFile;
                }

                var packageInfo = Packages.Get(candidate);
                var fromDirectory = LoadNodeModuleFromDirectory(
                    candidate,
                    packageInfo.Exists ? packageInfo : null,
                    esmMode: false);
                if (!fromDirectory.ContinueSearching)
                {
                    return fromDirectory;
                }
            }

            return ResolveResult.Continue;
        }

        private ResolveResult TryResolveConfiguredPath(string name, string containingDirectory)
        {
            var baseDirectory = Options.BaseUrl ?? Options.PathsBasePath ?? Options.ConfigDirectory ?? containingDirectory;
            if (string.IsNullOrEmpty(baseDirectory))
            {
                return ResolveResult.Continue;
            }

            string? matchedPattern = null;
            string? matchedStar = null;
            var bestPrefixLength = -1;
            foreach (var pattern in Options.Paths.Keys)
            {
                if (string.Equals(pattern, name, StringComparison.Ordinal))
                {
                    matchedPattern = pattern;
                    matchedStar = null;
                    break;
                }

                var starIndex = pattern.IndexOf('*');
                if (starIndex < 0 || pattern.IndexOf('*', starIndex + 1) >= 0)
                {
                    continue;
                }

                var prefix = pattern[..starIndex];
                var suffix = pattern[(starIndex + 1)..];
                if (!name.StartsWith(prefix, StringComparison.Ordinal) ||
                    !name.EndsWith(suffix, StringComparison.Ordinal) ||
                    name.Length < prefix.Length + suffix.Length)
                {
                    continue;
                }

                if (prefix.Length > bestPrefixLength)
                {
                    bestPrefixLength = prefix.Length;
                    matchedPattern = pattern;
                    matchedStar = name[prefix.Length..(name.Length - suffix.Length)];
                }
            }

            if (matchedPattern is null || !Options.Paths.TryGetValue(matchedPattern, out var targets))
            {
                return ResolveResult.Continue;
            }

            foreach (var targetTemplate in targets)
            {
                var target = matchedStar is null
                    ? targetTemplate
                    : ReplaceFirst(targetTemplate, "*", matchedStar);
                string candidate;
                try
                {
                    candidate = Path.GetFullPath(Path.Combine(baseDirectory, NormalizeSeparators(target)));
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                var resolved = LoadModuleByRelativeName(candidate, considerPackageJson: true, esmMode: _esmMode);
                if (!resolved.ContinueSearching)
                {
                    return resolved;
                }
            }

            return ResolveResult.Continue;
        }

        private ResolveResult LoadModuleFromImports(string name, string containingDirectory, int depth)
        {
            if (name == "#" || (name.StartsWith("#/", StringComparison.Ordinal) && !_importsPatternRoot))
            {
                return ResolveResult.Continue;
            }

            var scope = Packages.GetScopeForDirectory(containingDirectory);
            if (scope is null || !scope.Exists || scope.Imports is not { } imports || imports.ValueKind != JsonValueKind.Object)
            {
                return ResolveResult.Continue;
            }

            return LoadModuleFromExportsOrImports(imports, name, isImports: true, scope, depth);
        }

        private ResolveResult LoadModuleFromSelfName(string name, string containingDirectory, int depth)
        {
            var scope = Packages.GetScopeForDirectory(containingDirectory);
            if (scope is null || !scope.Exists || !scope.HasActiveExports || string.IsNullOrEmpty(scope.Name))
            {
                return ResolveResult.Continue;
            }

            // Provenance: pinned typescript-go internal/module/resolver.go
            // loadModuleFromSelfNameReference normalizes package path components, so a
            // trailing slash on a self-name never becomes an exports subpath trailing slash.
            var normalizedName = name.TrimEnd('/');
            string subpath;
            if (string.Equals(normalizedName, scope.Name, StringComparison.Ordinal))
            {
                subpath = ".";
            }
            else if (normalizedName.StartsWith(scope.Name + "/", StringComparison.Ordinal))
            {
                subpath = "./" + normalizedName[(scope.Name.Length + 1)..];
            }
            else
            {
                return ResolveResult.Continue;
            }

            return LoadModuleFromExports(scope, subpath, depth);
        }

        private ResolveResult LoadModuleFromNearestNodeModulesDirectory(string moduleName, string containingDirectory, int depth)
        {
            if (moduleName.StartsWith("node:", StringComparison.OrdinalIgnoreCase) || moduleName.Contains('\\'))
            {
                return ResolveResult.Continue;
            }

            if (!TrySplitPackageName(moduleName, out var packageName, out var rest))
            {
                return ResolveResult.Continue;
            }

            var directory = Path.GetFullPath(containingDirectory);
            while (!string.IsNullOrEmpty(directory))
            {
                if (!string.Equals(Path.GetFileName(directory), "node_modules", PathComparison))
                {
                    var nodeModulesDirectory = Path.Combine(directory, "node_modules");
                    if (Directory.Exists(nodeModulesDirectory))
                    {
                        var packageResult = LoadPackageFromNodeModulesDirectory(
                            nodeModulesDirectory,
                            packageName,
                            rest,
                            depth);
                        if (!packageResult.ContinueSearching)
                        {
                            return packageResult;
                        }

                        var atTypesDirectory = Path.Combine(nodeModulesDirectory, "@types");
                        if (Directory.Exists(atTypesDirectory))
                        {
                            var mangledName = MangleScopedPackageName(moduleName);
                            if (TrySplitPackageName(mangledName, out var mangledPackageName, out var mangledRest))
                            {
                                var typesResult = LoadPackageFromNodeModulesDirectory(
                                    atTypesDirectory,
                                    mangledPackageName,
                                    mangledRest,
                                    depth,
                                    declarationOnlyExports: true);
                                if (!typesResult.ContinueSearching)
                                {
                                    return typesResult;
                                }
                            }
                        }
                    }
                }

                var parent = Directory.GetParent(directory)?.FullName;
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, directory, PathComparison))
                {
                    break;
                }

                directory = parent;
            }

            return ResolveResult.Continue;
        }

        private ResolveResult LoadPackageFromNodeModulesDirectory(
            string nodeModulesDirectory,
            string packageName,
            string rest,
            int depth,
            bool declarationOnlyExports = false)
        {
            string packageDirectory;
            string candidate;
            try
            {
                packageDirectory = Path.GetFullPath(Path.Combine(nodeModulesDirectory, NormalizeSeparators(packageName)));
                candidate = rest.Length == 0
                    ? packageDirectory
                    : Path.TrimEndingDirectorySeparator(
                        Path.GetFullPath(Path.Combine(
                            nodeModulesDirectory,
                            NormalizeSeparators(packageName + "/" + rest))));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return ResolveResult.Continue;
            }

            var rootInfo = Packages.Get(packageDirectory);
            var candidateInfo = rest.Length == 0 ? rootInfo : Packages.Get(candidate);

            if (rest.Length > 0 && candidateInfo.Exists &&
                !(_resolveExports && rootInfo.Exists && rootInfo.HasActiveExports))
            {
                var candidateFile = LoadModuleFromFile(candidate, _esmMode);
                if (!candidateFile.ContinueSearching)
                {
                    return candidateFile;
                }

                var candidateDirectory = LoadNodeModuleFromDirectory(candidate, candidateInfo, _esmMode);
                if (!candidateDirectory.ContinueSearching)
                {
                    return candidateDirectory;
                }
            }

            if (rootInfo.Exists && rootInfo.HasActiveExports && _resolveExports)
            {
                // Exports are higher priority than direct file/subpath lookups and block them
                // when present (a top-level null exports value still allows fallback).
                var subpath = rest.Length == 0 ? "." : "./" + rest;
                return LoadModuleFromExports(rootInfo, subpath, depth, declarationOnlyExports);
            }

            if (rest.Length > 0)
            {
                var versions = TryLoadTypesVersions(rootInfo, rest);
                if (!versions.ContinueSearching)
                {
                    return versions;
                }

                var fromFile = LoadModuleFromFile(candidate, _esmMode);
                if (!fromFile.ContinueSearching)
                {
                    return fromFile;
                }

                var fromDirectory = LoadNodeModuleFromDirectory(
                    candidate,
                    candidateInfo.Exists ? candidateInfo : null,
                    _esmMode);
                if (!fromDirectory.ContinueSearching)
                {
                    return fromDirectory;
                }

                return ResolveResult.Continue;
            }

            if (!_esmMode)
            {
                var fromFile = LoadModuleFromFile(candidate, esmMode: false);
                if (!fromFile.ContinueSearching)
                {
                    return fromFile;
                }
            }

            var directoryResult = LoadNodeModuleFromDirectory(packageDirectory, rootInfo.Exists ? rootInfo : null, _esmMode);
            if (!directoryResult.ContinueSearching)
            {
                return directoryResult;
            }

            if (_esmMode && rootInfo.Exists && !rootInfo.HasActiveExports)
            {
                // Non-relative package resolutions in ESM mode still assume an index.js
                // entrypoint when no main/types/exports are present.
                var indexResult = LoadModuleFromFileNoImplicitExtensions(Path.Combine(packageDirectory, "index.js"));
                if (!indexResult.ContinueSearching)
                {
                    return indexResult;
                }
            }

            return ResolveResult.Continue;
        }

        private ResolveResult TryLoadTypesVersions(PackageJsonInfo packageInfo, string rest)
        {
            if (!packageInfo.Exists || packageInfo.TypesVersions is not { } typesVersions ||
                typesVersions.ValueKind != JsonValueKind.Object)
            {
                return ResolveResult.Continue;
            }

            JsonElement? selected = null;
            foreach (var versionProperty in typesVersions.EnumerateObject())
            {
                if (versionProperty.Name == "*" || IsApplicableVersionRange(versionProperty.Name))
                {
                    selected = versionProperty.Value;
                    break;
                }
            }

            if (selected is not { } paths || paths.ValueKind != JsonValueKind.Object)
            {
                return ResolveResult.Continue;
            }

            JsonElement? matched = null;
            var matchedStar = string.Empty;
            var bestPrefix = -1;
            foreach (var pathProperty in paths.EnumerateObject())
            {
                if (string.Equals(pathProperty.Name, rest, StringComparison.Ordinal))
                {
                    matched = pathProperty.Value;
                    matchedStar = string.Empty;
                    bestPrefix = int.MaxValue;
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
                return ResolveResult.Continue;
            }

            foreach (var substitution in substitutions.EnumerateArray())
            {
                if (substitution.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var target = substitution.GetString() ?? string.Empty;
                target = ReplaceFirst(target, "*", matchedStar);
                string candidate;
                try
                {
                    candidate = Path.GetFullPath(Path.Combine(packageInfo.PackageDirectory, NormalizeSeparators(target)));
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                var resolved = LoadModuleByRelativeName(
                    candidate,
                    considerPackageJson: false,
                    esmMode: _esmMode &&
                              string.Equals(packageInfo.Type, "module", StringComparison.Ordinal));
                if (!resolved.ContinueSearching)
                {
                    return resolved;
                }
            }

            return ResolveResult.Continue;
        }

        private ResolveResult LoadModuleFromExports(
            PackageJsonInfo packageInfo,
            string subpath,
            int depth,
            bool declarationOnlyExports = false)
        {
            if (!packageInfo.Exists || !packageInfo.HasActiveExports || packageInfo.Exports is not { } exports)
            {
                return ResolveResult.Continue;
            }

            if (subpath == ".")
            {
                JsonElement? mainExport = null;
                if (exports.ValueKind is JsonValueKind.String or JsonValueKind.Array)
                {
                    mainExport = exports;
                }
                else if (exports.ValueKind == JsonValueKind.Object)
                {
                    if (!IsSubpathObject(exports))
                    {
                        mainExport = exports;
                    }
                    else if (exports.TryGetProperty(".", out var dotExport))
                    {
                        mainExport = dotExport;
                    }
                }

                if (mainExport is { } target)
                {
                    return LoadModuleFromTargetOrImport(
                        target,
                        ".",
                        packageInfo,
                        isImports: false,
                        string.Empty,
                        isPattern: false,
                        ".",
                        depth,
                        declarationOnlyExports);
                }
            }
            else if (exports.ValueKind == JsonValueKind.Object && IsSubpathObject(exports))
            {
                return LoadModuleFromExportsOrImports(
                    exports,
                    subpath,
                    isImports: false,
                    packageInfo,
                    depth,
                    declarationOnlyExports);
            }

            return ResolveResult.Continue;
        }

        private ResolveResult LoadModuleFromExportsOrImports(
            JsonElement lookupTable,
            string moduleName,
            bool isImports,
            PackageJsonInfo scope,
            int depth,
            bool declarationOnlyExports = false)
        {
            if (!moduleName.EndsWith('/') && !moduleName.Contains('*') &&
                lookupTable.TryGetProperty(moduleName, out var exact))
            {
                return LoadModuleFromTargetOrImport(
                    exact,
                    moduleName,
                    scope,
                    isImports,
                    string.Empty,
                    isPattern: false,
                    moduleName,
                    depth,
                    declarationOnlyExports);
            }

            var patterns = new List<JsonProperty>();
            foreach (var property in lookupTable.EnumerateObject())
            {
                if (CountChar(property.Name, '*') == 1 || property.Name.EndsWith('/'))
                {
                    patterns.Add(property);
                }
            }

            patterns.Sort(static (left, right) => ComparePatternKeys(left.Name, right.Name));
            foreach (var pattern in patterns)
            {
                var potentialTarget = pattern.Name;
                if (_exportsPatternTrailers && MatchesPatternWithTrailer(potentialTarget, moduleName))
                {
                    var starPosition = potentialTarget.IndexOf('*');
                    var subpath = moduleName[
                        potentialTarget[..starPosition].Length..
                        (moduleName.Length - (potentialTarget.Length - 1 - starPosition))];
                    return LoadModuleFromTargetOrImport(
                        pattern.Value,
                        moduleName,
                        scope,
                        isImports,
                        subpath,
                        isPattern: true,
                        potentialTarget,
                        depth,
                        declarationOnlyExports);
                }

                if (potentialTarget.EndsWith('*') && moduleName.StartsWith(potentialTarget[..^1], StringComparison.Ordinal))
                {
                    var subpath = moduleName[(potentialTarget.Length - 1)..];
                    return LoadModuleFromTargetOrImport(
                        pattern.Value,
                        moduleName,
                        scope,
                        isImports,
                        subpath,
                        isPattern: true,
                        potentialTarget,
                        depth,
                        declarationOnlyExports);
                }

                if (moduleName.StartsWith(potentialTarget, StringComparison.Ordinal))
                {
                    var subpath = moduleName[potentialTarget.Length..];
                    return LoadModuleFromTargetOrImport(
                        pattern.Value,
                        moduleName,
                        scope,
                        isImports,
                        subpath,
                        isPattern: false,
                        potentialTarget,
                        depth,
                        declarationOnlyExports);
                }
            }

            return ResolveResult.Continue;
        }

        private ResolveResult LoadModuleFromTargetOrImport(
            JsonElement target,
            string moduleName,
            PackageJsonInfo scope,
            bool isImports,
            string subpath,
            bool isPattern,
            string key,
            int depth,
            bool declarationOnlyExports = false)
        {
            switch (target.ValueKind)
            {
                case JsonValueKind.String:
                {
                    var targetString = target.GetString() ?? string.Empty;
                    if (!isPattern && subpath.Length > 0 && !targetString.EndsWith('/'))
                    {
                        return ResolveResult.Continue;
                    }

                    if (!targetString.StartsWith("./", StringComparison.Ordinal))
                    {
                        if (isImports &&
                            !targetString.StartsWith("../", StringComparison.Ordinal) &&
                            !targetString.StartsWith('/') &&
                            !Path.IsPathRooted(targetString))
                        {
                            var combinedLookup = isPattern
                                ? targetString.Replace("*", subpath, StringComparison.Ordinal)
                                : targetString + subpath;
                            var recursive = ResolveNodeLike(combinedLookup, scope.PackageDirectory, depth + 1);
                            return recursive.Status == ResolutionStatus.Found ? recursive : ResolveResult.Continue;
                        }

                        return ResolveResult.Continue;
                    }

                    if (!HasValidTargetSegments(targetString[2..]) || !HasValidTargetSegments(subpath))
                    {
                        return ResolveResult.Continue;
                    }

                    var resolvedTarget = Path.Combine(scope.PackageDirectory, NormalizeSeparators(targetString));
                    var finalPath = isPattern
                        ? Path.GetFullPath(resolvedTarget.Replace("*", subpath, StringComparison.Ordinal))
                        : Path.GetFullPath(resolvedTarget + NormalizeSeparators(subpath));

                    var inputLink = TryLoadInputFileForPath(finalPath, subpath, scope);
                    if (!inputLink.ContinueSearching)
                    {
                        return inputLink;
                    }

                    var fieldResult = LoadFileNameFromPackageJSONField(
                        finalPath,
                        targetString,
                        declarationOnlyExports);
                    if (!fieldResult.ContinueSearching &&
                        targetString.EndsWith('*') &&
                        fieldResult.Module is { IsDeclarationFile: false } resolvedModule &&
                        IsImplementationTypeScriptExtension(resolvedModule.FilePath))
                    {
                        return ResolveResult.Found(resolvedModule with { ResolvedUsingTsExtension = true });
                    }

                    return fieldResult;
                }

                case JsonValueKind.Object:
                {
                    foreach (var condition in target.EnumerateObject())
                    {
                        if (!ConditionMatches(condition.Name))
                        {
                            continue;
                        }

                        var result = LoadModuleFromTargetOrImport(
                            condition.Value,
                            moduleName,
                            scope,
                            isImports,
                            subpath,
                            isPattern,
                            key,
                            depth,
                            declarationOnlyExports);
                        if (!result.ContinueSearching)
                        {
                            return result;
                        }
                    }

                    return ResolveResult.Continue;
                }

                case JsonValueKind.Array:
                {
                    if (target.GetArrayLength() == 0)
                    {
                        return ResolveResult.Continue;
                    }

                    foreach (var element in target.EnumerateArray())
                    {
                        var result = LoadModuleFromTargetOrImport(
                            element,
                            moduleName,
                            scope,
                            isImports,
                            subpath,
                            isPattern,
                            key,
                            depth,
                            declarationOnlyExports);
                        if (!result.ContinueSearching)
                        {
                            return result;
                        }
                    }

                    return ResolveResult.Continue;
                }

                case JsonValueKind.Null:
                    return ResolveResult.Blocked;

                default:
                    return ResolveResult.Continue;
            }
        }

        private ResolveResult TryLoadInputFileForPath(string finalPath, string subpath, PackageJsonInfo scope)
        {
            if (string.IsNullOrEmpty(Options.OutDir) ||
                finalPath.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", PathComparison))
            {
                return ResolveResult.Continue;
            }

            var rootDirectory = Options.RootDir ?? Options.ConfigDirectory;
            if (string.IsNullOrEmpty(rootDirectory) || !TryGetRelativePathWithin(Options.OutDir, finalPath, out var relativePath))
            {
                return ResolveResult.Continue;
            }

            var possibleInputBase = Path.GetFullPath(Path.Combine(rootDirectory, relativePath));
            string[] outputExtensions = [".mjs", ".cjs", ".js", ".json", ".d.mts", ".d.cts", ".d.ts"];
            foreach (var outputExtension in outputExtensions)
            {
                if (!possibleInputBase.EndsWith(outputExtension, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var extensionless = possibleInputBase[..^outputExtension.Length];
                var inputExtensions = outputExtension switch
                {
                    ".mjs" or ".d.mts" => new[] { ".mts", ".d.mts" },
                    ".cjs" or ".d.cts" => new[] { ".cts", ".d.cts" },
                    ".json" => new[] { ".json" },
                    _ => new[] { ".ts", ".tsx", ".d.ts" },
                };
                foreach (var inputExtension in inputExtensions)
                {
                    var possibleInput = extensionless + inputExtension;
                    if (!File.Exists(possibleInput))
                    {
                        continue;
                    }

                    var result = LoadFileNameFromPackageJSONField(possibleInput, string.Empty);
                    if (!result.ContinueSearching)
                    {
                        return result;
                    }
                }
            }

            return ResolveResult.Continue;
        }

        private ResolveResult LoadModuleByRelativeName(string candidate, bool considerPackageJson, bool esmMode)
        {
            if (!HasTrailingDirectorySeparator(candidate))
            {
                var parent = Path.GetDirectoryName(candidate);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                {
                    var fromFile = LoadModuleFromFile(candidate, esmMode);
                    if (!fromFile.ContinueSearching)
                    {
                        return fromFile;
                    }
                }
            }

            if (!Directory.Exists(candidate))
            {
                return ResolveResult.Continue;
            }

            if (esmMode)
            {
                return ResolveResult.Continue;
            }

            return LoadNodeModuleFromDirectory(
                candidate,
                considerPackageJson ? Packages.Get(candidate) : null,
                esmMode: false);
        }

        private ResolveResult LoadNodeModuleFromDirectory(string candidateDirectory, PackageJsonInfo? packageInfo, bool esmMode)
        {
            var packageFile = packageInfo is not null && packageInfo.Exists
                ? GetPackageFile(packageInfo)
                : null;
            if (packageInfo is not null && packageInfo.Exists && packageInfo.TypesVersions is not null)
            {
                var typesVersionsRest = NormalizeTypesVersionsRest(packageFile);
                if (typesVersionsRest.Length == 0)
                {
                    typesVersionsRest = "index";
                }

                var versionsResult = TryLoadTypesVersions(
                    packageInfo,
                    typesVersionsRest);
                if (!versionsResult.ContinueSearching)
                {
                    return versionsResult;
                }
            }

            if (!string.IsNullOrEmpty(packageFile))
            {
                string packageFilePath;
                try
                {
                    packageFilePath = Path.GetFullPath(Path.Combine(candidateDirectory, NormalizeSeparators(packageFile)));
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    packageFilePath = string.Empty;
                }

                if (packageFilePath.Length > 0)
                {
                    var targetEsm = esmMode && string.Equals(packageInfo!.Type, "module", StringComparison.Ordinal);
                    var explicitResult = LoadFileNameFromPackageJSONField(packageFilePath, packageFile);
                    if (!explicitResult.ContinueSearching)
                    {
                        return explicitResult;
                    }

                    var relativeResult = LoadModuleByRelativeName(packageFilePath, considerPackageJson: false, esmMode: targetEsm);
                    if (!relativeResult.ContinueSearching)
                    {
                        return relativeResult;
                    }
                }
            }

            if (esmMode)
            {
                return ResolveResult.Continue;
            }

            if (!Directory.Exists(candidateDirectory))
            {
                return ResolveResult.Continue;
            }

            return LoadModuleFromFile(Path.Combine(candidateDirectory, "index"), esmMode: false);
        }

        private static string NormalizeTypesVersionsRest(string? packageFile)
        {
            var normalized = (packageFile ?? string.Empty).Replace('\\', '/');
            while (normalized.StartsWith("./", StringComparison.Ordinal))
            {
                normalized = normalized[2..];
            }

            return normalized.TrimStart('/');
        }

        private static string? GetPackageFile(PackageJsonInfo packageInfo)
        {
            if (!string.IsNullOrEmpty(packageInfo.Typings)) return packageInfo.Typings;
            if (!string.IsNullOrEmpty(packageInfo.Types)) return packageInfo.Types;
            if (!string.IsNullOrEmpty(packageInfo.Main)) return packageInfo.Main;
            return null;
        }

        private ResolveResult LoadFileNameFromPackageJSONField(
            string candidate,
            string packageJsonValue,
            bool declarationOnly = false)
        {
            if (IsImplementationTypeScriptExtension(candidate))
            {
                if (!declarationOnly && File.Exists(candidate))
                {
                    return ResolveResult.Found(CreateResolvedModule(candidate, mappedFromJavaScript: false, isJson: false));
                }

                return ResolveResult.Continue;
            }

            if (IsDeclarationFileName(candidate))
            {
                return File.Exists(candidate)
                    ? ResolveResult.Found(CreateResolvedModule(candidate, mappedFromJavaScript: false, isJson: false))
                    : ResolveResult.Continue;
            }

            return LoadModuleFromFileNoImplicitExtensions(candidate, declarationOnly);
        }

        private ResolveResult LoadModuleFromFile(
            string candidate,
            bool esmMode,
            bool declarationOnly = false)
        {
            var replaced = LoadModuleFromFileNoImplicitExtensions(candidate, declarationOnly);
            if (!replaced.ContinueSearching)
            {
                return replaced;
            }

            if (!esmMode)
            {
                return TryAddingExtensions(candidate, string.Empty, declarationOnly);
            }

            return ResolveResult.Continue;
        }

        private ResolveResult LoadModuleFromFileNoImplicitExtensions(
            string candidate,
            bool declarationOnly = false)
        {
            var baseName = Path.GetFileName(candidate);
            if (!baseName.Contains('.'))
            {
                return ResolveResult.Continue;
            }

            var extensionless = candidate;
            var originalExtension = string.Empty;
            foreach (var extension in ExtensionsToRemove)
            {
                if (candidate.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    originalExtension = extension;
                    extensionless = candidate[..^extension.Length];
                    break;
                }
            }

            if (originalExtension.Length == 0)
            {
                var lastDot = candidate.LastIndexOf('.');
                var lastSeparator = candidate.LastIndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
                if (lastDot <= lastSeparator)
                {
                    return ResolveResult.Continue;
                }

                originalExtension = candidate[lastDot..];
                extensionless = candidate[..lastDot];
            }

            return TryAddingExtensions(extensionless, originalExtension, declarationOnly);
        }

        private ResolveResult TryAddingExtensions(
            string extensionless,
            string originalExtension,
            bool declarationOnly = false)
        {
            var directory = Path.GetDirectoryName(extensionless);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                return ResolveResult.Continue;
            }

            var normalizedExtension = originalExtension.ToLowerInvariant();
            var mappedFromJavaScript = normalizedExtension is ".js" or ".jsx" or ".mjs" or ".cjs";
            string[] candidates;
            switch (normalizedExtension)
            {
                case ".mjs" or ".mts" or ".d.mts":
                    candidates = declarationOnly ? [".d.mts"] : [".mts", ".d.mts"];
                    break;
                case ".cjs" or ".cts" or ".d.cts":
                    candidates = declarationOnly ? [".d.cts"] : [".cts", ".d.cts"];
                    break;
                case ".json":
                    candidates = declarationOnly ? [".d.json.ts"] : [".d.json.ts", ".json"];
                    break;
                case ".tsx" or ".jsx":
                    candidates = declarationOnly ? [".d.ts"] : [".tsx", ".ts", ".d.ts"];
                    break;
                case ".ts" or ".d.ts" or ".js" or "":
                    candidates = declarationOnly
                        ? [".d.ts", ".d.mts", ".d.cts"]
                        : [".ts", ".tsx", ".d.ts"];
                    break;
                default:
                    candidates = [$".d{normalizedExtension}.ts"];
                    break;
            }

            var moduleSuffixes = Options.ModuleSuffixes.Count > 0
                ? Options.ModuleSuffixes
                : [string.Empty];
            foreach (var candidateExtension in candidates)
            {
                if (candidateExtension == ".json" && !_includeJson)
                {
                    continue;
                }

                foreach (var suffix in moduleSuffixes)
                {
                    var path = extensionless + suffix + candidateExtension;
                    if (!File.Exists(path))
                    {
                        continue;
                    }

                    var resolved = TryResolveFile(path, mappedFromJavaScript, isJson: candidateExtension == ".json");
                    if (resolved is not null)
                    {
                        return ResolveResult.Found(resolved);
                    }
                }
            }

            return ResolveResult.Continue;
        }

        private ResolvedModule? TryResolveFile(string path, bool mappedFromJavaScript, bool isJson)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            if (isJson)
            {
                return _includeJson ? CreateResolvedModule(path, mappedFromJavaScript, isJson: true) : null;
            }

            if (IsDeclarationFileName(path) || IsImplementationTypeScriptExtension(path))
            {
                return CreateResolvedModule(path, mappedFromJavaScript, isJson: false);
            }

            return null;
        }

        private static ResolvedModule CreateResolvedModule(string path, bool mappedFromJavaScript, bool isJson)
        {
            var fullPath = Path.GetFullPath(path);
            return new ResolvedModule(fullPath, IsDeclarationFileName(fullPath), mappedFromJavaScript)
            {
                IsJsonFile = isJson,
            };
        }

        private bool ConditionMatches(string condition)
        {
            if (condition == "default" || _conditions.Contains(condition, StringComparer.Ordinal))
            {
                return true;
            }

            if (!_conditions.Contains("types", StringComparer.Ordinal))
            {
                return false;
            }

            return condition.StartsWith("types@", StringComparison.Ordinal) && IsApplicableVersionRange(condition["types@".Length..]);
        }

        public static bool IsApplicableVersionRange(string range)
        {
            // The pinned oracle uses TypeScript 7.1.0-dev. Supporting wildcard and simple
            // comparison ranges covers the package.json types@ convention without a full semver parser.
            var trimmed = range.Trim();
            if (trimmed.Length == 0 || trimmed == "*")
            {
                return true;
            }

            const string current = "7.1.0";
            foreach (var part in trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var comparison = part.StartsWith(">=", StringComparison.Ordinal) ? ">=" :
                    part.StartsWith("<=", StringComparison.Ordinal) ? "<=" :
                    part.StartsWith(">", StringComparison.Ordinal) ? ">" :
                    part.StartsWith("<", StringComparison.Ordinal) ? "<" :
                    string.Empty;
                var version = comparison.Length == 0 ? part : part[comparison.Length..];
                if (!TryParseSimpleVersion(version, out var requested))
                {
                    return false;
                }

                var compare = CompareVersions(current, requested);
                var matches = comparison switch
                {
                    ">=" => compare >= 0,
                    "<=" => compare <= 0,
                    ">" => compare > 0,
                    "<" => compare < 0,
                    _ => compare == 0,
                };
                if (!matches)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool TryParseSimpleVersion(string text, out string normalized)
        {
            normalized = string.Empty;
            var value = text.TrimStart('v');
            if (value.Length == 0)
            {
                return false;
            }

            var parts = value.Split('.');
            if (parts.Length > 3 || parts.Any(static part => part.Length == 0 || !part.All(char.IsDigit)))
            {
                return false;
            }

            var numbers = new int[3];
            for (var i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], out numbers[i]))
                {
                    return false;
                }
            }

            normalized = $"{numbers[0]}.{numbers[1]}.{numbers[2]}";
            return true;
        }

        private static int CompareVersions(string left, string right)
        {
            var leftParts = left.Split('.').Select(static part => int.Parse(part, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var rightParts = right.Split('.').Select(static part => int.Parse(part, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            for (var i = 0; i < 3; i++)
            {
                var comparison = leftParts[i].CompareTo(rightParts[i]);
                if (comparison != 0)
                {
                    return comparison;
                }
            }

            return 0;
        }

        private bool HasValidTargetSegments(string value)
        {
            if (value.Length == 0)
            {
                return true;
            }

            foreach (var segment in value.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (segment is "." or ".." || string.Equals(segment, "node_modules", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsSubpathObject(JsonElement element)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.StartsWith('.'))
                {
                    return true;
                }
            }

            return false;
        }

        private static int CountChar(string value, char target)
        {
            var count = 0;
            foreach (var character in value)
            {
                if (character == target) count++;
            }

            return count;
        }

        public static int ComparePatternKeys(string left, string right)
        {
            var leftStar = left.IndexOf('*');
            var rightStar = right.IndexOf('*');
            var leftBaseLength = leftStar == -1 ? left.Length : leftStar + 1;
            var rightBaseLength = rightStar == -1 ? right.Length : rightStar + 1;
            if (leftBaseLength != rightBaseLength)
            {
                return rightBaseLength.CompareTo(leftBaseLength);
            }

            if (leftStar == -1) return rightStar == -1 ? 0 : 1;
            if (rightStar == -1) return -1;
            if (left.Length != right.Length)
            {
                return right.Length.CompareTo(left.Length);
            }

            return string.CompareOrdinal(left, right);
        }

        private static bool MatchesPatternWithTrailer(string target, string name)
        {
            if (target.EndsWith('*'))
            {
                return false;
            }

            var star = target.IndexOf('*');
            if (star < 0)
            {
                return false;
            }

            var before = target[..star];
            var after = target[(star + 1)..];
            return name.Length >= before.Length + after.Length &&
                   name.StartsWith(before, StringComparison.Ordinal) &&
                   name.EndsWith(after, StringComparison.Ordinal);
        }

        private static string NormalizePathForCjsResolution(string containingDirectory, string specifier)
        {
            var combined = Path.Combine(containingDirectory, NormalizeSeparators(specifier));
            var normalized = Path.GetFullPath(combined);
            var normalizedSpecifier = NormalizeSeparators(specifier).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var lastSegment = normalizedSpecifier[(normalizedSpecifier.LastIndexOf(Path.DirectorySeparatorChar) + 1)..];
            var directoryIntent = specifier is "." or ".." ||
                                  lastSegment is "." or ".." ||
                                  specifier.EndsWith('/') ||
                                  specifier.EndsWith('\\');
            return directoryIntent ? EnsureTrailingDirectorySeparator(normalized) : normalized;
        }

        private static string EnsureTrailingDirectorySeparator(string path) =>
            HasTrailingDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

        private static bool HasTrailingDirectorySeparator(string path) =>
            path.Length > 0 && (path[^1] == Path.DirectorySeparatorChar || path[^1] == Path.AltDirectorySeparatorChar);

        private static bool IsImplementationTypeScriptExtension(string path) =>
            !IsDeclarationFileName(path) &&
            (path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith(".mts", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith(".cts", StringComparison.OrdinalIgnoreCase));

        private static bool IsDeclarationFileName(string path) =>
            path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase);

        private static bool TryGetRelativePathWithin(string parentDirectory, string candidate, out string relativePath)
        {
            relativePath = string.Empty;
            string fullParent;
            string fullCandidate;
            try
            {
                fullParent = EnsureTrailingDirectorySeparator(Path.GetFullPath(parentDirectory));
                fullCandidate = Path.GetFullPath(candidate);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }

            if (!fullCandidate.StartsWith(fullParent, PathComparison))
            {
                return false;
            }

            relativePath = fullCandidate[fullParent.Length..];
            return relativePath.Length > 0;
        }

        private static StringComparison PathComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    }
}
