using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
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

    // Build scans each module's directives once; cache the per-module reference-lib matches so
    // GetReferencedLibraries can reuse them without decoding and rescanning every source file.
    private static readonly ConditionalWeakTable<SourceModule, string[]> ReferencedLibraries = new();

    private ModuleGraph(ModuleLinkContext context)
    {
        Context = context;
    }

    public ModuleLinkContext Context { get; }

    public IReadOnlyList<SourceModule> Modules => Context.Modules;

    public static ModuleGraph Build(CompilerProject project, ModuleResolver resolver)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var expectedModuleCount = Math.Max(16, project.SourceFiles.Count * 2);
        var modules = new Dictionary<string, SourceModule>(expectedModuleCount, comparer);
        var orderedModules = new List<SourceModule>(expectedModuleCount);
        var queued = new HashSet<string>(expectedModuleCount, comparer);
        var queue = new Queue<string>(project.SourceFiles.Count);
        DiagnosticBag? referencePathDiagnostics = null;

        var initialPaths = new List<string>(project.SourceFiles.Count);
        foreach (var sourceFile in project.SourceFiles)
        {
            var fullPath = PathUtilities.GetFullPath(sourceFile);
            if (queued.Add(fullPath))
            {
                initialPaths.Add(fullPath);
            }
        }

        // All project roots are known before dependency discovery, so their file reads and
        // parses can run in parallel while preserving the original root order in the graph.
        var initialModules = new SourceModule?[initialPaths.Count];
        if (initialPaths.Count > 1 && Environment.ProcessorCount > 1)
        {
            var errors = new Exception?[initialPaths.Count];
            Parallel.For(
                0,
                initialPaths.Count,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, initialPaths.Count) },
                index =>
                {
                    try
                    {
                        initialModules[index] = ParseModule(initialPaths[index], resolver);
                    }
                    catch (Exception exception)
                    {
                        errors[index] = exception;
                    }
                });
            foreach (var error in errors)
            {
                if (error is not null)
                {
                    ExceptionDispatchInfo.Capture(error).Throw();
                }
            }
        }
        else
        {
            for (var index = 0; index < initialPaths.Count; index++)
            {
                initialModules[index] = ParseModule(initialPaths[index], resolver);
            }
        }

        foreach (var initialModule in initialModules)
        {
            var module = initialModule!;
            modules[module.FilePath] = module;
            orderedModules.Add(module);
            ProcessModule(module, queue, queued, resolver, ref referencePathDiagnostics);
        }

        while (queue.Count > 0)
        {
            var filePath = queue.Dequeue();
            if (modules.ContainsKey(filePath))
            {
                continue;
            }

            var module = ParseModule(filePath, resolver);
            modules[filePath] = module;
            orderedModules.Add(module);
            ProcessModule(module, queue, queued, resolver, ref referencePathDiagnostics);
        }

        if (referencePathDiagnostics is not null)
        {
            // Missing reference-path directives are include diagnostics, not syntax errors.
            // Compilation skips semantic checking for modules with any error in their
            // parse-stage diagnostic bag, so keep these diagnostics on a dedicated generated
            // declaration module while checking the referencing source file normally.
            var syntheticPath = CreateReferenceDiagnosticsPath(project, modules);
            var syntheticSource = SourceText.FromString(string.Empty, syntheticPath);
            var syntheticSyntax = new SourceFileSyntax(syntheticSource, [], isExternalModule: true, hasAnyExport: true);
            var syntheticModule = new SourceModule(
                syntheticPath,
                syntheticSource,
                syntheticSyntax,
                referencePathDiagnostics,
                isGeneratedLibrary: true)
            {
                ImpliedNodeFormat = ModuleFormat.EsModule,
                IsAmbientContext = true,
            };
            modules[syntheticPath] = syntheticModule;
            orderedModules.Add(syntheticModule);
            ReferencedLibraries.AddOrUpdate(syntheticModule, Array.Empty<string>());
        }

        return new ModuleGraph(new ModuleLinkContext(orderedModules, project.Options));
    }

    private static SourceModule ParseModule(string filePath, ModuleResolver resolver)
    {
        var isJson = filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        var source = isJson
            ? SourceText.FromString("export {};\n", filePath)
            : SourceText.FromFile(filePath, filePath);
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(source, diagnostics);
        return new SourceModule(filePath, source, syntax, diagnostics)
        {
            ImpliedNodeFormat = resolver.GetFileModuleFormat(filePath),
            IsJsonFile = isJson,
        };
    }

    private static void ProcessModule(
        SourceModule module,
        Queue<string> queue,
        HashSet<string> queued,
        ModuleResolver resolver,
        ref DiagnosticBag? referencePathDiagnostics)
    {
        if (module.IsJsonFile)
        {
            ReferencedLibraries.AddOrUpdate(module, Array.Empty<string>());
            return;
        }

        var filePath = module.FilePath;
        var source = module.Source;
        var syntax = module.Syntax;
        var directiveText = GetReferenceDirectiveText(source, out var hasPath, out var hasLib);
        if (directiveText is not null && hasPath)
        {
            foreach (Match match in ReferencePathPattern.Matches(directiveText))
            {
                var directory = Path.GetDirectoryName(filePath);
                if (string.IsNullOrEmpty(directory))
                {
                    continue;
                }

                var pathGroup = match.Groups["path"];
                var pathText = pathGroup.Value;
                var referencedPath = Path.GetFullPath(Path.Combine(
                    directory,
                    pathText.Replace('/', Path.DirectorySeparatorChar)));
                if (!File.Exists(referencedPath))
                {
                    referencePathDiagnostics ??= new DiagnosticBag();
                    // Regex indices are UTF-16 code-unit offsets; SourceText spans are UTF-8 bytes.
                    var utf16Start = pathGroup.Index;
                    var utf16End = utf16Start + pathGroup.Length;
                    var start = source.Utf16OffsetToUtf8Offset(utf16Start);
                    var end = source.Utf16OffsetToUtf8Offset(utf16End);
                    referencePathDiagnostics.ReportError(
                        source,
                        new TextSpan(start, end - start),
                        6053,
                        DiagnosticMessages.Format(6053, pathText.Replace('\\', '/')));
                    continue;
                }

                if (queued.Add(referencedPath))
                {
                    queue.Enqueue(referencedPath);
                }
            }
        }

        ReferencedLibraries.AddOrUpdate(
            module,
            directiveText is not null && hasLib
                ? ExtractReferencedLibraries(directiveText)
                : Array.Empty<string>());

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

    private static string CreateReferenceDiagnosticsPath(CompilerProject project, Dictionary<string, SourceModule> modules)
    {
        var basePath = project.ConfigPath.Length > 0
            ? project.ConfigPath + "::reference-directives"
            : Path.Combine(project.Directory, "::reference-directives");
        var candidate = basePath;
        var suffix = 1;
        while (modules.ContainsKey(candidate))
        {
            candidate = basePath + ":" + suffix++;
        }

        return candidate;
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
            if (!ReferencedLibraries.TryGetValue(module, out var moduleLibraries))
            {
                moduleLibraries = ScanReferencedLibraries(module.Source);
                ReferencedLibraries.AddOrUpdate(module, moduleLibraries);
            }

            foreach (var name in moduleLibraries)
            {
                if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                {
                    libraries.Add(name);
                }
            }
        }

        return libraries;
    }

    private static string? GetReferenceDirectiveText(SourceText source, out bool hasPath, out bool hasLib)
    {
        // Both directive regexes require these case-sensitive ASCII markers. Checking the raw
        // UTF-8 bytes first avoids allocating a whole-file string for files without directives;
        // a missing marker can never hide a match.
        var bytes = source.Bytes;
        hasPath = false;
        hasLib = false;
        if (bytes.IndexOf("<reference"u8) < 0 || bytes.IndexOf("///"u8) < 0)
        {
            return null;
        }

        hasPath = bytes.IndexOf("path"u8) >= 0;
        hasLib = bytes.IndexOf("lib"u8) >= 0;
        if (!hasPath && !hasLib)
        {
            return null;
        }

        return source.ToString(new TextSpan(0, source.Length));
    }

    private static string[] ScanReferencedLibraries(SourceText source)
    {
        var directiveText = GetReferenceDirectiveText(source, out _, out var hasLib);
        return directiveText is not null && hasLib
            ? ExtractReferencedLibraries(directiveText)
            : Array.Empty<string>();
    }

    private static string[] ExtractReferencedLibraries(string directiveText)
    {
        List<string>? libraries = null;
        foreach (Match match in ReferenceLibPattern.Matches(directiveText))
        {
            libraries ??= [];
            libraries.Add(match.Groups["lib"].Value);
        }

        return libraries is null ? Array.Empty<string>() : libraries.ToArray();
    }
}
