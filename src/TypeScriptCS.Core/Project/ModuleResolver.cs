namespace TypeScriptCS.Project;

public sealed record ResolvedModule(string FilePath, bool IsDeclarationFile, bool MappedFromJavaScript);

/// <summary>Resolves relative TypeScript module specifiers using the compiler's supported source extensions.</summary>
public sealed class ModuleResolver
{
    // Extension precedence mirrors internal/module/resolver.go tryAddingExtensions in the
    // pinned typescript-go oracle.
    private static readonly string[] ExtensionlessTypeScriptExtensions = [".ts", ".tsx", ".d.ts"];

    private static readonly string[] TypeScriptExtensions =
    [
        ".ts",
        ".tsx",
        ".d.ts",
        ".mts",
        ".cts",
        ".d.mts",
        ".d.cts",
    ];

    public static ModuleResolver Default { get; } = new();

    public ResolvedModule? Resolve(string containingFile, string specifier)
    {
        if (!IsRelativeSpecifier(specifier))
        {
            return null;
        }

        string basePath;
        try
        {
            var containingDirectory = Path.GetDirectoryName(Path.GetFullPath(containingFile));
            if (containingDirectory is null)
            {
                return null;
            }

            var normalizedSpecifier = specifier.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            basePath = Path.GetFullPath(Path.Combine(containingDirectory, normalizedSpecifier));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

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
            }

            return null;
        }

        var exact = TryFile(basePath, mappedFromJavaScript: false);
        if (exact is not null)
        {
            return exact;
        }

        foreach (var candidateExtension in ExtensionlessTypeScriptExtensions)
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

        foreach (var candidateExtension in ExtensionlessTypeScriptExtensions)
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
}
