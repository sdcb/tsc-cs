using System.Text.Json;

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
        public IReadOnlyList<string>? Include { get; init; }
        public IReadOnlyList<string>? Exclude { get; init; }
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
            var chain = string.Join(" -> ", resolutionStack.Append(canonical));
            throw new IOException($"Circularity detected while resolving configuration: {chain}");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllBytes(fullPath), JsonOptions);
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            throw new IOException($"Unable to read tsconfig '{fullPath}': {exception.Message}", exception);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new IOException($"Configuration '{fullPath}' must contain a JSON object.");
            }

            var directory = Path.GetDirectoryName(fullPath)!;
            var layers = new List<ConfigOptionLayer>();
            IReadOnlyList<string>? inheritedFiles = null;
            IReadOnlyList<string>? inheritedInclude = null;
            IReadOnlyList<string>? inheritedExclude = null;

            var nextStack = new List<string>(resolutionStack) { canonical };
            foreach (var extendsSpec in ReadExtends(root))
            {
                var extendedPath = ResolveExtendsPath(extendsSpec, directory)
                    ?? throw new IOException($"File '{extendsSpec}' not found while extending '{fullPath}'.");
                var extended = LoadEffectiveConfig(extendedPath, projectDirectory, nextStack);
                layers.AddRange(extended.OptionLayers);
                if (extended.Files is not null)
                {
                    inheritedFiles = RebasePatterns(extended.Files, extended.Directory, directory);
                }

                if (extended.Include is not null)
                {
                    inheritedInclude = RebasePatterns(extended.Include, extended.Directory, directory);
                }

                if (extended.Exclude is not null)
                {
                    inheritedExclude = RebasePatterns(extended.Exclude, extended.Directory, directory);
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
            if (ownFiles is not null)
            {
                inheritedFiles = ownFiles;
            }

            var ownInclude = ReadNullableStringArray(root, "include");
            if (ownInclude is not null)
            {
                inheritedInclude = ownInclude;
            }

            var ownExclude = ReadNullableStringArray(root, "exclude");
            if (ownExclude is not null)
            {
                inheritedExclude = ownExclude;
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
                Include = inheritedInclude,
                Exclude = inheritedExclude,
            };
        }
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
            return ResolveConfigCandidate(Path.GetFullPath(Path.Combine(configDirectory, normalized)));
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
        ApplyString(compilerOptions, "target", value => options.Target = value);
        ApplyString(compilerOptions, "module", value => options.Module = value);
        ApplyString(compilerOptions, "moduleResolution", value => options.ModuleResolution = value);
        ApplyString(compilerOptions, "jsx", value => options.Jsx = value.ToLowerInvariant());
        ApplyNullableBoolean(compilerOptions, "strict", value => options.Strict = value);
        ApplyNullableBoolean(compilerOptions, "strictNullChecks", value => options.StrictNullChecks = value);
        ApplyNullableBoolean(compilerOptions, "noUncheckedIndexedAccess", value => options.NoUncheckedIndexedAccess = value);
        ApplyNullableBoolean(compilerOptions, "exactOptionalPropertyTypes", value => options.ExactOptionalPropertyTypes = value);
        ApplyNullableBoolean(compilerOptions, "noUncheckedSideEffectImports", value => options.NoUncheckedSideEffectImports = value);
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
        ApplyBoolean(compilerOptions, "noLib", value => options.NoLib = value);
        ApplyBoolean(compilerOptions, "declaration", value => options.Declaration = value);
        ApplyBoolean(compilerOptions, "declarationMap", value => options.DeclarationMap = value);
        ApplyBoolean(compilerOptions, "emitDeclarationOnly", value => options.EmitDeclarationOnly = value);
        ApplyBoolean(compilerOptions, "sourceMap", value => options.SourceMap = value);
        ApplyBoolean(compilerOptions, "inlineSourceMap", value => options.InlineSourceMap = value);
        ApplyBoolean(compilerOptions, "inlineSources", value => options.InlineSources = value);
        ApplyBoolean(compilerOptions, "noEmit", value => options.NoEmit = value);
        ApplyBoolean(compilerOptions, "noEmitOnError", value => options.NoEmitOnError = value);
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
        ApplyStringArray(compilerOptions, "lib", value => options.Lib = value);
        ApplyStringArray(compilerOptions, "customConditions", value => options.CustomConditions = value);
        ApplyStringArray(
            compilerOptions,
            "types",
            value => options.Types = value.Where(static item => !string.IsNullOrEmpty(item)).ToArray());
        ApplyPathStringArray(compilerOptions, "typeRoots", directory, projectDirectory, value => options.TypeRoots = value);
        ApplyPathString(compilerOptions, "rootDir", directory, projectDirectory, value => options.RootDir = value);
        ApplyPathString(compilerOptions, "outDir", directory, projectDirectory, value => options.OutDir = value);
        ApplyPathString(compilerOptions, "declarationDir", directory, projectDirectory, value => options.DeclarationDir = value);
        ApplyPathString(compilerOptions, "baseUrl", directory, projectDirectory, value => options.BaseUrl = value);

        if (compilerOptions.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.Object)
        {
            options.Paths = ReadPaths(compilerOptions);
            options.PathsBasePath = directory;
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadPaths(JsonElement compilerOptions)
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
                .Select(static item => item.GetString()!)
                .ToArray();
            if (targets.Length > 0)
            {
                result[property.Name] = targets;
            }
        }

        return result;
    }

    private static void ApplyString(JsonElement element, string property, Action<string> apply)
    {
        if (element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String)
        {
            apply(value.GetString()!);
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
        if (raw.StartsWith("${configDir}", StringComparison.OrdinalIgnoreCase))
        {
            var suffix = raw[12..].TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar);
            return Path.GetFullPath(Path.Combine(projectDirectory, suffix));
        }

        return Path.GetFullPath(Path.Combine(directory, raw.Replace('/', Path.DirectorySeparatorChar)));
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
}
