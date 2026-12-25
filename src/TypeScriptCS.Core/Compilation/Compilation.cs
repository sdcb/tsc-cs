using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Diagnostics;
using System.Globalization;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Compilation;

public sealed class FileCompilation
{
    public required SourceText Source { get; init; }
    public required SourceFileSyntax Syntax { get; init; }
    public required SemanticModel Semantics { get; init; }
    public required DiagnosticBag Diagnostics { get; init; }
    public bool IsDeclarationFile { get; init; }
    public bool IsJsonFile { get; init; }
}

public sealed class CompilationResult
{
    public required CompilerProject Project { get; init; }
    public required IReadOnlyList<FileCompilation> Files { get; init; }
    public required IReadOnlyList<string> EmittedFiles { get; init; }
    public IReadOnlyList<string> LoadedLibraryFiles { get; init; } = [];
    public bool EmitSkipped { get; init; }

    public IReadOnlyList<Diagnostic> ProjectDiagnostics { get; init; } = [];

    public IEnumerable<Diagnostic> Diagnostics => ProjectDiagnostics.Concat(Files.SelectMany(static file => file.Diagnostics.Diagnostics));

    public bool HasErrors => ProjectDiagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) ||
                             Files.Any(static file => file.Diagnostics.HasErrors);
}

public sealed record CompilationPhaseTimings(
    TimeSpan ValidateOptions,
    TimeSpan BuildModuleGraph,
    TimeSpan ResolveLibraries,
    TimeSpan BindModules,
    TimeSpan CheckModules,
    TimeSpan Emit,
    TimeSpan Total,
    int ModuleCount,
    int LibraryCount,
    int EmittedFileCount)
{
    public string Format() => string.Create(
        CultureInfo.InvariantCulture,
        $"options={ValidateOptions.TotalMilliseconds:F3}ms graph={BuildModuleGraph.TotalMilliseconds:F3}ms libraries={ResolveLibraries.TotalMilliseconds:F3}ms bind={BindModules.TotalMilliseconds:F3}ms check={CheckModules.TotalMilliseconds:F3}ms emit={Emit.TotalMilliseconds:F3}ms total={Total.TotalMilliseconds:F3}ms modules={ModuleCount} librariesLoaded={LibraryCount} emitted={EmittedFileCount}");
}

public sealed record CompilationWorkMetrics(
    int Modules,
    int Libraries,
    int TopLevelStatements,
    int TypeSymbols,
    int ValueSymbols,
    int Diagnostics,
    int EmittedFiles)
{
    public string Format() => string.Create(
        CultureInfo.InvariantCulture,
        $"work modules={Modules} libraries={Libraries} statements={TopLevelStatements} types={TypeSymbols} values={ValueSymbols} diagnostics={Diagnostics} emitted={EmittedFiles}");

    public static CompilationWorkMetrics FromResult(CompilationResult result)
    {
        var statements = 0;
        var types = 0;
        var values = 0;
        foreach (var file in result.Files)
        {
            statements += file.Syntax.Statements.Count;
            types += file.Semantics.Types.Count;
            values += file.Semantics.Values.Count;
        }

        return new CompilationWorkMetrics(
            result.Files.Count,
            result.LoadedLibraryFiles.Count,
            statements,
            types,
            values,
            result.Diagnostics.Count(),
            result.EmittedFiles.Count);
    }
}

public sealed partial class Compiler
{
    public static FileCompilation CompileFile(string filePath)
    {
        var source = SourceText.FromFile(filePath);
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(source, diagnostics);
        var semantics = new Checker(syntax, diagnostics).Check();
        return new FileCompilation
        {
            Source = source,
            Syntax = syntax,
            Semantics = semantics,
            Diagnostics = diagnostics,
        };
    }

    public static CompilationResult CompileProject(CompilerProject project, bool emit = true)
    {
        return CompileProject(project, emit, out _);
    }

    public static CompilationResult CompileProject(
        CompilerProject project,
        bool emit,
        out CompilationPhaseTimings timings)
    {
        var totalStarted = Stopwatch.GetTimestamp();
        var phaseStarted = totalStarted;
        var options = project.Options;
        var projectDiagnostics = CompilerOptionValidator.Validate(project);
        var hasOptionErrors = projectDiagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var allProjectDiagnostics = projectDiagnostics.ToList();
        var validateOptionsElapsed = Stopwatch.GetElapsedTime(phaseStarted);
        // Checker resolves omitted/explicit values through the Effective* properties, keeping
        // CompilerProject.Options' raw omitted state intact.
        phaseStarted = Stopwatch.GetTimestamp();
        var moduleResolver = new ModuleResolver(options);
        var graph = ModuleGraph.Build(project, moduleResolver);
        var typeReferenceDiagnostics = ExpandTripleSlashTypeReferences(graph, moduleResolver);
        var buildModuleGraphElapsed = Stopwatch.GetElapsedTime(phaseStarted);
        phaseStarted = Stopwatch.GetTimestamp();
        IReadOnlyList<string> referencedLibraries = options.NoLib
            ? Array.Empty<string>()
            : ModuleGraph.GetReferencedLibraries(graph.Modules);
        var libraries = new BundledLibraryLoader(options, referencedLibraries);
        var resolveLibrariesElapsed = Stopwatch.GetElapsedTime(phaseStarted);

        // `@ts-expect-error`/`@ts-ignore` can suppress grammar diagnostics (for example Lit's
        // expected `accessor`/`declare` conflict). Strip those before classifying syntax-error
        // modules or capturing ProgramDiagnosticState during BindModules; otherwise one expected
        // parser error would disable semantic checking and runtime export elision for every file
        // in the program. A final pass after checking still suppresses binder/checker diagnostics.
        foreach (var module in graph.Modules)
        {
            module.Diagnostics.RemoveSuppressedByComments(module.Source);
        }

        var parseDiagnosticCounts = graph.Modules.ToDictionary(static module => module, static module => module.Diagnostics.Count);
        var syntaxErrorModules = graph.Modules
            .Where(module => module.Diagnostics.Diagnostics.Any(static diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error &&
                // TS1071 is a grammar modifier diagnostic emitted by the parser here;
                // the pinned typescript-go reports it from the checker and continues semantic
                // checking, so it must not discard read-only index signature write checks.
                diagnostic.Code is not (1071 or 1319 or 2404 or 2483)))
            .ToHashSet();
        ReportTypeReferenceDiagnostics(typeReferenceDiagnostics);
        var moduleResolutionCodes = new HashSet<int> { 2306, 2307, 2732, 2834, 2835, 2882 };
        phaseStarted = Stopwatch.GetTimestamp();
        if (!hasOptionErrors)
        {
            graph.Context.BindModules(libraries);
        }
        if (!hasOptionErrors && options.SkipLibCheck)
        {
            // SkipLibCheck suppresses declaration-file diagnostics, including module resolution
            // and binder diagnostics, while keeping syntax diagnostics produced by parsing.
            foreach (var module in graph.Modules)
            {
                if (module.IsDeclarationFile && !syntaxErrorModules.Contains(module))
                {
                    module.Diagnostics.Truncate(parseDiagnosticCounts[module]);
                    module.Diagnostics.SuppressFurtherReports = true;
                }
            }
        }
        if (!hasOptionErrors)
        {
            foreach (var module in graph.Modules)
            {
                module.Checker.OnDemandCheckAllowed =
                    !syntaxErrorModules.Contains(module) &&
                    !(options.SkipLibCheck && module.IsDeclarationFile);
            }
        }
        var bindModulesElapsed = Stopwatch.GetElapsedTime(phaseStarted);

        phaseStarted = Stopwatch.GetTimestamp();
        var hasMissingCoreGlobals = false;
        if (!hasOptionErrors && options.NoLib)
        {
            var declaredGlobalTypes = graph.Modules
                .Where(static module => !module.Syntax.IsExternalModule)
                .SelectMany(static module => module.Types.Keys)
                .ToHashSet(StringComparer.Ordinal);
            var requiredGlobalTypes = new List<string>(10)
            {
                // Provenance: pinned typescript-go internal/checker/checker.go
                // initializeGlobalTypes unconditionally resolves these core globals when
                // checking without a default library. Missing core globals abort semantic
                // checking, leaving only syntax/module-loading phase diagnostics.
                "Array",
                "Boolean",
                "Function",
                "IArguments",
                "Number",
                "Object",
                "RegExp",
                "String",
            };
            if (options.EffectiveStrict)
            {
                requiredGlobalTypes.Add("CallableFunction");
                requiredGlobalTypes.Add("NewableFunction");
            }

            if (options.EffectiveExperimentalDecorators &&
                HasLegacyDecoratorDescriptorMember(graph.Modules))
            {
                // Provenance: pinned checker.go initializeGlobalTypes and
                // newTypedPropertyDescriptorType resolve TypedPropertyDescriptor for legacy
                // method/accessor decorators.
                requiredGlobalTypes.Add("TypedPropertyDescriptor");
            }

            requiredGlobalTypes.Sort(StringComparer.Ordinal);
            foreach (var globalType in requiredGlobalTypes)
            {
                if (!declaredGlobalTypes.Contains(globalType))
                {
                    if (!string.Equals(globalType, "TypedPropertyDescriptor", StringComparison.Ordinal))
                    {
                        hasMissingCoreGlobals = true;
                    }

                    allProjectDiagnostics.Add(new Diagnostic(
                        string.Empty,
                        default,
                        DiagnosticSeverity.Error,
                        2318,
                        DiagnosticMessages.Format(2318, globalType)));
                }
            }
        }

        var checkedModules = new List<(SourceModule Module, SemanticModel Semantics, DiagnosticBag Diagnostics)>(graph.Modules.Count);
        var externalHelperModuleCache = options.ImportHelpers
            ? new Dictionary<string, SourceModule?>(StringComparer.Ordinal)
            : null;
        var parallelModuleResults = TryCheckIsolatedModulesInParallel(
            project,
            graph,
            libraries,
            moduleResolver,
            externalHelperModuleCache,
            hasOptionErrors,
            hasMissingCoreGlobals,
            syntaxErrorModules,
            allProjectDiagnostics.Count);
        foreach (var module in graph.Modules)
        {
            if (parallelModuleResults.TryGetValue(module, out var completedParallelModule))
            {
                checkedModules.Add(completedParallelModule);
                continue;
            }

            if (hasOptionErrors)
            {
                // tsgo suppresses semantic diagnostics when configuration validation fails, but
                // still parses files and emits JavaScript for valid source files.
                module.Diagnostics.SortAndDeduplicate();
                var parseOnlySemantics = new SemanticModel(module.Syntax, module.Types, module.Values, module.Diagnostics, module.Imports);
                checkedModules.Add((module, parseOnlySemantics, module.Diagnostics));
                continue;
            }

            SemanticModel semantics;
            if (syntaxErrorModules.Contains(module))
            {
                // tsgo does not run semantic checking after syntax errors; discard diagnostics
                // that binding may have added and expose the partial symbol model without checking.
                // Module resolution diagnostics are produced by the program's import linking even
                // when parsing failed, so retain those edge diagnostics.
                var moduleResolutionDiagnostics = module.Diagnostics.Diagnostics
                    .Skip(parseDiagnosticCounts[module])
                    .Where(diagnostic => moduleResolutionCodes.Contains(diagnostic.Code))
                    .ToArray();
                module.Diagnostics.Truncate(parseDiagnosticCounts[module]);
                foreach (var diagnostic in moduleResolutionDiagnostics)
                {
                    module.Diagnostics.Report(
                        module.Source,
                        diagnostic.Span,
                        diagnostic.Severity,
                        diagnostic.Code,
                        diagnostic.Message);
                }

                semantics = new SemanticModel(module.Syntax, module.Types, module.Values, module.Diagnostics, module.Imports);
            }
            else if (options.SkipLibCheck && module.IsDeclarationFile)
            {
                // Declaration symbols and their lazy resolvers remain available to consumers,
                // while eager checking of large ambient declarations is skipped.
                semantics = new SemanticModel(module.Syntax, module.Types, module.Values, module.Diagnostics, module.Imports);
            }
            else if (hasMissingCoreGlobals)
            {
                // Provenance: tsgo stops semantic checking when a required core global type
                // cannot be resolved; preserve parser diagnostics only.
                module.Diagnostics.Truncate(parseDiagnosticCounts[module]);
                semantics = new SemanticModel(module.Syntax, module.Types, module.Values, module.Diagnostics, module.Imports);
            }
            else
            {
                checkedModules.Add(CheckNormalModule(
                    module,
                    project,
                    graph,
                    moduleResolver,
                    externalHelperModuleCache));
                continue;
            }
            module.Diagnostics.SortAndDeduplicate();
            module.Diagnostics.RemoveSuppressedByComments(module.Source);
            checkedModules.Add((module, semantics, module.Diagnostics));
        }
        var checkModulesElapsed = Stopwatch.GetElapsedTime(phaseStarted);

        phaseStarted = Stopwatch.GetTimestamp();
        var files = new List<FileCompilation>(checkedModules.Count);
        foreach (var entry in checkedModules)
        {
            var module = entry.Module;
            var semantics = entry.Semantics;
            var diagnostics = entry.Diagnostics;

            files.Add(new FileCompilation
            {
                Source = module.Source,
                Syntax = module.Syntax,
                Semantics = semantics,
                Diagnostics = diagnostics,
                IsDeclarationFile = module.IsDeclarationFile,
                IsJsonFile = module.IsJsonFile,
            });
        }

        var hasErrors = hasOptionErrors ||
                        allProjectDiagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) ||
                        files.Any(static file => file.Diagnostics.HasErrors);
        var emitted = new List<string>();
        var emitSkipped = false;
        if (emit && !project.Options.NoEmit)
        {
            if (hasErrors && project.Options.NoEmitOnError)
            {
                emitSkipped = true;
            }
            else
            {
                emitSkipped = EmitFiles(project, files, emitted);
            }
        }
        var emitElapsed = Stopwatch.GetElapsedTime(phaseStarted);

        var result = new CompilationResult
        {
            Project = project,
            Files = files,
            ProjectDiagnostics = allProjectDiagnostics,
            EmittedFiles = emitted,
            LoadedLibraryFiles = libraries.LoadedFileNames.ToArray(),
            EmitSkipped = emitSkipped,
        };
        timings = new CompilationPhaseTimings(
            validateOptionsElapsed,
            buildModuleGraphElapsed,
            resolveLibrariesElapsed,
            bindModulesElapsed,
            checkModulesElapsed,
            emitElapsed,
            Stopwatch.GetElapsedTime(totalStarted),
            graph.Modules.Count,
            result.LoadedLibraryFiles.Count,
            result.EmittedFiles.Count);
        return result;
    }

    private readonly record struct TripleSlashTypeReferenceDirective(
        string TypeName,
        TextSpan TypeNameSpan,
        ModuleFormat ResolutionMode,
        TextSpan? ResolutionModeSpan,
        bool HasInvalidResolutionMode);

    private readonly record struct PendingReferenceTypeDiagnostic(
        SourceModule Module,
        TextSpan Span,
        int Code,
        string Message);

    /// <summary>
    /// Resolves source-file triple-slash <c>types</c> directives after the initial module
    /// graph is built. The pinned oracle resolves these directives with the containing file's
    /// default resolution mode (node16/nodenext package.json scope) or the directive's
    /// explicit <c>resolution-mode</c>, then includes the selected declaration file in the
    /// program so its globals and module augmentations participate in checking.
    /// </summary>
    private static List<PendingReferenceTypeDiagnostic> ExpandTripleSlashTypeReferences(
        ModuleGraph graph,
        ModuleResolver resolver)
    {
        var pendingDiagnostics = new List<PendingReferenceTypeDiagnostic>();
        var context = graph.Context;

        for (var moduleIndex = 0; moduleIndex < context.Modules.Count; moduleIndex++)
        {
            var module = context.Modules[moduleIndex];
            if (module.IsJsonFile)
            {
                continue;
            }

            var directives = ParseTripleSlashTypeReferenceDirectives(module.Source);
            for (var directiveIndex = 0; directiveIndex < directives.Count; directiveIndex++)
            {
                var directive = directives[directiveIndex];
                if (directive.HasInvalidResolutionMode)
                {
                    pendingDiagnostics.Add(new PendingReferenceTypeDiagnostic(
                        module,
                        directive.ResolutionModeSpan ?? directive.TypeNameSpan,
                        1453,
                        DiagnosticMessages.Format(1453)));
                }

                var resolved = resolver.ResolveTypeReferenceDirective(
                    module.FilePath,
                    directive.TypeName,
                    directive.ResolutionMode);
                if (resolved is null)
                {
                    pendingDiagnostics.Add(new PendingReferenceTypeDiagnostic(
                        module,
                        directive.TypeNameSpan,
                        2688,
                        DiagnosticMessages.Format(2688, directive.TypeName)));
                    continue;
                }

                EnsureGraphModule(context, resolved.FilePath, resolver);
            }
        }

        return pendingDiagnostics;
    }

    private static void ReportTypeReferenceDiagnostics(IReadOnlyList<PendingReferenceTypeDiagnostic> diagnostics)
    {
        for (var i = 0; i < diagnostics.Count; i++)
        {
            var diagnostic = diagnostics[i];
            diagnostic.Module.Diagnostics.ReportError(
                diagnostic.Module.Source,
                diagnostic.Span,
                diagnostic.Code,
                diagnostic.Message);
        }
    }

    private static void EnsureGraphModule(ModuleLinkContext context, string filePath, ModuleResolver resolver)
    {
        var normalizedPath = PathUtilities.GetFullPath(filePath);
        if (context.GetModule(normalizedPath) is not null)
        {
            return;
        }

        var isJson = normalizedPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        var source = isJson
            ? SourceText.FromString("export {};\n", normalizedPath)
            : SourceText.FromFile(normalizedPath);
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(source, diagnostics);
        var module = new SourceModule(normalizedPath, source, syntax, diagnostics)
        {
            ImpliedNodeFormat = resolver.GetFileModuleFormat(normalizedPath),
            IsJsonFile = isJson,
        };
        if (!context.AddModule(module) || isJson)
        {
            return;
        }

        var directory = Path.GetDirectoryName(normalizedPath);
        if (!string.IsNullOrEmpty(directory))
        {
            foreach (var pathText in ModuleGraph.EnumerateReferencePathDirectives(source))
            {
                var referencedPath = Path.GetFullPath(Path.Combine(
                    directory,
                    pathText.Replace('/', Path.DirectorySeparatorChar)));
                if (File.Exists(referencedPath))
                {
                    EnsureGraphModule(context, referencedPath, resolver);
                }
            }
        }

        foreach (var statement in syntax.Statements)
        {
            var rawSpecifier = statement switch
            {
                ImportDeclarationSyntax import => import.ModuleSpecifier,
                ImportEqualsDeclarationSyntax
                {
                    ModuleReference: ExternalModuleReferenceSyntax { Expression: LiteralExpressionSyntax literal },
                } => literal.Text,
                ExportDeclarationSyntax { ModuleSpecifier: not null } export => export.ModuleSpecifier,
                _ => null,
            };
            if (rawSpecifier is null)
            {
                continue;
            }

            var specifier = ModuleGraph.Unquote(rawSpecifier);
            var resolution = resolver.Resolve(normalizedPath, specifier);
            module.Edges[statement] = new ModuleEdge(
                statement,
                rawSpecifier,
                specifier,
                ModuleGraph.FindSpecifierSpan(statement, rawSpecifier),
                resolution,
                statement is ImportDeclarationSyntax or ImportEqualsDeclarationSyntax);
            if (resolution is not null)
            {
                EnsureGraphModule(context, resolution.FilePath, resolver);
            }
        }
    }

    private static List<TripleSlashTypeReferenceDirective> ParseTripleSlashTypeReferenceDirectives(SourceText source)
    {
        var bytes = source.Bytes;
        List<TripleSlashTypeReferenceDirective>? directives = null;
        var position = 0;
        if (bytes.Length >= 2 && bytes[0] == (byte)'#' && bytes[1] == (byte)'!')
        {
            position = SkipToLineEnd(bytes, 2);
        }

        while (position < bytes.Length)
        {
            var current = bytes[position];
            if (current is (byte)' ' or (byte)'\t' or (byte)'\v' or (byte)'\f' or (byte)'\r' or (byte)'\n')
            {
                position++;
                continue;
            }

            if (current >= 0x80)
            {
                var status = Rune.DecodeFromUtf8(bytes[position..], out var rune, out var consumed);
                if (status == OperationStatus.Done && (rune.Value == 0xFEFF || Rune.IsWhiteSpace(rune)))
                {
                    position += consumed;
                    continue;
                }

                break;
            }

            if (current != (byte)'/' || position + 1 >= bytes.Length)
            {
                break;
            }

            var next = bytes[position + 1];
            if (next == (byte)'/')
            {
                var commentStart = position;
                position += 2;
                while (position < bytes.Length && bytes[position] != (byte)'\r' && bytes[position] != (byte)'\n')
                {
                    position++;
                }

                var directive = ParseTripleSlashTypeReferenceDirective(
                    commentStart,
                    bytes[commentStart..position]);
                if (directive is not null)
                {
                    (directives ??= []).Add(directive.Value);
                }

                continue;
            }

            if (next == (byte)'*')
            {
                position += 2;
                var close = bytes[position..].IndexOf("*/"u8);
                position = close < 0 ? bytes.Length : position + close + 2;
                continue;
            }

            break;
        }

        return directives ?? [];
    }

    private static TripleSlashTypeReferenceDirective? ParseTripleSlashTypeReferenceDirective(
        int commentStart,
        ReadOnlySpan<byte> comment)
    {
        var position = 2;
        var tripleSlash = position < comment.Length && comment[position] == (byte)'/';
        if (tripleSlash)
        {
            position++;
        }

        position = SkipBlanks(comment, position);
        if (!tripleSlash || position >= comment.Length || comment[position] != (byte)'<')
        {
            return null;
        }

        var tagName = ExtractPragmaName(comment, position + 1, out _);
        if (tagName != "reference")
        {
            return null;
        }

        position += 10; // "<reference"
        var hasTypes = false;
        var typeName = string.Empty;
        var typeNameSpan = default(TextSpan);
        var resolutionMode = ModuleFormat.None;
        TextSpan? resolutionModeSpan = null;
        var invalidResolutionMode = false;
        var noDefaultLib = false;

        while (position < comment.Length)
        {
            position = SkipBlanks(comment, position);
            if (position + 1 < comment.Length && comment[position] == (byte)'/' && comment[position + 1] == (byte)'>')
            {
                break;
            }

            var argName = ExtractPragmaName(comment, position, out var argLength);
            if (argLength == 0)
            {
                break;
            }

            position = SkipBlanks(comment, position + argLength);
            if (position >= comment.Length || comment[position] != (byte)'=')
            {
                break;
            }

            position = SkipBlanks(comment, position + 1);
            if (!TryExtractQuotedValue(comment, position, out var valueStart, out var valueLength))
            {
                break;
            }

            var value = Encoding.UTF8.GetString(comment.Slice(valueStart, valueLength));
            var absoluteValueStart = commentStart + valueStart;
            var valueSpan = new TextSpan(absoluteValueStart, valueLength);
            switch (argName)
            {
                case "types":
                    hasTypes = true;
                    typeName = value;
                    typeNameSpan = valueSpan;
                    break;
                case "resolution-mode":
                    resolutionModeSpan = valueSpan;
                    invalidResolutionMode = value is not ("import" or "require");
                    resolutionMode = value switch
                    {
                        "import" => ModuleFormat.EsModule,
                        "require" => ModuleFormat.CommonJs,
                        _ => ModuleFormat.None,
                    };
                    break;
                case "no-default-lib":
                    noDefaultLib = value == "true";
                    break;
            }

            position = valueStart + valueLength + 1;
        }

        if (!hasTypes || noDefaultLib)
        {
            return null;
        }

        return new TripleSlashTypeReferenceDirective(
            typeName,
            typeNameSpan,
            resolutionMode,
            resolutionModeSpan,
            invalidResolutionMode);
    }

    private static int SkipBlanks(ReadOnlySpan<byte> text, int position)
    {
        while (position < text.Length && text[position] is (byte)' ' or (byte)'\t')
        {
            position++;
        }

        return position;
    }

    private static int SkipToLineEnd(ReadOnlySpan<byte> text, int position)
    {
        while (position < text.Length && text[position] != (byte)'\r' && text[position] != (byte)'\n')
        {
            position++;
        }

        return position;
    }

    private static string ExtractPragmaName(ReadOnlySpan<byte> text, int start, out int length)
    {
        var position = start;
        while (position < text.Length)
        {
            var current = text[position];
            if (current is not ((>= (byte)'A' and <= (byte)'Z') or
                                (>= (byte)'a' and <= (byte)'z') or
                                (byte)'-'))
            {
                break;
            }

            position++;
        }

        length = position - start;
        return length == 0 ? string.Empty : Encoding.ASCII.GetString(text.Slice(start, length)).ToLowerInvariant();
    }

    private static bool TryExtractQuotedValue(
        ReadOnlySpan<byte> text,
        int quotePosition,
        out int valueStart,
        out int valueLength)
    {
        valueStart = 0;
        valueLength = 0;
        if (quotePosition >= text.Length)
        {
            return false;
        }

        var quote = text[quotePosition];
        if (quote is not ((byte)'\'' or (byte)'"'))
        {
            return false;
        }

        var start = quotePosition + 1;
        var end = start;
        while (end < text.Length && text[end] != quote)
        {
            end++;
        }

        if (end >= text.Length)
        {
            return false;
        }

        valueStart = start;
        valueLength = end - start;
        return true;
    }

    private static bool HasLegacyDecoratorDescriptorMember(IReadOnlyList<SourceModule> modules)
    {
        foreach (var module in modules)
        {
            if (StatementsContainLegacyDecoratorDescriptorMember(module.Syntax.Statements))
            {
                return true;
            }
        }

        return false;
    }

    private static bool StatementsContainLegacyDecoratorDescriptorMember(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case ClassDeclarationSyntax declaration:
                    if (ClassContainsLegacyDecoratorDescriptorMember(declaration))
                    {
                        return true;
                    }

                    break;
                case ModuleDeclarationSyntax { ModuleBlock: { } block }:
                    if (StatementsContainLegacyDecoratorDescriptorMember(block.Statements))
                    {
                        return true;
                    }

                    break;
                case BlockSyntax block:
                    if (StatementsContainLegacyDecoratorDescriptorMember(block.Statements))
                    {
                        return true;
                    }

                    break;
                case FunctionDeclarationSyntax { Body: { } body }:
                    if (StatementsContainLegacyDecoratorDescriptorMember(body.Statements))
                    {
                        return true;
                    }

                    break;
            }
        }

        return false;
    }

    private static bool ClassContainsLegacyDecoratorDescriptorMember(ClassDeclarationSyntax declaration)
    {
        foreach (var member in declaration.Members)
        {
            if (member.HasDecorators &&
                member is MethodDeclarationSyntax or GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax)
            {
                return true;
            }

            switch (member)
            {
                case MethodDeclarationSyntax { Body: { } body } when
                    StatementsContainLegacyDecoratorDescriptorMember(body.Statements):
                    return true;
                case ConstructorDeclarationSyntax { Body: { } body } when
                    StatementsContainLegacyDecoratorDescriptorMember(body.Statements):
                    return true;
                case GetAccessorDeclarationSyntax { Body: { } body } when
                    StatementsContainLegacyDecoratorDescriptorMember(body.Statements):
                    return true;
                case SetAccessorDeclarationSyntax { Body: { } body } when
                    StatementsContainLegacyDecoratorDescriptorMember(body.Statements):
                    return true;
                case ClassStaticBlockDeclarationSyntax { Body: { } body } when
                    StatementsContainLegacyDecoratorDescriptorMember(body.Statements):
                    return true;
            }
        }

        return false;
    }

    private static (
        SourceModule Module,
        SemanticModel Semantics,
        DiagnosticBag Diagnostics) CheckNormalModule(
        SourceModule module,
        CompilerProject project,
        ModuleGraph graph,
        ModuleResolver moduleResolver,
        Dictionary<string, SourceModule?>? externalHelperModuleCache)
    {
        var semantics = module.Checker.Check();
        ReportExternalHelperDiagnostics(
            module,
            project,
            graph.Context,
            moduleResolver,
            externalHelperModuleCache);
        module.Diagnostics.SortAndDeduplicate();
        module.Diagnostics.RemoveSuppressedByComments(module.Source);
        return (module, semantics, module.Diagnostics);
    }

    /// <summary>
    /// Conservatively finds independent data modules that only touch per-module symbols and
    /// keyword types. All shared checker state is prepared on this thread first, and every
    /// other module in the program keeps the existing sequential path and source order.
    /// </summary>
    private static Dictionary<
        SourceModule,
        (SourceModule Module, SemanticModel Semantics, DiagnosticBag Diagnostics)> TryCheckIsolatedModulesInParallel(
        CompilerProject project,
        ModuleGraph graph,
        BundledLibraryLoader libraries,
        ModuleResolver moduleResolver,
        Dictionary<string, SourceModule?>? externalHelperModuleCache,
        bool hasOptionErrors,
        bool hasMissingCoreGlobals,
        IReadOnlySet<SourceModule> syntaxErrorModules,
        int projectDiagnosticCount)
    {
        var results = new Dictionary<
            SourceModule,
            (SourceModule Module, SemanticModel Semantics, DiagnosticBag Diagnostics)>(
            ReferenceEqualityComparer.Instance);
        if (hasOptionErrors ||
            hasMissingCoreGlobals ||
            projectDiagnosticCount != 0 ||
            syntaxErrorModules.Count != 0 ||
            project.Options.NoLib ||
            project.Options.ImportHelpers ||
            graph.Modules.Count < 3 ||
            Environment.ProcessorCount <= 1 ||
            graph.Context.AmbientModules.Count != 0)
        {
            return results;
        }

        var pathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var incomingPaths = new HashSet<string>(pathComparer);
        foreach (var module in graph.Modules)
        {
            if (module.IsDeclarationFile ||
                module.IsJsonFile ||
                module.IsGeneratedLibrary ||
                module.IsAmbientContext ||
                !module.Syntax.IsExternalModule ||
                !module.FilePath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                module.Diagnostics.HasErrors ||
                module.Source.Memory.Span.IndexOf("///"u8) >= 0 ||
                module.Syntax.Statements.Any(static statement => statement is ModuleDeclarationSyntax))
            {
                return results;
            }

            foreach (var edge in module.Edges.Values)
            {
                if (edge.Resolution is { } resolution)
                {
                    incomingPaths.Add(resolution.FilePath);
                }
            }
        }

        var eligibleModules = new List<SourceModule>(graph.Modules.Count);
        foreach (var module in graph.Modules)
        {
            if (module.Edges.Count != 0 ||
                module.Imports.Count != 0 ||
                module.Diagnostics.Count != 0 ||
                incomingPaths.Contains(module.FilePath) ||
                !IsParallelEligibleIsolatedModule(module.Syntax))
            {
                continue;
            }

            eligibleModules.Add(module);
        }

        if (eligibleModules.Count < 3)
        {
            return results;
        }

        Checker.PrepareForParallelModuleChecking();
        var loadedLibraryCountBeforeWarmup = libraries.LoadedFileNames.Count;
        var firstModule = eligibleModules[0];
        results[firstModule] = CheckNormalModule(
            firstModule,
            project,
            graph,
            moduleResolver,
            externalHelperModuleCache);
        if (libraries.LoadedFileNames.Count != loadedLibraryCountBeforeWarmup)
        {
            // The warmup module unexpectedly touched the mutable bundled-library cache.
            // Leave every remaining module on the sequential path.
            return results;
        }

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, eligibleModules.Count - 1),
        };
        var parallelResults = new (
            SourceModule Module,
            SemanticModel Semantics,
            DiagnosticBag Diagnostics)?[eligibleModules.Count];
        Parallel.For(
            1,
            eligibleModules.Count,
            parallelOptions,
            offset =>
            {
                var module = eligibleModules[offset];
                BundledLibraryLoader.EnterParallelReadOnlyCheck();
                try
                {
                    parallelResults[offset] = CheckNormalModule(
                        module,
                        project,
                        graph,
                        moduleResolver,
                        externalHelperModuleCache);
                }
                finally
                {
                    BundledLibraryLoader.ExitParallelReadOnlyCheck();
                }
            });
        for (var offset = 1; offset < eligibleModules.Count; offset++)
        {
            var completed = parallelResults[offset]!.Value;
            results[completed.Module] = completed;
        }

        return results;
    }

    private static bool IsParallelEligibleIsolatedModule(SourceFileSyntax syntax)
    {
        if (!syntax.IsExternalModule)
        {
            return false;
        }

        var declaredTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in syntax.Statements)
        {
            if (statement.HasDecorators)
            {
                return false;
            }

            switch (statement)
            {
                case InterfaceDeclarationSyntax declaration
                    when HasOnlyExportModifier(declaration.Modifiers) &&
                         declaration.TypeParameters.Count == 0 &&
                         declaration.Extends.Count == 0:
                    if (!declaredTypes.Add(declaration.Name.Value))
                    {
                        return false;
                    }

                    break;
                case VariableStatementSyntax variableStatement
                    when HasOnlyExportModifier(variableStatement.Modifiers) &&
                         variableStatement.DeclarationList.DeclarationKind == SyntaxKind.ConstKeyword:
                    break;
                default:
                    return false;
            }
        }

        foreach (var statement in syntax.Statements)
        {
            switch (statement)
            {
                case InterfaceDeclarationSyntax declaration:
                    foreach (var member in declaration.Members)
                    {
                        if (member is not PropertySignatureSyntax
                            {
                                HasDecorators: false,
                                Name: IdentifierNameSyntax,
                                IsOptional: false,
                                Type: { } propertyType,
                            } property ||
                            (property.Modifiers & ~SyntaxModifiers.Readonly) != SyntaxModifiers.None ||
                            !IsParallelSafeType(propertyType, declaredTypes))
                        {
                            return false;
                        }
                    }

                    break;
                case VariableStatementSyntax variableStatement:
                    foreach (var variable in variableStatement.DeclarationList.Declarations)
                    {
                        if (variable.Name is not IdentifierNameSyntax ||
                            variable.HasExclamation ||
                            variable.Initializer is null ||
                            (variable.Type is not null && !IsParallelSafeType(variable.Type, declaredTypes)) ||
                            !IsParallelSafeInitializer(variable.Initializer))
                        {
                            return false;
                        }
                    }

                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    private static bool HasOnlyExportModifier(SyntaxModifiers modifiers) =>
        (modifiers & ~SyntaxModifiers.Export) == SyntaxModifiers.None;

    private static bool IsParallelSafeType(TypeSyntax type, IReadOnlySet<string> declaredTypes) =>
        type switch
        {
            KeywordTypeSyntax => true,
            ArrayTypeSyntax { OperatorKeyword: null } array =>
                IsParallelSafeType(array.ElementType, declaredTypes),
            TypeOperatorSyntax { OperatorToken: SyntaxKind.ReadonlyKeyword, Type: ArrayTypeSyntax array } =>
                IsParallelSafeType(array.ElementType, declaredTypes),
            TypeReferenceSyntax { TypeName: IdentifierNameSyntax name, TypeArguments.Count: 0 } =>
                declaredTypes.Contains(name.Value),
            ParenthesizedTypeSyntax parenthesized =>
                IsParallelSafeType(parenthesized.Type, declaredTypes),
            _ => false,
        };

    private static bool IsParallelSafeInitializer(ExpressionSyntax expression) =>
        expression switch
        {
            LiteralExpressionSyntax literal => literal.Kind is
                SyntaxKind.StringLiteralExpression or
                SyntaxKind.NoSubstitutionTemplateLiteral or
                SyntaxKind.NumericLiteralExpression or
                SyntaxKind.BigIntLiteralExpression or
                SyntaxKind.TrueLiteralExpression or
                SyntaxKind.FalseLiteralExpression or
                SyntaxKind.NullLiteralExpression,
            ArrayLiteralExpressionSyntax array =>
                array.Elements.All(IsParallelSafeInitializer),
            ObjectLiteralExpressionSyntax objectLiteral =>
                objectLiteral.Properties.All(static property =>
                    property is PropertyAssignmentSyntax
                    {
                        HasDecorators: false,
                        Name: IdentifierNameSyntax or LiteralNameSyntax,
                        Initializer: { } initializer,
                    } assignment && IsParallelSafeInitializer(initializer)),
            ParenthesizedExpressionSyntax parenthesized =>
                IsParallelSafeInitializer(parenthesized.Expression),
            PrefixUnaryExpressionSyntax
            {
                OperatorToken: SyntaxKind.PlusToken or SyntaxKind.MinusToken,
                Operand: LiteralExpressionSyntax
                {
                    Kind: SyntaxKind.NumericLiteralExpression or SyntaxKind.BigIntLiteralExpression,
                },
            } => true,
            _ => false,
        };

    private static bool EmitFiles(CompilerProject project, IReadOnlyList<FileCompilation> files, List<string> emitted)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var projectFileIndex = DeclarationEmitter.BuildProjectFileIndex(files.Select(static file => file.Syntax));
        var emissionRoot = GetEmissionRoot(project, files);
        var relativePaths = files.Select(file => Path.GetRelativePath(emissionRoot, file.Source.FilePath)).ToArray();
        var resolveJsonModule = project.Options.ResolveJsonModule != false;
        var moduleResolver = new ModuleResolver(project.Options);
        var javaScriptOptionsCache = new ConcurrentDictionary<string, Lazy<JavaScriptEmitOptions>>(StringComparer.Ordinal);
        var outputDirectories = new OutputDirectoryCache();
        var emitSkipped = false;
        var maxDegree = Math.Min(Environment.ProcessorCount, files.Count);
        if (files.Count <= 1 || maxDegree <= 1 ||
            !HasUniqueOutputPaths(project, files, relativePaths, resolveJsonModule))
        {
            for (var index = 0; index < files.Count; index++)
            {
                var result = GenerateFileEmit(
                    project,
                    files[index],
                    relativePaths[index],
                    projectFileIndex,
                    resolveJsonModule,
                    moduleResolver,
                    javaScriptOptionsCache,
                    outputDirectories);
                WriteFileEmit(result, emitted, utf8);
                emitSkipped |= result.Skipped;
            }

            return emitSkipped;
        }

        return EmitFilesInParallel(
            project,
            files,
            relativePaths,
            projectFileIndex,
            resolveJsonModule,
            moduleResolver,
            javaScriptOptionsCache,
            outputDirectories,
            maxDegree,
            utf8,
            emitted,
            emitSkipped);
    }

    private static bool EmitFilesInParallel(
        CompilerProject project,
        IReadOnlyList<FileCompilation> files,
        string[] relativePaths,
        Dictionary<string, SourceFileSyntax> projectFileIndex,
        bool resolveJsonModule,
        ModuleResolver moduleResolver,
        ConcurrentDictionary<string, Lazy<JavaScriptEmitOptions>> javaScriptOptionsCache,
        OutputDirectoryCache outputDirectories,
        int maxDegree,
        UTF8Encoding utf8,
        List<string> emitted,
        bool emitSkipped)
    {
        // Output path uniqueness was checked above. Generate a bounded batch in parallel,
        // then write it in source order on this thread to avoid concurrent directory
        // metadata contention while keeping memory bounded for large projects.
        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = maxDegree };
        var batchSize = maxDegree;
        for (var batchStart = 0; batchStart < files.Count; batchStart += batchSize)
        {
            var batchCount = Math.Min(batchSize, files.Count - batchStart);
            var batchResults = new FileEmitResult[batchCount];
            Parallel.For(
                0,
                batchCount,
                parallelOptions,
                offset =>
                {
                    var fileIndex = batchStart + offset;
                    batchResults[offset] = GenerateFileEmit(
                        project,
                        files[fileIndex],
                        relativePaths[fileIndex],
                        projectFileIndex,
                        resolveJsonModule,
                        moduleResolver,
                        javaScriptOptionsCache,
                        outputDirectories);
                });

            for (var offset = 0; offset < batchCount; offset++)
            {
                var result = batchResults[offset];
                var paths = new List<string>(result.Artifacts.Count);
                WriteFileEmit(result, paths, utf8);
                emitted.AddRange(paths);
                emitSkipped |= result.Skipped;
            }
        }

        return emitSkipped;
    }

    private sealed record EmitArtifact(string Path, string? Text, byte[]? Bytes);

    private sealed record FileEmitResult(List<EmitArtifact> Artifacts, bool Skipped);

    private sealed class OutputDirectoryCache
    {
        private readonly object _gate = new();
        private readonly HashSet<string> _directories = new(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        public void Ensure(string directory)
        {
            lock (_gate)
            {
                if (_directories.Contains(directory))
                {
                    return;
                }

                Directory.CreateDirectory(directory);
                _directories.Add(directory);
            }
        }
    }

    private static bool HasUniqueOutputPaths(
        CompilerProject project,
        IReadOnlyList<FileCompilation> files,
        string[] relativePaths,
        bool resolveJsonModule)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var paths = new HashSet<string>(Math.Max(16, files.Count * 2), comparison);
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            if (file.IsDeclarationFile)
            {
                continue;
            }

            var relative = relativePaths[index];
            if (file.IsJsonFile)
            {
                if (resolveJsonModule && project.Options.OutDir is not null &&
                    !paths.Add(PathUtilities.GetFullPath(Path.Combine(project.Options.OutDir, relative))))
                {
                    return false;
                }

                continue;
            }

            var relativeOutputDirectory = Path.GetDirectoryName(relative);
            var outputDirectory = project.Options.OutDir is null
                ? Path.GetDirectoryName(file.Source.FilePath)!
                : project.Options.OutDir;
            if (project.Options.OutDir is not null && !string.IsNullOrEmpty(relativeOutputDirectory))
            {
                outputDirectory = Path.Combine(outputDirectory, relativeOutputDirectory);
            }

            var baseName = Path.GetFileNameWithoutExtension(relative);
            if (!project.Options.EmitDeclarationOnly)
            {
                var generatedFileName = baseName + GetJavaScriptOutputExtension(file.Source.FilePath, project.Options);
                if (!paths.Add(PathUtilities.GetFullPath(Path.Combine(outputDirectory, generatedFileName))) ||
                    project.Options.SourceMap && !paths.Add(PathUtilities.GetFullPath(Path.Combine(outputDirectory, generatedFileName + ".map"))))
                {
                    return false;
                }
            }

            if (project.Options.Declaration || project.Options.EmitDeclarationOnly)
            {
                var declarationOutputDirectory = outputDirectory;
                if (project.Options.DeclarationDir is not null)
                {
                    declarationOutputDirectory = project.Options.DeclarationDir;
                    if (!string.IsNullOrEmpty(relativeOutputDirectory))
                    {
                        declarationOutputDirectory = Path.Combine(declarationOutputDirectory, relativeOutputDirectory);
                    }
                }

                var declarationFileName = baseName + GetDeclarationOutputExtension(file.Source.FilePath);
                if (!paths.Add(PathUtilities.GetFullPath(Path.Combine(declarationOutputDirectory, declarationFileName))) ||
                    project.Options.DeclarationMap && !paths.Add(PathUtilities.GetFullPath(Path.Combine(declarationOutputDirectory, declarationFileName + ".map"))))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static FileEmitResult GenerateFileEmit(
        CompilerProject project,
        FileCompilation file,
        string relative,
        Dictionary<string, SourceFileSyntax> projectFileIndex,
        bool resolveJsonModule,
        ModuleResolver moduleResolver,
        ConcurrentDictionary<string, Lazy<JavaScriptEmitOptions>> javaScriptOptionsCache,
        OutputDirectoryCache outputDirectories)
    {
        var artifacts = new List<EmitArtifact>(2);
        if (file.IsDeclarationFile)
        {
            return new FileEmitResult(artifacts, Skipped: false);
        }

        if (file.IsJsonFile)
        {
            if (resolveJsonModule && project.Options.OutDir is not null)
            {
                var jsonOutputPath = Path.Combine(project.Options.OutDir, relative);
                EnsureOutputDirectory(Path.GetDirectoryName(jsonOutputPath)!, outputDirectories);
                if (!string.Equals(PathUtilities.GetFullPath(jsonOutputPath), PathUtilities.GetFullPath(file.Source.FilePath), StringComparison.OrdinalIgnoreCase))
                {
                    var jsonBytes = File.ReadAllBytes(file.Source.FilePath);
                    if (jsonBytes.Length > 0 && jsonBytes[^1] != (byte)'\n')
                    {
                        var terminated = new byte[jsonBytes.Length + 1];
                        jsonBytes.CopyTo(terminated, 0);
                        terminated[^1] = (byte)'\n';
                        jsonBytes = terminated;
                    }

                    artifacts.Add(new EmitArtifact(jsonOutputPath, Text: null, Bytes: jsonBytes));
                }
                else
                {
                    artifacts.Add(new EmitArtifact(jsonOutputPath, Text: null, Bytes: null));
                }
            }

            return new FileEmitResult(artifacts, Skipped: false);
        }

        var relativeOutputDirectory = Path.GetDirectoryName(relative);
        var outputDirectory = project.Options.OutDir is null
            ? Path.GetDirectoryName(file.Source.FilePath)!
            : project.Options.OutDir;
        if (project.Options.OutDir is not null && !string.IsNullOrEmpty(relativeOutputDirectory))
        {
            outputDirectory = Path.Combine(outputDirectory, relativeOutputDirectory);
        }

        EnsureOutputDirectory(outputDirectory, outputDirectories);
        var baseName = Path.GetFileNameWithoutExtension(relative);
        var sourcePathInMap = Path.GetRelativePath(outputDirectory, file.Source.FilePath).Replace('\\', '/');
        if (!project.Options.EmitDeclarationOnly)
        {
            var generatedFileName = baseName + GetJavaScriptOutputExtension(file.Source.FilePath, project.Options);
            var javaScriptPath = Path.Combine(outputDirectory, generatedFileName);
            var javaScriptOptions = javaScriptOptionsCache.GetOrAdd(
                moduleResolver.GetJavaScriptEmitModuleKind(file.Source.FilePath),
                static (moduleKind, options) => CreateLazyJavaScriptEmitOptions(moduleKind, options),
                project.Options).Value;
            if (project.Options.SourceMap)
            {
                var sourceContent = project.Options.InlineSources ? file.Source.ToString(new TextSpan(0, file.Source.Length)) : null;
                var emitResult = new JavaScriptEmitter(javaScriptOptions, file.Semantics).EmitWithSourceMap(
                    file.Syntax,
                    generatedFileName,
                    sourcePathInMap,
                    sourceContent,
                    project.Options.InlineSources);
                artifacts.Add(new EmitArtifact(javaScriptPath, emitResult.JavaScript, Bytes: null));
                artifacts.Add(new EmitArtifact(
                    Path.Combine(outputDirectory, emitResult.SourceMapFileName),
                    emitResult.SourceMap,
                    Bytes: null));
            }
            else
            {
                artifacts.Add(new EmitArtifact(
                    javaScriptPath,
                    new JavaScriptEmitter(javaScriptOptions, file.Semantics).Emit(file.Syntax),
                    Bytes: null));
            }
        }

        if (project.Options.Declaration || project.Options.EmitDeclarationOnly)
        {
            var declarationOutputDirectory = outputDirectory;
            if (project.Options.DeclarationDir is not null)
            {
                declarationOutputDirectory = project.Options.DeclarationDir;
                if (!string.IsNullOrEmpty(relativeOutputDirectory))
                {
                    declarationOutputDirectory = Path.Combine(declarationOutputDirectory, relativeOutputDirectory);
                }
            }

            EnsureOutputDirectory(declarationOutputDirectory, outputDirectories);
            var declarationDiagnosticCount = file.Diagnostics.Count;
            var declarationFileName = baseName + GetDeclarationOutputExtension(file.Source.FilePath);
            var declarationPath = Path.Combine(declarationOutputDirectory, declarationFileName);
            var declarationSourcePathInMap = Path.GetRelativePath(declarationOutputDirectory, file.Source.FilePath).Replace('\\', '/');
            var strictNullChecks = project.Options.EffectiveStrictNullChecks;
            if (project.Options.DeclarationMap)
            {
                // The pinned oracle ignores inlineSources for declaration maps
                // (internal/compiler/emitter.go emitDeclarationFile).
                var emitResult = new DeclarationEmitter(
                    strictNullChecks,
                    projectFileIndex,
                    project.Options.Module,
                    resolveJsonModule,
                    moduleResolver,
                    file.Diagnostics).EmitWithSourceMap(
                    file.Syntax,
                    declarationFileName,
                    declarationSourcePathInMap);
                if (file.Diagnostics.Count > declarationDiagnosticCount)
                {
                    file.Diagnostics.SortAndDeduplicate();
                    return new FileEmitResult(artifacts, Skipped: true);
                }
                // The pinned oracle forwards sourceRoot/mapRoot to declaration maps even
                // though DeclarationEmitter's current signature does not accept them.
                var declaration = ApplyDeclarationMapRoot(
                    emitResult.Declaration,
                    project.Options.MapRoot,
                    declarationFileName);
                var declarationSourceMap = ApplySourceMapSourceRoot(
                    emitResult.SourceMap,
                    project.Options.SourceRoot);
                artifacts.Add(new EmitArtifact(declarationPath, declaration, Bytes: null));
                artifacts.Add(new EmitArtifact(
                    Path.Combine(declarationOutputDirectory, emitResult.SourceMapFileName),
                    declarationSourceMap,
                    Bytes: null));
            }
            else
            {
                var declaration = new DeclarationEmitter(
                    strictNullChecks,
                    projectFileIndex,
                    project.Options.Module,
                    resolveJsonModule,
                    moduleResolver,
                    file.Diagnostics).Emit(file.Syntax);
                if (file.Diagnostics.Count > declarationDiagnosticCount)
                {
                    file.Diagnostics.SortAndDeduplicate();
                    return new FileEmitResult(artifacts, Skipped: true);
                }
                artifacts.Add(new EmitArtifact(declarationPath, declaration, Bytes: null));
            }
        }

        return new FileEmitResult(artifacts, Skipped: false);
    }

    private static void EnsureOutputDirectory(string directory, OutputDirectoryCache outputDirectories)
    {
        outputDirectories.Ensure(directory);
    }

    private static void WriteFileEmit(FileEmitResult result, List<string> emitted, UTF8Encoding utf8)
    {
        foreach (var artifact in result.Artifacts)
        {
            if (artifact.Bytes is not null)
            {
                File.WriteAllBytes(artifact.Path, artifact.Bytes);
            }
            else if (artifact.Text is not null)
            {
                File.WriteAllText(artifact.Path, artifact.Text, utf8);
            }

            emitted.Add(artifact.Path);
        }
    }

    private static JavaScriptEmitOptions CreateJavaScriptEmitOptions(CompilerOptions options, string moduleKind) =>
        new(moduleKind, options.Target)
        {
            UseDefineForClassFields = options.UseDefineForClassFields,
            ExperimentalDecorators = options.EffectiveExperimentalDecorators,
            // Provenance: core.CompilerOptions.ShouldPreserveConstEnums treats isolatedModules
            // (including verbatimModuleSyntax) as an implicit request to retain const enums.
            PreserveConstEnums = options.PreserveConstEnums == true || options.EffectiveIsolatedModules,
            NoEmitHelpers = options.NoEmitHelpers,
            ImportHelpers = options.ImportHelpers,
            RewriteRelativeImportExtensions = options.RewriteRelativeImportExtensions,
            EmitDecoratorMetadata = options.EffectiveEmitDecoratorMetadata,
            SourceRoot = options.SourceRoot ?? string.Empty,
            MapRoot = options.MapRoot ?? string.Empty,
            Jsx = options.Jsx,
            JsxFactory = options.JsxFactory,
            JsxFragmentFactory = options.JsxFragmentFactory,
            JsxImportSource = options.JsxImportSource,
            ReactNamespace = options.ReactNamespace,
        };

    private static Lazy<JavaScriptEmitOptions> CreateLazyJavaScriptEmitOptions(
        string moduleKind,
        CompilerOptions options) =>
        new(() => CreateJavaScriptEmitOptions(options, moduleKind), LazyThreadSafetyMode.ExecutionAndPublication);

    private static string GetJavaScriptOutputExtension(string sourceFilePath, CompilerOptions options)
    {
        if (sourceFilePath.EndsWith(".mts", StringComparison.OrdinalIgnoreCase))
        {
            return ".mjs";
        }

        if (sourceFilePath.EndsWith(".cts", StringComparison.OrdinalIgnoreCase))
        {
            return ".cjs";
        }

        if (options.HasExplicitJsx &&
            string.Equals(options.Jsx, "preserve", StringComparison.OrdinalIgnoreCase) &&
            (sourceFilePath.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ||
             sourceFilePath.EndsWith(".jsx", StringComparison.OrdinalIgnoreCase)))
        {
            return ".jsx";
        }

        return ".js";
    }

    private static string GetDeclarationOutputExtension(string sourceFilePath)
    {
        if (sourceFilePath.EndsWith(".mts", StringComparison.OrdinalIgnoreCase))
        {
            return ".d.mts";
        }

        if (sourceFilePath.EndsWith(".cts", StringComparison.OrdinalIgnoreCase))
        {
            return ".d.cts";
        }

        return ".d.ts";
    }

    private static string ApplyDeclarationMapRoot(string declaration, string? mapRoot, string declarationFileName)
    {
        if (string.IsNullOrEmpty(mapRoot))
        {
            return declaration;
        }

        const string marker = "//# sourceMappingURL=";
        var markerIndex = declaration.LastIndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return declaration;
        }

        var mapDirectory = mapRoot.Replace('\\', '/').TrimEnd('/');
        var mapUrl = SourceMapBuilder.EncodeUri(mapDirectory + "/" + declarationFileName + ".map");
        return declaration[..(markerIndex + marker.Length)] + mapUrl;
    }

    private static string ApplySourceMapSourceRoot(string sourceMap, string? sourceRoot)
    {
        if (string.IsNullOrEmpty(sourceRoot))
        {
            return sourceMap;
        }

        var normalized = sourceRoot.Replace('\\', '/');
        if (!normalized.EndsWith('/'))
        {
            normalized += "/";
        }

        const string placeholder = "\"sourceRoot\":\"\"";
        if (!sourceMap.Contains(placeholder, StringComparison.Ordinal))
        {
            return sourceMap;
        }

        var encoded = EncodeSourceMapString(normalized);
        return sourceMap.Replace(placeholder, "\"sourceRoot\":" + encoded, StringComparison.Ordinal);
    }

    private static string EncodeSourceMapString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var character = value[i];
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u00");
                        builder.Append("0123456789abcdef"[character >> 4]);
                        builder.Append("0123456789abcdef"[character & 0x0f]);
                    }
                    else if (char.IsHighSurrogate(character) &&
                             i + 1 < value.Length &&
                             char.IsLowSurrogate(value[i + 1]))
                    {
                        builder.Append(character);
                        builder.Append(value[++i]);
                    }
                    else if (char.IsSurrogate(character))
                    {
                        builder.Append('\ufffd');
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    private static string GetEmissionRoot(CompilerProject project, IReadOnlyList<FileCompilation> files)
    {
        var root = project.Options.RootDir;
        if (root is null)
        {
            var sourceFiles = files
                .Where(static file => !file.IsDeclarationFile && !file.IsJsonFile)
                .Select(static file => file.Source.FilePath)
                .ToArray();
            root = sourceFiles.Length > 0
                ? GetCommonDirectory(sourceFiles.Select(Path.GetDirectoryName)!)
                : files.Count > 0
                    ? GetCommonDirectory(files.Select(static file => Path.GetDirectoryName(file.Source.FilePath)!))
                    : project.Directory;
        }

        return root;
    }

    private static string GetCommonDirectory(IEnumerable<string> directories)
    {
        var parts = directories.Select(static directory => directory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).ToArray();
        if (parts.Length == 0)
        {
            return ".";
        }

        var common = new List<string>();
        var minimumLength = parts.Min(static part => part.Length);
        for (var i = 0; i < minimumLength; i++)
        {
            var candidate = parts[0][i];
            if (parts.All(part => string.Equals(part[i], candidate, StringComparison.OrdinalIgnoreCase)))
            {
                common.Add(candidate);
            }
            else
            {
                break;
            }
        }

        var result = string.Join(Path.DirectorySeparatorChar, common);
        return result.Length == 0 ? Path.DirectorySeparatorChar.ToString() : result;
    }
}
