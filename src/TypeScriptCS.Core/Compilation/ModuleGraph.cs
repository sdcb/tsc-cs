using System.Text;
using System.Text.RegularExpressions;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Compilation;

internal sealed class ModuleGraph
{
    private static readonly Regex ReferencePathPattern = new(
        "^\\s*///\\s*<reference\\s+path\\s*=\\s*(['\"])(?<path>[^'\"]+)\\1\\s*/>",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static readonly Regex ReferenceLibPattern = new(
        "^\\s*///\\s*<reference\\s+lib\\s*=\\s*(['\"])(?<lib>[^'\"]+)\\1[^>]*/>",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private ModuleGraph(ModuleLinkContext context)
    {
        Context = context;
    }

    public ModuleLinkContext Context { get; }

    public IReadOnlyList<SourceModule> Modules => Context.Modules;

    public static ModuleGraph Build(CompilerProject project, ModuleResolver resolver)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var modules = new Dictionary<string, SourceModule>(comparer);
        var orderedModules = new List<SourceModule>();
        var queued = new HashSet<string>(comparer);
        var queue = new Queue<string>();

        foreach (var sourceFile in project.SourceFiles)
        {
            var fullPath = Path.GetFullPath(sourceFile);
            if (queued.Add(fullPath))
            {
                queue.Enqueue(fullPath);
            }
        }

        while (queue.Count > 0)
        {
            var filePath = queue.Dequeue();
            if (modules.ContainsKey(filePath))
            {
                continue;
            }

            var isJson = filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            var source = isJson
                ? SourceText.FromString("export {};\n", filePath)
                : SourceText.FromFile(filePath);
            var diagnostics = new DiagnosticBag();
            var syntax = Parser.ParseSourceFile(source, diagnostics);
            var module = new SourceModule(filePath, source, syntax, diagnostics)
            {
                ImpliedNodeFormat = resolver.GetFileModuleFormat(filePath),
                IsJsonFile = isJson,
            };
            modules[filePath] = module;
            orderedModules.Add(module);

            if (isJson)
            {
                continue;
            }

            foreach (Match match in ReferencePathPattern.Matches(source.ToString(new TextSpan(0, source.Length))))
            {
                var directory = Path.GetDirectoryName(filePath);
                if (string.IsNullOrEmpty(directory))
                {
                    continue;
                }

                var referencedPath = Path.GetFullPath(Path.Combine(
                    directory,
                    match.Groups["path"].Value.Replace('/', Path.DirectorySeparatorChar)));
                if (File.Exists(referencedPath) && queued.Add(referencedPath))
                {
                    queue.Enqueue(referencedPath);
                }
            }

            foreach (var statement in syntax.Statements)
            {
                var rawSpecifier = statement switch
                {
                    ImportDeclarationSyntax import => import.ModuleSpecifier,
                    ImportEqualsDeclarationSyntax { ModuleReference: ExternalModuleReferenceSyntax { Expression: LiteralExpressionSyntax literal } } => literal.Text,
                    ExportDeclarationSyntax { ModuleSpecifier: not null } export => export.ModuleSpecifier,
                    _ => null,
                };
                if (rawSpecifier is null)
                {
                    continue;
                }

                var specifier = Unquote(rawSpecifier);
                var resolution = resolver.Resolve(filePath, specifier);
                var edge = new ModuleEdge(
                    statement,
                    rawSpecifier,
                    specifier,
                    FindSpecifierSpan(statement, rawSpecifier),
                    resolution,
                    statement is ImportDeclarationSyntax or ImportEqualsDeclarationSyntax);
                module.Edges[statement] = edge;

                if (resolution is not null && queued.Add(resolution.FilePath))
                {
                    queue.Enqueue(resolution.FilePath);
                }
            }
        }

        return new ModuleGraph(new ModuleLinkContext(orderedModules, project.Options));
    }

    internal static TextSpan FindSpecifierSpan(StatementSyntax statement, string rawSpecifier)
    {
        // SourceText spans and scanner tokens are UTF-8 byte offsets. Search the raw statement
        // bytes instead of mixing decoded UTF-16 string indices into a byte-based TextSpan.
        var needle = Encoding.UTF8.GetBytes(rawSpecifier);
        var relativeOffset = statement.Source.Slice(statement.Span).LastIndexOf(needle);
        return relativeOffset >= 0
            ? new TextSpan(statement.Span.Start + relativeOffset, needle.Length)
            : statement.Span;
    }

    internal static string Unquote(string value) =>
        value.Length >= 2 && (value[0] == '\'' || value[0] == '"') && value[^1] == value[0]
            ? value[1..^1]
            : value;

    internal static IReadOnlyList<string> GetReferencedLibraries(IEnumerable<SourceModule> modules)
    {
        var libraries = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var module in modules)
        {
            var text = module.Source.ToString(new TextSpan(0, module.Source.Length));
            foreach (Match match in ReferenceLibPattern.Matches(text))
            {
                var name = match.Groups["lib"].Value;
                if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                {
                    libraries.Add(name);
                }
            }
        }

        return libraries;
    }
}
