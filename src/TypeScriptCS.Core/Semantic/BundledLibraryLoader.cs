using System.Text;
using System.Text.RegularExpressions;
using TypeScriptCS.Bundled;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

/// <summary>
/// Loads pinned standard-library declaration files only when a source file actually references a
/// global that is not otherwise bound. This keeps projects that do not touch the library surface
/// on the fast path while still allowing selected declarations to participate in checking.
/// </summary>
internal sealed class BundledLibraryLoader(CompilerOptions options)
{
    internal CompilerOptions Options => options;

    private static readonly Regex ReferenceLibPattern = new(
        "///\\s*<reference\\s+lib\\s*=\\s*\"(?<name>[^\"]+)\"\\s*/>",
        RegexOptions.CultureInvariant);

    private static readonly Regex DeclarationPattern = new(
        "(?m)^\\s*(?:declare\\s+)?(?:interface|type|function|var|let|const|class|enum|namespace|module)\\s+(?<name>[A-Za-z_$][A-Za-z0-9_$]*)\\b",
        RegexOptions.CultureInvariant);

    private readonly Dictionary<string, ParsedLibrary> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _texts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _searchedNames = new(StringComparer.Ordinal);
    private readonly List<string> _loadedFileNames = [];
    private readonly Dictionary<string, TypeSymbol> _mergedTypes = new(StringComparer.Ordinal);
    private Dictionary<string, List<string>>? _declarationIndex;

    public IReadOnlyList<string> LoadedFileNames => _loadedFileNames;

    public bool TryGetType(string name, out TypeSymbol symbol)
    {
        EnsureCandidatesLoaded(name);
        MergeLoadedInterfaces(name);
        if (_mergedTypes.TryGetValue(name, out symbol!))
        {
            return true;
        }

        foreach (var library in _loaded.Values)
        {
            if (library.Model.Types.TryGetValue(name, out symbol!))
            {
                return true;
            }
        }

        symbol = null!;
        return false;
    }

    public bool TryGetValue(string name, out ValueSymbol symbol)
    {
        EnsureCandidatesLoaded(name);
        MergeLoadedInterfaces(name);
        foreach (var library in _loaded.Values)
        {
            if (!library.Model.Values.TryGetValue(name, out symbol!))
            {
                continue;
            }

            if (!symbol.IsTypeResolved)
            {
                library.Checker.ResolveValueSymbolType(symbol, topLevel: false);
            }

            return true;
        }

        symbol = null!;
        return false;
    }

    private void MergeLoadedInterfaces(string name)
    {
        if (_mergedTypes.ContainsKey(name))
        {
            return;
        }

        var matches = new List<(ParsedLibrary Library, InterfaceSymbol Symbol)>();
        foreach (var library in _loaded.Values)
        {
            if (library.Model.Types.TryGetValue(name, out var candidate) && candidate is InterfaceSymbol interfaceSymbol)
            {
                matches.Add((library, interfaceSymbol));
            }
        }

        if (matches.Count == 0)
        {
            return;
        }

        if (matches.Count > 1)
        {
            var firstDeclaration = matches[0].Symbol.Declaration;
            if (matches.All(match => match.Symbol.Declaration.TypeParameters.Count == firstDeclaration.TypeParameters.Count))
            {
                var extends = matches.SelectMany(match => match.Symbol.Declaration.Extends).ToArray();
                var members = matches.SelectMany(match => match.Symbol.Declaration.Members).ToArray();
                var mergedDeclaration = new InterfaceDeclarationSyntax(
                    firstDeclaration.Source,
                    firstDeclaration.Span,
                    firstDeclaration.Modifiers,
                    firstDeclaration.Name,
                    firstDeclaration.TypeParameters,
                    extends,
                    members);
                var merged = new InterfaceSymbol(mergedDeclaration, matches[0].Library.Checker.Resolver);
                _mergedTypes[name] = merged;
                foreach (var match in matches)
                {
                    if (match.Library.Model.Types is Dictionary<string, TypeSymbol> types)
                    {
                        types[name] = merged;
                    }
                }

                return;
            }
        }

        _mergedTypes[name] = matches[0].Symbol;
    }

    private void EnsureCandidatesLoaded(string name)
    {
        if (_searchedNames.Contains(name))
        {
            return;
        }

        _declarationIndex ??= BuildDeclarationIndex();
        if (!_declarationIndex.TryGetValue(name, out var candidates))
        {
            _searchedNames.Add(name);
            return;
        }

        foreach (var fileName in candidates)
        {
            if (_loaded.ContainsKey(fileName))
            {
                continue;
            }

            var text = GetText(fileName);
            var source = SourceText.FromString(text, $"<bundled>/{fileName}");
            var diagnostics = new DiagnosticBag();
            var syntax = Parser.ParseSourceFile(source, diagnostics);
            if (diagnostics.HasErrors)
            {
                continue;
            }

            var checker = new Checker(syntax, diagnostics);
            var model = checker.Check();
            _loaded[fileName] = new ParsedLibrary(checker, model);
            _loadedFileNames.Add(fileName);
        }

        _searchedNames.Add(name);
    }

    private Dictionary<string, List<string>> BuildDeclarationIndex()
    {
        var index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var fileName in GetEnabledLibraryFiles())
        {
            var text = GetText(fileName);
            foreach (Match match in DeclarationPattern.Matches(text))
            {
                var name = match.Groups["name"].Value;
                if (!index.TryGetValue(name, out var files))
                {
                    files = [];
                    index[name] = files;
                }

                if (!files.Contains(fileName, StringComparer.OrdinalIgnoreCase))
                {
                    files.Add(fileName);
                }
            }
        }

        return index;
    }

    private List<string> GetEnabledLibraryFiles()
    {
        var roots = options.Lib.Count > 0
            ? options.Lib.Select(NormalizeLibraryName).ToArray()
            : [GetDefaultLibraryName(options.Target)];

        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(roots);
        while (queue.Count > 0)
        {
            var fileName = queue.Dequeue();
            if (!BundledLibs.Contains(fileName) || !seen.Add(fileName))
            {
                continue;
            }

            files.Add(fileName);
            var text = GetText(fileName);
            foreach (Match match in ReferenceLibPattern.Matches(text))
            {
                queue.Enqueue(NormalizeLibraryName(match.Groups["name"].Value));
            }
        }

        return files;
    }

    private string GetText(string fileName)
    {
        if (!_texts.TryGetValue(fileName, out var text))
        {
            text = Encoding.UTF8.GetString(BundledLibs.GetBytes(fileName));
            _texts[fileName] = text;
        }

        return text;
    }

    private static string NormalizeLibraryName(string name)
    {
        var normalized = name.Trim().Replace('\\', '/').ToLowerInvariant();
        var slash = normalized.LastIndexOf('/');
        if (slash >= 0)
        {
            normalized = normalized[(slash + 1)..];
        }

        if (normalized.StartsWith("lib.", StringComparison.Ordinal))
        {
            return normalized.EndsWith(".d.ts", StringComparison.Ordinal) ? normalized : normalized + ".d.ts";
        }

        return $"lib.{normalized}.d.ts";
    }

    private static string GetDefaultLibraryName(string target)
    {
        var normalized = target.Trim().ToLowerInvariant();
        var candidate = normalized switch
        {
            "es5" => "lib.d.ts",
            "es6" or "es2015" => "lib.es2015.full.d.ts",
            "es2016" or "es2017" or "es2018" or "es2019" or "es2020" or "es2021" or "es2022" or "es2023" or "es2024" or "es2025" => $"lib.{normalized}.full.d.ts",
            "esnext" => "lib.esnext.full.d.ts",
            _ => "lib.d.ts",
        };

        return BundledLibs.Contains(candidate) ? candidate : "lib.d.ts";
    }

    private sealed record ParsedLibrary(Checker Checker, SemanticModel Model);
}
