using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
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
        var syntax = ParseSourceFileRobust(source, diagnostics);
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
        var hasConfigFileProgramErrors = !string.IsNullOrEmpty(project.ConfigPath)
            ? project.ConfigDiagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            : project.ConfigDiagnostics.Any(static diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error &&
                diagnostic.Code is 6053 or 6054 or 6231 or 6504);
        var hasOptionErrors =
            projectDiagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) ||
            hasConfigFileProgramErrors ||
            project.ConfigDiagnostics.Any(static diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error &&
                diagnostic.Code is 5023 or 5024 or 5025 or 6046);
        // Provenance: pinned typescript-go internal/compiler/program.go
        // GetDiagnosticsOfAnyProgram short-circuits per-file include/semantic diagnostics
        // after program-level option or file-resolution diagnostics. Config parsing diagnostics
        // such as unknown options remain non-short-circuiting and can coexist with TS6059.
        var hasRootDirBlockingProgramErrors =
            projectDiagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) ||
            project.ConfigDiagnostics.Any(static diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error &&
                diagnostic.Code is 6053 or 6054 or 6231 or 6504);
        var allProjectDiagnostics = project.ConfigDiagnostics
            .Concat(projectDiagnostics)
            .ToList();
        var validateOptionsElapsed = Stopwatch.GetElapsedTime(phaseStarted);
        // Checker resolves omitted/explicit values through the Effective* properties, keeping
        // CompilerProject.Options' raw omitted state intact.
        phaseStarted = Stopwatch.GetTimestamp();
        var moduleResolver = new ModuleResolver(options);
        var graph = ModuleGraph.Build(project, moduleResolver);
        var rootDirDiagnostics = CollectRootDirDiagnostics(graph, project);
        var deferredParseGrammarDiagnostics =
            new Dictionary<SourceModule, List<Diagnostic>>(ReferenceEqualityComparer.Instance);
        foreach (var module in graph.Modules)
        {
            var deferred = module.Diagnostics.ExtractParseGrammarDiagnostics();
            if (deferred.Count > 0)
            {
                deferredParseGrammarDiagnostics[module] = deferred;
            }

            module.Diagnostics.MarkParseDiagnosticBoundary();
        }

        var typeReferenceDiagnostics = ExpandTripleSlashTypeReferences(graph, moduleResolver, options);
        var buildModuleGraphElapsed = Stopwatch.GetElapsedTime(phaseStarted);
        phaseStarted = Stopwatch.GetTimestamp();
        IReadOnlyList<string> referencedLibraries = options.NoLib
            ? Array.Empty<string>()
            : ModuleGraph.GetReferencedLibraries(graph.Modules);
        var referenceLibraryDiagnostics = options.NoLib
            ? new List<PendingReferenceTypeDiagnostic>()
            : CollectReferenceLibraryDiagnostics(graph.Modules);
        var libraries = new BundledLibraryLoader(options, referencedLibraries);
        var resolveLibrariesElapsed = Stopwatch.GetElapsedTime(phaseStarted);

        var parseDiagnostics = graph.Modules.ToDictionary(
            static module => module,
            static module => module.Diagnostics.Diagnostics.ToArray());
        var parseDiagnosticCounts = parseDiagnostics.ToDictionary(
            static pair => pair.Key,
            static pair => pair.Value.Length);
        var syntaxErrorModules = graph.Modules
            .Where(module => module.Diagnostics.Diagnostics.Any(static diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error &&
                // TS1071 is a grammar modifier diagnostic emitted by the parser here;
                // the pinned typescript-go reports it from the checker and continues semantic
                // checking, so it must not discard read-only index signature write checks.
                // TS1024/1172/1175 are parser-emitted grammar diagnostics that pinned
                // typescript-go reports from the checker while continuing semantic checks.
                diagnostic.Code is not (1024 or 1028 or 1031 or 1071 or 1090 or 1172 or 1175 or 1235 or 1243 or 1244 or 1253 or 1274 or 1319 or 18010 or 2404 or 2483 or 6059)))
            .ToHashSet();
        // Provenance: pinned typescript-go internal/compiler/fileloader.go and
        // internal/compiler/program.go. Triple-slash reference-path failures are include
        // processor diagnostics collected during semantic checking, not parser errors, so
        // the synthetic module carrying them must not short-circuit located TS6059 or
        // checker execution. Project-level file-resolution errors in ConfigDiagnostics still
        // take the program diagnostic path above.
        var hasBlockingSyntaxErrors = syntaxErrorModules.Any(static module =>
            !module.IsReferencePathDiagnosticModule);
        ReportTypeReferenceDiagnostics(typeReferenceDiagnostics);
        ReportTypeReferenceDiagnostics(referenceLibraryDiagnostics);
        if (!hasRootDirBlockingProgramErrors && !hasBlockingSyntaxErrors)
        {
            ReportTypeReferenceDiagnostics(rootDirDiagnostics.Located);
            allProjectDiagnostics.AddRange(rootDirDiagnostics.Global);
        }
        var preBindDiagnosticCounts = graph.Modules.ToDictionary(
            static module => module,
            static module => module.Diagnostics.Count);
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
        HashSet<string>? declaredGlobalTypes = null;
        if (!hasOptionErrors && options.NoLib)
        {
            declaredGlobalTypes = graph.Modules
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

            requiredGlobalTypes.Sort(StringComparer.Ordinal);
            foreach (var globalType in requiredGlobalTypes)
            {
                if (!declaredGlobalTypes.Contains(globalType))
                {
                    hasMissingCoreGlobals = true;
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
            hasBlockingSyntaxErrors,
            allProjectDiagnostics.Count,
            deferredParseGrammarDiagnostics.Count > 0);
        var requiresTypedPropertyDescriptor = false;
        foreach (var module in graph.Modules)
        {
            deferredParseGrammarDiagnostics.TryGetValue(module, out var deferredGrammarDiagnostics);
            var grammarChecksRunForModule =
                !(options.NoCheck || module.Syntax.IsNoCheck) &&
                !(options.SkipLibCheck && module.IsDeclarationFile) &&
                !hasMissingCoreGlobals &&
                !hasBlockingSyntaxErrors;
            var checkerRunsForModule = !hasOptionErrors && grammarChecksRunForModule;
            if (parallelModuleResults.TryGetValue(module, out var completedParallelModule))
            {
                if (checkerRunsForModule && deferredGrammarDiagnostics is not null)
                {
                    completedParallelModule.Diagnostics.AppendRange(deferredGrammarDiagnostics);
                }

                if (options.NoCheck || module.Syntax.IsNoCheck)
                {
                    completedParallelModule.Diagnostics.ReplaceWith(parseDiagnostics[module]);
                }

                if (checkerRunsForModule && deferredGrammarDiagnostics is not null)
                {
                    completedParallelModule.Diagnostics.RemoveSuppressedByComments(
                        module.Source,
                        module.Syntax.CommentDirectives,
                        reportUnused: false);
                }

                completedParallelModule.Diagnostics.SortAndDeduplicate();

                requiresTypedPropertyDescriptor |=
                    checkerRunsForModule && module.Checker!.RequiresTypedPropertyDescriptor;
                checkedModules.Add(completedParallelModule);
                continue;
            }

            if (hasOptionErrors)
            {
                // tsgo suppresses semantic diagnostics when configuration validation fails, but
                // still parses files and emits JavaScript for valid source files.
                if (grammarChecksRunForModule)
                {
                    var grammarChecker = module.Checker ?? new Checker(module, graph.Context, libraries);
                    grammarChecker.CheckDeclarationGrammarOnly();
                    if (deferredGrammarDiagnostics is not null)
                    {
                        module.Diagnostics.AppendRange(deferredGrammarDiagnostics);
                    }

                    module.Diagnostics.RemoveSuppressedByComments(
                        module.Source,
                        module.Syntax.CommentDirectives,
                        reportUnused: false);
                }

                module.Diagnostics.SortAndDeduplicate();
                var parseOnlySemantics = new SemanticModel(module.Syntax, module.Types, module.Values, module.Diagnostics, module.Imports);
                checkedModules.Add((module, parseOnlySemantics, module.Diagnostics));
                continue;
            }

            if (options.NoCheck || module.Syntax.IsNoCheck)
            {
                // Provenance: pinned typescript-go internal/compiler/program.go
                // getBindAndCheckDiagnosticsWithChecker skips diagnostics when a
                // leading @ts-nocheck pragma disables checking for the file. Syntax
                // diagnostics remain; checking still runs to populate symbols for
                // emitted declarations and importers, then its diagnostics are dropped.
                if (syntaxErrorModules.Contains(module))
                {
                    module.Diagnostics.ReplaceWith(parseDiagnostics[module]);
                    module.Diagnostics.SortAndDeduplicate();
                    var parseOnlySemantics = new SemanticModel(
                        module.Syntax,
                        module.Types,
                        module.Values,
                        module.Diagnostics,
                        module.Imports);
                    checkedModules.Add((module, parseOnlySemantics, module.Diagnostics));
                    continue;
                }

                var noCheckSemantics = module.Checker!.Check();
                module.Diagnostics.ReplaceWith(parseDiagnostics[module]);
                if (checkerRunsForModule && deferredGrammarDiagnostics is not null)
                {
                    module.Diagnostics.AppendRange(deferredGrammarDiagnostics);
                    module.Diagnostics.RemoveSuppressedByComments(
                        module.Source,
                        module.Syntax.CommentDirectives,
                        reportUnused: false);
                }

                module.Diagnostics.SortAndDeduplicate();
                checkedModules.Add((module, noCheckSemantics, module.Diagnostics));
                continue;
            }

            SemanticModel semantics;
            if (syntaxErrorModules.Contains(module))
            {
                // Provenance: pinned typescript-go internal/compiler/program.go
                // GetDiagnosticsOfAnyProgram returns program syntax diagnostics without running
                // binding, module linkage, or semantic checking when any file has a blocking
                // syntax error. Discard binder/module-resolution diagnostics while preserving
                // parser and program-level triple-slash diagnostics captured before binding.
                module.Diagnostics.Truncate(preBindDiagnosticCounts[module]);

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
                var normalModule = CheckNormalModule(
                    module,
                    project,
                    graph,
                    moduleResolver,
                    externalHelperModuleCache,
                    checkerRunsForModule ? deferredGrammarDiagnostics : null);
                requiresTypedPropertyDescriptor |= module.Checker!.RequiresTypedPropertyDescriptor;
                checkedModules.Add(normalModule);
                continue;
            }
            if (checkerRunsForModule && deferredGrammarDiagnostics is not null)
            {
                module.Diagnostics.AppendRange(deferredGrammarDiagnostics);
            }

            module.Diagnostics.SortAndDeduplicate();
            module.Diagnostics.RemoveSuppressedByComments(
                module.Source,
                module.Syntax.CommentDirectives,
                reportUnused: false);
            checkedModules.Add((module, semantics, module.Diagnostics));
        }

        if (!hasOptionErrors &&
            options.NoLib &&
            options.EffectiveExperimentalDecorators &&
            !hasMissingCoreGlobals &&
            requiresTypedPropertyDescriptor &&
            declaredGlobalTypes is not null &&
            !declaredGlobalTypes.Contains("TypedPropertyDescriptor"))
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // initializeGlobalTypes resolves core globals first, then
            // newTypedPropertyDescriptorType lazily resolves TypedPropertyDescriptor only
            // when checking actually reaches a legacy method/accessor decorator.
            allProjectDiagnostics.Add(new Diagnostic(
                string.Empty,
                default,
                DiagnosticSeverity.Error,
                2318,
                DiagnosticMessages.Format(2318, "TypedPropertyDescriptor")));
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

        var hasAnyDiagnostics = allProjectDiagnostics.Count > 0 ||
            files.Any(static file => file.Diagnostics.Count > 0);
        var emitted = new List<string>();
        var emitSkipped = false;
        if (emit && !project.Options.NoEmit)
        {
            if (hasAnyDiagnostics && project.Options.NoEmitOnError)
            {
                emitSkipped = true;
            }
            else
            {
                emitSkipped = EmitFiles(project, files, emitted, allProjectDiagnostics);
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
        ModuleResolver resolver,
        CompilerOptions options)
    {
        var pendingDiagnostics = new List<PendingReferenceTypeDiagnostic>();
        if (options.NoResolve)
        {
            return pendingDiagnostics;
        }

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

                EnsureGraphModule(context, resolved.FilePath, resolver, options);
            }
        }

        return pendingDiagnostics;
    }

    private static void ReportTypeReferenceDiagnostics(IReadOnlyList<PendingReferenceTypeDiagnostic> diagnostics)
    {
        foreach (var group in diagnostics.GroupBy(static diagnostic => diagnostic.Module))
        {
            var pending = new DiagnosticBag();
            foreach (var diagnostic in group)
            {
                pending.ReportError(
                    diagnostic.Module.Source,
                    diagnostic.Span,
                    diagnostic.Code,
                    diagnostic.Message);
            }

            // Provenance: pinned typescript-go internal/compiler/program.go
            // getDiagnosticsWithPrecedingDirectives filters include-processor diagnostics
            // without consuming @ts-expect-error, so ordinary checking can still report TS2578.
            pending.RemoveSuppressedByComments(
                group.Key.Source,
                group.Key.Syntax.CommentDirectives,
                reportUnused: false,
                consumeExpectErrors: false);
            group.Key.Diagnostics.AddRange(pending);
        }
    }

    private static List<PendingReferenceTypeDiagnostic> CollectReferenceLibraryDiagnostics(
        IReadOnlyList<SourceModule> modules)
    {
        var diagnostics = new List<PendingReferenceTypeDiagnostic>();
        foreach (var module in modules)
        {
            foreach (var directive in ModuleGraph.GetReferencedLibraryDirectives(module))
            {
                if (BundledLibraryLoader.TryResolveReferenceLibrary(directive.Name, out _))
                {
                    continue;
                }

                // Provenance: pinned typescript-go internal/compiler/processingDiagnostic.go.
                var libName = directive.Name.ToLowerInvariant();
                var unqualifiedLibName = libName;
                if (unqualifiedLibName.StartsWith("lib.", StringComparison.Ordinal))
                {
                    unqualifiedLibName = unqualifiedLibName[4..];
                }

                if (unqualifiedLibName.EndsWith(".d.ts", StringComparison.Ordinal))
                {
                    unqualifiedLibName = unqualifiedLibName[..^5];
                }

                var suggestion = BundledLibraryLoader.IsReferenceLibraryKey(unqualifiedLibName)
                    ? string.Empty
                    : BundledLibraryLoader.GetReferenceLibrarySpellingSuggestion(unqualifiedLibName);
                diagnostics.Add(suggestion.Length > 0
                    ? new PendingReferenceTypeDiagnostic(
                        module,
                        directive.Span,
                        2727,
                        DiagnosticMessages.Format(2727, libName, suggestion))
                    : new PendingReferenceTypeDiagnostic(
                        module,
                        directive.Span,
                        2726,
                        DiagnosticMessages.Format(2726, libName)));
            }
        }

        return diagnostics;
    }

    private static (List<PendingReferenceTypeDiagnostic> Located, List<Diagnostic> Global)
        CollectRootDirDiagnostics(ModuleGraph graph, CompilerProject project)
    {
        var located = new List<PendingReferenceTypeDiagnostic>();
        var global = new List<Diagnostic>();
        var options = project.Options;
        string? rootDirectory;
        if (options.RootDir is not null)
        {
            try
            {
                rootDirectory = Path.GetFullPath(
                    Path.IsPathRooted(options.RootDir)
                        ? options.RootDir
                        : Path.Combine(project.Directory, options.RootDir));
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                rootDirectory = ProjectLoader.CombinePathText(project.Directory, options.RootDir);
            }
        }
        else if (!string.IsNullOrEmpty(project.ConfigPath) &&
                 (!string.IsNullOrEmpty(options.OutDir) ||
                  (!string.IsNullOrEmpty(options.SourceRoot) && (options.SourceMap || options.InlineSourceMap)) ||
                  (!string.IsNullOrEmpty(options.MapRoot) && (options.SourceMap || options.DeclarationMap)) ||
                  options.HasCompositeOrDeclaration && !string.IsNullOrEmpty(options.DeclarationDir)))
        {
            rootDirectory = Path.GetFullPath(project.Directory);
        }
        else
        {
            return (located, global);
        }

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var normalizedRoot = rootDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;
        var rootFiles = new HashSet<string>(
            project.SourceFiles.Select(PathUtilities.GetFullPath),
            comparer);
        var inclusionReasons = new Dictionary<string, string>(comparer);
        var importerOrder = new Dictionary<string, int>(comparer);
        var importerRank = 0;
        foreach (var pair in project.FileInclusionReasons)
        {
            var normalizedInclusionPath = PathUtilities.GetFullPath(pair.Key);
            inclusionReasons[normalizedInclusionPath] = pair.Value;
            importerOrder.TryAdd(normalizedInclusionPath, importerRank++);
        }

        var incomingImports = new Dictionary<string, List<(SourceModule Importer, string RawSpecifier, TextSpan SpecifierSpan)>>(comparer);
        foreach (var module in graph.Modules)
        {
            var moduleImports = new List<(string ResolvedPath, string RawSpecifier, TextSpan SpecifierSpan, bool IsStatic)>();
            foreach (var edge in module.Edges.Values)
            {
                if (edge.Resolution?.FilePath is { } resolvedPath)
                {
                    moduleImports.Add((
                        PathUtilities.GetFullPath(resolvedPath),
                        edge.RawSpecifier,
                        edge.SpecifierSpan,
                        edge.Node is StatementSyntax));
                }
            }

            foreach (var reference in module.ImportTypeReferences)
            {
                moduleImports.Add((
                    PathUtilities.GetFullPath(reference.ResolvedFilePath),
                    reference.RawSpecifier,
                    reference.SpecifierSpan,
                    IsStatic: false));
            }

            // Provenance: pinned typescript-go internal/parser/references.go collects
            // top-level static imports first, then dynamic import() calls and literal
            // import-type nodes together in source order.
            foreach (var import in moduleImports
                .OrderBy(static item => item.IsStatic ? 0 : 1)
                .ThenBy(static item => item.SpecifierSpan.Start))
            {
                var normalizedPath = import.ResolvedPath;
                if (!incomingImports.TryGetValue(normalizedPath, out var importList))
                {
                    incomingImports[normalizedPath] = importList = [];
                }

                importList.Add((module, import.RawSpecifier, import.SpecifierSpan));
            }
        }

        foreach (var key in incomingImports.Keys.ToArray())
        {
            var orderedImports = incomingImports[key]
                .Select((item, index) => (Item: item, Index: index))
                .OrderBy(entry => importerOrder.TryGetValue(
                    PathUtilities.GetFullPath(entry.Item.Importer.FilePath),
                    out var rank)
                    ? rank
                    : int.MaxValue)
                .ThenBy(static entry => entry.Index)
                .Select(static entry => entry.Item)
                .ToList();
            incomingImports[key] = orderedImports;
        }

        foreach (var module in graph.Modules)
        {
            if (module.IsDeclarationFile || project.TypeDirectiveFiles.Contains(module.FilePath))
            {
                continue;
            }

            var fullPath = PathUtilities.GetFullPath(module.FilePath);
            if (string.Equals(fullPath, normalizedRoot, comparison) ||
                fullPath.StartsWith(rootPrefix, comparison))
            {
                continue;
            }

            // Provenance: pinned typescript-go internal/compiler/program.go
            // checkSourceFilesBelongToPath and processingDiagnostic.go file include chains.
            var displayPath = fullPath.Replace('\\', '/');
            var displayRoot = rootDirectory.Replace('\\', '/');
            var message = DiagnosticMessages.Format(6059, displayPath, displayRoot);
            var reasons = new List<string>();
            var hasImport = incomingImports.TryGetValue(fullPath, out var incoming);
            if (hasImport)
            {
                foreach (var import in incoming!)
                {
                    reasons.Add(DiagnosticMessages.Format(
                        1393,
                        import.RawSpecifier,
                        PathUtilities.GetFullPath(import.Importer.FilePath).Replace('\\', '/')));
                }
            }

            if (rootFiles.Contains(fullPath))
            {
                reasons.Add(inclusionReasons.TryGetValue(fullPath, out var reason) &&
                    !string.IsNullOrWhiteSpace(reason)
                    ? reason
                    : DiagnosticMessages.Format(1409));
            }

            if (reasons.Count > 0 && (!hasImport || reasons.Count > 1))
            {
                message += "\n  " + DiagnosticMessages.Format(1430);
                foreach (var reason in reasons)
                {
                    message += "\n    " + reason;
                }
            }

            if (hasImport && incoming is { Count: > 0 })
            {
                var primaryImport = incoming[0];
                located.Add(new PendingReferenceTypeDiagnostic(
                    primaryImport.Importer,
                    primaryImport.SpecifierSpan,
                    6059,
                    message));
            }
            else
            {
                global.Add(new Diagnostic(
                    string.Empty,
                    default,
                    DiagnosticSeverity.Error,
                    6059,
                    message));
            }
        }

        return (located, global);
    }

    private static void EnsureGraphModule(
        ModuleLinkContext context,
        string filePath,
        ModuleResolver resolver,
        CompilerOptions options)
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
        var syntax = ParseSourceFileRobust(source, diagnostics, experimentalDecorators: options.EffectiveExperimentalDecorators);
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
            foreach (var directive in ModuleGraph.EnumerateReferencePathDirectiveSpans(source))
            {
                var resolution = ModuleGraph.ResolveReferencePath(directory, directive.PathText, options);
                if (resolution.FilePath is not null)
                {
                    EnsureGraphModule(context, resolution.FilePath, resolver, options);
                }
                else if (!options.NoCheck && !syntax.IsNoCheck)
                {
                    module.Diagnostics.ReportError(
                        source,
                        directive.PathSpan,
                        resolution.Code,
                        resolution.Message);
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
                EnsureGraphModule(context, resolution.FilePath, resolver, options);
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

    private static (
        SourceModule Module,
        SemanticModel Semantics,
        DiagnosticBag Diagnostics) CheckNormalModule(
        SourceModule module,
        CompilerProject project,
        ModuleGraph graph,
        ModuleResolver moduleResolver,
        Dictionary<string, SourceModule?>? externalHelperModuleCache,
        IReadOnlyList<Diagnostic>? deferredParseGrammarDiagnostics = null)
    {
        var semantics = HasDeepStructuredStatements(module.Syntax.Statements)
            ? RunOnLargeStack(module.Checker.Check)
            : module.Checker.Check();
        ReportExternalHelperDiagnostics(
            module,
            project,
            graph.Context,
            moduleResolver,
            externalHelperModuleCache);
        if (deferredParseGrammarDiagnostics is not null)
        {
            module.Diagnostics.AppendRange(deferredParseGrammarDiagnostics);
        }

        module.Diagnostics.SortAndDeduplicate();
        module.Diagnostics.RemoveSuppressedByComments(
            module.Source,
            module.Syntax.CommentDirectives,
            reportUnused: true);
        return (module, semantics, module.Diagnostics);
    }

    private static T RunOnLargeStack<T>(Func<T> action)
    {
        T? result = default;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = action();
                }
                catch (Exception exception)
                {
                    failure = ExceptionDispatchInfo.Capture(exception);
                }
            },
            32 * 1024 * 1024)
        {
            IsBackground = true,
            Name = "tscs deep statement checker",
        };
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result!;
    }

    internal static SourceFileSyntax ParseSourceFileRobust(
        SourceText source,
        DiagnosticBag diagnostics,
        bool experimentalDecorators = false)
    {
        if (HasDeepDelimiterNesting(source))
        {
            return RunOnLargeStack(() => Parser.ParseSourceFile(
                source,
                diagnostics,
                experimentalDecorators: experimentalDecorators));
        }

        return Parser.ParseSourceFile(
            source,
            diagnostics,
            experimentalDecorators: experimentalDecorators);
    }

    private static bool HasDeepDelimiterNesting(SourceText source)
    {
        if (source.Length < 1024)
        {
            return false;
        }

        var depth = 0;
        foreach (var value in source.Memory.Span)
        {
            if (value is (byte)'{' or (byte)'(' or (byte)'[')
            {
                if (++depth >= 128)
                {
                    return true;
                }
            }
            else if (value is (byte)'}' or (byte)')' or (byte)']' && depth > 0)
            {
                depth--;
            }
        }

        return false;
    }

    // The semantic statement walker uses the normal stack for nested control-flow
    // checking. Ordinary files stay on the caller's stack; unusually deep but valid
    // statement nesting gets bounded extra stack so checking does not abort the process.
    private static bool HasDeepStructuredStatements(
        IReadOnlyList<StatementSyntax> statements,
        int threshold = 128)
    {
        var hasStructuredRoot = false;
        for (var index = 0; index < statements.Count; index++)
        {
            if (IsNestedStatementContainer(statements[index]))
            {
                hasStructuredRoot = true;
                break;
            }
        }

        if (!hasStructuredRoot)
        {
            return false;
        }

        var pending = new Stack<(StatementSyntax Statement, int Depth)>();
        for (var index = statements.Count - 1; index >= 0; index--)
        {
            if (IsNestedStatementContainer(statements[index]))
            {
                pending.Push((statements[index], 1));
            }
        }

        while (pending.Count > 0)
        {
            var (statement, depth) = pending.Pop();
            if (depth >= threshold)
            {
                return true;
            }

            switch (statement)
            {
                case BlockSyntax block:
                    Push(block.Statements, depth + 1);
                    break;
                case IfStatementSyntax ifStatement:
                    pending.Push((ifStatement.ThenStatement, depth + 1));
                    if (ifStatement.ElseStatement is not null)
                    {
                        pending.Push((ifStatement.ElseStatement, depth + 1));
                    }

                    break;
                case WhileStatementSyntax whileStatement:
                    pending.Push((whileStatement.Statement, depth + 1));
                    break;
                case DoStatementSyntax doStatement:
                    pending.Push((doStatement.Statement, depth + 1));
                    break;
                case ForStatementSyntax forStatement:
                    pending.Push((forStatement.Statement, depth + 1));
                    break;
                case ForInStatementSyntax forInStatement:
                    pending.Push((forInStatement.Statement, depth + 1));
                    break;
                case ForOfStatementSyntax forOfStatement:
                    pending.Push((forOfStatement.Statement, depth + 1));
                    break;
                case WithStatementSyntax withStatement:
                    pending.Push((withStatement.Statement, depth + 1));
                    break;
                case LabeledStatementSyntax labeledStatement:
                    pending.Push((labeledStatement.Statement, depth + 1));
                    break;
                case TryStatementSyntax tryStatement:
                    pending.Push((tryStatement.TryBlock, depth + 1));
                    if (tryStatement.CatchClause is { } catchClause)
                    {
                        pending.Push((catchClause.Block, depth + 1));
                    }

                    if (tryStatement.FinallyBlock is { } finallyBlock)
                    {
                        pending.Push((finallyBlock, depth + 1));
                    }

                    break;
                case SwitchStatementSyntax switchStatement:
                    foreach (var clause in switchStatement.Clauses)
                    {
                        Push(clause.Statements, depth + 1);
                    }

                    break;
                case ModuleDeclarationSyntax moduleDeclaration:
                    if (moduleDeclaration.ModuleBlock is { } moduleBlock)
                    {
                        Push(moduleBlock.Statements, depth + 1);
                    }
                    else if (moduleDeclaration.Body is StatementSyntax nestedStatement)
                    {
                        pending.Push((nestedStatement, depth + 1));
                    }

                    break;
            }

            void Push(IReadOnlyList<StatementSyntax> children, int childDepth)
            {
                for (var index = children.Count - 1; index >= 0; index--)
                {
                    pending.Push((children[index], childDepth));
                }
            }
        }

        return false;

        static bool IsNestedStatementContainer(StatementSyntax statement) =>
            statement is BlockSyntax or IfStatementSyntax or WhileStatementSyntax or DoStatementSyntax or
                ForStatementSyntax or ForInStatementSyntax or ForOfStatementSyntax or WithStatementSyntax or
                LabeledStatementSyntax or TryStatementSyntax or SwitchStatementSyntax or ModuleDeclarationSyntax;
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
        bool hasBlockingSyntaxErrors,
        int projectDiagnosticCount,
        bool hasDeferredParseGrammarDiagnostics)
    {
        var results = new Dictionary<
            SourceModule,
            (SourceModule Module, SemanticModel Semantics, DiagnosticBag Diagnostics)>(
            ReferenceEqualityComparer.Instance);
        if (hasOptionErrors ||
            project.Options.NoCheck ||
            hasDeferredParseGrammarDiagnostics ||
            hasMissingCoreGlobals ||
            projectDiagnosticCount != 0 ||
            hasBlockingSyntaxErrors ||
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
            var hasModuleDeclaration = false;
            for (var statementIndex = 0; statementIndex < module.Syntax.Statements.Count; statementIndex++)
            {
                if (module.Syntax.Statements[statementIndex] is ModuleDeclarationSyntax)
                {
                    hasModuleDeclaration = true;
                    break;
                }
            }

            if (module.IsDeclarationFile ||
                module.IsJsonFile ||
                module.IsGeneratedLibrary ||
                module.IsAmbientContext ||
                !module.Syntax.IsExternalModule ||
                !module.FilePath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
                module.Diagnostics.HasErrors ||
                module.Source.Memory.Span.IndexOf("///"u8) >= 0 ||
                hasModuleDeclaration)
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
        var declaredTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in graph.Modules)
        {
            if (module.Edges.Count != 0 ||
                module.Imports.Count != 0 ||
                module.Diagnostics.Count != 0 ||
                incomingPaths.Contains(module.FilePath) ||
                !IsParallelEligibleIsolatedModule(module.Syntax, declaredTypes))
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

    private static bool IsParallelEligibleIsolatedModule(SourceFileSyntax syntax, HashSet<string> declaredTypes)
    {
        declaredTypes.Clear();
        if (!syntax.IsExternalModule)
        {
            return false;
        }

        var statements = syntax.Statements;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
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

        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            switch (statement)
            {
                case InterfaceDeclarationSyntax declaration:
                    var members = declaration.Members;
                    for (var memberIndex = 0; memberIndex < members.Count; memberIndex++)
                    {
                        var member = members[memberIndex];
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
                    var declarations = variableStatement.DeclarationList.Declarations;
                    for (var declarationIndex = 0; declarationIndex < declarations.Count; declarationIndex++)
                    {
                        var variable = declarations[declarationIndex];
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
                AreParallelSafeInitializers(array.Elements),
            ObjectLiteralExpressionSyntax objectLiteral =>
                AreParallelSafeObjectProperties(objectLiteral.Properties),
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

    private static bool AreParallelSafeInitializers(IReadOnlyList<ExpressionSyntax> elements)
    {
        for (var index = 0; index < elements.Count; index++)
        {
            if (!IsParallelSafeInitializer(elements[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreParallelSafeObjectProperties(IReadOnlyList<ObjectLiteralElementSyntax> properties)
    {
        for (var index = 0; index < properties.Count; index++)
        {
            var property = properties[index];
            if (property is not PropertyAssignmentSyntax
                {
                    HasDecorators: false,
                    Name: IdentifierNameSyntax or LiteralNameSyntax,
                    Initializer: { } initializer,
                } ||
                !IsParallelSafeInitializer(initializer))
            {
                return false;
            }
        }

        return true;
    }

    private static bool EmitFiles(
        CompilerProject project,
        IReadOnlyList<FileCompilation> files,
        List<string> emitted,
        List<Diagnostic> projectDiagnostics)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var projectFileIndex = DeclarationEmitter.BuildProjectFileIndex(files.Select(static file => file.Syntax));
        var emissionRoot = GetEmissionRoot(project, files);
        string[] relativePaths;
        try
        {
            relativePaths = files.Select(file => Path.GetRelativePath(emissionRoot, file.Source.FilePath)).ToArray();
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            relativePaths = files.Select(static file => file.Source.FilePath).ToArray();
        }
        var resolveJsonModule = project.Options.ResolveJsonModule != false;
        var collisionAnalysis = AnalyzeOutputCollisions(project, files, relativePaths, resolveJsonModule);
        projectDiagnostics.AddRange(collisionAnalysis.Diagnostics);
        var blockedOutputPaths = collisionAnalysis.BlockedPaths;
        var hasCollisions = blockedOutputPaths.Count > 0;
        var moduleResolver = new ModuleResolver(project.Options);
        var javaScriptOptionsCache = new ConcurrentDictionary<string, Lazy<JavaScriptEmitOptions>>(StringComparer.Ordinal);
        var outputDirectories = new OutputDirectoryCache();
        if (project.Options.NoEmitOnError)
        {
            if (hasCollisions)
            {
                return true;
            }

            var results = GenerateFileEmitResultsForNoEmitOnError(
                project,
                files,
                relativePaths,
                projectFileIndex,
                resolveJsonModule,
                moduleResolver,
                javaScriptOptionsCache,
                outputDirectories);
            foreach (var result in results)
            {
                if (result.Skipped)
                {
                    return true;
                }
            }

            var hadNoEmitWriteError = false;
            foreach (var result in results)
            {
                hadNoEmitWriteError |= WriteFileEmit(
                    result,
                    emitted,
                    utf8,
                    blockedOutputPaths,
                    project.Options.EmitBOM,
                    outputDirectories,
                    projectDiagnostics);
            }

            return false;
        }

        var emitSkipped = false;
        var hadWriteError = false;
        var maxDegree = Math.Min(Environment.ProcessorCount, files.Count);
        if (files.Count <= 1 || maxDegree <= 1 ||
            hasCollisions)
        {
            for (var index = 0; index < files.Count; index++)
            {
                var result = GenerateFileEmitWithSufficientStack(
                    project,
                    files[index],
                    relativePaths[index],
                    projectFileIndex,
                    resolveJsonModule,
                    moduleResolver,
                    javaScriptOptionsCache,
                    outputDirectories);
                hadWriteError |= WriteFileEmit(
                    result,
                    emitted,
                    utf8,
                    blockedOutputPaths,
                    project.Options.EmitBOM,
                    outputDirectories,
                    projectDiagnostics);
                emitSkipped |= result.Skipped;
            }

            return emitSkipped || hasCollisions;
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
            emitSkipped,
            blockedOutputPaths,
            projectDiagnostics);
    }

    private static FileEmitResult[] GenerateFileEmitResultsForNoEmitOnError(
        CompilerProject project,
        IReadOnlyList<FileCompilation> files,
        string[] relativePaths,
        Dictionary<string, SourceFileSyntax> projectFileIndex,
        bool resolveJsonModule,
        ModuleResolver moduleResolver,
        ConcurrentDictionary<string, Lazy<JavaScriptEmitOptions>> javaScriptOptionsCache,
        OutputDirectoryCache outputDirectories)
    {
        // NoEmitOnError requires a complete emit preflight before any output is written:
        // collision diagnostics are already collected above, and declaration diagnostics are
        // produced while generating declarations. Keep the generated artifacts in memory and
        // defer directory creation/writes until every file has passed.
        var results = new FileEmitResult[files.Count];
        var maxDegree = Math.Min(Environment.ProcessorCount, files.Count);
        if (files.Count <= 1 || maxDegree <= 1)
        {
            for (var index = 0; index < files.Count; index++)
            {
                results[index] = GenerateFileEmitWithSufficientStack(
                    project,
                    files[index],
                    relativePaths[index],
                    projectFileIndex,
                    resolveJsonModule,
                    moduleResolver,
                    javaScriptOptionsCache,
                    outputDirectories,
                    ensureOutputDirectories: false);
            }

            return results;
        }

        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = maxDegree };
        var batchSize = maxDegree;
        for (var batchStart = 0; batchStart < files.Count; batchStart += batchSize)
        {
            var start = batchStart;
            var batchCount = Math.Min(batchSize, files.Count - start);
            Parallel.For(
                0,
                batchCount,
                parallelOptions,
                offset =>
                {
                    var fileIndex = start + offset;
                    results[fileIndex] = GenerateFileEmitWithSufficientStack(
                        project,
                        files[fileIndex],
                        relativePaths[fileIndex],
                        projectFileIndex,
                        resolveJsonModule,
                        moduleResolver,
                        javaScriptOptionsCache,
                        outputDirectories,
                        ensureOutputDirectories: false);
                });
        }

        return results;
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
        bool emitSkipped,
        IReadOnlySet<string> blockedOutputPaths,
        List<Diagnostic> projectDiagnostics)
    {
        // Output path uniqueness was checked above. Generate a bounded batch in parallel,
        // then write it in source order on this thread to avoid concurrent directory
        // metadata contention while keeping memory bounded for large projects.
        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = maxDegree };
        var batchSize = maxDegree;
        var hadWriteError = false;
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
                    batchResults[offset] = GenerateFileEmitWithSufficientStack(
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
                hadWriteError |= WriteFileEmit(
                    result,
                    paths,
                    utf8,
                    blockedOutputPaths,
                    project.Options.EmitBOM,
                    outputDirectories,
                    projectDiagnostics);
                emitted.AddRange(paths);
                emitSkipped |= result.Skipped;
            }
        }

        return emitSkipped;
    }

    private static FileEmitResult GenerateFileEmitWithSufficientStack(
        CompilerProject project,
        FileCompilation file,
        string relativePath,
        Dictionary<string, SourceFileSyntax> projectFileIndex,
        bool resolveJsonModule,
        ModuleResolver moduleResolver,
        ConcurrentDictionary<string, Lazy<JavaScriptEmitOptions>> javaScriptOptionsCache,
        OutputDirectoryCache outputDirectories,
        bool ensureOutputDirectories = false)
    {
        if (!HasDeepStructuredStatements(file.Syntax.Statements))
        {
            return GenerateFileEmit(
                project,
                file,
                relativePath,
                projectFileIndex,
                resolveJsonModule,
                moduleResolver,
                javaScriptOptionsCache,
                outputDirectories,
                ensureOutputDirectories);
        }

        return RunOnLargeStack(() => GenerateFileEmit(
            project,
            file,
            relativePath,
            projectFileIndex,
            resolveJsonModule,
            moduleResolver,
            javaScriptOptionsCache,
            outputDirectories,
            ensureOutputDirectories));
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
            if (file.IsDeclarationFile || project.TypeDirectiveFiles.Contains(file.Source.FilePath))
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

            if (project.Options.Declaration || project.Options.Composite == true)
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

    private sealed record OutputCollisionAnalysis(
        HashSet<string> BlockedPaths,
        List<Diagnostic> Diagnostics);

    private static OutputCollisionAnalysis AnalyzeOutputCollisions(
        CompilerProject project,
        IReadOnlyList<FileCompilation> files,
        string[] relativePaths,
        bool resolveJsonModule)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var blockedPaths = new HashSet<string>(comparison);
        var inputPaths = new HashSet<string>(files.Select(file => PathUtilities.GetFullPath(file.Source.FilePath)), comparison);
        var outputOwners = new Dictionary<string, List<FileCompilation>>(comparison);
        var inputOverwritePaths = new HashSet<string>(comparison);

        void Register(string path, FileCompilation file, bool checkInputOverwrite = true)
        {
            string fullPath;
            try
            {
                fullPath = PathUtilities.GetFullPath(path);
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return;
            }

            if (!outputOwners.TryGetValue(fullPath, out var owners))
            {
                outputOwners[fullPath] = owners = [];
            }

            if (!owners.Contains(file))
            {
                owners.Add(file);
            }

            if (checkInputOverwrite && inputPaths.Contains(fullPath))
            {
                inputOverwritePaths.Add(fullPath);
            }
        }

        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            if (file.IsDeclarationFile || project.TypeDirectiveFiles.Contains(file.Source.FilePath))
            {
                continue;
            }

            var relative = relativePaths[index];
            if (file.IsJsonFile)
            {
                if (resolveJsonModule && project.Options.OutDir is not null)
                {
                    var jsonOutputPath = Path.Combine(project.Options.OutDir, relative);
                    bool sameAsInput;
                    try
                    {
                        sameAsInput = comparison.Equals(
                            PathUtilities.GetFullPath(jsonOutputPath),
                            PathUtilities.GetFullPath(file.Source.FilePath));
                    }
                    catch (Exception exception) when (
                        exception is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        sameAsInput = false;
                    }

                    if (!sameAsInput)
                    {
                        Register(jsonOutputPath, file);
                    }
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
                Register(Path.Combine(outputDirectory, generatedFileName), file);
                if (project.Options.SourceMap)
                {
                    Register(Path.Combine(outputDirectory, generatedFileName + ".map"), file);
                }
            }

            if (project.Options.Declaration || project.Options.Composite == true)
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
                Register(Path.Combine(declarationOutputDirectory, declarationFileName), file);
                if (project.Options.DeclarationMap)
                {
                    Register(Path.Combine(declarationOutputDirectory, declarationFileName + ".map"), file);
                }
            }
        }

        var diagnostics = new List<Diagnostic>();
        foreach (var path in inputOverwritePaths)
        {
            blockedPaths.Add(path);
            diagnostics.Add(new Diagnostic(
                string.Empty,
                default,
                DiagnosticSeverity.Error,
                5055,
                DiagnosticMessages.Format(5055, path.Replace('\\', '/'))));
        }

        foreach (var (path, owners) in outputOwners)
        {
            if (owners.Count <= 1)
            {
                continue;
            }

            blockedPaths.Add(path);
            diagnostics.Add(new Diagnostic(
                string.Empty,
                default,
                DiagnosticSeverity.Error,
                5056,
                DiagnosticMessages.Format(5056, path.Replace('\\', '/'))));
        }

        diagnostics.Sort(static (left, right) =>
        {
            var codeComparison = left.Code.CompareTo(right.Code);
            return codeComparison != 0
                ? codeComparison
                : string.CompareOrdinal(left.Message, right.Message);
        });
        return new OutputCollisionAnalysis(blockedPaths, diagnostics);
    }

    private static FileEmitResult GenerateFileEmit(
        CompilerProject project,
        FileCompilation file,
        string relative,
        Dictionary<string, SourceFileSyntax> projectFileIndex,
        bool resolveJsonModule,
        ModuleResolver moduleResolver,
        ConcurrentDictionary<string, Lazy<JavaScriptEmitOptions>> javaScriptOptionsCache,
        OutputDirectoryCache outputDirectories,
        bool ensureOutputDirectories = false)
    {
        var artifacts = new List<EmitArtifact>(2);
        if (file.IsDeclarationFile || project.TypeDirectiveFiles.Contains(file.Source.FilePath))
        {
            return new FileEmitResult(artifacts, Skipped: false);
        }

        if (file.IsJsonFile)
        {
            // Provenance: pinned typescript-go internal/compiler/emitter.go and
            // program.go select EmitOnlyDts for emitDeclarationOnly and do not schedule
            // JSON source files as copy artifacts in that mode.
            if (!project.Options.EmitDeclarationOnly &&
                resolveJsonModule &&
                project.Options.OutDir is not null)
            {
                var jsonOutputPath = Path.Combine(project.Options.OutDir, relative);
                if (ensureOutputDirectories)
                {
                    EnsureOutputDirectory(Path.GetDirectoryName(jsonOutputPath)!, outputDirectories);
                }

                if (!string.Equals(PathUtilities.GetFullPath(jsonOutputPath), PathUtilities.GetFullPath(file.Source.FilePath), StringComparison.OrdinalIgnoreCase))
                {
                    // Provenance: pinned typescript-go internal/printer/printer.go
                    // emitSourceFile prints JSON source tokens in place, then the emitter
                    // appends one configured newline. Preserve the authored layout instead
                    // of reformatting the parsed JSON object graph.
                    var contentLength = file.Source.Length;
                    while (contentLength > 0 && file.Source[contentLength - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                    {
                        contentLength--;
                    }

                    var newLine = string.Equals(project.Options.NewLine, "crlf", StringComparison.OrdinalIgnoreCase)
                        ? "\r\n"
                        : "\n";
                    var newLineBytes = Encoding.UTF8.GetBytes(newLine);
                    var bomLength = project.Options.EmitBOM ? 3 : 0;
                    var jsonBytes = new byte[bomLength + contentLength + newLineBytes.Length];
                    if (bomLength != 0)
                    {
                        jsonBytes[0] = 0xEF;
                        jsonBytes[1] = 0xBB;
                        jsonBytes[2] = 0xBF;
                    }

                    file.Source.Bytes[..contentLength].CopyTo(jsonBytes.AsSpan(bomLength));
                    newLineBytes.CopyTo(jsonBytes.AsSpan(bomLength + contentLength));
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

        if (ensureOutputDirectories)
        {
            EnsureOutputDirectory(outputDirectory, outputDirectories);
        }

        var baseName = Path.GetFileNameWithoutExtension(relative);
        var sourcePathInMap = GetEmitRelativePath(outputDirectory, file.Source.FilePath);
        if (!project.Options.EmitDeclarationOnly)
        {
            var generatedFileName = baseName + GetJavaScriptOutputExtension(file.Source.FilePath, project.Options);
            var javaScriptPath = Path.Combine(outputDirectory, generatedFileName);
            var javaScriptOptions = javaScriptOptionsCache.GetOrAdd(
                moduleResolver.GetJavaScriptEmitModuleKind(file.Source.FilePath),
                static (moduleKind, options) => CreateLazyJavaScriptEmitOptions(moduleKind, options),
                project.Options).Value;
            if (project.Options.SourceMap || project.Options.InlineSourceMap)
            {
                var sourceContent = project.Options.InlineSources ? file.Source.ToString(new TextSpan(0, file.Source.Length)) : null;
                var emitResult = new JavaScriptEmitter(javaScriptOptions, file.Semantics).EmitWithSourceMap(
                    file.Syntax,
                    generatedFileName,
                    sourcePathInMap,
                    sourceContent,
                    project.Options.InlineSources);
                artifacts.Add(new EmitArtifact(javaScriptPath, emitResult.JavaScript, Bytes: null));
                if (!project.Options.InlineSourceMap)
                {
                    artifacts.Add(new EmitArtifact(
                        Path.Combine(outputDirectory, emitResult.SourceMapFileName),
                        emitResult.SourceMap,
                        Bytes: null));
                }
            }
            else
            {
                artifacts.Add(new EmitArtifact(
                    javaScriptPath,
                    new JavaScriptEmitter(javaScriptOptions, file.Semantics).Emit(file.Syntax),
                    Bytes: null));
            }
        }

        if (project.Options.Declaration || project.Options.Composite == true)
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

            if (ensureOutputDirectories)
            {
                EnsureOutputDirectory(declarationOutputDirectory, outputDirectories);
            }

            var declarationDiagnosticCount = file.Diagnostics.Count;
            var declarationFileName = baseName + GetDeclarationOutputExtension(file.Source.FilePath);
            var declarationPath = Path.Combine(declarationOutputDirectory, declarationFileName);
            var declarationSourcePathInMap = GetEmitRelativePath(declarationOutputDirectory, file.Source.FilePath);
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
                    file.Diagnostics,
                    project.Options.NewLine).EmitWithSourceMap(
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
                    file.Diagnostics,
                    project.Options.NewLine).Emit(file.Syntax);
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

    private static string GetEmitRelativePath(string directory, string sourcePath)
    {
        try
        {
            return Path.GetRelativePath(directory, sourcePath).Replace('\\', '/');
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return sourcePath.Replace('\\', '/');
        }
    }

    private static bool WriteFileEmit(
        FileEmitResult result,
        List<string> emitted,
        UTF8Encoding utf8,
        IReadOnlySet<string> blockedOutputPaths,
        bool emitBom,
        OutputDirectoryCache outputDirectories,
        List<Diagnostic> projectDiagnostics)
    {
        var hadError = false;
        foreach (var artifact in result.Artifacts)
        {
            if (artifact.Path.IndexOf('\0') >= 0)
            {
                var outputDirectory = Path.GetDirectoryName(artifact.Path) ?? string.Empty;
                ReportWriteError(
                    projectDiagnostics,
                    artifact.Path,
                    $"mkdir {outputDirectory.Replace('\\', '/')}: invalid argument");
                hadError = true;
                continue;
            }

            string fullPath;
            try
            {
                fullPath = PathUtilities.GetFullPath(artifact.Path);
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                ReportWriteError(projectDiagnostics, artifact.Path, exception.Message);
                hadError = true;
                continue;
            }

            if (blockedOutputPaths.Contains(fullPath))
            {
                continue;
            }

            var directory = Path.GetDirectoryName(artifact.Path);
            try
            {
                if (!string.IsNullOrEmpty(directory))
                {
                    outputDirectories.Ensure(directory);
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
            {
                ReportWriteError(
                    projectDiagnostics,
                    artifact.Path,
                    FormatWriteErrorDetail(artifact.Path, directory, exception, creatingDirectory: true));
                hadError = true;
                continue;
            }

            try
            {
                if (artifact.Bytes is not null)
                {
                    File.WriteAllBytes(artifact.Path, artifact.Bytes);
                }
                else if (artifact.Text is not null)
                {
                    if (emitBom && !artifact.Path.EndsWith(".map", StringComparison.OrdinalIgnoreCase))
                    {
                        var textBytes = utf8.GetBytes(artifact.Text);
                        var bytes = new byte[textBytes.Length + 3];
                        bytes[0] = 0xEF;
                        bytes[1] = 0xBB;
                        bytes[2] = 0xBF;
                        Buffer.BlockCopy(textBytes, 0, bytes, 3, textBytes.Length);
                        File.WriteAllBytes(artifact.Path, bytes);
                    }
                    else
                    {
                        File.WriteAllText(artifact.Path, artifact.Text, utf8);
                    }
                }

                emitted.Add(artifact.Path);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
            {
                ReportWriteError(
                    projectDiagnostics,
                    artifact.Path,
                    FormatWriteErrorDetail(artifact.Path, directory, exception, creatingDirectory: false));
                hadError = true;
            }
        }

        return hadError;
    }

    private static string FormatWriteErrorDetail(
        string artifactPath,
        string? directory,
        Exception exception,
        bool creatingDirectory)
    {
        var displayPath = artifactPath.Replace('\\', '/');
        if (creatingDirectory)
        {
            var displayDirectory = (directory ?? string.Empty).Replace('\\', '/');
            if (!string.IsNullOrEmpty(directory) && File.Exists(directory))
            {
                return $"mkdir {displayDirectory}: The system cannot find the path specified.";
            }

            if (exception is UnauthorizedAccessException)
            {
                return $"mkdir {displayDirectory}: Access is denied.";
            }

            return $"mkdir {displayDirectory}: {exception.Message}";
        }

        if (Directory.Exists(artifactPath))
        {
            return $"open {displayPath}: is a directory";
        }

        if (exception is UnauthorizedAccessException)
        {
            return $"open {displayPath}: Access is denied.";
        }

        if (File.Exists(artifactPath))
        {
            try
            {
                if ((File.GetAttributes(artifactPath) & FileAttributes.ReadOnly) != 0)
                {
                    return $"open {displayPath}: Access is denied.";
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        if (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return $"open {displayPath}: The system cannot find the path specified.";
        }

        return $"open {displayPath}: {exception.Message}";
    }

    private static void ReportWriteError(List<Diagnostic> diagnostics, string path, string detail)
    {
        diagnostics.Add(new Diagnostic(
            string.Empty,
            default,
            DiagnosticSeverity.Error,
            5033,
            DiagnosticMessages.Format(5033, path.Replace('\\', '/'), detail)));
    }

    private static JavaScriptEmitOptions CreateJavaScriptEmitOptions(CompilerOptions options, string moduleKind) =>
        new(moduleKind, options.Target)
        {
            UseDefineForClassFields = options.UseDefineForClassFields,
            ExperimentalDecorators = options.EffectiveExperimentalDecorators,
            // Provenance: core.CompilerOptions.ShouldPreserveConstEnums treats isolatedModules
            // (including verbatimModuleSyntax) as an implicit request to retain const enums.
            PreserveConstEnums = options.PreserveConstEnums == true || options.EffectiveIsolatedModules,
            InlineConstEnums = !options.EffectiveIsolatedModules,
            NoEmitHelpers = options.NoEmitHelpers,
            ImportHelpers = options.ImportHelpers,
            RewriteRelativeImportExtensions = options.RewriteRelativeImportExtensions,
            EmitDecoratorMetadata = options.EffectiveEmitDecoratorMetadata,
            SourceRoot = options.SourceRoot ?? string.Empty,
            MapRoot = options.MapRoot ?? string.Empty,
            InlineSourceMap = options.InlineSourceMap,
            RemoveComments = options.RemoveComments,
            NewLine = string.Equals(options.NewLine, "crlf", StringComparison.OrdinalIgnoreCase)
                ? "\r\n"
                : "\n",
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
        if (sourceFilePath.EndsWith(".mts", StringComparison.OrdinalIgnoreCase) ||
            sourceFilePath.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase))
        {
            return ".mjs";
        }

        if (sourceFilePath.EndsWith(".cts", StringComparison.OrdinalIgnoreCase) ||
            sourceFilePath.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase))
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
        if (sourceFilePath.EndsWith(".mts", StringComparison.OrdinalIgnoreCase) ||
            sourceFilePath.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase))
        {
            return ".d.mts";
        }

        if (sourceFilePath.EndsWith(".cts", StringComparison.OrdinalIgnoreCase) ||
            sourceFilePath.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase))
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
            if (!string.IsNullOrEmpty(project.ConfigPath))
            {
                return project.Directory;
            }

            var sourceFiles = files
                .Where(file =>
                    !file.IsDeclarationFile &&
                    !project.TypeDirectiveFiles.Contains(file.Source.FilePath))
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
