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
        var configPath = System.IO.Directory.Exists(fullPath) ? Path.Combine(fullPath, "tsconfig.json") : fullPath;
        if (!File.Exists(configPath))
        {
            throw new FileNotFoundException($"Cannot find a tsconfig file at '{configPath}'.", configPath);
        }

        var projectDirectory = Path.GetDirectoryName(configPath)!;
        using var document = JsonDocument.Parse(File.ReadAllBytes(configPath), JsonOptions);
        var root = document.RootElement;
        var options = ParseCompilerOptions(root, projectDirectory);
        var include = ReadStringArray(root, "include");
        var exclude = ReadStringArray(root, "exclude");
        var files = ReadStringArray(root, "files");
        var sourceFiles = files.Count > 0
            ? files.Select(file => Path.GetFullPath(Path.Combine(projectDirectory, file))).Where(File.Exists).Order(StringComparer.Ordinal).ToArray()
            : DiscoverSourceFiles(projectDirectory, include, exclude, options);

        return new CompilerProject
        {
            ConfigPath = configPath,
            Directory = projectDirectory,
            Options = options,
            SourceFiles = sourceFiles,
        };
    }

    private static CompilerOptions ParseCompilerOptions(JsonElement root, string projectDirectory)
    {
        var options = new CompilerOptions { ConfigDirectory = projectDirectory };
        if (!root.TryGetProperty("compilerOptions", out var compilerOptions) || compilerOptions.ValueKind != JsonValueKind.Object)
        {
            return options;
        }

        if (ReadOptionalString(compilerOptions, "target") is { } target)
        {
            options.Target = target;
        }

        if (ReadOptionalString(compilerOptions, "module") is { } module)
        {
            options.Module = module;
        }

        if (ReadOptionalString(compilerOptions, "moduleResolution") is { } moduleResolution)
        {
            options.ModuleResolution = moduleResolution;
        }

        options.Strict = ReadOptionalBoolean(compilerOptions, "strict");
        options.StrictNullChecks = ReadOptionalBoolean(compilerOptions, "strictNullChecks");
        options.ExactOptionalPropertyTypes = ReadOptionalBoolean(compilerOptions, "exactOptionalPropertyTypes");
        options.NoUncheckedSideEffectImports = ReadOptionalBoolean(compilerOptions, "noUncheckedSideEffectImports");
        options.IsolatedModules = ReadOptionalBoolean(compilerOptions, "isolatedModules");
        options.VerbatimModuleSyntax = ReadOptionalBoolean(compilerOptions, "verbatimModuleSyntax");
        options.AllowSyntheticDefaultImports = ReadOptionalBoolean(compilerOptions, "allowSyntheticDefaultImports");
        options.EsModuleInterop = ReadOptionalBoolean(compilerOptions, "esModuleInterop");
        options.UseDefineForClassFields = ReadOptionalBoolean(compilerOptions, "useDefineForClassFields");
        options.ExperimentalDecorators = ReadOptionalBoolean(compilerOptions, "experimentalDecorators");
        options.EmitDecoratorMetadata = ReadOptionalBoolean(compilerOptions, "emitDecoratorMetadata");
        options.ResolveJsonModule = ReadOptionalBoolean(compilerOptions, "resolveJsonModule");
        options.ResolvePackageJsonExports = ReadOptionalBoolean(compilerOptions, "resolvePackageJsonExports");
        options.ResolvePackageJsonImports = ReadOptionalBoolean(compilerOptions, "resolvePackageJsonImports");
        options.PreserveConstEnums = ReadOptionalBoolean(compilerOptions, "preserveConstEnums");
        options.Composite = ReadOptionalBoolean(compilerOptions, "composite");
        options.CustomConditions = ReadStringArray(compilerOptions, "customConditions");
        options.SkipLibCheck = ReadBoolean(compilerOptions, "skipLibCheck", options.SkipLibCheck);
        options.NoLib = ReadBoolean(compilerOptions, "noLib", options.NoLib);
        options.Declaration = ReadBoolean(compilerOptions, "declaration", options.Declaration);
        options.DeclarationMap = ReadBoolean(compilerOptions, "declarationMap", options.DeclarationMap);
        options.EmitDeclarationOnly = ReadBoolean(compilerOptions, "emitDeclarationOnly", options.EmitDeclarationOnly);
        options.SourceMap = ReadBoolean(compilerOptions, "sourceMap", options.SourceMap);
        options.InlineSourceMap = ReadBoolean(compilerOptions, "inlineSourceMap", options.InlineSourceMap);
        options.InlineSources = ReadBoolean(compilerOptions, "inlineSources", options.InlineSources);
        options.SourceRoot = ReadOptionalString(compilerOptions, "sourceRoot");
        options.MapRoot = ReadOptionalString(compilerOptions, "mapRoot");
        options.NoEmit = ReadBoolean(compilerOptions, "noEmit", options.NoEmit);
        options.NoEmitOnError = ReadBoolean(compilerOptions, "noEmitOnError", options.NoEmitOnError);
        options.NoEmitHelpers = ReadBoolean(compilerOptions, "noEmitHelpers", options.NoEmitHelpers);
        if (ReadOptionalString(compilerOptions, "jsx") is { } jsx)
        {
            options.Jsx = jsx.ToLowerInvariant();
        }

        options.JsxFactory = ReadString(compilerOptions, "jsxFactory", options.JsxFactory);
        options.JsxFragmentFactory = ReadString(compilerOptions, "jsxFragmentFactory", options.JsxFragmentFactory);
        options.JsxImportSource = ReadString(compilerOptions, "jsxImportSource", options.JsxImportSource);
        options.ReactNamespace = ReadString(compilerOptions, "reactNamespace", options.ReactNamespace);
        options.Lib = ReadStringArray(compilerOptions, "lib");
        var rootDir = ReadOptionalString(compilerOptions, "rootDir");
        var outDir = ReadOptionalString(compilerOptions, "outDir");
        options.RootDir = rootDir is null ? null : Path.GetFullPath(Path.Combine(projectDirectory, rootDir));
        options.OutDir = outDir is null ? null : Path.GetFullPath(Path.Combine(projectDirectory, outDir));
        var baseUrl = ReadOptionalString(compilerOptions, "baseUrl");
        options.BaseUrl = baseUrl is null ? null : Path.GetFullPath(Path.Combine(projectDirectory, baseUrl));
        options.Paths = ReadPaths(compilerOptions, projectDirectory);
        return options;
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadPaths(JsonElement compilerOptions, string projectDirectory)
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

    private static IReadOnlyList<string> DiscoverSourceFiles(string projectDirectory, IReadOnlyList<string> include, IReadOnlyList<string> exclude, CompilerOptions options)
    {
        var includePatterns = include.Count == 0 ? new[] { "**/*" } : include.Select(static item => item.Replace('\\', '/')).ToArray();
        var excludePatterns = exclude.Select(static item => item.Replace('\\', '/')).ToList();
        excludePatterns.Add("**/node_modules/**");
        excludePatterns.Add("**/bin/**");
        excludePatterns.Add("**/obj/**");
        excludePatterns.Add("**/.git/**");
        if (options.OutDir is not null && options.OutDir.StartsWith(projectDirectory, StringComparison.OrdinalIgnoreCase))
        {
            var relativeOut = Path.GetRelativePath(projectDirectory, options.OutDir).Replace('\\', '/').TrimEnd('/');
            excludePatterns.Add(relativeOut + "/**");
        }

        var includes = includePatterns.Select(GlobToRegex).ToArray();
        var excludes = excludePatterns.Select(GlobToRegex).ToArray();
        var files = new List<string>();
        foreach (var file in Directory.EnumerateFiles(projectDirectory, "*", SearchOption.AllDirectories))
        {
            if ((!file.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) &&
                 !file.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) &&
                 !file.EndsWith(".mts", StringComparison.OrdinalIgnoreCase) &&
                 !file.EndsWith(".cts", StringComparison.OrdinalIgnoreCase)) ||
                file.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
                file.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
                file.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = Path.GetRelativePath(projectDirectory, file).Replace('\\', '/');
            if (includes.Any(regex => regex.IsMatch(relative)) && !excludes.Any(regex => regex.IsMatch(relative)))
            {
                files.Add(Path.GetFullPath(file));
            }
        }

        files.Sort(StringComparer.Ordinal);
        return files;
    }

    private static Regex GlobToRegex(string pattern)
    {
        var normalized = pattern.StartsWith("./", StringComparison.Ordinal) ? pattern[2..] : pattern.TrimStart('/');
        var builder = new System.Text.StringBuilder("^");
        for (var i = 0; i < normalized.Length; i++)
        {
            var current = normalized[i];
            if (current == '*' && i + 1 < normalized.Length && normalized[i + 1] == '*')
            {
                i++;
                if (i + 1 < normalized.Length && normalized[i + 1] == '/')
                {
                    i++;
                    builder.Append("(?:.*/)?");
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

        builder.Append('$');
        return new Regex(builder.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }

    private static string ReadString(JsonElement element, string property, string fallback) => ReadOptionalString(element, property) ?? fallback;

    private static string? ReadOptionalString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool ReadBoolean(JsonElement element, string property, bool fallback) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;

    private static bool? ReadOptionalBoolean(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    private static IReadOnlyList<string> ReadStringArray(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return value.EnumerateArray().Where(static item => item.ValueKind == JsonValueKind.String).Select(static item => item.GetString()!).ToArray();
    }
}
