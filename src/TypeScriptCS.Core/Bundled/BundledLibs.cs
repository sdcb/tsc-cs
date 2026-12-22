using System.Collections.Frozen;
using System.Reflection;
using TypeScriptCS.Text;

namespace TypeScriptCS.Bundled;

/// <summary>Provides the standard-library declaration files bundled with the pinned TypeScript oracle.</summary>
public static class BundledLibs
{
    private const string Prefix = "TypeScriptCS.BundledLibs.";
    private static readonly Assembly Assembly = typeof(BundledLibs).Assembly;
    private static readonly FrozenDictionary<string, string> Resources = Assembly.GetManifestResourceNames()
        .Where(static name => name.StartsWith(Prefix, StringComparison.Ordinal))
        .ToFrozenDictionary(
            static name => name[Prefix.Length..],
            static name => name,
            StringComparer.OrdinalIgnoreCase);

    public static int Count => Resources.Count;

    public static IReadOnlyList<string> Names { get; } = Resources.Keys.Order(StringComparer.Ordinal).ToArray();

    public static bool Contains(string fileName) => Resources.ContainsKey(Normalize(fileName));

    public static byte[] GetBytes(string fileName)
    {
        var resourceName = Resources.TryGetValue(Normalize(fileName), out var found)
            ? found
            : throw new FileNotFoundException($"Bundled library '{fileName}' was not found.", fileName);
        using var stream = Assembly.GetManifestResourceStream(resourceName) ?? throw new InvalidOperationException($"Missing embedded resource '{resourceName}'.");
        using var memory = new MemoryStream(checked((int)stream.Length));
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    public static SourceText GetSourceText(string fileName) => SourceText.FromString(System.Text.Encoding.UTF8.GetString(GetBytes(fileName)), $"<bundled>/{Normalize(fileName)}");

    private static string Normalize(string fileName)
    {
        var normalized = fileName.Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        if (slash >= 0)
        {
            normalized = normalized[(slash + 1)..];
        }

        return normalized.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ? normalized : normalized + ".d.ts";
    }
}
