using System.Text.Json;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Text;

namespace TypeScriptCS.Project;

public static partial class ProjectLoader
{
    private sealed record ConfigOptionLayer(string Directory, JsonElement? CompilerOptions);

    private sealed class EffectiveConfig
    {
        public required string Directory { get; init; }
        public required CompilerOptions Options { get; init; }
        public required IReadOnlyList<ConfigOptionLayer> OptionLayers { get; init; }
        public IReadOnlyList<string>? Files { get; init; }
        public bool HasFiles { get; init; }
        public IReadOnlyList<string>? Include { get; init; }
        public IReadOnlyList<string>? Exclude { get; init; }
        public IReadOnlyList<string>? DiscoveryInclude { get; init; }
        public IReadOnlyList<string>? DiscoveryExclude { get; init; }
        public bool HasReferences { get; init; }
        public bool ConfigParseFailed { get; init; }
        public IReadOnlyList<Diagnostic> Diagnostics { get; init; } = [];
    }

    private static EffectiveConfig LoadEffectiveConfig(
        string configPath,
        string projectDirectory,
        List<string> resolutionStack)
    {
        var fullPath = Path.GetFullPath(configPath);
        var canonical = Path.GetFullPath(fullPath);
        if (resolutionStack.Contains(canonical, StringComparer.OrdinalIgnoreCase))
        {
            return new EffectiveConfig
            {
                Directory = Path.GetDirectoryName(fullPath)!,
                Options = new CompilerOptions(),
                OptionLayers = [],
                Diagnostics =
                [
                    new Diagnostic(
                        string.Empty,
                        default,
                        DiagnosticSeverity.Error,
                        18000,
                        DiagnosticMessages.Format(18000, "{0}")),
                ],
            };
        }

        JsonDocument document;
        byte[] sourceBytes;
        try
        {
            sourceBytes = SourceTextDecoder.DecodeBytes(File.ReadAllBytes(fullPath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Unable to read tsconfig '{fullPath}': {exception.Message}", exception);
        }

        if (IsWhitespaceOnly(sourceBytes))
        {
            return new EffectiveConfig
            {
                Directory = Path.GetDirectoryName(fullPath)!,
                Options = new CompilerOptions(),
                OptionLayers = [],
                ConfigParseFailed = true,
            };
        }

        try
        {
            document = JsonDocument.Parse(sourceBytes, JsonOptions);
        }
        catch (JsonException)
        {
            var position = sourceBytes.Length;
            return new EffectiveConfig
            {
                Directory = Path.GetDirectoryName(fullPath)!,
                Options = new CompilerOptions(),
                OptionLayers = [],
                ConfigParseFailed = true,
                Diagnostics =
                [
                    new Diagnostic(
                        fullPath,
                        new TextSpan(position, 0),
                        DiagnosticSeverity.Error,
                        1005,
                        DiagnosticMessages.Format(1005, "}")),
                ],
            };
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                var start = 0;
                while (start < sourceBytes.Length && IsJsonWhitespace(sourceBytes[start]))
                {
                    start++;
                }

                return new EffectiveConfig
                {
                    Directory = Path.GetDirectoryName(fullPath)!,
                    Options = new CompilerOptions(),
                    OptionLayers = [],
                    ConfigParseFailed = true,
                    Diagnostics =
                    [
                        new Diagnostic(
                            fullPath,
                            new TextSpan(start, 0),
                            DiagnosticSeverity.Error,
                            5092,
                            DiagnosticMessages.Format(5092, "tsconfig.json")),
                    ],
                };
            }

            var diagnostics = new List<Diagnostic>();
            CompilerOptionSchema.ValidateConfig(root, sourceBytes, fullPath, diagnostics);
            if (resolutionStack.Count == 0 &&
                root.TryGetProperty("files", out var filesElement) &&
                filesElement.ValueKind == JsonValueKind.Array &&
                filesElement.GetArrayLength() == 0 &&
                !(root.TryGetProperty("extends", out var extendsElement) &&
                  extendsElement.ValueKind != JsonValueKind.Null) &&
                !(root.TryGetProperty("references", out var referencesElement) &&
                  referencesElement.ValueKind == JsonValueKind.Array &&
                  referencesElement.GetArrayLength() > 0))
            {
                var span = TryFindTopLevelPropertyValueSpan(sourceBytes, "files", out var valueSpan)
                    ? valueSpan
                    : new TextSpan(0, 0);
                diagnostics.Add(new Diagnostic(
                    fullPath,
                    span,
                    DiagnosticSeverity.Error,
                    18002,
                    DiagnosticMessages.Format(18002, fullPath.Replace('\\', '/'))));
            }

            var ownInclude = ValidateFileSpecs(
                root,
                sourceBytes,
                fullPath,
                "include",
                disallowTrailingRecursion: true,
                diagnostics);
            var ownExclude = ValidateFileSpecs(
                root,
                sourceBytes,
                fullPath,
                "exclude",
                disallowTrailingRecursion: false,
                diagnostics);

            var directory = Path.GetDirectoryName(fullPath)!;
            var layers = new List<ConfigOptionLayer>();
            IReadOnlyList<string>? inheritedFiles = null;
            var hasFiles = false;
            IReadOnlyList<string>? inheritedInclude = null;
            IReadOnlyList<string>? inheritedExclude = null;
            IReadOnlyList<string>? inheritedDiscoveryInclude = null;
            IReadOnlyList<string>? inheritedDiscoveryExclude = null;
            var hasReferences = false;

            var nextStack = new List<string>(resolutionStack) { canonical };
            foreach (var extendsSpec in ReadExtends(root))
            {
                var extendedPath = ResolveExtendsPath(extendsSpec, directory);
                if (extendedPath is null)
                {
                    var missingPath = ResolveMissingExtendsPath(extendsSpec, directory);
                    diagnostics.Add(new Diagnostic(
                        string.Empty,
                        default,
                        DiagnosticSeverity.Error,
                        5083,
                        DiagnosticMessages.Format(5083, missingPath.Replace('\\', '/'))));
                    continue;
                }

                var extended = LoadEffectiveConfig(extendedPath, projectDirectory, nextStack);
                diagnostics.AddRange(extended.Diagnostics);
                layers.AddRange(extended.OptionLayers);
                hasReferences |= extended.HasReferences;
                if (extended.Files is not null)
                {
                    inheritedFiles = RebasePatterns(extended.Files, extended.Directory, directory);
                }
                hasFiles |= extended.HasFiles;

                if (extended.Include is not null)
                {
                    inheritedInclude = RebasePatterns(extended.Include, extended.Directory, directory);
                }

                if (extended.DiscoveryInclude is not null)
                {
                    inheritedDiscoveryInclude = RebasePatterns(
                        extended.DiscoveryInclude,
                        extended.Directory,
                        directory);
                }

                if (extended.Exclude is not null)
                {
                    inheritedExclude = RebasePatterns(extended.Exclude, extended.Directory, directory);
                }

                if (extended.DiscoveryExclude is not null)
                {
                    inheritedDiscoveryExclude = RebasePatterns(
                        extended.DiscoveryExclude,
                        extended.Directory,
                        directory);
                }
            }

            JsonElement? ownCompilerOptions = null;
            if (root.TryGetProperty("compilerOptions", out var compilerOptions) &&
                compilerOptions.ValueKind == JsonValueKind.Object)
            {
                ownCompilerOptions = compilerOptions.Clone();
                layers.Add(new ConfigOptionLayer(directory, ownCompilerOptions));
            }

            var ownFiles = ReadNullableStringArray(root, "files");
            if (root.TryGetProperty("files", out _))
            {
                hasFiles = true;
            }
            if (ownFiles is not null)
            {
                inheritedFiles = ownFiles;
            }

            var rawOwnInclude = ReadNullableStringArray(root, "include");
            if (rawOwnInclude is not null)
            {
                inheritedInclude = rawOwnInclude;
            }

            if (ownInclude is not null)
            {
                inheritedDiscoveryInclude = ownInclude;
            }

            var rawOwnExclude = ReadNullableStringArray(root, "exclude");
            if (rawOwnExclude is not null)
            {
                inheritedExclude = rawOwnExclude;
            }

            if (ownExclude is not null)
            {
                inheritedDiscoveryExclude = ownExclude;
            }

            if (root.TryGetProperty("references", out _))
            {
                hasReferences = true;
            }

            var options = new CompilerOptions();
            foreach (var layer in layers)
            {
                if (layer.CompilerOptions is { } layerOptions)
                {
                    ApplyCompilerOptions(options, layerOptions, layer.Directory, projectDirectory);
                }
            }

            return new EffectiveConfig
            {
                Directory = directory,
                Options = options,
                OptionLayers = layers,
                Files = inheritedFiles,
                HasFiles = hasFiles,
                Include = inheritedInclude,
                Exclude = inheritedExclude,
                DiscoveryInclude = inheritedDiscoveryInclude,
                DiscoveryExclude = inheritedDiscoveryExclude,
                HasReferences = hasReferences,
                Diagnostics = diagnostics,
            };
        }
    }

    private static string ResolveMissingExtendsPath(string spec, string configDirectory)
    {
        var normalized = spec.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized) ||
            normalized.StartsWith("." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            normalized.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            try
            {
                return Path.GetFullPath(Path.Combine(configDirectory, normalized));
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return CombinePathText(configDirectory, normalized);
            }
        }

        return spec;
    }

    internal static string CombinePathText(string baseDirectory, string path)
    {
        var normalizedPath = path.Replace('\\', '/');
        if (normalizedPath.StartsWith('/', StringComparison.Ordinal) ||
            normalizedPath.Length >= 2 && char.IsAsciiLetter(normalizedPath[0]) && normalizedPath[1] == ':')
        {
            return NormalizeAbsolutePattern(normalizedPath);
        }

        return NormalizeAbsolutePattern(baseDirectory.Replace('\\', '/') + "/" + normalizedPath);
    }

    private static IReadOnlyList<string> ReadExtends(JsonElement root)
    {
        if (!root.TryGetProperty("extends", out var extendsElement))
        {
            return [];
        }

        if (extendsElement.ValueKind == JsonValueKind.String)
        {
            var value = extendsElement.GetString();
            return string.IsNullOrEmpty(value) ? [] : [value];
        }

        if (extendsElement.ValueKind == JsonValueKind.Array)
        {
            return extendsElement.EnumerateArray()
                .Where(static item => item.ValueKind == JsonValueKind.String)
                .Select(static item => item.GetString())
                .Where(static item => !string.IsNullOrEmpty(item))
                .Select(static item => item!)
                .ToArray();
        }

        return [];
    }

    private static IReadOnlyList<string>? ReadNullableStringArray(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var element) || element.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return ReadStringArray(root, property);
    }

    private static IReadOnlyList<string> RebasePatterns(
        IReadOnlyList<string> patterns,
        string extendedDirectory,
        string currentDirectory)
    {
        var relative = Path.GetRelativePath(currentDirectory, extendedDirectory).Replace('\\', '/');
        var result = new List<string>(patterns.Count);
        foreach (var pattern in patterns)
        {
            if (pattern.StartsWith("${configDir}", StringComparison.OrdinalIgnoreCase) ||
                Path.IsPathRooted(pattern) ||
                (pattern.Length >= 2 && char.IsLetter(pattern[0]) && pattern[1] == ':'))
            {
                result.Add(pattern);
                continue;
            }

            var normalized = pattern.Replace('\\', '/');
            result.Add(relative == "."
                ? normalized
                : relative.TrimEnd('/') + "/" + normalized);
        }

        return result;
    }

    private static string? ResolveExtendsPath(string spec, string configDirectory)
    {
        var normalized = spec.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalized) ||
            normalized.StartsWith("." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            normalized.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            try
            {
                return ResolveConfigCandidate(Path.GetFullPath(Path.Combine(configDirectory, normalized)));
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }

        for (var directory = new DirectoryInfo(configDirectory); directory is not null; directory = directory.Parent)
        {
            var nodeModules = Path.Combine(directory.FullName, "node_modules");
            if (!Directory.Exists(nodeModules))
            {
                continue;
            }

            var candidate = Path.Combine(nodeModules, normalized);
            var resolved = ResolveConfigCandidate(candidate);
            if (resolved is not null)
            {
                return resolved;
            }

            resolved = ResolvePackageJsonExtends(candidate, normalized);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return null;
    }

    private static string? ResolveConfigCandidate(string candidate)
    {
        if (File.Exists(candidate))
        {
            return Path.GetFullPath(candidate);
        }

        if (!candidate.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && File.Exists(candidate + ".json"))
        {
            return Path.GetFullPath(candidate + ".json");
        }

        if (Directory.Exists(candidate))
        {
            var tsconfig = Path.Combine(candidate, "tsconfig.json");
            if (File.Exists(tsconfig))
            {
                return Path.GetFullPath(tsconfig);
            }
        }

        return null;
    }

    private static string? ResolvePackageJsonExtends(string candidate, string normalizedSpec)
    {
        var segments = normalizedSpec.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return null;
        }

        var packageSegmentCount = segments[0].StartsWith('@') ? 2 : 1;
        if (segments.Length < packageSegmentCount)
        {
            return null;
        }

        var packageDirectory = candidate;
        var subpathParts = segments.Skip(packageSegmentCount).ToArray();
        for (var index = segments.Length - 1; index >= packageSegmentCount; index--)
        {
            packageDirectory = Path.GetDirectoryName(packageDirectory)!;
        }

        var packageJsonPath = Path.Combine(packageDirectory, "package.json");
        if (!File.Exists(packageJsonPath))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(packageJsonPath), JsonOptions);
            var root = document.RootElement;
            var target = subpathParts.Length == 0 ? "." : "./" + string.Join('/', subpathParts);
            if (root.TryGetProperty("exports", out var exports))
            {
                if (exports.ValueKind == JsonValueKind.String && target == ".")
                {
                    return ResolveConfigCandidate(Path.GetFullPath(Path.Combine(packageDirectory, exports.GetString()!)));
                }

                if (exports.ValueKind == JsonValueKind.Object &&
                    exports.TryGetProperty(target, out var mapped) &&
                    mapped.ValueKind == JsonValueKind.String)
                {
                    return ResolveConfigCandidate(Path.GetFullPath(Path.Combine(packageDirectory, mapped.GetString()!)));
                }
            }

            if (subpathParts.Length == 0 &&
                root.TryGetProperty("tsconfig", out var tsconfig) &&
                tsconfig.ValueKind == JsonValueKind.String &&
                tsconfig.GetString() is { Length: > 0 } tsconfigPath)
            {
                return ResolveConfigCandidate(Path.GetFullPath(Path.Combine(packageDirectory, tsconfigPath)));
            }

            if (subpathParts.Length == 0 &&
                root.TryGetProperty("main", out var main) &&
                main.ValueKind == JsonValueKind.String)
            {
                return ResolveConfigCandidate(Path.GetFullPath(Path.Combine(packageDirectory, main.GetString()!)));
            }
        }
        catch (Exception exception) when (exception is JsonException or IOException or ArgumentException)
        {
            return null;
        }

        return null;
    }

    private static void ApplyCompilerOptions(
        CompilerOptions options,
        JsonElement compilerOptions,
        string directory,
        string projectDirectory)
    {
        ApplyEnumString(compilerOptions, "target", value => options.Target = value);
        ApplyEnumString(compilerOptions, "module", value => options.Module = value);
        ApplyEnumString(compilerOptions, "moduleResolution", value => options.ModuleResolution = value);
        ApplyEnumString(compilerOptions, "jsx", value => options.Jsx = value.ToLowerInvariant());
        ApplyNullableBoolean(compilerOptions, "strict", value => options.Strict = value);
        ApplyNullableBoolean(compilerOptions, "noImplicitAny", value => options.NoImplicitAny = value);
        ApplyNullableBoolean(compilerOptions, "strictNullChecks", value => options.StrictNullChecks = value);
        ApplyNullableBoolean(
            compilerOptions,
            "strictPropertyInitialization",
            value => options.StrictPropertyInitialization = value);
        ApplyNullableBoolean(compilerOptions, "noUncheckedIndexedAccess", value => options.NoUncheckedIndexedAccess = value);
        ApplyNullableBoolean(compilerOptions, "exactOptionalPropertyTypes", value => options.ExactOptionalPropertyTypes = value);
        ApplyNullableBoolean(compilerOptions, "noUncheckedSideEffectImports", value => options.NoUncheckedSideEffectImports = value);
        ApplyNullableBoolean(compilerOptions, "allowUnusedLabels", value => options.AllowUnusedLabels = value);
        ApplyNullableBoolean(compilerOptions, "allowUnreachableCode", value => options.AllowUnreachableCode = value);
        ApplyBoolean(compilerOptions, "noFallthroughCasesInSwitch", value => options.NoFallthroughCasesInSwitch = value);
        ApplyBoolean(compilerOptions, "erasableSyntaxOnly", value => options.ErasableSyntaxOnly = value);
        ApplyNullableBoolean(compilerOptions, "isolatedModules", value => options.IsolatedModules = value);
        ApplyNullableBoolean(compilerOptions, "verbatimModuleSyntax", value => options.VerbatimModuleSyntax = value);
        ApplyNullableBoolean(compilerOptions, "allowSyntheticDefaultImports", value => options.AllowSyntheticDefaultImports = value);
        ApplyNullableBoolean(compilerOptions, "esModuleInterop", value => options.EsModuleInterop = value);
        ApplyNullableBoolean(compilerOptions, "useDefineForClassFields", value => options.UseDefineForClassFields = value);
        ApplyNullableBoolean(compilerOptions, "experimentalDecorators", value => options.ExperimentalDecorators = value);
        ApplyNullableBoolean(compilerOptions, "emitDecoratorMetadata", value => options.EmitDecoratorMetadata = value);
        ApplyNullableBoolean(compilerOptions, "resolveJsonModule", value => options.ResolveJsonModule = value);
        ApplyNullableBoolean(compilerOptions, "resolvePackageJsonExports", value => options.ResolvePackageJsonExports = value);
        ApplyNullableBoolean(compilerOptions, "resolvePackageJsonImports", value => options.ResolvePackageJsonImports = value);
        ApplyNullableBoolean(compilerOptions, "preserveConstEnums", value => options.PreserveConstEnums = value);
        ApplyNullableBoolean(compilerOptions, "composite", value => options.Composite = value);
        ApplyBoolean(compilerOptions, "skipLibCheck", value => options.SkipLibCheck = value);
        ApplyBoolean(compilerOptions, "skipDefaultLibCheck", value => options.SkipDefaultLibCheck = value);
        ApplyBoolean(compilerOptions, "allowJs", value => options.AllowJs = value);
        ApplyBoolean(compilerOptions, "noLib", value => options.NoLib = value);
        ApplyBoolean(compilerOptions, "declaration", value => options.Declaration = value);
        ApplyBoolean(compilerOptions, "declarationMap", value => options.DeclarationMap = value);
        ApplyBoolean(compilerOptions, "emitDeclarationOnly", value => options.EmitDeclarationOnly = value);
        ApplyBoolean(compilerOptions, "sourceMap", value => options.SourceMap = value);
        ApplyBoolean(compilerOptions, "inlineSourceMap", value => options.InlineSourceMap = value);
        ApplyBoolean(compilerOptions, "inlineSources", value => options.InlineSources = value);
        ApplyBoolean(compilerOptions, "removeComments", value => options.RemoveComments = value);
        ApplyBoolean(compilerOptions, "emitBOM", value => options.EmitBOM = value);
        ApplyBoolean(compilerOptions, "noEmit", value => options.NoEmit = value);
        ApplyBoolean(compilerOptions, "noEmitOnError", value => options.NoEmitOnError = value);
        ApplyBoolean(compilerOptions, "noCheck", value => options.NoCheck = value);
        ApplyBoolean(compilerOptions, "noResolve", value => options.NoResolve = value);
        ApplyBoolean(compilerOptions, "noEmitHelpers", value => options.NoEmitHelpers = value);
        ApplyBoolean(compilerOptions, "noImplicitReturns", value => options.NoImplicitReturns = value);
        ApplyBoolean(compilerOptions, "noUnusedLocals", value => options.NoUnusedLocals = value);
        ApplyBoolean(compilerOptions, "importHelpers", value => options.ImportHelpers = value);
        ApplyBoolean(compilerOptions, "allowImportingTsExtensions", value => options.AllowImportingTsExtensions = value);
        ApplyBoolean(compilerOptions, "rewriteRelativeImportExtensions", value => options.RewriteRelativeImportExtensions = value);
        ApplyString(compilerOptions, "jsxFactory", value => options.JsxFactory = value);
        ApplyString(compilerOptions, "jsxFragmentFactory", value => options.JsxFragmentFactory = value);
        ApplyString(compilerOptions, "jsxImportSource", value => options.JsxImportSource = value);
        ApplyString(compilerOptions, "reactNamespace", value => options.ReactNamespace = value);
        ApplyString(compilerOptions, "sourceRoot", value => options.SourceRoot = value);
        ApplyString(compilerOptions, "mapRoot", value => options.MapRoot = value);
        ApplyEnumString(compilerOptions, "newLine", value => options.NewLine = value);
        ApplyStringArray(compilerOptions, "lib", value => options.Lib = value);
        ApplyStringArray(compilerOptions, "customConditions", value => options.CustomConditions = value);
        ApplyStringArray(compilerOptions, "moduleSuffixes", value => options.ModuleSuffixes = value);
        ApplyStringArray(
            compilerOptions,
            "types",
            value => options.Types = value.Where(static item => !string.IsNullOrEmpty(item)).ToArray());
        ApplyPathStringArray(compilerOptions, "typeRoots", directory, projectDirectory, value => options.TypeRoots = value);
        ApplyPathStringArray(compilerOptions, "rootDirs", directory, projectDirectory, value => options.RootDirs = value);
        ApplyPathString(compilerOptions, "rootDir", directory, projectDirectory, value => options.RootDir = value);
        ApplyPathString(compilerOptions, "outDir", directory, projectDirectory, value => options.OutDir = value);
        ApplyPathString(compilerOptions, "declarationDir", directory, projectDirectory, value => options.DeclarationDir = value);
        ApplyPathString(compilerOptions, "baseUrl", directory, projectDirectory, value => options.BaseUrl = value);

        if (compilerOptions.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.Object)
        {
            options.Paths = ReadPaths(compilerOptions, projectDirectory);
            options.PathsBasePath = directory;
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadPaths(
        JsonElement compilerOptions,
        string projectDirectory)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (!compilerOptions.TryGetProperty("paths", out var paths) || paths.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var property in paths.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var targets = property.Value.EnumerateArray()
                .Where(static item => item.ValueKind == JsonValueKind.String)
                .Select(item => ExpandConfigDirTemplate(item.GetString()!, projectDirectory))
                .ToArray();
            if (targets.Length > 0)
            {
                result[property.Name] = targets;
            }
        }

        return result;
    }

    private static string ExpandConfigDirTemplate(string value, string projectDirectory)
    {
        if (!value.StartsWith("${configDir}", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        var substituted = value.StartsWith("${configDir}", StringComparison.Ordinal)
            ? "./" + value[12..]
            : value;
        return Path.Combine(projectDirectory, substituted.Replace('/', Path.DirectorySeparatorChar));
    }

    private static void ApplyString(JsonElement element, string property, Action<string> apply)
    {
        if (element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String)
        {
            apply(value.GetString()!);
        }
    }

    private static void ApplyEnumString(JsonElement element, string property, Action<string> apply)
    {
        if (element.TryGetProperty(property, out var value) &&
            value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString()!;
            if (CompilerOptionSchema.IsAllowedEnumValue(property, text))
            {
                apply(text);
            }
        }
    }

    private static void ApplyPathString(
        JsonElement element,
        string property,
        string directory,
        string projectDirectory,
        Action<string> apply)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return;
        }

        apply(ResolvePathString(value.GetString()!, directory, projectDirectory));
    }

    private static void ApplyPathStringArray(
        JsonElement element,
        string property,
        string directory,
        string projectDirectory,
        Action<IReadOnlyList<string>> apply)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var paths = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                paths.Add(ResolvePathString(item.GetString()!, directory, projectDirectory));
            }
        }

        apply(paths);
    }

    private static string ResolvePathString(string raw, string directory, string projectDirectory)
    {
        try
        {
            if (raw.StartsWith("${configDir}", StringComparison.OrdinalIgnoreCase))
            {
                var substituted = raw.StartsWith("${configDir}", StringComparison.Ordinal)
                    ? "./" + raw[12..]
                    : raw;
                return Path.GetFullPath(
                    Path.Combine(projectDirectory, substituted.Replace('/', Path.DirectorySeparatorChar)));
            }

            return Path.GetFullPath(Path.Combine(directory, raw.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (ArgumentException) when (raw.IndexOf('\0') >= 0)
        {
            // A JSON-escaped NUL is valid config text. Keep the decoded option value in the
            // same absolute textual shape as Path.GetFullPath without routing it through the
            // OS path parser; later phases decide whether the path needs to be materialized.
            return CombinePathText(directory, raw);
        }
    }

    private static void ApplyNullableBoolean(JsonElement element, string property, Action<bool> apply)
    {
        if (element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            apply(value.GetBoolean());
        }
    }

    private static void ApplyBoolean(JsonElement element, string property, Action<bool> apply) =>
        ApplyNullableBoolean(element, property, apply);

    private static void ApplyStringArray(JsonElement element, string property, Action<IReadOnlyList<string>> apply)
    {
        if (element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array)
        {
            apply(ReadStringArray(element, property));
        }
    }

    private static bool IsWhitespaceOnly(ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            if (!IsJsonWhitespace(value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsJsonWhitespace(byte value) =>
        value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static bool TryFindTopLevelPropertyValueSpan(
        ReadOnlySpan<byte> bytes,
        string propertyName,
        out TextSpan span)
    {
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        var rootDepth = -1;
        while (reader.Read())
        {
            if (rootDepth < 0 && reader.TokenType == JsonTokenType.StartObject)
            {
                rootDepth = reader.CurrentDepth;
                continue;
            }

            if (rootDepth >= 0 &&
                reader.CurrentDepth == rootDepth + 1 &&
                reader.TokenType == JsonTokenType.PropertyName &&
                reader.GetString() == propertyName &&
                reader.Read())
            {
                span = new TextSpan((int)reader.TokenStartIndex, 1);
                return true;
            }
        }

        span = default;
        return false;
    }

    private static IReadOnlyList<string>? ValidateFileSpecs(
        JsonElement root,
        ReadOnlySpan<byte> sourceBytes,
        string configPath,
        string propertyName,
        bool disallowTrailingRecursion,
        List<Diagnostic> diagnostics)
    {
        if (!root.TryGetProperty(propertyName, out var element) ||
            element.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        // Provenance: pinned typescript-go internal/tsoptions/tsconfigparsing.go
        // validateSpecs / specToDiagnostic. Invalid specs are diagnosed and removed before
        // discovery so they cannot be normalized into valid recursive globs.
        var spans = ReadTopLevelStringArrayElementSpans(sourceBytes, propertyName);
        var spanIndex = 0;
        var valid = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var spec = item.GetString() ?? string.Empty;
            var span = spanIndex < spans.Count ? spans[spanIndex].Span : default;
            spanIndex++;
            int? diagnosticCode = null;
            if (disallowTrailingRecursion && InvalidTrailingRecursion(spec))
            {
                diagnosticCode = 5010;
            }
            else if (InvalidDotDotAfterRecursiveWildcard(spec))
            {
                diagnosticCode = 5065;
            }

            if (diagnosticCode is { } code)
            {
                diagnostics.Add(new Diagnostic(
                    configPath,
                    span,
                    DiagnosticSeverity.Error,
                    code,
                    DiagnosticMessages.Format(code, spec)));
            }
            else
            {
                valid.Add(spec);
            }
        }

        return valid;
    }

    private static bool InvalidTrailingRecursion(string spec)
    {
        var trimmed = spec.EndsWith('/') ? spec[..^1] : spec;
        return trimmed == "**" || trimmed.EndsWith("/**", StringComparison.Ordinal);
    }

    private static bool InvalidDotDotAfterRecursiveWildcard(string spec)
    {
        var wildcardIndex = spec.StartsWith("**/", StringComparison.Ordinal)
            ? 0
            : spec.IndexOf("/**/", StringComparison.Ordinal);
        if (wildcardIndex < 0)
        {
            return false;
        }

        var lastDotIndex = -1;
        for (var index = spec.Length - 4; index >= 0; index--)
        {
            if (spec[index] == '/' &&
                spec[index + 1] == '.' &&
                spec[index + 2] == '.' &&
                spec[index + 3] == '/')
            {
                lastDotIndex = index;
                break;
            }
        }

        if (spec.EndsWith("/..", StringComparison.Ordinal))
        {
            lastDotIndex = spec.Length;
        }

        return lastDotIndex > wildcardIndex;
    }

    private static List<(string Value, TextSpan Span)> ReadTopLevelStringArrayElementSpans(
        ReadOnlySpan<byte> bytes,
        string propertyName)
    {
        var result = new List<(string Value, TextSpan Span)>();
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        var rootDepth = -1;
        var inTargetArray = false;
        var arrayDepth = -1;
        while (reader.Read())
        {
            if (rootDepth < 0 && reader.TokenType == JsonTokenType.StartObject)
            {
                rootDepth = reader.CurrentDepth;
                continue;
            }

            if (!inTargetArray)
            {
                if (rootDepth >= 0 &&
                    reader.CurrentDepth == rootDepth + 1 &&
                    reader.TokenType == JsonTokenType.PropertyName &&
                    reader.GetString() == propertyName &&
                    reader.Read() &&
                    reader.TokenType == JsonTokenType.StartArray)
                {
                    inTargetArray = true;
                    arrayDepth = reader.CurrentDepth;
                }

                continue;
            }

            if (reader.TokenType == JsonTokenType.EndArray && reader.CurrentDepth == arrayDepth)
            {
                break;
            }

            if (reader.TokenType == JsonTokenType.String && reader.CurrentDepth == arrayDepth + 1)
            {
                var start = (int)reader.TokenStartIndex;
                var length = Math.Max(0, (int)reader.BytesConsumed - start);
                result.Add((reader.GetString() ?? string.Empty, new TextSpan(start, length)));
            }
        }

        return result;
    }
}
