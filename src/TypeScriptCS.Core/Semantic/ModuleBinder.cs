using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Project;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

internal readonly record struct ExportLookupKey(ModuleBinder Module, string Name);

internal enum ValueResolutionStatus
{
    Found,
    Missing,
    OnlyType,
    ExportedTypeOnly,
    Circular,
    SyntheticDefault,
}

internal sealed record ValueResolution(
    ValueResolutionStatus Status,
    ModuleBinder? Owner = null,
    ValueSymbol? Symbol = null);

internal static class NamespaceDeclarationSyntaxHelpers
{
    public readonly record struct Level(ModuleDeclarationSyntax Declaration, IdentifierNameSyntax Name);

    public static IReadOnlyList<Level> GetChain(ModuleDeclarationSyntax declaration)
    {
        var levels = new List<Level>();
        ModuleDeclarationSyntax? current = declaration;
        while (current is not null && current.Name is IdentifierNameSyntax name)
        {
            levels.Add(new Level(current, name));
            current = current.Body as ModuleDeclarationSyntax;
        }

        return levels;
    }

    /// <summary>
    /// Returns the module block for a namespace declaration, normalizing the parser's
    /// dotted chain (<c>A</c> -> <c>B</c> -> leaf block) into nested declarations with
    /// direct module blocks. Each synthetic layer preserves the original declaration's
    /// modifiers, name node, and span so diagnostics and visibility decisions remain
    /// anchored to the source.
    /// </summary>
    public static ModuleBlockSyntax? GetModuleBlock(ModuleDeclarationSyntax declaration)
    {
        return declaration.Body switch
        {
            ModuleBlockSyntax block => block,
            ModuleDeclarationSyntax nested
                when declaration.Name is IdentifierNameSyntax && nested.Name is IdentifierNameSyntax =>
                new ModuleBlockSyntax(declaration.Source, declaration.Span, [NormalizeDottedBody(nested)]),
            _ => null,
        };
    }

    private static ModuleDeclarationSyntax NormalizeDottedBody(ModuleDeclarationSyntax declaration)
    {
        if (declaration.Body is not ModuleDeclarationSyntax nested ||
            declaration.Name is not IdentifierNameSyntax ||
            nested.Name is not IdentifierNameSyntax)
        {
            return declaration;
        }

        var normalizedNested = NormalizeDottedBody(nested);
        var body = new ModuleBlockSyntax(nested.Source, nested.Span, [normalizedNested]);
        return new ModuleDeclarationSyntax(
            declaration.Source,
            declaration.Span,
            declaration.Modifiers,
            declaration.Keyword,
            declaration.Name,
            body);
    }
}

internal readonly record struct ModuleScopedVarDeclaration(
    VariableDeclarationSyntax Declaration,
    SyntaxModifiers Modifiers,
    bool IsDeclarationVisible,
    bool IsDirectVariableStatement,
    bool IsForInInitializer = false);

/// <summary>
/// Collects function-scoped <c>var</c> declarations belonging to a module or namespace
/// container. The pinned binder keeps <c>var</c> in the enclosing function/source/namespace
/// locals even when it is nested in a block, <c>if</c>, loop, <c>catch</c>, or <c>switch</c>;
/// nested function-like and namespace/class bodies own their declarations and are not entered.
/// </summary>
internal static class ModuleScopeVarScanner
{
    public static bool HasPrivateVarDeclaration(
        IReadOnlyList<StatementSyntax> statements,
        bool isGlobalScript,
        bool isAmbientScope)
    {
        for (var i = 0; i < statements.Count; i++)
        {
            if (CanContainHoistedVarDeclarations(statements[i]) &&
                VisitForPrivateVar(statements[i], isDirect: true, isGlobalScript, isAmbientScope))
            {
                return true;
            }
        }

        return false;
    }

    public static void Collect(
        IReadOnlyList<StatementSyntax> statements,
        bool isGlobalScript,
        bool isAmbientScope,
        List<ModuleScopedVarDeclaration> results)
    {
        for (var i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            if (statement is VariableStatementSyntax variableStatement &&
                variableStatement.DeclarationList.DeclarationKind == SyntaxKind.VarKeyword)
            {
                foreach (var declaration in variableStatement.DeclarationList.Declarations)
                {
                    results.Add(new ModuleScopedVarDeclaration(
                        declaration,
                        variableStatement.Modifiers,
                        IsDeclarationVisible: true,
                        IsDirectVariableStatement: true));
                }
            }
            else if (CanContainHoistedVarDeclarations(statement))
            {
                Visit(statement, isDirect: true, isGlobalScript, isAmbientScope, results);
            }
        }
    }

    public static bool CanContainHoistedVarDeclarations(StatementSyntax statement) => statement is
        BlockSyntax or IfStatementSyntax or ForStatementSyntax or ForInStatementSyntax or
        ForOfStatementSyntax or WhileStatementSyntax or DoStatementSyntax or TryStatementSyntax or
        SwitchStatementSyntax or WithStatementSyntax or LabeledStatementSyntax;

    public static void CollectStatement(
        StatementSyntax statement,
        bool isGlobalScript,
        bool isAmbientScope,
        List<ModuleScopedVarDeclaration> results)
    {
        Visit(statement, isDirect: true, isGlobalScript, isAmbientScope, results);
    }

    private static void Visit(
        StatementSyntax statement,
        bool isDirect,
        bool isGlobalScript,
        bool isAmbientScope,
        List<ModuleScopedVarDeclaration> results)
    {
        var pending = new Stack<(StatementSyntax Statement, bool IsDirect)>();
        pending.Push((statement, isDirect));
        while (pending.Count > 0)
        {
            var (current, currentIsDirect) = pending.Pop();
            switch (current)
            {
                case VariableStatementSyntax variableStatement
                    when variableStatement.DeclarationList.DeclarationKind == SyntaxKind.VarKeyword:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        results.Add(new ModuleScopedVarDeclaration(
                            declaration,
                            variableStatement.Modifiers,
                            IsDeclarationVisible: currentIsDirect,
                            IsDirectVariableStatement: currentIsDirect));
                    }

                    break;
                case ForStatementSyntax forStatement:
                    if (forStatement.InitializerDeclaration is { DeclarationKind: SyntaxKind.VarKeyword } forInitializer)
                    {
                        AddForInitializer(
                            forInitializer,
                            currentIsDirect && (isGlobalScript || isAmbientScope),
                            results);
                    }

                    pending.Push((forStatement.Statement, false));
                    break;
                case ForInStatementSyntax forInStatement:
                    if (forInStatement.InitializerDeclaration is { DeclarationKind: SyntaxKind.VarKeyword } forInInitializer)
                    {
                        AddForInitializer(
                            forInInitializer,
                            currentIsDirect && (isGlobalScript || isAmbientScope),
                            results,
                            isForInInitializer: true);
                    }

                    pending.Push((forInStatement.Statement, false));
                    break;
                case ForOfStatementSyntax forOfStatement:
                    if (forOfStatement.InitializerDeclaration is { DeclarationKind: SyntaxKind.VarKeyword } forOfInitializer)
                    {
                        AddForInitializer(
                            forOfInitializer,
                            currentIsDirect && (isGlobalScript || isAmbientScope),
                            results);
                    }

                    pending.Push((forOfStatement.Statement, false));
                    break;
                case BlockSyntax block:
                    PushStatements(pending, block.Statements);
                    break;
                case IfStatementSyntax ifStatement:
                    if (ifStatement.ElseStatement is not null)
                    {
                        pending.Push((ifStatement.ElseStatement, false));
                    }

                    pending.Push((ifStatement.ThenStatement, false));
                    break;
                case WhileStatementSyntax whileStatement:
                    pending.Push((whileStatement.Statement, false));
                    break;
                case DoStatementSyntax doStatement:
                    pending.Push((doStatement.Statement, false));
                    break;
                case WithStatementSyntax withStatement:
                    pending.Push((withStatement.Statement, false));
                    break;
                case LabeledStatementSyntax labeledStatement:
                    pending.Push((labeledStatement.Statement, false));
                    break;
                case TryStatementSyntax tryStatement:
                    if (tryStatement.FinallyBlock is { } finallyBlock)
                    {
                        pending.Push((finallyBlock, false));
                    }

                    if (tryStatement.CatchClause is { } catchClause)
                    {
                        pending.Push((catchClause.Block, false));
                    }

                    pending.Push((tryStatement.TryBlock, false));
                    break;
                case SwitchStatementSyntax switchStatement:
                    for (var clauseIndex = switchStatement.CaseBlock.Clauses.Count - 1;
                         clauseIndex >= 0;
                         clauseIndex--)
                    {
                        PushStatements(pending, switchStatement.CaseBlock.Clauses[clauseIndex].Statements);
                    }

                    break;
            }
        }
    }

    private static bool VisitForPrivateVar(
        StatementSyntax statement,
        bool isDirect,
        bool isGlobalScript,
        bool isAmbientScope)
    {
        var pending = new Stack<(StatementSyntax Statement, bool IsDirect)>();
        pending.Push((statement, isDirect));
        while (pending.Count > 0)
        {
            var (current, currentIsDirect) = pending.Pop();
            switch (current)
            {
                case VariableStatementSyntax variableStatement
                    when variableStatement.DeclarationList.DeclarationKind == SyntaxKind.VarKeyword:
                    return !currentIsDirect;
                case ForStatementSyntax forStatement:
                    if (forStatement.InitializerDeclaration is { DeclarationKind: SyntaxKind.VarKeyword } &&
                        !(currentIsDirect && (isGlobalScript || isAmbientScope)))
                    {
                        return true;
                    }

                    pending.Push((forStatement.Statement, false));
                    break;
                case ForInStatementSyntax forInStatement:
                    if (forInStatement.InitializerDeclaration is { DeclarationKind: SyntaxKind.VarKeyword } &&
                        !(currentIsDirect && (isGlobalScript || isAmbientScope)))
                    {
                        return true;
                    }

                    pending.Push((forInStatement.Statement, false));
                    break;
                case ForOfStatementSyntax forOfStatement:
                    if (forOfStatement.InitializerDeclaration is { DeclarationKind: SyntaxKind.VarKeyword } &&
                        !(currentIsDirect && (isGlobalScript || isAmbientScope)))
                    {
                        return true;
                    }

                    pending.Push((forOfStatement.Statement, false));
                    break;
                case BlockSyntax block:
                    PushStatements(pending, block.Statements);
                    break;
                case IfStatementSyntax ifStatement:
                    if (ifStatement.ElseStatement is not null)
                    {
                        pending.Push((ifStatement.ElseStatement, false));
                    }

                    pending.Push((ifStatement.ThenStatement, false));
                    break;
                case WhileStatementSyntax whileStatement:
                    pending.Push((whileStatement.Statement, false));
                    break;
                case DoStatementSyntax doStatement:
                    pending.Push((doStatement.Statement, false));
                    break;
                case WithStatementSyntax withStatement:
                    pending.Push((withStatement.Statement, false));
                    break;
                case LabeledStatementSyntax labeledStatement:
                    pending.Push((labeledStatement.Statement, false));
                    break;
                case TryStatementSyntax tryStatement:
                    if (tryStatement.FinallyBlock is { } finallyBlock)
                    {
                        pending.Push((finallyBlock, false));
                    }

                    if (tryStatement.CatchClause is { } catchClause)
                    {
                        pending.Push((catchClause.Block, false));
                    }

                    pending.Push((tryStatement.TryBlock, false));
                    break;
                case SwitchStatementSyntax switchStatement:
                    for (var clauseIndex = switchStatement.CaseBlock.Clauses.Count - 1;
                         clauseIndex >= 0;
                         clauseIndex--)
                    {
                        PushStatements(pending, switchStatement.CaseBlock.Clauses[clauseIndex].Statements);
                    }

                    break;
            }
        }

        return false;
    }

    private static void PushStatements(
        Stack<(StatementSyntax Statement, bool IsDirect)> pending,
        IReadOnlyList<StatementSyntax> statements)
    {
        for (var index = statements.Count - 1; index >= 0; index--)
        {
            pending.Push((statements[index], false));
        }
    }

    private static void AddForInitializer(
        VariableDeclarationListSyntax initializer,
        bool isDeclarationVisible,
        List<ModuleScopedVarDeclaration> results,
        bool isForInInitializer = false)
    {
        foreach (var declaration in initializer.Declarations)
        {
            results.Add(new ModuleScopedVarDeclaration(
                declaration,
                SyntaxModifiers.None,
                isDeclarationVisible,
                IsDirectVariableStatement: false,
                isForInInitializer));
        }
    }
}

public sealed partial class Checker
{
    private static readonly object ParallelPreparationLock = new();

    /// <summary>
    /// Initializes the small set of process-wide checker types that can be observed by an
    /// isolated module. Compilation only calls this after proving that no program globals,
    /// cross-module edges, or bundled-library lookups are reachable from the parallel batch.
    /// </summary>
    internal static void PrepareForParallelModuleChecking()
    {
        lock (ParallelPreparationLock)
        {
            var primitives = new[]
            {
                PrimitiveType.Any,
                PrimitiveType.Unknown,
                PrimitiveType.Number,
                PrimitiveType.String,
                PrimitiveType.Boolean,
                PrimitiveType.Void,
                PrimitiveType.Undefined,
                PrimitiveType.Null,
                PrimitiveType.Never,
                PrimitiveType.BigInt,
                PrimitiveType.Symbol,
                PrimitiveType.Object,
            };
            foreach (var primitive in primitives)
            {
                _ = primitive.EnsureIdentityHashCode();
            }

            _ = ErrorType.Instance.EnsureIdentityHashCode();
            _ = InferenceContextPlaceholder.EnsureIdentityHashCode();
            _ = ContextSensitivePlaceholderType.Instance.EnsureIdentityHashCode();
            _ = TypeResolver.ThisType.EnsureIdentityHashCode();
            _ = NumberOrBigIntType.EnsureIdentityHashCode();
            _ = AnyReadonlyArrayType.EnsureIdentityHashCode();
            _ = BooleanTrueLiteral.EnsureIdentityHashCode();
            _ = BooleanFalseLiteral.EnsureIdentityHashCode();
            _ = FlowEmptyObjectType.EnsureIdentityHashCode();
            _ = FlowEmptyObjectType.Properties;
            _ = FlowEmptyObjectType.IndexSignatures;
            _ = FlowEmptyObjectType.CallSignatures;
            _ = FlowEmptyObjectType.ConstructSignatures;
            TypeRelations.PrepareSharedObjectTypeForParallelRelation(FlowEmptyObjectType);

            // Primitive apparent types are shared ObjectTypes with lazy member caches. Warm
            // each member once while single-threaded so isolated modules only perform reads.
            var functionTarget = new ObjectType("Function", propertyResolver: static () => []);
            foreach (var primitive in new[]
                     {
                         PrimitiveType.String,
                         PrimitiveType.Number,
                         PrimitiveType.Boolean,
                         PrimitiveType.BigInt,
                         PrimitiveType.Symbol,
                     })
            {
                // Keep one relation probe to warm relation/apparent-type caches, then
                // materialize the primitive apparent caches directly instead of running
                // dozens of deliberately failing property relations.
                _ = TypeRelations.IsAssignableTo(primitive, functionTarget);
                if (TypeRelations.TryGetPrimitiveApparentType(primitive, out var apparentType))
                {
                    _ = apparentType.Properties;
                    _ = apparentType.IndexSignatures;
                    _ = apparentType.CallSignatures;
                    _ = apparentType.ConstructSignatures;
                    TypeRelations.PrepareSharedObjectTypeForParallelRelation(apparentType);
                }
            }
        }
    }
}

internal sealed class ModuleLinkContext
{
    private readonly Dictionary<string, SourceModule> _modules;
    private readonly List<SourceModule> _orderedModuleList;
    private readonly ReadOnlyCollection<SourceModule> _orderedModules;
    private readonly Dictionary<string, SourceModule> _ambientModules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SourceModule> _ambientPatternModules = new(StringComparer.Ordinal);
    private readonly List<SourceModule> _ambientModuleSources = [];
    private readonly ConcurrentDictionary<ExportLookupKey, ExportLookupResult> _exportLookupCache = new();
    private bool _exportLookupCacheEnabled;

    [ThreadStatic]
    private static Stack<HashSet<ExportLookupKey>>? t_activeExportLookups;

    public ModuleLinkContext(IEnumerable<SourceModule> modules, CompilerOptions options)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        Options = options;
        var moduleList = modules as IReadOnlyList<SourceModule>;
        var initialCapacity = moduleList?.Count ?? 0;
        _modules = new Dictionary<string, SourceModule>(initialCapacity, comparer);
        var ordered = new List<SourceModule>(initialCapacity);
        if (moduleList is not null)
        {
            for (var i = 0; i < moduleList.Count; i++)
            {
                var module = moduleList[i];
                if (_modules.TryAdd(module.FilePath, module))
                {
                    ordered.Add(module);
                }
            }
        }
        else
        {
            foreach (var module in modules)
            {
                if (_modules.TryAdd(module.FilePath, module))
                {
                    ordered.Add(module);
                }
            }
        }

        _orderedModuleList = ordered;
        _orderedModules = ordered.AsReadOnly();
    }

    public IReadOnlyList<SourceModule> Modules => _orderedModules;

    internal IReadOnlyList<SourceModule> AmbientModules => _ambientModuleSources;

    internal bool AddModule(SourceModule module)
    {
        if (!_modules.TryAdd(module.FilePath, module))
        {
            return false;
        }

        _orderedModuleList.Add(module);
        return true;
    }

    public CompilerOptions Options { get; }

    public BundledLibraryLoader? Libraries { get; private set; }

    public SourceModule? GetModule(string filePath) => _modules.GetValueOrDefault(filePath);

    internal DiagnosticBag? GetSourceDiagnostics(SourceText source) =>
        _modules.TryGetValue(source.FilePath, out var origin) ? origin.Diagnostics : null;

    public SourceModule? GetAmbientModule(string specifier)
    {
        if (_ambientModules.TryGetValue(specifier, out var exact))
        {
            return exact;
        }

        SourceModule? best = null;
        var bestPrefixLength = -1;
        foreach (var pair in _ambientPatternModules)
        {
            var star = pair.Key.IndexOf('*');
            if (star < 0 || pair.Key.IndexOf('*', star + 1) >= 0)
            {
                continue;
            }

            var prefix = pair.Key[..star];
            var suffix = pair.Key[(star + 1)..];
            if (specifier.Length >= prefix.Length + suffix.Length &&
                specifier.StartsWith(prefix, StringComparison.Ordinal) &&
                specifier.EndsWith(suffix, StringComparison.Ordinal) &&
                prefix.Length > bestPrefixLength)
            {
                bestPrefixLength = prefix.Length;
                best = pair.Value;
            }
        }

        return best;
    }

    public void BindModules(BundledLibraryLoader? libraries)
    {
        Libraries = libraries;
        var resolver = new ModuleResolver(Options);
        var binders = new List<ModuleBinder>(_orderedModules.Count);
        for (var i = 0; i < _orderedModules.Count; i++)
        {
            var module = _orderedModules[i];
            var checker = new Checker(module, this, libraries);
            module.Checker = checker;
            checker.Resolver.SourceDiagnosticsLookup = GetSourceDiagnostics;
            var binder = new ModuleBinder(module, this, checker.Resolver);
            module.Binder = binder;
            binders.Add(binder);
        }

        Dictionary<string, AmbientModuleBuilder>? ambientBuilders = null;
        List<ModuleAugmentation>? moduleAugmentations = null;
        for (var moduleIndex = 0; moduleIndex < _orderedModules.Count; moduleIndex++)
        {
            var module = _orderedModules[moduleIndex];
            var statements = module.Syntax.Statements;
            for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
            {
                var statement = statements[statementIndex];
                if (statement is not ModuleDeclarationSyntax
                    {
                        Name: LiteralExpressionSyntax literal,
                    } moduleDeclaration)
                {
                    continue;
                }

                var block = moduleDeclaration.ModuleBlock;
                var name = literal.CookedValue;
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                // A string-literal module declaration inside an external module is a module
                // augmentation when its specifier resolves to an external module in the program.
                // Otherwise it contributes declarations to an ambient external module, which may
                // be assembled from several files (mirroring the oracle's ambient module merging).
                if (module.Syntax.IsExternalModule &&
                    block is not null &&
                    resolver.Resolve(module.FilePath, name) is { } resolved &&
                    _modules.TryGetValue(resolved.FilePath, out var targetModule) &&
                    targetModule.Syntax.IsExternalModule)
                {
                    (moduleAugmentations ??= []).Add(new ModuleAugmentation(
                        targetModule,
                        module,
                        block.Statements));
                    continue;
                }

                ambientBuilders ??= new Dictionary<string, AmbientModuleBuilder>(StringComparer.Ordinal);
                if (!ambientBuilders.TryGetValue(name, out var builder))
                {
                    builder = new AmbientModuleBuilder(name, module.Source);
                    ambientBuilders[name] = builder;
                }

                if (block is not null)
                {
                    builder.AddStatements(module.FilePath, block.Statements);
                }
            }
        }

        if (ambientBuilders is { Count: > 0 })
        {
            var ambientOrigins = new Dictionary<string, IReadOnlyDictionary<StatementSyntax, string>>(StringComparer.Ordinal);
            var ambientBinders = new List<ModuleBinder>(ambientBuilders.Count);
            foreach (var builder in ambientBuilders.Values)
            {
                var syntax = new SourceFileSyntax(
                    builder.Source,
                    builder.Statements,
                    isExternalModule: true,
                    hasAnyExport: true);
                var ambientModule = new SourceModule(
                    builder.Name,
                    builder.Source,
                    syntax,
                    new DiagnosticBag(),
                    isGeneratedLibrary: true)
                {
                    ImpliedNodeFormat = ModuleFormat.CommonJs,
                    IsAmbientContext = true,
                };
                var checker = new Checker(ambientModule, this, libraries);
                ambientModule.Checker = checker;
                checker.Resolver.SourceDiagnosticsLookup = GetSourceDiagnostics;
                checker.Resolver.RouteDiagnosticsBySource = true;
                var binder = new ModuleBinder(ambientModule, this, checker.Resolver);
                ambientModule.Binder = binder;
                _ambientModuleSources.Add(ambientModule);
                ambientOrigins[builder.Name] = builder.StatementOrigins;
                if (builder.Name.Contains('*'))
                {
                    _ambientPatternModules[builder.Name] = ambientModule;
                }
                else
                {
                    _ambientModules[builder.Name] = ambientModule;
                    _modules[builder.Name] = ambientModule;
                }

                ambientBinders.Add(binder);
            }

            foreach (var binder in ambientBinders)
            {
                PopulateAmbientEdges(binder.Module, ambientOrigins[binder.Module.FilePath], resolver);
            }

            binders.AddRange(ambientBinders);
        }

        // Imports can refer to declarations and export directives in modules that have not been
        // visited yet, so every module receives its binding pass before any edge is validated.
        foreach (var binder in binders)
        {
            binder.RegisterDeclarations();
        }

        ReportCrossFileNamespaceMerges(binders);

        foreach (var binder in binders)
        {
            binder.BindImports();
        }

        // Global and nested namespace projections created from a module resolve their
        // declaration annotations through the enclosing module's scope. Populate that outer
        // scope before eagerly initializing program globals so declarations such as
        // `declare global { var x: Local; }` can resolve module-local types.
        foreach (var binder in binders)
        {
            binder.PropagateOuterScopeToNestedNamespaces();
        }

        // Ambient module blocks can reference global/script namespaces from the files that
        // contribute them. Ensure the shared program scope is available before export= and
        // declaration annotations are resolved in a synthetic ambient module binder.
        if (binders.Count > 0)
        {
            binders[0].Module.Checker?.EnsureProgramGlobalScope();
        }

        foreach (var binder in binders)
        {
            binder.BindExports();
        }

        if (moduleAugmentations is not null)
        {
            foreach (var augmentation in moduleAugmentations)
            {
                augmentation.Target.Binder.MergeAugmentedModule(
                    augmentation.Statements,
                    augmentation.Origin.Binder);
            }
        }

        BindUmdGlobalNamespaces(binders);

        ModuleBinder.ValidateModuleAliasCycles(binders);
        foreach (var binder in binders)
        {
            binder.ValidateBindings();
        }

        // Strict-mode binding grammar is a binder concern (upstream binder.bind), so it
        // runs alongside symbol binding. Walk only the original per-file binders: ambient
        // module and nested namespace binders are synthetic projections of statements that
        // the per-file walk already visits, and walking them would duplicate diagnostics.
        for (var binderIndex = 0; binderIndex < _orderedModules.Count; binderIndex++)
        {
            binders[binderIndex].ValidateStrictModeBindingGrammar();
        }

        _exportLookupCacheEnabled = true;

        // The pinned command-line pipeline adds declaration diagnostics for no-emit
        // compilations when declarations were requested, provided earlier phases found no
        // errors. Compilation cannot call the emitter when NoEmit is set, so run the same
        // declaration visibility pass here (it only reports diagnostics and writes nothing).
        if (Options.NoEmit && Options.HasCompositeOrDeclaration)
        {
            var projectFilesByPath = DeclarationEmitter.BuildProjectFileIndex(
                _orderedModules.Select(static module => module.Syntax));
            var declarationResolver = new ModuleResolver(Options);
            for (var moduleIndex = 0; moduleIndex < _orderedModules.Count; moduleIndex++)
            {
                var module = _orderedModules[moduleIndex];
                if (module.IsDeclarationFile ||
                    module.IsJsonFile ||
                    module.IsGeneratedLibrary ||
                    module.Diagnostics.HasErrors)
                {
                    continue;
                }

                var emitter = new DeclarationEmitter(
                    Options.EffectiveStrictNullChecks,
                    projectFilesByPath,
                    Options.Module,
                    Options.EffectiveResolveJsonModule,
                    declarationResolver,
                    module.Diagnostics);
                emitter.ReportNoEmitDeclarationDiagnostics(module.Syntax);
            }
        }
    }

    private static void BindUmdGlobalNamespaces(IReadOnlyList<ModuleBinder> binders)
    {
        Dictionary<string, (ModuleBinder Target, TextSpan Span)>? umdNamespaces = null;
        for (var binderIndex = 0; binderIndex < binders.Count; binderIndex++)
        {
            var binder = binders[binderIndex];
            if (!binder.Module.Syntax.IsExternalModule)
            {
                continue;
            }

            var statements = binder.Module.Syntax.Statements;
            for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
            {
                if (statements[statementIndex] is NamespaceExportDeclarationSyntax namespaceExport)
                {
                    (umdNamespaces ??= new Dictionary<string, (ModuleBinder Target, TextSpan Span)>(StringComparer.Ordinal))
                        .TryAdd(namespaceExport.Name.Value, (binder, namespaceExport.Name.Span));
                }
            }
        }

        if (umdNamespaces is null || umdNamespaces.Count == 0)
        {
            return;
        }

        ReportUmdGlobalBlockScopedConflicts(binders, umdNamespaces);

        // `export as namespace X` exposes the module namespace as a global in scripts.
        // Values are installed directly on each script's module scope so both value access
        // (typeof import) and qualified type references (X.Member) resolve through the
        // existing ModuleNamespaceType path. The oracle uses first-in-wins semantics for
        // duplicate UMD global names.
        for (var scriptIndex = 0; scriptIndex < binders.Count; scriptIndex++)
        {
            var script = binders[scriptIndex];
            if (script.Module.Syntax.IsExternalModule)
            {
                // External modules can refer to UMD namespace types without importing the
                // runtime binding. Keep this in a type-only map so unsupported value access
                // still follows the normal module lookup and TS2686 behavior.
                foreach (var pair in umdNamespaces)
                {
                    if (script.Module.Types.ContainsKey(pair.Key) || script.Module.Values.ContainsKey(pair.Key))
                    {
                        continue;
                    }

                    script.Module.UmdNamespaceTargets[pair.Key] = pair.Value.Target;
                }

                continue;
            }

            foreach (var pair in umdNamespaces)
            {
                if (script.Module.Types.ContainsKey(pair.Key) || script.Module.Values.ContainsKey(pair.Key))
                {
                    continue;
                }

                var symbol = new NamespaceValueSymbol(pair.Value.Target, pair.Key, pair.Value.Span, isTypeOnlyImport: false)
                {
                    Type = new ModuleNamespaceType(pair.Value.Target, isTypeOnlyImport: false),
                    IsTypeResolved = true,
                };
                script.Module.Values[pair.Key] = symbol;
            }
        }
    }

    private static void ReportUmdGlobalBlockScopedConflicts(
        IReadOnlyList<ModuleBinder> binders,
        IReadOnlyDictionary<string, (ModuleBinder Target, TextSpan Span)> umdNamespaces)
    {
        var reportedGlobalSpans = new HashSet<(ModuleBinder Module, int Start)>();
        foreach (var binder in binders)
        {
            var statements = binder.Module.Syntax.Statements;
            for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
            {
                var statement = statements[statementIndex];
                if (!binder.Module.Syntax.IsExternalModule)
                {
                    ReportUmdConflictFromStatement(binder, statement, umdNamespaces, reportedGlobalSpans);
                }

                if (statement is ModuleDeclarationSyntax
                    {
                        Keyword: SyntaxKind.GlobalKeyword,
                        ModuleBlock: { } globalBlock,
                    })
                {
                    for (var globalIndex = 0; globalIndex < globalBlock.Statements.Count; globalIndex++)
                    {
                        ReportUmdConflictFromStatement(
                            binder,
                            globalBlock.Statements[globalIndex],
                            umdNamespaces,
                            reportedGlobalSpans);
                    }
                }
            }
        }
    }

    private static void ReportUmdConflictFromStatement(
        ModuleBinder binder,
        StatementSyntax statement,
        IReadOnlyDictionary<string, (ModuleBinder Target, TextSpan Span)> umdNamespaces,
        HashSet<(ModuleBinder Module, int Start)> reportedGlobalSpans)
    {
        if (statement is not VariableStatementSyntax variableStatement ||
            variableStatement.DeclarationList.DeclarationKind is not (
                SyntaxKind.LetKeyword or SyntaxKind.ConstKeyword or SyntaxKind.UsingKeyword))
        {
            return;
        }

        var declarations = variableStatement.DeclarationList.Declarations;
        for (var declarationIndex = 0; declarationIndex < declarations.Count; declarationIndex++)
        {
            var names = new List<IdentifierNameSyntax>();
            CollectUmdBoundIdentifierNames(declarations[declarationIndex].Name, names);
            foreach (var name in names)
            {
                if (!umdNamespaces.TryGetValue(name.Value, out var umdExport) ||
                    !reportedGlobalSpans.Add((binder, name.Span.Start)))
                {
                    continue;
                }

                var message = DiagnosticMessages.Format(2451, name.Value);
                binder.Module.Diagnostics.ReportError(binder.Module.Source, name.Span, 2451, message);
                umdExport.Target.Module.Diagnostics.ReportError(
                    umdExport.Target.Module.Source,
                    umdExport.Span,
                    2451,
                    message);
            }
        }
    }

    private static void CollectUmdBoundIdentifierNames(
        NameSyntax name,
        List<IdentifierNameSyntax> names)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                if (!string.IsNullOrEmpty(identifier.Value))
                {
                    names.Add(identifier);
                }

                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    CollectUmdBoundIdentifierNames(element.Name, names);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (DeclaredBindingPattern.IsOmittedArrayElement(element))
                    {
                        continue;
                    }

                    CollectUmdBoundIdentifierNames(element.Name, names);
                }

                break;
        }
    }

    private void PopulateAmbientEdges(
        SourceModule ambientModule,
        IReadOnlyDictionary<StatementSyntax, string> statementOrigins,
        ModuleResolver resolver)
    {
        var statements = ambientModule.Syntax.Statements;
        for (var i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            var rawSpecifier = statement switch
            {
                ImportDeclarationSyntax { HasParseError: false } import => import.ModuleSpecifier,
                ImportEqualsDeclarationSyntax
                {
                    ModuleReference: ExternalModuleReferenceSyntax
                    {
                        Expression: LiteralExpressionSyntax literal,
                    },
                } => literal.Text,
                ExportDeclarationSyntax { ModuleSpecifier: not null, HasParseError: false } export => export.ModuleSpecifier,
                _ => null,
            };
            if (string.IsNullOrEmpty(rawSpecifier))
            {
                continue;
            }

            var specifier = ModuleGraph.Unquote(rawSpecifier);
            var originFilePath = statementOrigins.TryGetValue(statement, out var statementOrigin)
                ? statementOrigin
                : ambientModule.FilePath;
            ResolvedModule? resolution = GetAmbientModule(specifier) is { } ambientTarget
                ? new ResolvedModule(ambientTarget.FilePath, IsDeclarationFile: true, MappedFromJavaScript: false)
                : resolver.Resolve(originFilePath, specifier);
            ambientModule.Edges[statement] = new ModuleEdge(
                statement,
                rawSpecifier,
                specifier,
                ModuleGraph.FindSpecifierSpan(statement, rawSpecifier),
                resolution,
                statement is ImportDeclarationSyntax or ImportEqualsDeclarationSyntax);
        }
    }

    private sealed class AmbientModuleBuilder(string name, SourceText source)
    {
        public string Name { get; } = name;

        public SourceText Source { get; } = source;

        public List<StatementSyntax> Statements { get; } = [];

        public Dictionary<StatementSyntax, string> StatementOrigins { get; } = new();

        public void AddStatements(string statementOriginFilePath, IReadOnlyList<StatementSyntax> statements)
        {
            for (var i = 0; i < statements.Count; i++)
            {
                var statement = statements[i];
                Statements.Add(statement);
                StatementOrigins[statement] = statementOriginFilePath;
            }
        }
    }

    private sealed record ModuleAugmentation(
        SourceModule Target,
        SourceModule Origin,
        IReadOnlyList<StatementSyntax> Statements);

    public ExportLookupResult LookupExport(ModuleBinder module, string exportName)
    {
        var key = new ExportLookupKey(module, exportName);
        if (_exportLookupCacheEnabled && _exportLookupCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var active = RentExportLookupSet();
        try
        {
            var result = module.ResolveExportCore(exportName, active);
            if (_exportLookupCacheEnabled)
            {
                _exportLookupCache[key] = result;
            }

            return result;
        }
        finally
        {
            active.Clear();
            (t_activeExportLookups ??= new Stack<HashSet<ExportLookupKey>>()).Push(active);
        }
    }

    private static HashSet<ExportLookupKey> RentExportLookupSet()
    {
        var pool = t_activeExportLookups ??= new Stack<HashSet<ExportLookupKey>>();
        if (pool.Count == 0)
        {
            return new HashSet<ExportLookupKey>();
        }

        var active = pool.Pop();
        active.Clear();
        return active;
    }

    public ValueResolution ResolveImportedValue(ImportedValueSymbol alias)
    {
        var visited = new HashSet<ImportedValueSymbol>(ReferenceEqualityComparer.Instance);
        var current = alias;
        var exportedTypeOnly = false;
        while (true)
        {
            if (!visited.Add(current))
            {
                return new ValueResolution(ValueResolutionStatus.Circular);
            }

            if (current.Target is null)
            {
                return new ValueResolution(ValueResolutionStatus.Missing);
            }

            if (current.UseNodeCjsDefaultWrapper)
            {
                // In node16+ module modes, an ESM default import of a CommonJS module yields
                // the CJS module namespace object (typeof import("mod")), not its unwrapped
                // default export.
                return new ValueResolution(ValueResolutionStatus.SyntheticDefault, current.Target);
            }

            var result = LookupExport(current.Target, current.ExportName);
            if (result.Status != ExportLookupStatus.Found || result.Binding is not { } binding)
            {
                if (result.Status != ExportLookupStatus.Circular &&
                    current.UseSyntheticDefault &&
                    current.Target.CanHaveSyntheticDefault())
                {
                    return new ValueResolution(ValueResolutionStatus.SyntheticDefault, current.Target);
                }

                var status = result.Status == ExportLookupStatus.Circular
                    ? ValueResolutionStatus.Circular
                    : ValueResolutionStatus.Missing;
                return new ValueResolution(status);
            }

            if (binding.IsTypeOnly)
            {
                exportedTypeOnly = true;
            }

            if (binding.ValueSymbol is ImportedValueSymbol nested)
            {
                if (nested.IsTypeOnlyImport)
                {
                    return new ValueResolution(ValueResolutionStatus.ExportedTypeOnly);
                }

                current = nested;
                continue;
            }

            if (binding.ValueSymbol is { } valueSymbol)
            {
                return new ValueResolution(
                    exportedTypeOnly ? ValueResolutionStatus.ExportedTypeOnly : ValueResolutionStatus.Found,
                    binding.Owner,
                    valueSymbol);
            }

            return new ValueResolution(exportedTypeOnly ? ValueResolutionStatus.ExportedTypeOnly : ValueResolutionStatus.OnlyType);
        }
    }

    /// <summary>
    /// Resolves whether an exported binding has a runtime value meaning after following
    /// import aliases. Mirrors the pinned oracle's isAliasResolvedToValue semantics:
    /// type-only aliases/exports carry no runtime value, unresolved identities are retained,
    /// and const enums are erased unless preserveConstEnums/isolatedModules keeps them.
    /// </summary>
    internal bool IsRuntimeValueExport(ExportBinding binding)
    {
        var visitedAliases = new HashSet<ImportedValueSymbol>(ReferenceEqualityComparer.Instance);
        var current = binding;
        while (true)
        {
            if (current.IsTypeOnly)
            {
                return false;
            }

            switch (current.ValueSymbol)
            {
                case null:
                    return false;
                case NamespaceValueSymbol namespaceValue:
                    return !namespaceValue.IsTypeOnlyImport;
                case ImportedValueSymbol imported:
                    if (imported.IsTypeOnlyImport)
                    {
                        return false;
                    }

                    if (imported.UseNodeCjsDefaultWrapper ||
                        imported.UseSyntheticDefault ||
                        imported.Target is null)
                    {
                        return true;
                    }

                    if (!visitedAliases.Add(imported))
                    {
                        return true;
                    }

                    var lookup = LookupExport(imported.Target, imported.ExportName);
                    if (lookup.Status != ExportLookupStatus.Found || lookup.Binding is null)
                    {
                        // The checker treats an unresolved alias target as unknown rather than
                        // type-only; retain it to match the oracle's conservative erasure.
                        return true;
                    }

                    current = lookup.Binding;
                    continue;
                default:
                    var flags = SymbolFlagsAdapter.GetFlags(current.ValueSymbol);
                    if (flags.IsNone())
                    {
                        // Synthetic value symbols without declaration metadata represent
                        // unknown/export= expansions and must stay emitted.
                        return true;
                    }

                    if (!flags.IsValue())
                    {
                        return false;
                    }

                    if (flags.HasAny(SymbolFlags.ConstEnum) &&
                        Options.PreserveConstEnums != true &&
                        !Options.EffectiveIsolatedModules)
                    {
                        return false;
                    }

                    return true;
            }
        }
    }

    private void ReportCrossFileNamespaceMerges(IReadOnlyList<ModuleBinder> binders)
    {
        List<ModuleBinder>? scriptBinders = null;
        for (var i = 0; i < binders.Count; i++)
        {
            if (!binders[i].Module.Syntax.IsExternalModule)
            {
                (scriptBinders ??= []).Add(binders[i]);
            }
        }

        if (scriptBinders is null || scriptBinders.Count < 2)
        {
            return;
        }

        foreach (var binder in scriptBinders)
        {
            HashSet<string>? otherValueNames = null;
            foreach (var other in scriptBinders)
            {
                if (ReferenceEquals(other, binder))
                {
                    continue;
                }

                var otherStatements = other.Module.Syntax.Statements;
                for (var statementIndex = 0; statementIndex < otherStatements.Count; statementIndex++)
                {
                    var name = otherStatements[statementIndex] switch
                    {
                        ClassDeclarationSyntax @class => @class.Name?.Value,
                        FunctionDeclarationSyntax function => function.Name.Value,
                        _ => null,
                    };
                    if (name is not null)
                    {
                        (otherValueNames ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
                    }
                }
            }

            if (otherValueNames is null || otherValueNames.Count == 0)
            {
                continue;
            }

            var statements = binder.Module.Syntax.Statements;
            for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
            {
                if (statements[statementIndex] is ModuleDeclarationSyntax namespaceDeclaration &&
                    namespaceDeclaration.Keyword != SyntaxKind.GlobalKeyword &&
                    namespaceDeclaration.Name is IdentifierNameSyntax namespaceName &&
                    !binder.Module.IsAmbientContext &&
                    !binder.Module.IsDeclarationFile &&
                    (namespaceDeclaration.Modifiers & SyntaxModifiers.Declare) == 0 &&
                    namespaceDeclaration.ModuleBlock is { } namespaceBlock &&
                    SymbolFlagsAdapter.IsInstantiatedNamespace(
                        namespaceBlock.Statements,
                        Options.PreserveConstEnums == true || Options.EffectiveIsolatedModules) &&
                    otherValueNames.Contains(namespaceName.Value))
                {
                    binder.Module.Diagnostics.ReportError(
                        binder.Module.Source,
                        namespaceName.Span,
                        2433,
                        DiagnosticMessages.Format(2433));
                }
            }
        }
    }
}

internal sealed partial class ModuleBinder
{
    private readonly SourceModule _module;
    private readonly TypeResolver _resolver;
    private readonly ModuleBinder? _parentNamespaceBinder;
    private Dictionary<string, ExportBinding>? _directExports;
    private List<LocalExportDirective>? _localExports;
    private List<ModuleExportDirective>? _moduleExports;
    private List<StarExportDirective>? _starExports;
    private List<ImportValidation>? _importValidations;
    private List<ImportBindingInfo>? _importBindings;
    private List<ImportEqualsBindingInfo>? _importEqualsBindings;
    private Dictionary<string, ModuleBinder>? _typeOnlyImportEqualsTargets;
    private Dictionary<string, SourceModule>? _cjsDefaultWrapperLocals;
    private Dictionary<string, SourceModule>? _namespaceImports;
    private Dictionary<string, ExportBinding>? _unknownExportBindings;
    private HashSet<ValueSymbol>? _namespaceValueSymbols;
    private Dictionary<string, ModuleBinder>? _nestedNamespaceBindersByName;
    private Dictionary<string, ValueSymbol>? _namespaceSymbolsByName;
    private Dictionary<string, NestedNamespaceOrderingState>? _nestedNamespaceOrdering;
    private List<EntityImportValidation>? _entityImportValidations;
    private List<ModuleBinder>? _nestedNamespaceBinders;
    private List<ModuleBinder>? _mergedNamespaceBinders;
    private HashSet<SyntaxNode>? _suppressedValueDeclarations;
    // A conflicting declaration can still populate an empty export table when its local table
    // already has a non-exported type; its class/enum value is exposed through that export.
    private HashSet<SyntaxNode>? _exportableTypeConflictSymbols;
    private Dictionary<SyntaxNode, TypeSymbol>? _conflictingDeclarationTypes;
    private Dictionary<string, List<TextSpan>>? _instantiatedNamespaceDeclarations;
    private HashSet<int>? _reportedNamespaceOrderingDiagnostics;
    private HashSet<int>? _reportedTsExtensionImportSpans;
    private HashSet<string>? _namespaceValuesOverriddenByValue;
    private HashSet<string>? _exportedNamespacePaths;
    private static long s_augmentationScopeSequence;
    private static readonly string[] SupportedTypeScriptExtensions = [".mts", ".cts", ".tsx", ".ts"];
    private static readonly IReadOnlySet<ExportSpecifierSyntax> EmptyRuntimeValueExportSpecifiers =
        new HashSet<ExportSpecifierSyntax>();

    [ThreadStatic]
    private static int t_namespacePropertyBuildDepth;
    private bool _exportEqualsUnknown;
    private List<TsProperty>? _namespaceRuntimeProperties;
    private bool _buildingNamespaceRuntimeProperties;

    private Dictionary<string, ExportBinding> DirectExports =>
        _directExports ??= new Dictionary<string, ExportBinding>(
            Math.Clamp(_module.Syntax.Statements.Count, 4, 64),
            StringComparer.Ordinal);

    private List<LocalExportDirective> LocalExports => _localExports ??= [];
    private List<ModuleExportDirective> ModuleExports => _moduleExports ??= [];
    private List<StarExportDirective> StarExports => _starExports ??= [];
    private List<ImportValidation> ImportValidations => _importValidations ??= [];
    private List<ImportBindingInfo> ImportBindings => _importBindings ??= [];
    private List<ImportEqualsBindingInfo> ImportEqualsBindings => _importEqualsBindings ??= [];
    private Dictionary<string, SourceModule> CjsDefaultWrapperLocals =>
        _cjsDefaultWrapperLocals ??= new Dictionary<string, SourceModule>(StringComparer.Ordinal);
    private Dictionary<string, SourceModule> NamespaceImports =>
        _namespaceImports ??= new Dictionary<string, SourceModule>(StringComparer.Ordinal);
    private Dictionary<string, ExportBinding> UnknownExportBindings =>
        _unknownExportBindings ??= new Dictionary<string, ExportBinding>(StringComparer.Ordinal);
    private HashSet<ValueSymbol> NamespaceValueSymbols =>
        _namespaceValueSymbols ??= new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
    private Dictionary<string, ModuleBinder> NestedNamespaceBindersByName =>
        _nestedNamespaceBindersByName ??= new Dictionary<string, ModuleBinder>(StringComparer.Ordinal);
    private Dictionary<string, ValueSymbol> NamespaceSymbolsByName =>
        _namespaceSymbolsByName ??= new Dictionary<string, ValueSymbol>(StringComparer.Ordinal);
    private Dictionary<string, NestedNamespaceOrderingState> NestedNamespaceOrdering =>
        _nestedNamespaceOrdering ??= new Dictionary<string, NestedNamespaceOrderingState>(StringComparer.Ordinal);
    private List<EntityImportValidation> EntityImportValidations => _entityImportValidations ??= [];
    private List<ModuleBinder> NestedNamespaceBinders => _nestedNamespaceBinders ??= [];
    private List<ModuleBinder> MergedNamespaceBinders => _mergedNamespaceBinders ??= [];
    private HashSet<SyntaxNode> SuppressedValueDeclarations => _suppressedValueDeclarations ??= [];
    private HashSet<SyntaxNode> ExportableTypeConflictSymbols => _exportableTypeConflictSymbols ??= [];
    private Dictionary<SyntaxNode, TypeSymbol> ConflictingDeclarationTypes =>
        _conflictingDeclarationTypes ??= new Dictionary<SyntaxNode, TypeSymbol>();
    private Dictionary<string, List<TextSpan>> InstantiatedNamespaceDeclarations =>
        _instantiatedNamespaceDeclarations ??= new Dictionary<string, List<TextSpan>>(StringComparer.Ordinal);
    private HashSet<int> ReportedNamespaceOrderingDiagnostics => _reportedNamespaceOrderingDiagnostics ??= [];
    private HashSet<int> ReportedTsExtensionImportSpans => _reportedTsExtensionImportSpans ??= [];
    private HashSet<string> NamespaceValuesOverriddenByValue =>
        _namespaceValuesOverriddenByValue ??= new HashSet<string>(StringComparer.Ordinal);
    private HashSet<string> ExportedNamespacePaths =>
        _exportedNamespacePaths ??= new HashSet<string>(StringComparer.Ordinal);

    public ModuleBinder(
        SourceModule module,
        ModuleLinkContext context,
        TypeResolver resolver,
        ModuleBinder? parentNamespaceBinder = null,
        IReadOnlyList<string>? namespacePath = null)
    {
        _module = module;
        Context = context;
        _resolver = resolver;
        _parentNamespaceBinder = parentNamespaceBinder;
        NamespacePath = namespacePath ?? [];
    }

    public ModuleLinkContext Context { get; }

    public SourceModule Module => _module;

    internal IReadOnlyList<string> NamespacePath { get; }

    /// <summary>
    /// Root value type of a resolved JSON module. Importers use this directly for
    /// CommonJS namespace imports and wrap it in <c>{ default: ... }</c> for ESM imports
    /// under the node16+ module kinds, matching the pinned checker.
    /// </summary>
    internal TsType? JsonRootType { get; private set; }

    internal ModuleBinder? GetNestedNamespaceBinder(string name) =>
        _nestedNamespaceBindersByName?.GetValueOrDefault(name);

    internal NamespaceScope CreateExportedNamespaceScope(string name)
    {
        var scope = new NamespaceScope(name);
        var exportNames = GetNamedExportNames();
        for (var i = 0; i < exportNames.Count; i++)
        {
            var exportName = exportNames[i];
            var result = ResolveExportCore(exportName, new HashSet<ExportLookupKey>());
            if (result.Status != ExportLookupStatus.Found || result.Binding is not { } binding)
            {
                continue;
            }

            if (binding.TypeSymbol is { } typeSymbol)
            {
                scope.Types.TryAdd(exportName, typeSymbol);
                scope.ExportedTypes.TryAdd(exportName, typeSymbol);
            }

            if (binding.ValueSymbol is { } valueSymbol)
            {
                scope.Values.TryAdd(exportName, valueSymbol);
                scope.ExportedValues.TryAdd(exportName, valueSymbol);
            }
        }

        // `export import Alias = Target` aliases are bound by BindImports before the
        // program global namespace projection runs, but their direct exports are normally
        // installed later in BindExports. Project exported aliases here as well so ambient
        // `export = Namespace` flattening observes the same alias members as direct access.
        var statements = _module.Syntax.Statements;
        for (var i = 0; i < statements.Count; i++)
        {
            if (statements[i] is not ImportEqualsDeclarationSyntax importEquals ||
                !IsExported(importEquals.Modifiers))
            {
                continue;
            }

            var aliasName = importEquals.Name.Value;
            if (_module.Types.TryGetValue(aliasName, out var aliasType))
            {
                scope.Types.TryAdd(aliasName, aliasType);
                scope.ExportedTypes.TryAdd(aliasName, aliasType);
            }

            if (_module.Values.TryGetValue(aliasName, out var aliasValue))
            {
                scope.Values.TryAdd(aliasName, aliasValue);
                scope.ExportedValues.TryAdd(aliasName, aliasValue);
            }
        }

        return scope;
    }

    private ModuleBinder GetProgramNamespaceValueOwner(ValueSymbol? value)
    {
        if (value is not null &&
            Context.Libraries is { } libraries &&
            libraries.TryGetProgramNamespaceValueOwner(value, out var owner))
        {
            return owner;
        }

        return this;
    }

    internal void ApplyProgramNamespaceMerges(BundledLibraryLoader libraries)
    {
        Dictionary<TypeSymbol, TypeSymbol>? replacements = null;
        foreach (var state in libraries.ProgramNamespaceMergeStates.Values)
        {
            if (state.Replacements.Count == 0)
            {
                continue;
            }

            replacements ??= new Dictionary<TypeSymbol, TypeSymbol>(ReferenceEqualityComparer.Instance);
            foreach (var pair in state.Replacements)
            {
                replacements[pair.Key] = pair.Value;
            }
        }

        foreach (var pair in libraries.ProgramNamespaceMergeStates)
        {
            _resolver.ApplyProgramNamespaceExports(pair.Key, pair.Value.ExportedTypes);
        }

        if (replacements is { Count: > 0 })
        {
            ApplyTypeSymbolReplacements(replacements);
            _resolver.ReplaceNamespaceTypeSymbols(replacements);
        }

        var programNamespaceName = GetProgramNamespaceStateName();
        if (programNamespaceName is not null &&
            libraries.ProgramNamespaceMergeStates.TryGetValue(programNamespaceName, out var namespaceState))
        {
            ApplyMergedNamespaceTypes(namespaceState);
        }

        if (_nestedNamespaceBinders is not null)
        {
            foreach (var nested in _nestedNamespaceBinders)
            {
                nested.ApplyProgramNamespaceMerges(libraries);
            }
        }
    }

    private string? GetProgramNamespaceStateName() => NamespacePath.Count switch
    {
        >= 2 when string.Equals(NamespacePath[0], "global", StringComparison.Ordinal) => NamespacePath[1],
        >= 1 when !string.Equals(NamespacePath[0], "global", StringComparison.Ordinal) => NamespacePath[0],
        _ => null,
    };

    private void ApplyMergedNamespaceTypes(BundledLibraryLoader.ProgramNamespaceMergeState state)
    {
        var ownExportedNames = state.ExportedTypeNamesByBinder.GetValueOrDefault(this);
        foreach (var pair in state.ExportedTypes)
        {
            var name = pair.Key;
            var canonical = pair.Value;
            if (_module.Types.TryGetValue(name, out var existing))
            {
                if (state.Replacements.TryGetValue(existing, out var replacement))
                {
                    _module.Types[name] = replacement;
                }
                else if (ownExportedNames?.Contains(name) == true)
                {
                    _module.Types[name] = canonical;
                }
            }
            else
            {
                // Cross-file namespace members are visible unqualified inside every
                // declaration block of the same global namespace. Adding absent exported
                // types is needed when `interface Arg extends Base` in one file refers to
                // `Base` from another file of `declare namespace Ns`.
                _module.Types[name] = canonical;
            }
        }
    }

    private void ApplyTypeSymbolReplacements(IReadOnlyDictionary<TypeSymbol, TypeSymbol> replacements)
    {
        if (_directExports is not null)
        {
            foreach (var exportName in _directExports.Keys.ToArray())
            {
                var binding = _directExports[exportName];
                if (binding.TypeSymbol is { } typeSymbol &&
                    replacements.TryGetValue(typeSymbol, out var replacement))
                {
                    _directExports[exportName] = new ExportBinding(
                        binding.Owner,
                        replacement,
                        binding.ValueSymbol,
                        binding.IsTypeOnly);
                }
            }
        }

        foreach (var valueSymbol in _module.Values.Values)
        {
            if (valueSymbol.DeclarationTypeSymbol is { } declarationType &&
                replacements.TryGetValue(declarationType, out var replacement))
            {
                valueSymbol.DeclarationTypeSymbol = replacement;
                if (valueSymbol.IsTypeResolved)
                {
                    valueSymbol.IsTypeResolved = false;
                    valueSymbol.Type = PrimitiveType.Any;
                }
            }
        }
    }

    public void RegisterDeclarations()
    {
        if (_module.IsJsonFile)
        {
            RegisterJsonDeclarations();
            return;
        }

        CollectExportedNamespacePaths();
        CreateNestedNamespaceBinders();

        HashSet<int>? reportedDuplicateFunctionStarts = null;
        var statements = _module.Syntax.Statements;
        ReportMultipleDefaultExports(ref reportedDuplicateFunctionStarts);

        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            switch (statement)
            {
                case InterfaceDeclarationSyntax declaration:
                    var interfaceSymbol = new InterfaceSymbol(declaration, _resolver);
                    RegisterType(interfaceSymbol, declaration.Name.Span);
                    AddDeclarationExport(
                        declaration.Modifiers,
                        interfaceSymbol,
                        valueSymbol: null,
                        implicitlyExported: _module.IsImplicitlyExported(declaration));
                    break;
                case TypeAliasDeclarationSyntax declaration:
                    var aliasSymbol = new TypeAliasSymbol(declaration, _resolver);
                    RegisterType(aliasSymbol, declaration.Name.Span);
                    AddDeclarationExport(
                        declaration.Modifiers,
                        aliasSymbol,
                        valueSymbol: null,
                        implicitlyExported: _module.IsImplicitlyExported(declaration));
                    break;
                case ClassDeclarationSyntax declaration:
                    var className = declaration.Name?.Value ?? "default";
                    var classSymbol = new ClassSymbol(className, declaration, _resolver, NamespacePath);
                    RegisterType(classSymbol, declaration.Name?.Span ?? declaration.Span);
                    AddDeclarationExport(
                        declaration.Modifiers,
                        classSymbol,
                        valueSymbol: null,
                        implicitlyExported: _module.IsImplicitlyExported(declaration));
                    break;
                case EnumDeclarationSyntax declaration:
                    var enumSymbol = new EnumSymbol(declaration);
                    RegisterType(enumSymbol, declaration.Name.Span);
                    AddDeclarationExport(
                        declaration.Modifiers,
                        enumSymbol,
                        valueSymbol: null,
                        implicitlyExported: _module.IsImplicitlyExported(declaration));
                    break;
                case ModuleDeclarationSyntax { Keyword: not SyntaxKind.GlobalKeyword, Name: IdentifierNameSyntax namespaceName } moduleDeclaration
                    when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleDeclaration) is { } namespaceBlock:
                    var (suppressTypeExports, suppressValueExports) =
                        GetTopLevelMixedNamespaceExportSuppression(moduleDeclaration, namespaceName.Value);
                    RegisterNamespaceDeclarations(
                        [namespaceName.Value],
                        namespaceBlock,
                        _module.IsAmbientContext || (moduleDeclaration.Modifiers & SyntaxModifiers.Declare) != 0,
                        suppressSharedTypeExports: suppressTypeExports,
                        suppressSharedValueExports: suppressValueExports);
                    break;
            }
        }

        List<ModuleScopedVarDeclaration>? hoistedVars = null;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            switch (statement)
            {
                case VariableStatementSyntax variableStatement:
                    var isConst = variableStatement.DeclarationList.DeclarationKind == SyntaxKind.ConstKeyword;
                    var isDefaultVariable = IsDefaultExport(variableStatement.Modifiers);
                    for (var index = 0; index < variableStatement.DeclarationList.Declarations.Count; index++)
                    {
                        var declaration = variableStatement.DeclarationList.Declarations[index];
                        if (declaration.Type is { } declaredType)
                        {
                            _resolver.RegisterDeclarationTypeResolver(declaredType);
                        }

                        var symbol = new ValueSymbol(declaration.Name.Value, declaration.Name.Span)
                        {
                            Modifiers = variableStatement.Modifiers,
                            IsConst = isConst,
                            DeclarationKind = variableStatement.DeclarationList.DeclarationKind,
                            VariableDeclaration = declaration,
                        };
                        var registeredPattern = RegisterValue(symbol);
                        if (declaration.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                        {
                            var boundNames = new List<IdentifierNameSyntax>();
                            CollectBoundIdentifierNames(declaration.Name, boundNames);
                            foreach (var boundName in boundNames)
                            {
                                var boundSymbol = new ValueSymbol(boundName.Value, boundName.Span)
                                {
                                    Modifiers = variableStatement.Modifiers,
                                    IsConst = isConst,
                                    DeclarationKind = variableStatement.DeclarationList.DeclarationKind,
                                    VariableDeclaration = declaration,
                                };
                                if (RegisterValue(boundSymbol) &&
                                    (IsExported(variableStatement.Modifiers) || _module.IsImplicitlyExported(variableStatement)) &&
                                    !isDefaultVariable)
                                {
                                    AddDirectExport(
                                        boundName.Value,
                                        typeSymbol: null,
                                        _module.Values.GetValueOrDefault(boundName.Value) ?? boundSymbol);
                                }
                            }

                            continue;
                        }

                        if (registeredPattern &&
                            (IsExported(variableStatement.Modifiers) || _module.IsImplicitlyExported(variableStatement)) &&
                            (!isDefaultVariable || index == 0))
                        {
                            var exportName = isDefaultVariable ? "default" : declaration.Name.Value;
                            AddDirectExport(
                                exportName,
                                typeSymbol: null,
                                _module.Values.GetValueOrDefault(declaration.Name.Value) ?? symbol);
                        }
                    }

                    break;
                case FunctionDeclarationSyntax functionDeclaration:
                    var functionSymbol = new ValueSymbol(functionDeclaration.Name.Value, functionDeclaration.Name.Span)
                    {
                        Modifiers = functionDeclaration.Modifiers,
                        IsFunction = true,
                        FunctionDeclaration = functionDeclaration,
                    };
                    if (RegisterValue(functionSymbol))
                    {
                        AddDeclarationExport(
                            functionDeclaration.Modifiers,
                            typeSymbol: null,
                            functionSymbol,
                            implicitlyExported: _module.IsImplicitlyExported(functionDeclaration));
                    }

                    break;
                case ClassDeclarationSyntax classDeclaration:
                    var className = classDeclaration.Name?.Value ?? "default";
                    TypeSymbol? conflictClassType = null;
                    _conflictingDeclarationTypes?.TryGetValue(classDeclaration, out conflictClassType);
                    var classValue = new ValueSymbol(className, classDeclaration.Name?.Span ?? classDeclaration.Span)
                    {
                        Modifiers = classDeclaration.Modifiers,
                        ClassDeclaration = classDeclaration,
                        DeclarationTypeSymbol = conflictClassType ?? _module.Types.GetValueOrDefault(className),
                    };
                    if (RegisterValue(classValue))
                    {
                        AddDeclarationExport(
                            classDeclaration.Modifiers,
                            typeSymbol: null,
                            classValue,
                            implicitlyExported: _module.IsImplicitlyExported(classDeclaration));
                    }

                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    TypeSymbol? conflictEnumType = null;
                    _conflictingDeclarationTypes?.TryGetValue(enumDeclaration, out conflictEnumType);
                    var enumValue = new ValueSymbol(enumDeclaration.Name.Value, enumDeclaration.Name.Span)
                    {
                        Modifiers = enumDeclaration.Modifiers,
                        EnumDeclaration = enumDeclaration,
                        DeclarationTypeSymbol = conflictEnumType ?? _module.Types.GetValueOrDefault(enumDeclaration.Name.Value),
                    };
                    if (RegisterValue(enumValue))
                    {
                        AddDeclarationExport(
                            enumDeclaration.Modifiers,
                            typeSymbol: null,
                            enumValue,
                            implicitlyExported: _module.IsImplicitlyExported(enumDeclaration));
                    }

                    break;
                case ModuleDeclarationSyntax { Keyword: not SyntaxKind.GlobalKeyword, Name: IdentifierNameSyntax namespaceName } moduleDeclaration
                    when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleDeclaration) is { } moduleBlock:
                    if (_namespaceSymbolsByName is null ||
                        !_namespaceSymbolsByName.TryGetValue(namespaceName.Value, out var namespaceValue))
                    {
                        var nestedBinder = NestedNamespaceBindersByName[namespaceName.Value];
                        namespaceValue = new ValueSymbol(namespaceName.Value, namespaceName.Span)
                        {
                            Modifiers = moduleDeclaration.Modifiers,
                            Type = new ModuleNamespaceType(nestedBinder, isTypeOnlyImport: false),
                            IsTypeResolved = true,
                        };
                        NamespaceSymbolsByName[namespaceName.Value] = namespaceValue;
                        NamespaceValueSymbols.Add(namespaceValue);
                    }

                    var isInstantiatedNamespace = SymbolFlagsAdapter.IsInstantiatedNamespace(
                        moduleBlock.Statements,
                        Context.Options.PreserveConstEnums == true || Context.Options.EffectiveIsolatedModules);
                    if (RegisterValue(
                            namespaceValue,
                            namespaceName.Span,
                            isNamespaceDeclaration: true,
                            isInstantiatedNamespace: isInstantiatedNamespace,
                            isAmbientNamespace: _module.IsAmbientContext ||
                                (moduleDeclaration.Modifiers & SyntaxModifiers.Declare) != 0))
                    {
                        AddDeclarationExport(
                            moduleDeclaration.Modifiers,
                            typeSymbol: null,
                            _module.Values.GetValueOrDefault(namespaceName.Value) ?? namespaceValue,
                            implicitlyExported: _module.IsImplicitlyExported(moduleDeclaration));
                    }

                    break;
            }

            if (ModuleScopeVarScanner.CanContainHoistedVarDeclarations(statement))
            {
                hoistedVars ??= [];
                hoistedVars.Clear();
                ModuleScopeVarScanner.CollectStatement(
                    statement,
                    isGlobalScript: !_module.Syntax.IsExternalModule,
                    isAmbientScope: _module.IsAmbientContext,
                    hoistedVars);
                for (var hoistedIndex = 0; hoistedIndex < hoistedVars.Count; hoistedIndex++)
                {
                    var item = hoistedVars[hoistedIndex];
                    if (item.IsDirectVariableStatement)
                    {
                        continue;
                    }

                    RegisterHoistedVarBinding(item);
                }
            }
        }

        CheckMergedValueExportConsistency();
        ReportDuplicateFunctionImplementations(reportedDuplicateFunctionStarts);
    }

    [Flags]
    private enum MergedDeclarationSpace
    {
        None = 0,
        Type = 1,
        Value = 2,
        Namespace = 4,
    }

    private readonly record struct MergedExportDeclaration(
        TextSpan Span,
        bool Exported,
        bool DefaultExported,
        MergedDeclarationSpace Spaces,
        bool IsFunction,
        bool IsFunctionImplementation,
        bool IsTypeAlias);

    private void CheckMergedValueExportConsistency()
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // checkExportsOnMergedDeclarations and internal/binder/binder.go
        // setExportContextFlag/hasExportDeclarations. Exported and local declarations
        // that share a value declaration space must all be exported or all local.
        CheckMergedValueExportConsistency(
            _module.Syntax.Statements,
            _module.IsAmbientContext,
            _module.ImplicitExportStatements);
    }

    private void CheckMergedValueExportConsistency(
        IReadOnlyList<StatementSyntax> statements,
        bool ambientContext,
        IReadOnlySet<StatementSyntax>? implicitExportStatements,
        bool inGlobalAugmentation = false)
    {
        // Provenance: pinned typescript-go internal/binder/binder.go setExportContextFlag and
        // internal/checker/checker.go getEffectiveDeclarationFlags. An ambient container remains
        // an export context when individual members carry explicit export modifiers. A member
        // with its own declare modifier (or a direct member of a declare global block) does not
        // gain implicit export, while nested ambient namespaces regain their own export context.
        var implicitlyExported = ambientContext &&
                                 !inGlobalAugmentation &&
                                 !SourceModule.HasTopLevelExportDeclarations(statements);
        Dictionary<string, List<MergedExportDeclaration>>? groups = null;
        for (var i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            switch (statement)
            {
                case FunctionDeclarationSyntax functionDeclaration:
                    AddExportDeclaration(
                        functionDeclaration.Name.Value,
                        functionDeclaration.Name.Span,
                        functionDeclaration.Modifiers,
                        functionDeclaration,
                        MergedDeclarationSpace.Value,
                        isFunction: true,
                        isFunctionImplementation: functionDeclaration.Body is not null);
                    break;
                case ClassDeclarationSyntax { Name: { } className } classDeclaration:
                    AddExportDeclaration(
                        className.Value,
                        className.Span,
                        classDeclaration.Modifiers,
                        classDeclaration,
                        MergedDeclarationSpace.Type | MergedDeclarationSpace.Value);
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    AddExportDeclaration(
                        enumDeclaration.Name.Value,
                        enumDeclaration.Name.Span,
                        enumDeclaration.Modifiers,
                        enumDeclaration,
                        MergedDeclarationSpace.Type | MergedDeclarationSpace.Value);
                    break;
                case InterfaceDeclarationSyntax interfaceDeclaration:
                    AddExportDeclaration(
                        interfaceDeclaration.Name.Value,
                        interfaceDeclaration.Name.Span,
                        interfaceDeclaration.Modifiers,
                        interfaceDeclaration,
                        MergedDeclarationSpace.Type);
                    break;
                case TypeAliasDeclarationSyntax typeAliasDeclaration:
                    AddExportDeclaration(
                        typeAliasDeclaration.Name.Value,
                        typeAliasDeclaration.Name.Span,
                        typeAliasDeclaration.Modifiers,
                        typeAliasDeclaration,
                        MergedDeclarationSpace.Type,
                        isTypeAlias: true);
                    break;
                case VariableStatementSyntax variableStatement:
                    for (var declarationIndex = 0; declarationIndex < variableStatement.DeclarationList.Declarations.Count; declarationIndex++)
                    {
                        var declaration = variableStatement.DeclarationList.Declarations[declarationIndex];
                        var names = new List<IdentifierNameSyntax>();
                        CollectBoundIdentifierNames(declaration.Name, names);
                        for (var nameIndex = 0; nameIndex < names.Count; nameIndex++)
                        {
                            AddExportDeclaration(
                                names[nameIndex].Value,
                                names[nameIndex].Span,
                                variableStatement.Modifiers,
                                variableStatement,
                                MergedDeclarationSpace.Value);
                        }
                    }

                    break;
                case ModuleDeclarationSyntax { Keyword: not SyntaxKind.GlobalKeyword, Name: IdentifierNameSyntax namespaceName } moduleDeclaration
                    when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleDeclaration) is not null:
                    var namespaceSpaces = MergedDeclarationSpace.Namespace;
                    if (IsInstantiatedNamespaceDeclaration(moduleDeclaration))
                    {
                        namespaceSpaces |= MergedDeclarationSpace.Value;
                    }

                    AddExportDeclaration(
                        namespaceName.Value,
                        namespaceName.Span,
                        moduleDeclaration.Modifiers,
                        moduleDeclaration,
                        namespaceSpaces);
                    break;
            }

            if (statement is ModuleDeclarationSyntax moduleBlockDeclaration &&
                NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleBlockDeclaration) is { } nestedBlock)
            {
                var nestedAmbient = ambientContext ||
                                    (moduleBlockDeclaration.Modifiers & SyntaxModifiers.Declare) != 0 ||
                                    moduleBlockDeclaration.Name is LiteralExpressionSyntax;
                CheckMergedValueExportConsistency(
                    nestedBlock.Statements,
                    nestedAmbient,
                    implicitExportStatements: null,
                    inGlobalAugmentation: moduleBlockDeclaration.Keyword == SyntaxKind.GlobalKeyword);
            }
        }

        if (groups is null)
        {
            return;
        }

        foreach (var pair in groups)
        {
            var declarations = pair.Value;
            var exportedSpaces = MergedDeclarationSpace.None;
            var nonExportedSpaces = MergedDeclarationSpace.None;
            var defaultExportedSpaces = MergedDeclarationSpace.None;
            var allFunctions = true;
            var allTypeOnly = true;
            List<MergedExportDeclaration>? functionDeclarations = null;
            MergedExportDeclaration? canonicalImplementation = null;
            for (var i = 0; i < declarations.Count; i++)
            {
                var declaration = declarations[i];
                allFunctions &= declaration.IsFunction;
                allTypeOnly &= declaration.Spaces == MergedDeclarationSpace.Type;
                if (declaration.IsFunction)
                {
                    (functionDeclarations ??= []).Add(declaration);
                    if (declaration.IsFunctionImplementation && canonicalImplementation is null)
                    {
                        canonicalImplementation = declaration;
                    }
                }

                if (declaration.Exported)
                {
                    if (declaration.DefaultExported)
                    {
                        defaultExportedSpaces |= declaration.Spaces;
                    }
                    else
                    {
                        exportedSpaces |= declaration.Spaces;
                    }
                }
                else
                {
                    nonExportedSpaces |= declaration.Spaces;
                }
            }

            // Provenance: pinned typescript-go internal/checker/checker.go
            // checkFunctionOrConstructorSymbolWorker checks overload export agreement on the
            // function declarations in a merged symbol independently of coalesced namespaces.
            if (functionDeclarations is { Count: > 1 })
            {
                var someFunctionExported = false;
                var allFunctionsExported = true;
                for (var i = 0; i < functionDeclarations.Count; i++)
                {
                    someFunctionExported |= functionDeclarations[i].Exported;
                    allFunctionsExported &= functionDeclarations[i].Exported;
                }

                if (someFunctionExported != allFunctionsExported)
                {
                    var canonicalExported = (canonicalImplementation ?? functionDeclarations[0]).Exported;
                    for (var i = 0; i < functionDeclarations.Count; i++)
                    {
                        var declaration = functionDeclarations[i];
                        if (declaration.Exported == canonicalExported ||
                            HasDiagnosticAt(2383, declaration.Span))
                        {
                            continue;
                        }

                        _module.Diagnostics.ReportError(
                            _module.Source,
                            declaration.Span,
                            2383,
                            DiagnosticMessages.Format(2383));
                    }
                }
            }

            // Function declarations do not invoke checkExportsOnMergedDeclarations in the
            // pinned checker; only TS2383 applies when every merged declaration is a function.
            if (allFunctions)
            {
                continue;
            }

            var nonDefaultExportedSpaces = exportedSpaces | nonExportedSpaces;
            var exportLocalIntersection = exportedSpaces & nonExportedSpaces;
            var defaultIntersection = defaultExportedSpaces & nonDefaultExportedSpaces;
            if (allTypeOnly &&
                defaultExportedSpaces == MergedDeclarationSpace.None &&
                !inGlobalAugmentation)
            {
                // Ordinary namespace/module type tables are already checked at registration;
                // re-running the merged-space rule here would add TS2395 on the local-then-
                // exported duplicate-alias form where the oracle reports only duplicate TS2300.
                continue;
            }

            if (exportLocalIntersection == MergedDeclarationSpace.None &&
                defaultIntersection == MergedDeclarationSpace.None)
            {
                continue;
            }

            var typeAliasCount = 0;
            if (inGlobalAugmentation)
            {
                for (var i = 0; i < declarations.Count; i++)
                {
                    if (declarations[i].IsTypeAlias)
                    {
                        typeAliasCount++;
                    }
                }
            }

            for (var i = 0; i < declarations.Count; i++)
            {
                var declaration = declarations[i];
                if (inGlobalAugmentation &&
                    declaration.IsTypeAlias &&
                    typeAliasCount > 1 &&
                    !HasDiagnosticAt(2300, declaration.Span))
                {
                    _module.Diagnostics.ReportError(
                        _module.Source,
                        declaration.Span,
                        2300,
                        DiagnosticMessages.Format(2300, pair.Key));
                }

                var defaultConflict =
                    (declaration.Spaces & defaultIntersection) != MergedDeclarationSpace.None;
                var exportLocalConflict =
                    (declaration.Spaces & exportLocalIntersection) != MergedDeclarationSpace.None;
                if (!defaultConflict && !exportLocalConflict)
                {
                    continue;
                }

                if (defaultConflict)
                {
                    if (HasDiagnosticAt(2652, declaration.Span))
                    {
                        continue;
                    }

                    _module.Diagnostics.ReportError(
                        _module.Source,
                        declaration.Span,
                        2652,
                        DiagnosticMessages.Format(2652, pair.Key));
                    continue;
                }

                if (HasDiagnosticAt(2395, declaration.Span))
                {
                    continue;
                }

                _module.Diagnostics.ReportError(
                    _module.Source,
                    declaration.Span,
                    2395,
                    DiagnosticMessages.Format(2395, pair.Key));
            }
        }

        return;

        bool IsImplicitlyExported(StatementSyntax declaration) =>
            !HasExplicitAmbientModifier(declaration) &&
            (implicitExportStatements?.Contains(declaration) ?? implicitlyExported);

        static bool HasExplicitAmbientModifier(StatementSyntax statement)
        {
            SyntaxModifiers modifiers = statement switch
            {
                FunctionDeclarationSyntax functionDeclaration => functionDeclaration.Modifiers,
                ClassDeclarationSyntax classDeclaration => classDeclaration.Modifiers,
                EnumDeclarationSyntax enumDeclaration => enumDeclaration.Modifiers,
                InterfaceDeclarationSyntax interfaceDeclaration => interfaceDeclaration.Modifiers,
                TypeAliasDeclarationSyntax typeAliasDeclaration => typeAliasDeclaration.Modifiers,
                VariableStatementSyntax variableStatement => variableStatement.Modifiers,
                ModuleDeclarationSyntax moduleDeclaration => moduleDeclaration.Modifiers,
                ImportEqualsDeclarationSyntax importEqualsDeclaration => importEqualsDeclaration.Modifiers,
                _ => SyntaxModifiers.None,
            };
            return (modifiers & SyntaxModifiers.Declare) != 0;
        }

        void AddExportDeclaration(
            string name,
            TextSpan span,
            SyntaxModifiers modifiers,
            StatementSyntax statement,
            MergedDeclarationSpace spaces,
            bool isFunction = false,
            bool isFunctionImplementation = false,
            bool isTypeAlias = false)
        {
            var exported = IsExported(modifiers) || IsImplicitlyExported(statement);
            var defaultExported = exported && IsDefaultExport(modifiers);
            groups ??= new Dictionary<string, List<MergedExportDeclaration>>(StringComparer.Ordinal);
            if (!groups.TryGetValue(name, out var declarations))
            {
                declarations = [];
                groups[name] = declarations;
            }

            declarations.Add(new MergedExportDeclaration(
                span,
                exported,
                defaultExported,
                spaces,
                isFunction,
                isFunctionImplementation,
                isTypeAlias));
        }
    }

    private bool HasDiagnosticAt(int code, TextSpan span) =>
        _module.Diagnostics.Diagnostics.Any(diagnostic =>
            diagnostic.Code == code &&
            diagnostic.Span.Start == span.Start &&
            diagnostic.Span.Length == span.Length);

    private void RegisterHoistedVarBinding(ModuleScopedVarDeclaration item)
    {
        var boundNames = new List<IdentifierNameSyntax>();
        CollectBoundIdentifierNames(item.Declaration.Name, boundNames);
        for (var i = 0; i < boundNames.Count; i++)
        {
            var boundName = boundNames[i];
            var symbol = new ValueSymbol(boundName.Value, boundName.Span)
            {
                Modifiers = item.Modifiers,
                DeclarationKind = SyntaxKind.VarKeyword,
                VariableDeclaration = item.Declaration,
            };
            if (item.IsForInInitializer)
            {
                symbol.Type = PrimitiveType.String;
                symbol.IsTypeResolved = true;
            }

            RegisterValue(symbol);
        }
    }

    private void CreateNestedNamespaceBinders()
    {
        Dictionary<string, NamespaceBlockBuilder>? blocksByName = null;
        HashSet<string>? exportedNamespaceNames = null;
        var statements = _module.Syntax.Statements;
        for (var i = 0; i < statements.Count; i++)
        {
            if (statements[i] is ModuleDeclarationSyntax { Name: IdentifierNameSyntax namespaceName } moduleDeclaration &&
                (IsExported(moduleDeclaration.Modifiers) || _module.IsImplicitlyExported(moduleDeclaration)))
            {
                (exportedNamespaceNames ??= new HashSet<string>(StringComparer.Ordinal)).Add(namespaceName.Value);
            }
        }

        for (var i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            if (statement is not ModuleDeclarationSyntax moduleDeclaration ||
                moduleDeclaration.Name is not IdentifierNameSyntax namespaceName ||
                NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleDeclaration) is not { } block)
            {
                continue;
            }

            // Upstream keeps exported namespace members in a separate export symbol from
            // local declarations of the same name. When both forms merge, qualified lookup
            // through the exported namespace sees only the exported declarations.
            var statementIsExported = IsExported(moduleDeclaration.Modifiers) ||
                                      _module.IsImplicitlyExported(moduleDeclaration);
            if (!statementIsExported && exportedNamespaceNames?.Contains(namespaceName.Value) == true)
            {
                continue;
            }

            blocksByName ??= new Dictionary<string, NamespaceBlockBuilder>(StringComparer.Ordinal);
            if (!blocksByName.TryGetValue(namespaceName.Value, out var builder))
            {
                builder = new NamespaceBlockBuilder(namespaceName.Value);
                blocksByName[namespaceName.Value] = builder;
            }

            var blockIsAmbient = _module.IsAmbientContext ||
                (moduleDeclaration.Modifiers & SyntaxModifiers.Declare) != 0;
            builder.IsAmbient |= blockIsAmbient;
            if (blockIsAmbient && !SourceModule.HasTopLevelExportDeclarations(block.Statements))
            {
                var blockStatements = block.Statements;
                for (var statementIndex = 0; statementIndex < blockStatements.Count; statementIndex++)
                {
                    builder.ImplicitExportStatements.Add(blockStatements[statementIndex]);
                }
            }

            var childStatements = block.Statements;
            for (var childIndex = 0; childIndex < childStatements.Count; childIndex++)
            {
                builder.Statements.Add(childStatements[childIndex]);
            }
        }

        if (blocksByName is null)
        {
            return;
        }

        foreach (var pair in blocksByName)
        {
            var builder = pair.Value;
            var syntax = new SourceFileSyntax(
                _module.Source,
                builder.Statements,
                isExternalModule: true,
                hasAnyExport: true);
            var nestedModule = new SourceModule(
                $"{_module.FilePath}::{builder.Name}",
                _module.Source,
                syntax,
                new DiagnosticBag(),
                isGeneratedLibrary: true)
            {
                ImpliedNodeFormat = _module.ImpliedNodeFormat,
                IsAmbientContext = builder.IsAmbient,
                ImplicitExportStatements = builder.ImplicitExportStatements,
            };
            var checker = new Checker(nestedModule, Context, Context.Libraries);
            nestedModule.Checker = checker;
            checker.Resolver.SourceDiagnosticsLookup = Context.GetSourceDiagnostics;
            checker.Resolver.RouteDiagnosticsBySource = true;
            var binder = new ModuleBinder(
                nestedModule,
                Context,
                checker.Resolver,
                this,
                [.. NamespacePath, builder.Name]);
            nestedModule.Binder = binder;
            binder.RegisterDeclarations();
            NestedNamespaceBindersByName[builder.Name] = binder;
            NestedNamespaceBinders.Add(binder);
        }
    }

    private void CollectExportedNamespacePaths()
    {
        _exportedNamespacePaths?.Clear();
        CollectExportedNamespacePaths(
            _module.Syntax.Statements,
            [],
            _module.IsAmbientContext,
            _module.ImplicitlyExportsDeclarations,
            _module.ImplicitExportStatements);
    }

    private void CollectExportedNamespacePaths(
        IReadOnlyList<StatementSyntax> statements,
        IReadOnlyList<string> parentPath,
        bool ambientContext,
        bool implicitExports,
        IReadOnlySet<StatementSyntax>? implicitExportStatements)
    {
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            if (statement is not ModuleDeclarationSyntax { Keyword: not SyntaxKind.GlobalKeyword } moduleDeclaration)
            {
                continue;
            }

            var chain = NamespaceDeclarationSyntaxHelpers.GetChain(moduleDeclaration);
            if (chain.Count == 0 || chain[^1].Declaration.Body is not ModuleBlockSyntax leafBlock)
            {
                continue;
            }

            var path = new List<string>(parentPath.Count + chain.Count);
            for (var parentIndex = 0; parentIndex < parentPath.Count; parentIndex++)
            {
                path.Add(parentPath[parentIndex]);
            }

            var chainAmbient = ambientContext;
            var statementImplicitlyExported = implicitExportStatements?.Contains(moduleDeclaration) ?? implicitExports;
            for (var i = 0; i < chain.Count; i++)
            {
                var level = chain[i];
                var exportedFromParent = IsExported(level.Declaration.Modifiers) ||
                                         (i == 0 && statementImplicitlyExported);
                path.Add(level.Name.Value);
                if (path.Count > 1 && exportedFromParent)
                {
                    ExportedNamespacePaths.Add(GetNamespacePathKey(path));
                }

                chainAmbient |= (level.Declaration.Modifiers & SyntaxModifiers.Declare) != 0;
            }

            var leafImplicitExports = chainAmbient &&
                                      !SourceModule.HasTopLevelExportDeclarations(leafBlock.Statements);
            CollectExportedNamespacePaths(
                leafBlock.Statements,
                path,
                chainAmbient,
                leafImplicitExports,
                implicitExportStatements: null);
        }
    }

    internal List<TsProperty> GetNamespaceRuntimeProperties()
    {
        if (_namespaceRuntimeProperties is not null)
        {
            return _namespaceRuntimeProperties;
        }

        if (_buildingNamespaceRuntimeProperties)
        {
            return [];
        }

        _buildingNamespaceRuntimeProperties = true;
        try
        {
            return _namespaceRuntimeProperties = BuildNamespaceProperties(
                _module.Syntax.Statements,
                _module.IsAmbientContext && _module.ImplicitExportStatements is null);
        }
        finally
        {
            _buildingNamespaceRuntimeProperties = false;
        }
    }

    private List<TsProperty> BuildNamespaceProperties(
        IReadOnlyList<StatementSyntax> statements,
        bool isAmbientNamespace = false,
        IReadOnlyList<string>? namespacePath = null)
    {
        if (t_namespacePropertyBuildDepth >= 16)
        {
            // Self-referential export-assignment namespaces (for example Node's
            // `assert.strict: Omit<typeof assert, ...> & { strict: typeof strict }`)
            // can re-enter namespace property construction through typeof/keys.
            // Stop expanding at a bounded depth so lazy consumers get a safe empty shape.
            return [];
        }

        t_namespacePropertyBuildDepth++;
        var pushedScopes = namespacePath is { Count: > 0 }
            ? _resolver.PushNamespaceScopes(namespacePath)
            : 0;
        try
        {
            var properties = new List<TsProperty>();
            var implicitlyExports = isAmbientNamespace &&
                !SourceModule.HasTopLevelExportDeclarations(statements);
            for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
            {
                var statement = statements[statementIndex];
                var modifiers = statement switch
                {
                    VariableStatementSyntax variable => variable.Modifiers,
                    FunctionDeclarationSyntax function => function.Modifiers,
                    ClassDeclarationSyntax @class => @class.Modifiers,
                    EnumDeclarationSyntax @enum => @enum.Modifiers,
                    ModuleDeclarationSyntax module when module.Keyword != SyntaxKind.GlobalKeyword => module.Modifiers,
                    _ => SyntaxModifiers.None,
                };
                if ((modifiers & SyntaxModifiers.Export) == 0 &&
                    !implicitlyExports &&
                    !_module.IsImplicitlyExported(statement))
                {
                    continue;
                }

                switch (statement)
                {
                    case VariableStatementSyntax variableStatement:
                        var declarations = variableStatement.DeclarationList.Declarations;
                        for (var declarationIndex = 0; declarationIndex < declarations.Count; declarationIndex++)
                        {
                            var declaration = declarations[declarationIndex];
                            var selfName = namespacePath is { Count: > 0 }
                                ? namespacePath[^1]
                                : GetModuleNamespaceSelfName();
                            var hasSelfReference = declaration.Type is not null &&
                                selfName is not null &&
                                Regex.IsMatch(
                                    declaration.Type.Text,
                                    $"\\btypeof\\s+{Regex.Escape(selfName)}\\b",
                                    RegexOptions.CultureInvariant);
                            var type = declaration.Type is not null
                                ? hasSelfReference
                                    ? PrimitiveType.Any
                                    : _resolver.ResolveType(declaration.Type)
                                : declaration.Initializer?.Kind switch
                                {
                                    SyntaxKind.StringLiteralExpression => PrimitiveType.String,
                                    SyntaxKind.NumericLiteralExpression => PrimitiveType.Number,
                                    SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression => PrimitiveType.Boolean,
                                    _ => PrimitiveType.Any,
                                };
                            properties.Add(new TsProperty(declaration.Name.Value, type, false, false));
                        }

                        break;
                    case FunctionDeclarationSyntax functionDeclaration:
                        properties.Add(new TsProperty(functionDeclaration.Name.Value, PrimitiveType.Any, false, false));
                        break;
                    case ClassDeclarationSyntax classDeclaration when classDeclaration.Name is not null:
                        properties.Add(new TsProperty(classDeclaration.Name.Value, PrimitiveType.Any, false, false));
                        break;
                    case EnumDeclarationSyntax enumDeclaration:
                        properties.Add(new TsProperty(enumDeclaration.Name.Value, PrimitiveType.Any, false, false));
                        break;
                    case ModuleDeclarationSyntax { Keyword: not SyntaxKind.GlobalKeyword, Name: IdentifierNameSyntax nestedName } nestedDeclaration
                        when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(nestedDeclaration) is { } nestedBlock:
                        var nestedAmbient = isAmbientNamespace ||
                                            _module.IsImplicitlyExported(nestedDeclaration) ||
                                            (nestedDeclaration.Modifiers & SyntaxModifiers.Declare) != 0;
                        IReadOnlyList<string>? nestedPath = namespacePath is null
                            ? null
                            : [.. namespacePath, nestedName.Value];
                        var nestedProperties = BuildNamespaceProperties(nestedBlock.Statements, nestedAmbient, nestedPath);
                        properties.Add(new TsProperty(
                            nestedName.Value,
                            new ObjectType(nestedName.Value, () => nestedProperties),
                            false,
                            false));
                        break;
                }
            }

            return properties;
        }
        finally
        {
            if (pushedScopes > 0)
            {
                _resolver.PopNamespaceScopes(pushedScopes);
            }

            t_namespacePropertyBuildDepth--;
        }
    }

    private string? GetModuleNamespaceSelfName()
    {
        var marker = _module.FilePath.LastIndexOf("::", StringComparison.Ordinal);
        if (marker < 0 || marker + 2 >= _module.FilePath.Length)
        {
            return null;
        }

        var suffix = _module.FilePath[(marker + 2)..];
        var separator = suffix.LastIndexOf("::", StringComparison.Ordinal);
        return separator >= 0 ? suffix[(separator + 2)..] : suffix;
    }

    private void RegisterJsonDeclarations()
    {
        TsType rootType = PrimitiveType.Any;
        var exportedProperties = new List<TsProperty>();
        try
        {
            using var document = JsonDocument.Parse(
                SourceTextDecoder.DecodeBytes(File.ReadAllBytes(_module.FilePath)),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
            rootType = ConvertJsonType(document.RootElement, 0);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    exportedProperties.Add(new TsProperty(property.Name, ConvertJsonType(property.Value, 0), false, false));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            rootType = PrimitiveType.Any;
        }

        JsonRootType = rootType;

        var defaultSymbol = new ValueSymbol("default", _module.Syntax.Span)
        {
            Type = rootType,
            IsTypeResolved = true,
        };
        _module.Values["default"] = defaultSymbol;
        AddDirectExport("default", typeSymbol: null, defaultSymbol);

        foreach (var property in exportedProperties)
        {
            var propertySymbol = new ValueSymbol(property.Name, _module.Syntax.Span)
            {
                Type = property.Type,
                IsTypeResolved = true,
            };
            AddDirectExport(property.Name, typeSymbol: null, propertySymbol);
        }
    }

    private static TsType ConvertJsonType(JsonElement element, int depth)
    {
        if (depth > 64)
        {
            return PrimitiveType.Any;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var properties = new List<TsProperty>();
                foreach (var property in element.EnumerateObject())
                {
                    properties.Add(new TsProperty(property.Name, ConvertJsonType(property.Value, depth + 1), false, false));
                }

                // Leave the anonymous object unnamed so diagnostics print its structural
                // shape (for example `{ version: number; }`) like the pinned checker.
                return new ObjectType(null, () => properties);
            }
            case JsonValueKind.Array:
            {
                TsType? elementType = null;
                foreach (var item in element.EnumerateArray())
                {
                    var itemType = ConvertJsonType(item, depth + 1);
                    elementType = elementType is null ? itemType : CombineJsonTypes(elementType, itemType);
                }

                return new ArrayType(elementType ?? PrimitiveType.Any);
            }
            case JsonValueKind.String:
                return PrimitiveType.String;
            case JsonValueKind.Number:
                return PrimitiveType.Number;
            case JsonValueKind.True or JsonValueKind.False:
                return PrimitiveType.Boolean;
            case JsonValueKind.Null:
                return PrimitiveType.Null;
            default:
                return PrimitiveType.Any;
        }
    }

    private static TsType CombineJsonTypes(TsType left, TsType right)
    {
        if (left.DisplayName == right.DisplayName)
        {
            return left;
        }

        var leftTypes = left is UnionType leftUnion ? leftUnion.Types : [left];
        var rightTypes = right is UnionType rightUnion ? rightUnion.Types : [right];
        return new UnionType(leftTypes.Concat(rightTypes).ToArray());
    }

    public void BindImports()
    {
        List<ImportEqualsDeclarationSyntax>? deferredEntityImports = null;
        var statements = _module.Syntax.Statements;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            if (statement is ImportEqualsDeclarationSyntax importEquals)
            {
                if (importEquals.ModuleReference is ExternalModuleReferenceSyntax)
                {
                    BindImportEquals(importEquals);
                }
                else
                {
                    (deferredEntityImports ??= []).Add(importEquals);
                }

                continue;
            }

            if (statement is not ImportDeclarationSyntax import)
            {
                continue;
            }

            var importClauseHasGrammarError = ValidateImportClause(import);
            ValidateImportAttributes(import, import.ImportAttributes);
            if (!_module.Edges.TryGetValue(import, out var edge))
            {
                continue;
            }

            ValidateTypeScriptExtensionImport(
                edge,
                isTypeOnly: import.IsTypeOnly,
                isEmittable: !import.IsTypeOnly &&
                    (import.DefaultImport is not null ||
                     import.NamespaceImport is not null ||
                     import.NamedImports.Count > 0));

            var target = ResolveEdgeTarget(edge);
            var targetBinder = target?.Binder;
            var hasBinding = import.DefaultImport is not null || import.NamespaceImport is not null || import.NamedImports.Count > 0;
            var hasEmptyImportClause = !hasBinding && HasEmptyImportClause(import, edge);
            var hasImportClause = hasBinding || hasEmptyImportClause;
            _module.AddImport(new ModuleImport(edge.Specifier, target?.FilePath, import.IsTypeOnly, edge.SpecifierSpan));

            if (target is null)
            {
                var extensionSuggestion = GetRelativeExtensionSuggestion(edge.Specifier);
                if (extensionSuggestion is not null)
                {
                    if (extensionSuggestion.Length == 0)
                    {
                        Report(edge.SpecifierSpan, 2834, DiagnosticMessages.Format(2834));
                    }
                    else
                    {
                        Report(edge.SpecifierSpan, 2835, DiagnosticMessages.Format(2835, extensionSuggestion));
                    }

                    if (hasImportClause)
                    {
                        BindMissingModuleImports(import);
                    }

                    continue;
                }

                if (!hasImportClause && !import.IsTypeOnly)
                {
                    if (Context.Options.EffectiveNoUncheckedSideEffectImports)
                    {
                        Report(edge.SpecifierSpan, 2882, DiagnosticMessages.Format(2882, edge.Specifier));
                    }
                }
                else
                {
                    if (!Context.Options.EffectiveResolveJsonModule &&
                        edge.Specifier.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        Report(edge.SpecifierSpan, 2732, DiagnosticMessages.Format(2732, edge.Specifier));
                    }
                    else
                    {
                        ReportMissingModule(edge);
                    }

                    BindMissingModuleImports(import);
                }

                continue;
            }

            if (hasImportClause && !target.Syntax.IsExternalModule)
            {
                ReportNotAModule(edge, target);
            }

            if (ShouldReportEsmCjsMismatch(target) &&
                !HasValidResolutionModeOverride(import.ImportAttributes))
            {
                if (import.IsTypeOnly)
                {
                    Report(edge.SpecifierSpan, 1541, DiagnosticMessages.Format(1541));
                }
                else
                {
                    Report(edge.SpecifierSpan, 1479, DiagnosticMessages.Format(1479, edge.Specifier));
                }
            }

            // Provenance: pinned typescript-go internal/checker/checker.go checkImportDeclaration.
            // ESM imports of JSON modules (and .d.json.ts declarations) require an explicit
            // `type: "json"` attribute starting with module node18; node16 reports TS2823 from
            // checkImportAttributes instead.
            if (hasImportClause &&
                !import.IsTypeOnly &&
                Context.Options.Module is "node18" or "node20" or "nodenext" &&
                IsOnlyImportableAsDefault(target) &&
                !HasTypeJsonImportAttribute(import.ImportAttributes))
            {
                Report(
                    edge.SpecifierSpan,
                    1543,
                    DiagnosticMessages.Format(1543, GetModuleKindDisplayName(Context.Options.Module)));
            }

            var validateTarget = target.Syntax.IsExternalModule;
            if (import.DefaultImport is { } defaultImport)
            {
                var useNode20ModuleExports = ShouldUseNode20ModuleExportsDefault(target);
                var defaultImportedName = useNode20ModuleExports ? "module.exports" : "default";
                var exposeNamespaceValue = ShouldExposeTypeOnlyNamespaceValue(targetBinder, "default", defaultImport.Value);
                var defaultValueAlias = BindAlias(
                    defaultImport.Value,
                    defaultImport.Span,
                    defaultImportedName,
                    import.IsTypeOnly && !exposeNamespaceValue,
                    targetBinder,
                    registerValue: !ShouldUseGlobalFallbackForImportedType(targetBinder, "default", defaultImport.Value));
                var wrapNodeCjsDefault = ShouldWrapNodeCjsDefault(target, import.IsTypeOnly);
                if (wrapNodeCjsDefault)
                {
                    defaultValueAlias.UseNodeCjsDefaultWrapper = true;
                    CjsDefaultWrapperLocals[defaultImport.Value] = target;
                }

                var defaultBinding = new ImportBindingInfo(
                    edge,
                    target,
                    defaultImportedName,
                    defaultImport.Value,
                    defaultImport.Span,
                    import.IsTypeOnly,
                    IsDefault: true,
                    IsNamespace: false,
                    wrapNodeCjsDefault);
                ImportBindings.Add(defaultBinding);
                if (validateTarget && !importClauseHasGrammarError)
                {
                    ImportValidations.Add(new ImportValidation(
                        edge,
                        target,
                        defaultImportedName,
                        defaultImport.Span,
                        IsDefault: !useNode20ModuleExports,
                        defaultValueAlias,
                        LocalName: defaultImport.Value,
                        Binding: defaultBinding));
                }
            }

            if (import.NamespaceImport is { } namespaceImport)
            {
                var symbol = new NamespaceValueSymbol(validateTarget ? targetBinder : null, namespaceImport.Value, namespaceImport.Span, import.IsTypeOnly);
                symbol.Type = CreateNamespaceImportType(target, symbol.NamespaceType);
                symbol.IsTypeResolved = true;
                RegisterImportedValue(symbol);
                if (validateTarget)
                {
                    NamespaceImports[namespaceImport.Value] = target;
                }

                ImportBindings.Add(new ImportBindingInfo(
                    edge,
                    target,
                    string.Empty,
                    namespaceImport.Value,
                    namespaceImport.Span,
                    import.IsTypeOnly,
                    IsDefault: false,
                    IsNamespace: true,
                    UseNodeCjsDefaultWrapper: false));
            }

            var namedImports = import.NamedImports;
            for (var namedIndex = 0; namedIndex < namedImports.Count; namedIndex++)
            {
                var specifier = namedImports[namedIndex];
                var isTypeOnly = import.IsTypeOnly || specifier.IsTypeOnly;
                var importedName = GetModuleExportName(specifier.ImportedName);
                if (importedName == "default" && ShouldUseNode20ModuleExportsDefault(target))
                {
                    importedName = "module.exports";
                }
                var exposeNamespaceValue = ShouldExposeTypeOnlyNamespaceValue(
                    targetBinder,
                    importedName,
                    specifier.LocalName.Value);
                var alias = BindAlias(
                    specifier.LocalName.Value,
                    specifier.LocalName.Span,
                    importedName,
                    isTypeOnly && !exposeNamespaceValue,
                    targetBinder,
                    registerValue: !ShouldUseGlobalFallbackForImportedType(
                        targetBinder,
                        importedName,
                        specifier.LocalName.Value));
                var wrapNodeCjsDefault = importedName == "default" && ShouldWrapNodeCjsDefault(target, isTypeOnly);
                if (wrapNodeCjsDefault)
                {
                    alias.UseNodeCjsDefaultWrapper = true;
                    CjsDefaultWrapperLocals[specifier.LocalName.Value] = target;
                }

                var importBinding = new ImportBindingInfo(
                    edge,
                    target,
                    importedName,
                    specifier.LocalName.Value,
                    specifier.Span,
                    isTypeOnly,
                    IsDefault: false,
                    IsNamespace: false,
                    wrapNodeCjsDefault);
                ImportBindings.Add(importBinding);
                if (validateTarget && !importClauseHasGrammarError)
                {
                    ImportValidations.Add(new ImportValidation(
                        edge,
                        target,
                        importedName,
                        specifier.ImportedName.Span,
                        IsDefault: false,
                        LocalName: specifier.LocalName.Value,
                        Binding: importBinding));
                }
            }
        }

        // Entity-name import aliases (`import X = N.X`) are hoisted like ordinary imports;
        // bind them after this file's module imports so the root namespace alias is present.
        if (deferredEntityImports is not null)
        {
            foreach (var importEquals in deferredEntityImports)
            {
                BindImportEquals(importEquals);
            }
        }

        if (_nestedNamespaceBinders is not null)
        {
            foreach (var nested in _nestedNamespaceBinders)
            {
                nested.BindImports();
            }
        }
    }

    private static bool HasEmptyImportClause(ImportDeclarationSyntax import, ModuleEdge edge)
    {
        // `import {} from "x"` has an ImportClause with zero named bindings, unlike a
        // side-effect import `import "x"`. The AST stores both with no default/namespace/
        // named imports, so detect the empty clause brace in the import header trivia.
        var bytes = import.Source.Bytes;
        var start = Math.Clamp(import.Span.Start, 0, bytes.Length);
        var end = Math.Clamp(edge.SpecifierSpan.Start, start, bytes.Length);
        for (var position = start; position < end; position++)
        {
            if (bytes[position] == (byte)'/' && position + 1 < end)
            {
                if (bytes[position + 1] == (byte)'/')
                {
                    position += 2;
                    while (position < end && bytes[position] is not (byte)'\r' and not (byte)'\n')
                    {
                        position++;
                    }

                    continue;
                }

                if (bytes[position + 1] == (byte)'*')
                {
                    position += 2;
                    while (position + 1 < end &&
                           !(bytes[position] == (byte)'*' && bytes[position + 1] == (byte)'/'))
                    {
                        position++;
                    }

                    position++;
                    continue;
                }
            }

            if (bytes[position] == (byte)'{')
            {
                return true;
            }
        }

        return false;
    }

    private void BindImportEquals(ImportEqualsDeclarationSyntax importEquals)
    {
        if (importEquals.ModuleReference is NameSyntax entityName)
        {
            BindEntityImportEquals(importEquals, entityName);
            return;
        }

        if (importEquals.ModuleReference is not ExternalModuleReferenceSyntax || !_module.Edges.TryGetValue(importEquals, out var edge))
        {
            return;
        }

        ValidateTypeScriptExtensionImport(edge, importEquals.IsTypeOnly, isEmittable: !importEquals.IsTypeOnly);

        var target = ResolveEdgeTarget(edge);
        _module.AddImport(new ModuleImport(edge.Specifier, target?.FilePath, importEquals.IsTypeOnly, edge.SpecifierSpan));
        if (target is null)
        {
            ReportMissingModule(edge);
            var missing = new NamespaceValueSymbol(null, importEquals.Name.Value, importEquals.Name.Span, importEquals.IsTypeOnly)
            {
                Type = ErrorType.Instance,
                IsTypeResolved = true,
            };
            RegisterImportedValue(missing);
            return;
        }

        var isExternalModule = target.Syntax.IsExternalModule;
        if (!isExternalModule)
        {
            ReportNotAModule(edge, target);
        }

        if (isExternalModule && ShouldReportEsmCjsMismatch(target))
        {
            Report(edge.SpecifierSpan, 1471, DiagnosticMessages.Format(1471, edge.Specifier));
        }

        if (isExternalModule)
        {
            ImportEqualsBindings.Add(new ImportEqualsBindingInfo(
                target.Binder,
                importEquals.Name.Value,
                importEquals.Span,
                importEquals.IsTypeOnly,
                IsExported(importEquals.Modifiers)));
        }

        var symbol = new NamespaceValueSymbol(isExternalModule ? target.Binder : null, importEquals.Name.Value, importEquals.Name.Span, importEquals.IsTypeOnly);
        symbol.Type = symbol.NamespaceType is { } namespaceType ? namespaceType : ErrorType.Instance;
        symbol.IsTypeResolved = true;

        if (CanMergeTypeOnlyImportEqualsWithLocalValue(importEquals, target))
        {
            // A type-only import-equals contributes only type meaning. When the required
            // module exports a pure type, a local value of the same name remains legal.
            (_typeOnlyImportEqualsTargets ??= new Dictionary<string, ModuleBinder>(StringComparer.Ordinal))
                [importEquals.Name.Value] = target.Binder;
            return;
        }

        RegisterImportedValue(symbol);
    }

    private bool CanMergeTypeOnlyImportEqualsWithLocalValue(
        ImportEqualsDeclarationSyntax importEquals,
        SourceModule target)
    {
        if (!importEquals.IsTypeOnly ||
            !_module.Values.TryGetValue(importEquals.Name.Value, out var existingValue) ||
            existingValue is NamespaceValueSymbol or ImportedValueSymbol ||
            _typeOnlyImportEqualsTargets?.ContainsKey(importEquals.Name.Value) == true)
        {
            return false;
        }

        var localFlags = SymbolFlagsAdapter.GetFlags(existingValue);
        if (_module.Types.TryGetValue(importEquals.Name.Value, out var localType))
        {
            localFlags |= SymbolFlagsAdapter.GetFlags(localType);
        }

        var excludedMeanings = GetExcludedAliasMeanings(localFlags);
        if (excludedMeanings == SymbolFlags.None)
        {
            return false;
        }

        var targetFlags = GetDirectExportEqualsTargetFlags(target.Binder);
        return targetFlags != SymbolFlags.None &&
               !targetFlags.IsValue() &&
               (targetFlags & excludedMeanings) == SymbolFlags.None;
    }

    private static SymbolFlags GetDirectExportEqualsTargetFlags(ModuleBinder target)
    {
        var statements = target.Module.Syntax.Statements;
        for (var i = 0; i < statements.Count; i++)
        {
            if (statements[i] is not ExportAssignmentSyntax
                {
                    IsExportEquals: true,
                    Expression: IdentifierExpressionSyntax identifier,
                })
            {
                continue;
            }

            var flags = SymbolFlags.None;
            if (target.Module.Types.TryGetValue(identifier.Value, out var typeSymbol))
            {
                flags |= SymbolFlagsAdapter.GetFlags(typeSymbol);
            }

            if (target.Module.Values.TryGetValue(identifier.Value, out var valueSymbol))
            {
                if (valueSymbol is NamespaceValueSymbol or ImportedValueSymbol)
                {
                    return SymbolFlags.None;
                }

                flags |= SymbolFlagsAdapter.GetFlags(valueSymbol);
            }

            return flags;
        }

        return SymbolFlags.None;
    }

    private void BindEntityImportEquals(ImportEqualsDeclarationSyntax importEquals, NameSyntax entityName)
    {
        var parts = new List<(string Name, TextSpan Span)>();
        CollectEntityNameParts(entityName, parts);
        if (parts.Count == 0)
        {
            return;
        }

        if (_parentNamespaceBinder is null)
        {
            var targetPath = new string[parts.Count];
            var targetSpans = new TextSpan[parts.Count];
            for (var i = 0; i < parts.Count; i++)
            {
                targetPath[i] = parts[i].Name;
                targetSpans[i] = parts[i].Span;
            }

            AddModuleEntityAliasValidation(
                importEquals.Name.Value,
                targetPath,
                targetSpans,
                IsExported(importEquals.Modifiers),
                importEquals.Span);
        }

        var root = parts[0];
        var hasLocalValue = _module.Values.TryGetValue(root.Name, out var rootValue);
        var currentBinder = hasLocalValue && rootValue is not null
            ? ResolveNamespaceTarget(this, rootValue)
            : null;
        if (currentBinder is null && TryResolveOuterNamespaceTargetBinder(root.Name) is { } outerBinder)
        {
            if (hasLocalValue &&
                rootValue is not null &&
                IsLocalValueHidingNamespace(rootValue) &&
                ModuleBinderHasValueMeaning(outerBinder))
            {
                ReportEntityImportError(root.Span, 2437, DiagnosticMessages.Format(2437, root.Name));
            }

            currentBinder = outerBinder;
        }

        if (currentBinder is null)
        {
            if (!IsDeclaredNamespaceAliasInLexicalScope(root.Name) &&
                ShouldReportCannotFindNamespaceForImportEqualsRoot(hasLocalValue, rootValue, root.Name))
            {
                ReportEntityImportError(root.Span, 2503, DiagnosticMessages.Format(2503, root.Name));
            }

            BindErrorBinding(importEquals.Name.Value, importEquals.Name.Span, importEquals.IsTypeOnly);
            return;
        }

        var isTypeOnly = importEquals.IsTypeOnly ||
            rootValue is NamespaceValueSymbol { IsTypeOnlyImport: true } or ImportedValueSymbol { IsTypeOnlyImport: true };
        if (parts.Count == 1)
        {
            var namespaceSymbol = new NamespaceValueSymbol(currentBinder, importEquals.Name.Value, importEquals.Name.Span, isTypeOnly)
            {
                Type = new ModuleNamespaceType(currentBinder, isTypeOnly),
                IsTypeResolved = true,
            };
            RegisterImportedValue(namespaceSymbol);
            return;
        }

        var namespacePath = root.Name;
        for (var i = 1; i < parts.Count - 1; i++)
        {
            var part = parts[i];
            var lookup = Context.LookupExport(currentBinder, part.Name);
            if (lookup.Status != ExportLookupStatus.Found ||
                lookup.Binding is not { ValueSymbol: { } namespaceValue } ||
                ResolveNamespaceTarget(lookup.Binding.Owner, namespaceValue) is not { } nestedBinder)
            {
                BindErrorBinding(importEquals.Name.Value, importEquals.Name.Span, importEquals.IsTypeOnly);
                return;
            }

            currentBinder = nestedBinder;
            namespacePath = $"{namespacePath}.{part.Name}";
        }

        var targetPart = parts[^1];
        var typeAlias = new ImportedTypeSymbol(
            this,
            currentBinder,
            targetPart.Name,
            importEquals.Name.Value,
            importEquals.Name.Span,
            isTypeOnly);
        var valueAlias = new ImportedValueSymbol(
            this,
            currentBinder,
            targetPart.Name,
            importEquals.Name.Value,
            importEquals.Name.Span,
            isTypeOnly);
        RegisterImportedAlias(typeAlias, valueAlias);
        if (_parentNamespaceBinder is not null)
        {
            EntityImportValidations.Add(new EntityImportValidation(
                currentBinder,
                targetPart.Name,
                targetPart.Span,
                namespacePath,
                importEquals.Name.Value,
                importEquals.Span));
        }
    }

    private ModuleBinder? TryResolveOuterNamespaceTargetBinder(string name)
    {
        for (var parent = _parentNamespaceBinder; parent is not null; parent = parent._parentNamespaceBinder)
        {
            if (parent._nestedNamespaceBindersByName is not null &&
                parent._nestedNamespaceBindersByName.TryGetValue(name, out var nested))
            {
                return nested;
            }

            var lookup = parent.ResolveExportCore(name, new HashSet<ExportLookupKey>());
            if (lookup.Status == ExportLookupStatus.Found &&
                lookup.Binding is { ValueSymbol: { } exportValue } &&
                ResolveNamespaceTarget(lookup.Binding.Owner, exportValue) is { } exportNamespace)
            {
                return exportNamespace;
            }

            if (parent._module.Values.TryGetValue(name, out var localValue) &&
                ResolveNamespaceTarget(parent, localValue) is { } localNamespace)
            {
                return localNamespace;
            }
        }

        return null;
    }

    private static bool IsLocalValueHidingNamespace(ValueSymbol value) =>
        value is not ImportedValueSymbol and not NamespaceValueSymbol &&
        (value.VariableDeclaration is not null ||
         value.FunctionDeclaration is not null ||
         value.FunctionDeclarations.Count > 0 ||
         value.ClassDeclaration is not null ||
         value.EnumDeclaration is not null);

    private void ReportEntityImportError(TextSpan span, int code, string message)
    {
        var reporter = this;
        while (reporter._parentNamespaceBinder is not null)
        {
            reporter = reporter._parentNamespaceBinder;
        }

        reporter.Report(span, code, message);
    }

    private static void CollectEntityNameParts(NameSyntax name, List<(string Name, TextSpan Span)> parts)
    {
        if (name is QualifiedNameSyntax qualified)
        {
            CollectEntityNameParts(qualified.Left, parts);
            parts.Add((qualified.Right.Value, qualified.Right.Span));
        }
        else
        {
            parts.Add((name.Value, name.Span));
        }
    }

    private SourceModule? ResolveEdgeTarget(ModuleEdge edge)
    {
        if (edge.Resolution is not null && Context.GetModule(edge.Resolution.FilePath) is { } target)
        {
            // Provenance: pinned typescript-go module resolution treats an ambient module
            // declaration in a resolved script .d.ts (for example @types/chai's
            // `declare module "chai" { export = ... }`) as the module target instead of
            // reporting the containing declaration file as a non-module.
            if (!target.Syntax.IsExternalModule && Context.GetAmbientModule(edge.Specifier) is { } ambient)
            {
                return ambient;
            }

            return target;
        }

        return Context.GetAmbientModule(edge.Specifier);
    }

    // Provenance: pinned typescript-go internal/checker/checker.go checkImportAttributes and
    // getResolutionModeOverride. Resolution-mode diagnostics apply only to exclusively
    // type-only imports/exports, and a valid resolution-mode suppresses the remaining
    // import-attribute grammar checks.
    private void ValidateImportAttributes(StatementSyntax declaration, ImportAttributesSyntax? attributes)
    {
        if (attributes is null)
        {
            return;
        }

        var isTypeOnly = declaration switch
        {
            ImportDeclarationSyntax import => import.IsTypeOnly,
            ExportDeclarationSyntax export => export.IsTypeOnly,
            _ => false,
        };
        var resolutionMode = GetResolutionModeOverride(attributes, reportErrors: isTypeOnly);
        if (isTypeOnly && resolutionMode != ModuleFormat.None)
        {
            return;
        }

        if (!ModuleFormatHelpers.SupportsImportAttributes(Context.Options.Module))
        {
            Report(attributes.Span, 2823, DiagnosticMessages.Format(2823));
            return;
        }

        // The pinned oracle reports TS2856 for any attribute on a CommonJS-emitting
        // statement. This bounded fix covers resolution-mode attributes and explicitly
        // CommonJS files; package-scoped .ts JSON attributes keep their existing behavior.
        if (IsCjsEmitFormat() &&
            (HasResolutionModeAttribute(attributes) ||
             ModuleFormatHelpers.HasExtension(_module.FilePath, ".cts", ".cjs")))
        {
            Report(attributes.Span, 2856, DiagnosticMessages.Format(2856));
            return;
        }

        if (isTypeOnly)
        {
            Report(attributes.Span, 2857, DiagnosticMessages.Format(2857));
            return;
        }

        if (resolutionMode != ModuleFormat.None)
        {
            Report(attributes.Span, 1454, DiagnosticMessages.Format(1454));
        }
    }

    private ModuleFormat GetResolutionModeOverride(ImportAttributesSyntax attributes, bool reportErrors)
    {
        if (attributes.Attributes.Count != 1)
        {
            if (reportErrors)
            {
                Report(attributes.Span, 1464, DiagnosticMessages.Format(1464));
            }

            return ModuleFormat.None;
        }

        var attribute = attributes.Attributes[0];
        if (attribute.Name is not LiteralNameSyntax { Kind: SyntaxKind.StringLiteral } nameLiteral)
        {
            return ModuleFormat.None;
        }

        var name = JsStringLiteralDecoder.DecodeQuoted(nameLiteral.Source.Slice(nameLiteral.Span)).Value;
        if (name != "resolution-mode")
        {
            if (reportErrors)
            {
                Report(attribute.Name.Span, 1463, DiagnosticMessages.Format(1463));
            }

            return ModuleFormat.None;
        }

        if (attribute.Value is not LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            } valueLiteral)
        {
            return ModuleFormat.None;
        }

        var value = valueLiteral.CookedValue;
        if (value is not ("import" or "require"))
        {
            if (reportErrors)
            {
                Report(valueLiteral.Span, 1453, DiagnosticMessages.Format(1453));
            }

            return ModuleFormat.None;
        }

        return value == "import" ? ModuleFormat.EsModule : ModuleFormat.CommonJs;
    }

    private static bool HasResolutionModeAttribute(ImportAttributesSyntax attributes)
    {
        foreach (var attribute in attributes.Attributes)
        {
            if (attribute.Name is LiteralNameSyntax { Kind: SyntaxKind.StringLiteral } nameLiteral &&
                JsStringLiteralDecoder.DecodeQuoted(nameLiteral.Source.Slice(nameLiteral.Span)).Value == "resolution-mode")
            {
                return true;
            }
        }

        return false;
    }

    private bool HasValidResolutionModeOverride(ImportAttributesSyntax? attributes) =>
        attributes is not null &&
        GetResolutionModeOverride(attributes, reportErrors: false) != ModuleFormat.None;

    private bool ValidateImportClause(ImportDeclarationSyntax import)
    {
        if (!import.IsDeferred)
        {
            return false;
        }

        // Provenance: pinned typescript-go internal/checker/grammarchecks.go
        // checkGrammarImportClause reports the first deferred-import restriction.
        var span = import.ImportClauseSpan ?? import.Span;
        if (import.DefaultImport is not null)
        {
            Report(span, 18058, DiagnosticMessages.Format(18058));
            return true;
        }

        if (import.HasNamedImportsClause || import.NamedImports.Count > 0)
        {
            Report(span, 18059, DiagnosticMessages.Format(18059));
            return true;
        }

        if (Context.Options.Module != "esnext" && Context.Options.Module != "preserve")
        {
            Report(span, 18060, DiagnosticMessages.Format(18060));
            return true;
        }

        return false;
    }

    private bool ShouldReportEsmCjsMismatch(SourceModule target) =>
        Context.Options.Module is "node16" or "node18" &&
        _module.ImpliedNodeFormat != ModuleFormat.EsModule &&
        target.ImpliedNodeFormat == ModuleFormat.EsModule &&
        target.Syntax.IsExternalModule;

    private bool ShouldWrapNodeCjsDefault(SourceModule target, bool isTypeOnly) =>
        !isTypeOnly &&
        ModuleFormatHelpers.IsNodeModuleKind(Context.Options.Module) &&
        _module.ImpliedNodeFormat == ModuleFormat.EsModule &&
        target.ImpliedNodeFormat == ModuleFormat.CommonJs &&
        target.Syntax.IsExternalModule &&
        !HasExportEqualsAssignment(target.Syntax);

    private bool ShouldUseNode20ModuleExportsDefault(SourceModule target) =>
        Context.Options.Module is "node20" or "nodenext" &&
        _module.ImpliedNodeFormat == ModuleFormat.CommonJs &&
        target.ImpliedNodeFormat == ModuleFormat.EsModule &&
        target.Syntax.IsExternalModule &&
        DeclaresModuleExportsExport(target.Syntax);

    private static bool DeclaresModuleExportsExport(SourceFileSyntax syntax)
    {
        foreach (var statement in syntax.Statements)
        {
            if (statement is not ExportDeclarationSyntax
                {
                    ModuleSpecifier: null,
                    IsTypeOnly: false,
                } export)
            {
                continue;
            }

            foreach (var specifier in export.NamedExports)
            {
                if (!specifier.IsTypeOnly &&
                    GetModuleExportName(specifier.ExportedName) == "module.exports")
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool ShouldWrapNodeCjsDefaultForReExport(ModuleExportDirective directive) =>
        directive.ImportedName == "default" &&
        !directive.IsTypeOnly &&
        ModuleFormatHelpers.IsNodeModuleKind(Context.Options.Module) &&
        _module.ImpliedNodeFormat == ModuleFormat.EsModule &&
        directive.Target.Module.ImpliedNodeFormat == ModuleFormat.CommonJs &&
        directive.Target.Module.Syntax.IsExternalModule &&
        !HasExportEqualsAssignment(directive.Target.Module.Syntax);

    private static bool HasExportEqualsAssignment(SourceFileSyntax syntax)
    {
        for (var i = 0; i < syntax.Statements.Count; i++)
        {
            if (syntax.Statements[i] is ExportAssignmentSyntax { IsExportEquals: true })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Provenance: pinned typescript-go internal/checker/checker.go isOnlyImportableAsDefault
    /// combined with resolveESModuleSymbol/getTypeWithSyntheticDefaultOnly. In node16+ module
    /// modes an ESM namespace import of a JSON module exposes only <c>default</c> (wrapping the
    /// JSON root value), while a CommonJS namespace import sees the JSON object shape directly.
    /// </summary>
    private TsType CreateNamespaceImportType(SourceModule target, ModuleNamespaceType? namespaceType)
    {
        if (target.IsJsonFile && target.Binder.JsonRootType is { } jsonRootType)
        {
            if (IsOnlyImportableAsDefault(target))
            {
                var defaultProperty = new TsProperty("default", jsonRootType, false, false);
                return new ObjectType(null, () => [defaultProperty]);
            }

            return CreateCommonJsJsonNamespaceType(jsonRootType);
        }

        return namespaceType ?? (TsType)ErrorType.Instance;
    }

    private static TsType CreateCommonJsJsonNamespaceType(TsType jsonRootType)
    {
        if (jsonRootType is not ObjectType rootObject)
        {
            return jsonRootType;
        }

        var rootProperties = rootObject.Properties;
        var hasDefaultProperty = false;
        for (var i = 0; i < rootProperties.Count; i++)
        {
            if (rootProperties[i].Name == "default")
            {
                hasDefaultProperty = true;
                break;
            }
        }

        if (!hasDefaultProperty)
        {
            return jsonRootType;
        }

        // Provenance: pinned checker getTypeWithSyntheticDefaultImportType spreads the JSON
        // object with a synthetic default wrapper, so `default` resolves to the JSON root
        // while the remaining JSON object members stay visible on the CJS namespace.
        return new ObjectType(null, () =>
        {
            var properties = new List<TsProperty>(rootProperties.Count);
            for (var i = 0; i < rootProperties.Count; i++)
            {
                var property = rootProperties[i];
                properties.Add(property.Name == "default"
                    ? new TsProperty("default", jsonRootType, false, false)
                    : property);
            }

            return properties;
        });
    }

    internal bool IsOnlyImportableAsDefault(SourceModule target) =>
        ModuleFormatHelpers.IsNodeModuleKind(Context.Options.Module) &&
        _module.ImpliedNodeFormat == ModuleFormat.EsModule &&
        IsJsonModuleTarget(target);

    private static bool IsJsonModuleTarget(SourceModule target) =>
        target.IsJsonFile || IsJsonDeclarationFileName(target.FilePath);

    private static string GetModuleExportName(NameSyntax name)
    {
        if (name is LiteralNameSyntax { Kind: SyntaxKind.StringLiteral } literal)
        {
            var decoded = JsStringLiteralDecoder.DecodeQuoted(literal.Source.Slice(literal.Span));
            if (decoded.IsValid)
            {
                return decoded.Value;
            }

            var raw = literal.Value;
            return raw.Length >= 2 && (raw[0] == '\'' || raw[0] == '"') && raw[^1] == raw[0]
                ? raw[1..^1]
                : raw;
        }

        return name.Value;
    }

    private static bool IsJsonDeclarationFileName(string filePath)
    {
        // Mirrors pinned tspath.GetDeclarationFileExtension(fileName) == ".d.json.ts".
        var baseName = Path.GetFileName(filePath);
        if (baseName.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            baseName.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
            baseName.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase) ||
            !baseName.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var declarationIndex = baseName.IndexOf(".d.", StringComparison.OrdinalIgnoreCase);
        return declarationIndex >= 0 &&
               string.Equals(baseName[declarationIndex..], ".d.json.ts", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetModuleKindDisplayName(string module) => module switch
    {
        "node16" => "Node16",
        "node18" => "Node18",
        "node20" => "Node20",
        "nodenext" => "NodeNext",
        _ => module,
    };

    private static bool HasTypeJsonImportAttribute(ImportAttributesSyntax? attributes)
    {
        if (attributes is null)
        {
            return false;
        }

        foreach (var attribute in attributes.Attributes)
        {
            var attributeName = attribute.Name is LiteralNameSyntax { Kind: SyntaxKind.StringLiteral } literalName
                ? JsStringLiteralDecoder.DecodeQuoted(literalName.Source.Slice(literalName.Span)).Value
                : attribute.Name.Value;
            if (attributeName == "type" &&
                attribute.Value is LiteralExpressionSyntax
                {
                    Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
                } valueLiteral &&
                valueLiteral.CookedValue == "json")
            {
                return true;
            }
        }

        return false;
    }

    private bool IsCjsEmitFormat()
    {
        var emitFormat = ModuleFormatHelpers.GetEmitModuleFormatOfFile(Context.Options, _module.FilePath);
        if (emitFormat == ModuleFormat.CommonJs)
        {
            return true;
        }

        if (emitFormat == ModuleFormat.EsModule)
        {
            return false;
        }

        return Context.Options.Module == "commonjs";
    }

    private bool ShouldReportVerbatimCjsSyntax() =>
        Context.Options.EffectiveVerbatimModuleSyntax && IsCjsEmitFormat();

    private void ReportVerbatimCjsSyntax(TextSpan span)
    {
        var code = ModuleFormatHelpers.HasExtension(_module.FilePath, ".cts") ||
            ModuleFormatHelpers.HasExtension(_module.FilePath, ".cjs")
            ? 1286
            : 1295;
        Report(span, code, DiagnosticMessages.Format(code));
    }

    private string? GetRelativeExtensionSuggestion(string specifier)
    {
        if (Context.Options.EffectiveModuleResolutionKind is not ("node16" or "nodenext") ||
            _module.ImpliedNodeFormat != ModuleFormat.EsModule ||
            !IsRelativeSpecifier(specifier) ||
            Path.GetExtension(specifier.Replace('\\', '/')).Length > 0)
        {
            return null;
        }

        var directory = Path.GetDirectoryName(_module.FilePath);
        if (string.IsNullOrEmpty(directory))
        {
            return string.Empty;
        }

        var normalizedSpecifier = specifier.Replace('\\', '/');
        string basePath;
        try
        {
            basePath = Path.GetFullPath(Path.Combine(directory, normalizedSpecifier.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }

        (string InputExtension, string OutputExtension)[] candidates =
        [
            (".mts", ".mjs"),
            (".ts", ".js"),
            (".cts", ".cjs"),
            (".mjs", ".mjs"),
            (".js", ".js"),
            (".cjs", ".cjs"),
            (".tsx", string.Equals(Context.Options.Jsx, "preserve", StringComparison.OrdinalIgnoreCase) && Context.Options.HasExplicitJsx ? ".jsx" : ".js"),
            (".jsx", ".jsx"),
            (".json", ".json"),
        ];
        foreach (var (inputExtension, outputExtension) in candidates)
        {
            if (File.Exists(basePath + inputExtension))
            {
                return specifier + outputExtension;
            }
        }

        return string.Empty;
    }

    private static bool IsRelativeSpecifier(string specifier) =>
        specifier is "." or ".." ||
        specifier.StartsWith("./", StringComparison.Ordinal) ||
        specifier.StartsWith("../", StringComparison.Ordinal) ||
        specifier.StartsWith(".\\", StringComparison.Ordinal) ||
        specifier.StartsWith("..\\", StringComparison.Ordinal);

    private void ValidateIsolatedAndVerbatimSyntax()
    {
        var verbatim = Context.Options.EffectiveVerbatimModuleSyntax;
        var isolatedExplicit = Context.Options.IsolatedModules == true;
        var cjsEmit = IsCjsEmitFormat();
        if (_importBindings is not null)
        {
            foreach (var binding in _importBindings)
            {
                if (binding.IsTypeOnly)
                {
                    continue;
                }

                if (verbatim && cjsEmit)
                {
                    ReportVerbatimCjsSyntax(binding.NodeSpan);
                }

                if (binding.IsNamespace)
                {
                    continue;
                }

                var exportResult = binding.Target.Binder.ResolveExportCore(
                    binding.ImportedName,
                    new HashSet<ExportLookupKey>());
                if (exportResult.Status != ExportLookupStatus.Found || exportResult.Binding is not { } exportBinding)
                {
                    continue;
                }

                var isType = exportBinding.ValueSymbol is null ||
                             exportBinding.TypeSymbol is null &&
                             IsTypeOnlyNamespaceExport(binding.Target, binding.ImportedName);
                var typeOnlyAlias = exportBinding.IsTypeOnly ||
                                    exportBinding.ValueSymbol is ImportedValueSymbol { IsTypeOnlyImport: true };
                var displayName = binding.IsDefault ? binding.LocalName : binding.ImportedName;
                if (verbatim)
                {
                    if (isType)
                    {
                        Report(binding.NodeSpan, 1484, DiagnosticMessages.Format(1484, displayName));
                    }
                    else if (typeOnlyAlias)
                    {
                        Report(binding.NodeSpan, 1485, DiagnosticMessages.Format(1485, displayName));
                    }
                }

                // Mirrors checkAliasSymbol's isolatedModules check: only plain compilerOptions
                // isolatedModules (not verbatimModuleSyntax) reports global-value shadowing, and
                // only when the imported name has no value meaning of its own.
                if (isolatedExplicit && isType &&
                    Context.Libraries?.TryGetValue(binding.LocalName, out _) == true &&
                    LooksLikeGlobalValueUse(binding.LocalName))
                {
                    Report(binding.NodeSpan, 2866, DiagnosticMessages.Format(2866, binding.LocalName));
                }
            }
        }

        if (verbatim && !_module.IsAmbientContext && _importEqualsBindings is not null)
        {
            foreach (var binding in _importEqualsBindings)
            {
                if (binding.IsTypeOnly)
                {
                    continue;
                }

                var targetResolution = ResolveModuleExportValueClassification(
                    binding.Target,
                    new HashSet<ModuleBinder>());
                if (!targetResolution.HasValueMeaning)
                {
                    Report(
                        binding.NodeSpan,
                        1484,
                        DiagnosticMessages.Format(1484, binding.LocalName));
                }
            }
        }

        if (verbatim && cjsEmit && !_module.IsAmbientContext)
        {
            foreach (var statement in _module.Syntax.Statements)
            {
                var modifiers = statement switch
                {
                    VariableStatementSyntax variable => variable.Modifiers,
                    FunctionDeclarationSyntax function => function.Modifiers,
                    ClassDeclarationSyntax @class => @class.Modifiers,
                    EnumDeclarationSyntax @enum => @enum.Modifiers,
                    ModuleDeclarationSyntax module => module.Modifiers,
                    _ => SyntaxModifiers.None,
                };
                if ((modifiers & SyntaxModifiers.Export) != 0 &&
                    (modifiers & SyntaxModifiers.Declare) == 0 &&
                    (statement is not ModuleDeclarationSyntax moduleDeclaration ||
                     IsInstantiatedNamespaceDeclaration(moduleDeclaration)))
                {
                    Report(statement.Span, 1287, DiagnosticMessages.Format(1287));
                }
            }
        }
    }

    private bool LooksLikeGlobalValueUse(string name)
    {
        var text = _module.Source.ToString(new TextSpan(0, _module.Source.Length));
        var searchStart = 0;
        while (searchStart < text.Length)
        {
            var index = text.IndexOf(name, searchStart, StringComparison.Ordinal);
            if (index < 0)
            {
                return false;
            }

            searchStart = index + name.Length;
            if (index > 0 && (char.IsLetterOrDigit(text[index - 1]) || text[index - 1] is '_' or '$' or '.'))
            {
                continue;
            }

            var after = index + name.Length;
            if (after < text.Length && (char.IsLetterOrDigit(text[after]) || text[after] is '_' or '$'))
            {
                continue;
            }

            var cursor = after;
            while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
            if (cursor < text.Length && text[cursor] is '(' or '[')
            {
                return true;
            }

            if (cursor < text.Length && text[cursor] == '.')
            {
                cursor++;
                while (cursor < text.Length && (char.IsLetterOrDigit(text[cursor]) || text[cursor] is '_' or '$')) cursor++;
                while (cursor < text.Length && char.IsWhiteSpace(text[cursor])) cursor++;
                if (cursor < text.Length && text[cursor] == '(')
                {
                    return true;
                }
            }

            var before = index - 1;
            while (before >= 0 && char.IsWhiteSpace(text[before])) before--;
            var wordEnd = before + 1;
            while (before >= 0 && (char.IsLetterOrDigit(text[before]) || text[before] is '_' or '$')) before--;
            var previousWord = text[(before + 1)..wordEnd];
            if (previousWord is "new" or "typeof")
            {
                return true;
            }
        }

        return false;
    }

    private void ValidateModuleCallInterop()
    {
        if ((_cjsDefaultWrapperLocals?.Count ?? 0) == 0 && (_namespaceImports?.Count ?? 0) == 0)
        {
            return;
        }

        var statements = _module.Syntax.Statements;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            switch (statement)
            {
                case ExpressionStatementSyntax expressionStatement:
                    InspectCallInteropExpression(expressionStatement.Expression);
                    break;
                case VariableStatementSyntax variableStatement:
                    var declarations = variableStatement.DeclarationList.Declarations;
                    for (var declarationIndex = 0; declarationIndex < declarations.Count; declarationIndex++)
                    {
                        var declaration = declarations[declarationIndex];
                        if (declaration.Initializer is { } initializer)
                        {
                            InspectCallInteropExpression(initializer);
                        }
                    }

                    break;
                case ReturnStatementSyntax { Expression: { } returnExpression }:
                    InspectCallInteropExpression(returnExpression);
                    break;
            }
        }
    }

    private void InspectCallInteropExpression(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                InspectCallInteropExpression(parenthesized.Expression);
                break;
            case CallExpressionSyntax call:
            {
                var callee = call.Expression;
                while (callee is ParenthesizedExpressionSyntax innerParenthesized)
                {
                    callee = innerParenthesized.Expression;
                }

                if (callee is IdentifierExpressionSyntax identifier &&
                    _cjsDefaultWrapperLocals is not null &&
                    _cjsDefaultWrapperLocals.TryGetValue(identifier.Value, out var target))
                {
                    ReportNotCallable(identifier.Span, "typeof import(" + '"' + target.ModuleId + '"' + ")");
                }
                else if (callee is PropertyAccessExpressionSyntax access &&
                         access.Expression is IdentifierExpressionSyntax namespaceIdentifier &&
                         _namespaceImports is not null &&
                         _namespaceImports.TryGetValue(namespaceIdentifier.Value, out var targetModule))
                {
                    var result = targetModule.Binder.ResolveExportCore(
                        access.Name.Value,
                        new HashSet<ExportLookupKey>());
                    if (result.Status == ExportLookupStatus.Found &&
                        result.Binding?.ValueSymbol?.Type is ModuleNamespaceType namespaceType &&
                        namespaceType.Target.Module.ImpliedNodeFormat == ModuleFormat.CommonJs)
                    {
                        ReportNotCallable(access.Name.Span, namespaceType.DisplayName);
                    }
                }

                InspectCallInteropExpression(call.Expression);
                var arguments = call.Arguments;
                for (var i = 0; i < arguments.Count; i++)
                {
                    InspectCallInteropExpression(arguments[i]);
                }

                break;
            }
            case PropertyAccessExpressionSyntax access:
                InspectCallInteropExpression(access.Expression);
                break;
        }
    }

    private void ReportNotCallable(TextSpan span, string typeDisplayName)
    {
        Report(
            span,
            2349,
            DiagnosticMessages.Format(2349) + $"\n  Type '{typeDisplayName}' has no call signatures.");
    }

    private static bool IsTypeOnlyNamespaceExport(SourceModule module, string name)
    {
        var foundNamespace = false;
        var statements = module.Syntax.Statements;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            switch (statement)
            {
                case VariableStatementSyntax variableStatement
                    when ContainsVariableName(variableStatement.DeclarationList.Declarations, name):
                case FunctionDeclarationSyntax function when function.Name.Value == name:
                case ClassDeclarationSyntax @class when @class.Name?.Value == name:
                case EnumDeclarationSyntax @enum when @enum.Name.Value == name:
                    return false;
            }
        }

        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            if (statements[statementIndex] is ModuleDeclarationSyntax
                {
                    Keyword: not SyntaxKind.GlobalKeyword,
                    Name: IdentifierNameSyntax namespaceName,
                } namespaceDeclaration &&
                NamespaceDeclarationSyntaxHelpers.GetModuleBlock(namespaceDeclaration) is { } block &&
                namespaceName.Value == name)
            {
                foundNamespace = true;
                if (HasInstantiatedNamespaceMembers(block))
                {
                    return false;
                }
            }
        }

        return foundNamespace;
    }

    private static bool ContainsVariableName(IReadOnlyList<VariableDeclarationSyntax> declarations, string name)
    {
        for (var i = 0; i < declarations.Count; i++)
        {
            if (declarations[i].Name.Value == name)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasInstantiatedNamespaceMembers(ModuleBlockSyntax block)
    {
        // Provenance: pinned typescript-go internal/ast/utilities.go
        // getModuleInstanceStateWorker treats exported import aliases and re-export
        // declarations as instantiated module members.
        var statements = block.Statements;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            switch (statement)
            {
                case VariableStatementSyntax:
                case FunctionDeclarationSyntax:
                case ClassDeclarationSyntax:
                case EnumDeclarationSyntax:
                    return true;
                case ImportEqualsDeclarationSyntax importEquals
                    when IsExported(importEquals.Modifiers):
                    return true;
                case ExportDeclarationSyntax exportDeclaration
                    when exportDeclaration.ModuleSpecifier is not null:
                    return true;
                case ModuleDeclarationSyntax moduleDeclaration
                    when moduleDeclaration.Keyword != SyntaxKind.GlobalKeyword &&
                         NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleDeclaration) is { } nested:
                    if (HasInstantiatedNamespaceMembers(nested))
                    {
                        return true;
                    }

                    break;
            }
        }

        return false;
    }

    private static bool IsInstantiatedNamespaceDeclaration(ModuleDeclarationSyntax declaration)
    {
        if (declaration.Keyword == SyntaxKind.GlobalKeyword)
        {
            return false;
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // checkModuleDeclaration only reports TS1287 for non-ambient namespaces with a
        // ValueModule symbol whose isInstantiatedModule state is Instantiated.
        return NamespaceDeclarationSyntaxHelpers.GetModuleBlock(declaration) is not { } block ||
            HasInstantiatedNamespaceMembers(block);
    }

    public void BindExports()
    {
        var statements = _module.Syntax.Statements;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            if (statement is ExportAssignmentSyntax assignment)
            {
                BindExportAssignment(assignment);
                continue;
            }

            if (statement is ImportEqualsDeclarationSyntax importEquals && IsExported(importEquals.Modifiers))
            {
                if (_module.Values.TryGetValue(importEquals.Name.Value, out var valueSymbol))
                {
                    DirectExports[importEquals.Name.Value] = new ExportBinding(
                        this,
                        _module.Types.GetValueOrDefault(importEquals.Name.Value),
                        valueSymbol,
                        importEquals.IsTypeOnly);
                }

                continue;
            }

            if (statement is not ExportDeclarationSyntax export)
            {
                continue;
            }

            ValidateImportAttributes(export, export.ImportAttributes);
            if (export.ModuleSpecifier is null)
            {
                var namedExports = export.NamedExports;
                for (var namedIndex = 0; namedIndex < namedExports.Count; namedIndex++)
                {
                    var specifier = namedExports[namedIndex];
                    if (!(export.IsTypeOnly || specifier.IsTypeOnly) && ShouldReportVerbatimCjsSyntax())
                    {
                        ReportVerbatimCjsSyntax(specifier.Span);
                    }

                    LocalExports.Add(new LocalExportDirective(
                        specifier,
                        GetModuleExportName(specifier.LocalName),
                        GetModuleExportName(specifier.ExportedName),
                        export.IsTypeOnly || specifier.IsTypeOnly,
                        specifier.LocalName.Span));
                }

                continue;
            }

            if (!_module.Edges.TryGetValue(export, out var edge))
            {
                continue;
            }

            ValidateTypeScriptExtensionImport(
                edge,
                export.IsTypeOnly,
                isEmittable: !export.IsTypeOnly &&
                    (!export.HasNamedExportsClause ||
                     export.NamedExports.Count > 0 ||
                     export.NamespaceExport is not null));

            var target = ResolveEdgeTarget(edge);
            if (target is null)
            {
                ReportMissingModule(edge);
                continue;
            }

            if (!target.Syntax.IsExternalModule)
            {
                ReportNotAModule(edge, target);
                continue;
            }

            if (ShouldReportEsmCjsMismatch(target) &&
                !HasValidResolutionModeOverride(export.ImportAttributes))
            {
                Report(edge.SpecifierSpan, 1479, DiagnosticMessages.Format(1479, edge.Specifier));
            }

            var targetBinder = target.Binder;
            if (export.NamespaceExport is { } namespaceExport)
            {
                if (HasExportEqualsAssignment(target.Syntax))
                {
                    Report(
                        edge.SpecifierSpan,
                        2498,
                        DiagnosticMessages.Format(2498, Quote(target.ModuleId)));
                    continue;
                }

                var exportName = GetModuleExportName(namespaceExport);
                if (!export.IsTypeOnly && ShouldReportVerbatimCjsSyntax())
                {
                    ReportVerbatimCjsSyntax(namespaceExport.Span);
                }

                var namespaceSymbol = new NamespaceValueSymbol(targetBinder, exportName, namespaceExport.Span, export.IsTypeOnly);
                namespaceSymbol.Type = namespaceSymbol.NamespaceType is { } namespaceType ? namespaceType : ErrorType.Instance;
                namespaceSymbol.IsTypeResolved = true;
                AddDirectExport(exportName, typeSymbol: null, namespaceSymbol, export.IsTypeOnly);
                continue;
            }

            if (export.NamedExports.Count == 0 && !export.HasNamedExportsClause)
            {
                if (HasExportEqualsAssignment(target.Syntax))
                {
                    Report(
                        edge.SpecifierSpan,
                        2498,
                        DiagnosticMessages.Format(2498, Quote(target.ModuleId)));
                    continue;
                }

                StarExports.Add(new StarExportDirective(targetBinder, edge.RawSpecifier, export.Span, export.IsTypeOnly));
                continue;
            }

            var moduleSpecifiers = export.NamedExports;
            for (var namedIndex = 0; namedIndex < moduleSpecifiers.Count; namedIndex++)
            {
                var specifier = moduleSpecifiers[namedIndex];
                var isTypeOnly = export.IsTypeOnly || specifier.IsTypeOnly;
                if (!isTypeOnly && ShouldReportVerbatimCjsSyntax())
                {
                    ReportVerbatimCjsSyntax(specifier.Span);
                }

                ModuleExports.Add(new ModuleExportDirective(
                    targetBinder,
                    edge.Specifier,
                    GetModuleExportName(specifier.LocalName),
                    GetModuleExportName(specifier.ExportedName),
                    isTypeOnly,
                    specifier));
            }
        }

        // Inner namespaces resolve names from their enclosing module/namespace scope. The
        // propagation must originate at this binder (recursing into its descendants), after
        // this binder's imports and exports have been registered.
        PropagateOuterScopeToNestedNamespaces();
        if (NamespacePath.Count > 0)
        {
            var exportedScope = CreateExportedNamespaceScope(NamespacePath[^1]);
            _resolver.RegisterExportedNamespaceScope(NamespacePath, exportedScope);
            RegisterNestedExportedNamespaceScopes(this, NamespacePath, exportedScope);
            if (Context.Libraries is { } libraries &&
                GetProgramNamespaceStateName() is { } programNamespaceName &&
                libraries.ProgramNamespaceMergeStates.TryGetValue(programNamespaceName, out var namespaceState))
            {
                _resolver.ApplyProgramNamespaceExports(programNamespaceName, namespaceState.ExportedTypes);
            }
        }

        if (_nestedNamespaceBinders is not null)
        {
            foreach (var nested in _nestedNamespaceBinders)
            {
                nested.BindExports();
            }
        }
    }

    private void RegisterNestedExportedNamespaceScopes(
        ModuleBinder binder,
        IReadOnlyList<string> parentPath,
        NamespaceScope parentExportedScope)
    {
        if (binder._nestedNamespaceBindersByName is null)
        {
            return;
        }

        foreach (var pair in binder._nestedNamespaceBindersByName)
        {
            if (!parentExportedScope.ExportedValues.ContainsKey(pair.Key) &&
                !parentExportedScope.ExportedTypes.ContainsKey(pair.Key))
            {
                continue;
            }

            var childPath = new string[parentPath.Count + 1];
            for (var i = 0; i < parentPath.Count; i++)
            {
                childPath[i] = parentPath[i];
            }

            childPath[^1] = pair.Key;
            var childScope = pair.Value.CreateExportedNamespaceScope(pair.Key);
            _resolver.RegisterExportedNamespaceScope(childPath, childScope);
            RegisterNestedExportedNamespaceScopes(pair.Value, childPath, childScope);
        }
    }

    internal void PropagateOuterScopeToNestedNamespaces()
    {
        if (_nestedNamespaceBinders is null)
        {
            return;
        }

        var rootBinder = this;
        while (rootBinder._parentNamespaceBinder is not null)
        {
            rootBinder = rootBinder._parentNamespaceBinder;
        }

        foreach (var nested in _nestedNamespaceBinders)
        {
            foreach (var pair in _module.Types)
            {
                nested._module.Types.TryAdd(pair.Key, pair.Value);
            }

            foreach (var pair in _module.Values)
            {
                nested._module.Values.TryAdd(pair.Key, pair.Value);
            }

            if (nested.NamespacePath.Count >= 2 &&
                !nested.NamespacePath.Any(static segment =>
                    string.Equals(segment, "global", StringComparison.Ordinal)))
            {
                nested._resolver.InheritOuterNamespaceScopes(rootBinder._resolver);
            }

            nested.PropagateOuterScopeToNestedNamespaces();
        }
    }

    private void BindExportAssignment(ExportAssignmentSyntax assignment)
    {
        if (assignment.IsExportEquals)
        {
            BindExportEquals(assignment);
            return;
        }

        if (ShouldReportVerbatimCjsSyntax())
        {
            ReportVerbatimCjsSyntax(assignment.Span);
        }

        if (assignment.Expression is IdentifierExpressionSyntax identifier)
        {
            var existingValue = _module.Values.GetValueOrDefault(identifier.Value);
            var existingType = _module.Types.GetValueOrDefault(identifier.Value);
            if (existingValue is not null || existingType is not null)
            {
                var valueIsTypeOnlyAlias =
                    existingValue is ImportedValueSymbol { IsTypeOnlyImport: true } or
                    NamespaceValueSymbol { IsTypeOnlyImport: true };
                if (Context.Options.EffectiveVerbatimModuleSyntax &&
                    (existingValue is null || valueIsTypeOnlyAlias) &&
                    existingType is not null)
                {
                    Report(
                        identifier.Span,
                        1284,
                        DiagnosticMessages.Format(1284, identifier.Value));
                }

                // `export default TypeAlias;` exports the type-only binding when no value exists.
                // Keep both faces for merged declarations (for example interface plus value).
                AddDirectExport(
                    "default",
                    existingType,
                    existingValue,
                    isTypeOnly: existingValue is null);
                return;
            }
        }

        var symbol = new ValueSymbol("default", assignment.Expression.Span)
        {
            ExportExpressionDeclaration = assignment.Expression,
        };
        if (!_module.Values.TryAdd("default", symbol))
        {
            Report(assignment.Expression.Span, 2300, DiagnosticMessages.Format(2300, "default"));
            symbol = _module.Values["default"];
        }

        AddDirectExport("default", typeSymbol: null, symbol);
    }

    private void BindExportEquals(ExportAssignmentSyntax assignment)
    {
        ValidateVerbatimExportEquals(assignment);

        if (assignment.Expression is IdentifierExpressionSyntax globalIdentifier &&
            _module.IsAmbientContext &&
            !_module.Values.ContainsKey(globalIdentifier.Value) &&
            _resolver.FindGlobalOnlyNamespaceScope([globalIdentifier.Value]) is { } globalNamespaceScope)
        {
            // Ambient external modules in declaration packages often merge with a global
            // class/namespace (`declare namespace Mocha { ... }` + `export = Mocha`).
            // Re-expose the merged global namespace's exported members on the module face.
            // Preserve the declaring namespace binder as each value's Owner so lazy
            // signature resolution uses the namespace's declaration context instead of
            // treating namespace-local annotations as any.
            var exportedTypes = globalNamespaceScope.ExportedTypes;
            var exportedValues = globalNamespaceScope.ExportedValues;
            foreach (var pair in exportedTypes)
            {
                var valueSymbol = exportedValues.GetValueOrDefault(pair.Key);
                AddDirectExport(
                    pair.Key,
                    new ExportBinding(GetProgramNamespaceValueOwner(valueSymbol), pair.Value, valueSymbol, isTypeOnly: false));
            }

            foreach (var pair in exportedValues)
            {
                if (exportedTypes.ContainsKey(pair.Key))
                {
                    continue;
                }

                AddDirectExport(
                    pair.Key,
                    new ExportBinding(GetProgramNamespaceValueOwner(pair.Value), typeSymbol: null, pair.Value, isTypeOnly: false));
            }

            return;
        }

        if (assignment.Expression is IdentifierExpressionSyntax identifier &&
            _module.Values.TryGetValue(identifier.Value, out var existing))
        {
            AddDirectExport(
                "default",
                _module.Types.GetValueOrDefault(identifier.Value),
                existing);

            // `export = ns` exports the namespace symbol itself; consumers see the
            // namespace's members (including type-only declarations) as module exports.
            // The nested namespace binder owns those members, so merge its export table
            // for lookups through namespace imports and qualified type references.
            ModuleBinder? exportedNamespaceBinder = null;
            if (_nestedNamespaceBindersByName is not null &&
                _nestedNamespaceBindersByName.TryGetValue(identifier.Value, out var nestedNamespace))
            {
                exportedNamespaceBinder = nestedNamespace;
                AddMergedNamespaceBinder(nestedNamespace);
            }
            else if (existing.Type is ModuleNamespaceType exportedNamespace)
            {
                exportedNamespaceBinder = exportedNamespace.Target;
                AddMergedNamespaceBinder(exportedNamespace.Target);
            }

            var properties = CollectMergedNamespaceProperties(identifier.Value);
            var exportedType = existing.Type;
            if (exportedType is not ObjectType &&
                existing.VariableDeclaration?.Type is { } declaredType)
            {
                exportedType = TypeRelations.Materialize(_resolver.ResolveType(declaredType));
            }

            if (properties.Count == 0 && exportedType is ObjectType objectType)
            {
                properties.AddRange(objectType.Properties);
            }

            foreach (var property in properties)
            {
                // Preserve the namespace member's type face (for example `class Component`
                // in React's `export = React`) while keeping the synthetic value's resolved
                // runtime shape for nested script namespaces.
                TypeSymbol? propertyTypeSymbol = null;
                if (exportedNamespaceBinder is not null)
                {
                    var namespaceExport = exportedNamespaceBinder.ResolveExportCore(
                        property.Name,
                        new HashSet<ExportLookupKey>());
                    if (namespaceExport.Status == ExportLookupStatus.Found)
                    {
                        // `BuildNamespaceProperties` is a runtime-shape projection and represents
                        // functions as `any`. Reuse the namespace binder's actual declaration
                        // binding for type-predicate functions so the lazy call signature and
                        // its narrowing contract survive `export =` synthesis.
                        if (namespaceExport.Binding is { ValueSymbol: { IsFunction: true } namespaceValue } namespaceBinding &&
                            namespaceValue.FunctionDeclarations.Any(static declaration => declaration.ReturnType is TypePredicateSyntax))
                        {
                            AddDirectExport(property.Name, namespaceBinding);
                            continue;
                        }

                        propertyTypeSymbol = namespaceExport.Binding?.TypeSymbol;
                    }
                }

                var propertySymbol = new ValueSymbol(property.Name, assignment.Span)
                {
                    Type = property.Type,
                    IsTypeResolved = true,
                };
                AddDirectExport(property.Name, propertyTypeSymbol, propertySymbol);
            }

            return;
        }

        // export = globalThis.console and similar ambient expressions cannot be resolved
        // syntactically here; behave as an ambient module whose unknown members are any.
        _exportEqualsUnknown = true;
    }

    private void ValidateVerbatimExportEquals(ExportAssignmentSyntax assignment)
    {
        if (!Context.Options.EffectiveVerbatimModuleSyntax ||
            _module.IsAmbientContext ||
            _parentNamespaceBinder is not null ||
            assignment.Expression is not IdentifierExpressionSyntax identifier)
        {
            return;
        }

        var resolution = ClassifyExportEqualsIdentifier(
            identifier.Value,
            new HashSet<ModuleBinder>());
        if (!resolution.HasSymbol)
        {
            return;
        }

        if (!resolution.HasValueMeaning)
        {
            Report(identifier.Span, 1282, DiagnosticMessages.Format(1282, identifier.Value));
        }
        else if (resolution.HasTypeOnlyValueAlias)
        {
            Report(identifier.Span, 1283, DiagnosticMessages.Format(1283, identifier.Value));
        }
    }

    private ExportEqualsClassification ClassifyExportEqualsIdentifier(
        string name,
        HashSet<ModuleBinder> activeModules)
    {
        var hasValue = _module.Values.TryGetValue(name, out var valueSymbol);
        var hasType = _module.Types.ContainsKey(name);
        ModuleBinder? pendingTarget = null;
        var hasPendingAlias = _typeOnlyImportEqualsTargets is not null &&
                              _typeOnlyImportEqualsTargets.TryGetValue(name, out pendingTarget);
        if (!hasValue && !hasType && !hasPendingAlias)
        {
            return default;
        }

        var hasValueMeaning = false;
        var hasTypeOnlyValueAlias = false;
        if (hasValue && valueSymbol is not null)
        {
            var valueResolution = ClassifyLocalValueSymbol(valueSymbol, activeModules);
            hasValueMeaning |= valueResolution.HasValueMeaning;
            hasTypeOnlyValueAlias |= valueResolution.HasTypeOnlyValueAlias;
        }

        if (hasPendingAlias && pendingTarget is not null)
        {
            var aliasResolution = ResolveModuleExportValueClassification(pendingTarget, activeModules);
            hasValueMeaning |= aliasResolution.HasValueMeaning;
            hasTypeOnlyValueAlias |= aliasResolution.HasValueMeaning;
        }

        return new ExportEqualsClassification(
            HasSymbol: true,
            hasValueMeaning,
            hasTypeOnlyValueAlias);
    }

    private AliasValueClassification ClassifyLocalValueSymbol(
        ValueSymbol symbol,
        HashSet<ModuleBinder> activeModules)
    {
        switch (symbol)
        {
            case ImportedValueSymbol imported:
                return ClassifyImportedValueSymbol(
                    imported,
                    activeModules,
                    new HashSet<ImportedValueSymbol>(ReferenceEqualityComparer.Instance));
            case NamespaceValueSymbol namespaceValue:
                return ClassifyNamespaceValueSymbol(namespaceValue, activeModules);
            default:
                var flags = SymbolFlagsAdapter.GetFlags(symbol);
                return new AliasValueClassification(
                    HasValueMeaning: flags.IsNone() || flags.IsValue(),
                    HasTypeOnlyValueAlias: false);
        }
    }

    private AliasValueClassification ClassifyImportedValueSymbol(
        ImportedValueSymbol imported,
        HashSet<ModuleBinder> activeModules,
        HashSet<ImportedValueSymbol> activeAliases)
    {
        if (imported.Target is null)
        {
            return UnknownAliasValue;
        }

        var current = imported;
        var sawTypeOnly = imported.IsTypeOnlyImport;
        while (true)
        {
            if (!activeAliases.Add(current) || current.Target is null)
            {
                return UnknownAliasValue;
            }

            var result = Context.LookupExport(current.Target, current.ExportName);
            if (result.Status != ExportLookupStatus.Found || result.Binding is not { } binding)
            {
                return UnknownAliasValue;
            }

            sawTypeOnly |= binding.IsTypeOnly;
            switch (binding.ValueSymbol)
            {
                case ImportedValueSymbol nested:
                    sawTypeOnly |= nested.IsTypeOnlyImport;
                    current = nested;
                    continue;
                case NamespaceValueSymbol namespaceValue:
                    sawTypeOnly |= namespaceValue.IsTypeOnlyImport;
                    var namespaceResolution = ClassifyNamespaceValueSymbol(namespaceValue, activeModules);
                    return new AliasValueClassification(
                        namespaceResolution.HasValueMeaning,
                        namespaceResolution.HasValueMeaning &&
                        (sawTypeOnly || namespaceResolution.HasTypeOnlyValueAlias));
                case ValueSymbol valueSymbol:
                    var valueResolution = ClassifyLocalValueSymbol(valueSymbol, activeModules);
                    return new AliasValueClassification(
                        valueResolution.HasValueMeaning,
                        valueResolution.HasValueMeaning &&
                        (sawTypeOnly || valueResolution.HasTypeOnlyValueAlias));
                default:
                    return new AliasValueClassification(
                        HasValueMeaning: false,
                        HasTypeOnlyValueAlias: false);
            }
        }
    }

    private AliasValueClassification ClassifyNamespaceValueSymbol(
        NamespaceValueSymbol symbol,
        HashSet<ModuleBinder> activeModules)
    {
        if (symbol.Target is null)
        {
            return UnknownAliasValue;
        }

        var target = ResolveModuleExportValueClassification(symbol.Target, activeModules);
        return new AliasValueClassification(
            target.HasValueMeaning,
            target.HasValueMeaning && (symbol.IsTypeOnlyImport || target.HasTypeOnlyValueAlias));
    }

    private AliasValueClassification ResolveModuleExportValueClassification(
        ModuleBinder target,
        HashSet<ModuleBinder> activeModules)
    {
        if (!activeModules.Add(target))
        {
            return UnknownAliasValue;
        }

        try
        {
            var statements = target.Module.Syntax.Statements;
            for (var i = 0; i < statements.Count; i++)
            {
                if (statements[i] is not ExportAssignmentSyntax { IsExportEquals: true } assignment)
                {
                    continue;
                }

                if (assignment.Expression is not IdentifierExpressionSyntax identifier)
                {
                    return UnknownAliasValue;
                }

                var resolution = target.ClassifyExportEqualsIdentifier(identifier.Value, activeModules);
                return resolution.HasSymbol
                    ? new AliasValueClassification(
                        resolution.HasValueMeaning,
                        resolution.HasTypeOnlyValueAlias)
                    : UnknownAliasValue;
            }

            // With no `export =`, an import-equals alias resolves to the external module
            // symbol, which has value meaning even when the module has only type exports.
            return new AliasValueClassification(
                HasValueMeaning: true,
                HasTypeOnlyValueAlias: false);
        }
        finally
        {
            activeModules.Remove(target);
        }
    }

    private List<TsProperty> CollectMergedNamespaceProperties(string name)
    {
        var properties = new List<TsProperty>();
        var statements = _module.Syntax.Statements;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            if (statement is ModuleDeclarationSyntax
                {
                    Keyword: not SyntaxKind.GlobalKeyword,
                    Name: IdentifierNameSyntax namespaceName,
                } moduleDeclaration &&
                NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleDeclaration) is { } block &&
                namespaceName.Value == name)
            {
                var isAmbientNamespace = _module.IsAmbientContext ||
                                         (moduleDeclaration.Modifiers & SyntaxModifiers.Declare) != 0;
                properties.AddRange(BuildNamespaceProperties(block.Statements, isAmbientNamespace, [name]));
            }
        }

        return properties;
    }

    public void ValidateBindings()
    {
        ValidateNamespaceAliasConflicts();
        ValidateMergedNamespaceStaticMemberConflicts();

        if (_entityImportValidations is not null)
        {
            foreach (var validation in _entityImportValidations)
            {
                if (IsCyclicModuleAliasPosition(validation.DeclarationSpan.Start))
                {
                    continue;
                }

                var result = Context.LookupExport(validation.Target, validation.ImportedName);
                if (result.Status != ExportLookupStatus.Found)
                {
                    Report(
                        validation.Span,
                        2694,
                        DiagnosticMessages.Format(2694, Quote(validation.NamespacePath), validation.ImportedName));
                }
            }
        }

        if (_importValidations is not null)
        {
            foreach (var validation in _importValidations)
            {
                if (validation.Binding is { } binding &&
                    IsCyclicModuleAliasPosition(binding.NodeSpan.Start))
                {
                    continue;
                }

                var targetBinder = validation.Target.Binder;
                if (validation.IsDefault && validation.ValueAlias?.UseNodeCjsDefaultWrapper == true)
                {
                    continue;
                }

                // Provenance: pinned typescript-go internal/checker/checker.go
                // getExternalModuleMember: ESM named imports from JSON modules are rejected
                // under node16 and later, but still resolve to the JSON property symbol.
                if (!validation.IsDefault &&
                    validation.ImportedName != "default" &&
                    IsOnlyImportableAsDefault(validation.Target))
                {
                    Report(
                        validation.Span,
                        1544,
                        DiagnosticMessages.Format(1544, GetModuleKindDisplayName(Context.Options.Module)));
                    continue;
                }

                var result = targetBinder.ResolveExportCore(validation.ImportedName, new HashSet<ExportLookupKey>());
                if (result.Status == ExportLookupStatus.Found)
                {
                    continue;
                }

                if (validation.IsDefault)
                {
                    if (validation.Target.Binder.CanHaveSyntheticDefault())
                    {
                        if (validation.ValueAlias is not null)
                        {
                            validation.ValueAlias.UseSyntheticDefault = true;
                        }

                        continue;
                    }

                    var moduleId = Quote(validation.Target.ModuleId);
                    var suggestedName = validation.LocalName;
                    if (!string.IsNullOrEmpty(suggestedName) &&
                        targetBinder.ResolveExportCore(suggestedName, new HashSet<ExportLookupKey>()).Status ==
                            ExportLookupStatus.Found)
                    {
                        Report(
                            validation.Span,
                            2613,
                            $"Module '{moduleId}' has no default export. Did you mean to use 'import {{ {suggestedName} }} from {moduleId}' instead?");
                    }
                    else
                    {
                        Report(validation.Span, 1192, DiagnosticMessages.Format(1192, moduleId));
                    }

                    continue;
                }

                var quotedSpecifier = Quote(validation.Edge.Specifier);
                if (targetBinder.GetNamedExportNames().Count == 0 &&
                    targetBinder.ResolveExportCore("default", new HashSet<ExportLookupKey>()).Status == ExportLookupStatus.Found)
                {
                    Report(validation.Span, 2614, DiagnosticMessages.Format(2614, quotedSpecifier, validation.ImportedName));
                    continue;
                }

                if (targetBinder.FindLocalExportAlias(validation.ImportedName) is { } alias)
                {
                    Report(validation.Span, 2460, DiagnosticMessages.Format(2460, quotedSpecifier, validation.ImportedName, alias));
                }
                else if (targetBinder.DeclaresLocally(validation.ImportedName))
                {
                    Report(validation.Span, 2459, DiagnosticMessages.Format(2459, quotedSpecifier, validation.ImportedName));
                }
                else
                {
                    Report(validation.Span, 2305, DiagnosticMessages.Format(2305, quotedSpecifier, validation.ImportedName));
                }
            }
        }

        ValidateIsolatedAndVerbatimSyntax();
        foreach (var edge in _module.Edges.Values)
        {
            if (edge.Node is CallExpressionSyntax)
            {
                ValidateTypeScriptExtensionImport(edge, isTypeOnly: false, isEmittable: true);
            }
        }

        ValidateModuleCallInterop();

        if (_localExports is not null)
        {
            var verbatim = Context.Options.EffectiveVerbatimModuleSyntax;
            foreach (var directive in _localExports)
            {
                if (IsCyclicModuleAliasPosition(directive.Span.Start))
                {
                    continue;
                }

                if (!DeclaresLocally(directive.LocalName))
                {
                    Report(directive.Span, 2304, DiagnosticMessages.Format(2304, directive.LocalName));
                    continue;
                }

                if (_module.IsAmbientContext || directive.IsTypeOnly || !Context.Options.EffectiveIsolatedModules)
                {
                    continue;
                }

                var typeSymbol = _module.Types.GetValueOrDefault(directive.LocalName);
                var valueSymbol = _module.Values.GetValueOrDefault(directive.LocalName);
                if (typeSymbol is null && valueSymbol is null)
                {
                    continue;
                }

                var classification = valueSymbol is null
                    ? new AliasValueClassification(HasValueMeaning: false, HasTypeOnlyValueAlias: false)
                    : ClassifyLocalValueSymbol(valueSymbol, new HashSet<ModuleBinder>());
                var isType = !classification.HasValueMeaning;
                var typeOnlyAlias = classification.HasTypeOnlyValueAlias ||
                    valueSymbol is ImportedValueSymbol { IsTypeOnlyImport: true } or
                        NamespaceValueSymbol { IsTypeOnlyImport: true };
                if (!isType && !typeOnlyAlias)
                {
                    continue;
                }

                // Provenance: pinned typescript-go internal/checker/checker.go
                // checkAliasSymbol ExportSpecifier branch. With isolatedModules, a same-file
                // `import type` alias may be re-exported without `export type`; verbatim module
                // syntax always reports, using TS1205 for a type-only declaration and TS1448
                // when a type-only alias still has a value meaning.
                if (!verbatim && typeOnlyAlias)
                {
                    continue;
                }

                var flagName = verbatim
                    ? "verbatimModuleSyntax"
                    : "isolatedModules";
                if (isType)
                {
                    Report(directive.Span, 1205, DiagnosticMessages.Format(1205, flagName));
                }
                else
                {
                    Report(
                        directive.Span,
                        1448,
                        DiagnosticMessages.Format(1448, directive.LocalName, flagName));
                }
            }
        }

        if (_moduleExports is not null)
        {
            foreach (var directive in _moduleExports)
            {
                if (IsCyclicModuleAliasPosition(directive.Specifier.LocalName.Span.Start))
                {
                    continue;
                }

                var result = directive.Target.ResolveExportCore(directive.ImportedName, new HashSet<ExportLookupKey>());
                var canUseSyntheticDefault =
                    directive.ImportedName == "default" &&
                    !directive.IsTypeOnly &&
                    directive.Target.CanHaveSyntheticDefault();
                if (result.Status != ExportLookupStatus.Found && !canUseSyntheticDefault)
                {
                    Report(
                        directive.Specifier.LocalName.Span,
                        2305,
                        DiagnosticMessages.Format(2305, Quote(directive.ModuleSpecifier), directive.ImportedName));
                    continue;
                }

                if (!directive.IsTypeOnly &&
                    result.Binding is { } exportBinding &&
                    Context.Options.EffectiveIsolatedModules &&
                    (exportBinding.ValueSymbol is null ||
                     exportBinding.IsTypeOnly ||
                     exportBinding.ValueSymbol is ImportedValueSymbol { IsTypeOnlyImport: true }))
                {
                    var flagName = Context.Options.EffectiveVerbatimModuleSyntax
                        ? "verbatimModuleSyntax"
                        : "isolatedModules";
                    if (exportBinding.ValueSymbol is null)
                    {
                        Report(directive.Specifier.Span, 1205, DiagnosticMessages.Format(1205, flagName));
                    }
                    else
                    {
                        Report(
                            directive.Specifier.Span,
                            1448,
                            DiagnosticMessages.Format(1448, directive.ImportedName, flagName));
                    }
                }
            }
        }

        ValidateStarExportConflicts();
        if (_nestedNamespaceBinders is not null)
        {
            foreach (var nested in _nestedNamespaceBinders)
            {
                nested.ValidateBindings();
            }
        }
    }

    private void ValidateMergedNamespaceStaticMemberConflicts()
    {
        foreach (var pair in _module.Values)
        {
            var value = pair.Value;
            var classDeclaration = value.ClassDeclaration ??
                (value.DeclarationTypeSymbol as ClassSymbol)?.Declaration;
            var enumDeclarations = value.EnumDeclarations.Count > 0
                ? value.EnumDeclarations
                : value.DeclarationTypeSymbol is EnumSymbol enumSymbol
                    ? enumSymbol.AllDeclarations
                    : [];
            if (classDeclaration is null && enumDeclarations.Count == 0)
            {
                continue;
            }

            var namespaceBinders = new List<ModuleBinder>();
            if (_nestedNamespaceBindersByName is not null &&
                _nestedNamespaceBindersByName.TryGetValue(pair.Key, out var localNamespaceBinder))
            {
                namespaceBinders.Add(localNamespaceBinder);
            }

            foreach (var mergedNamespace in value.MergedNamespaceValues)
            {
                if (mergedNamespace.Type is ModuleNamespaceType mergedNamespaceType &&
                    !namespaceBinders.Contains(mergedNamespaceType.Target))
                {
                    namespaceBinders.Add(mergedNamespaceType.Target);
                }
            }

            if (namespaceBinders.Count == 0)
            {
                continue;
            }

            var staticMembers = new Dictionary<string, TextSpan>(StringComparer.Ordinal);
            if (classDeclaration is not null)
            {
                foreach (var member in classDeclaration.Members)
                {
                    switch (member)
                    {
                        case PropertyDeclarationSyntax property when
                            (property.Modifiers & SyntaxModifiers.Static) != 0:
                            staticMembers.TryAdd(ModuleGraph.Unquote(property.Name.Value), property.Name.Span);
                            break;
                        case MethodDeclarationSyntax method when
                            (method.Modifiers & SyntaxModifiers.Static) != 0:
                            staticMembers.TryAdd(ModuleGraph.Unquote(method.Name.Value), method.Name.Span);
                            break;
                        case GetAccessorDeclarationSyntax getter when
                            (getter.Modifiers & SyntaxModifiers.Static) != 0:
                            staticMembers.TryAdd(ModuleGraph.Unquote(getter.Name.Value), getter.Name.Span);
                            break;
                        case SetAccessorDeclarationSyntax setter when
                            (setter.Modifiers & SyntaxModifiers.Static) != 0:
                            staticMembers.TryAdd(ModuleGraph.Unquote(setter.Name.Value), setter.Name.Span);
                            break;
                    }
                }
            }

            foreach (var declaration in enumDeclarations)
            {
                foreach (var member in declaration.Members)
                {
                    staticMembers.TryAdd(ModuleGraph.Unquote(member.Name.Value), member.Name.Span);
                }
            }

            if (staticMembers.Count == 0)
            {
                continue;
            }

            foreach (var namespaceBinder in namespaceBinders)
            {
                if (!ReferenceEquals(namespaceBinder.Module.Source, _module.Source))
                {
                    continue;
                }

                foreach (var exportName in namespaceBinder.GetNamedExportNames())
                {
                    if (!staticMembers.TryGetValue(exportName, out var staticSpan))
                    {
                        continue;
                    }

                    var exportLookup = namespaceBinder.ResolveExportCore(
                        exportName,
                        new HashSet<ExportLookupKey>());
                    if (exportLookup.Status != ExportLookupStatus.Found ||
                        exportLookup.Binding is not { IsTypeOnly: false, ValueSymbol: { } exportValue })
                    {
                        continue;
                    }

                    var exportSpan = GetNamespaceExportNameSpan(exportValue);
                    var message = DiagnosticMessages.Format(2300, exportName);
                    _module.Diagnostics.ReportError(_module.Source, staticSpan, 2300, message);
                    _module.Diagnostics.ReportError(_module.Source, exportSpan, 2300, message);
                }
            }
        }
    }

    private static TextSpan GetNamespaceExportNameSpan(ValueSymbol symbol) =>
        symbol.VariableDeclaration?.Name.Span ??
        symbol.FunctionDeclaration?.Name.Span ??
        symbol.ClassDeclaration?.Name?.Span ??
        symbol.EnumDeclaration?.Name.Span ??
        symbol.Span;

    private void ValidateStarExportConflicts()
    {
        if (_starExports is null || _starExports.Count < 2)
        {
            return;
        }

        var firstExports = new Dictionary<string, StarExportOrigin>(StringComparer.Ordinal);
        foreach (var star in _starExports)
        {
            var targetNames = star.Target.GetNamedExportNames();
            for (var i = 0; i < targetNames.Count; i++)
            {
                var name = targetNames[i];
                if (IsExplicitlyExported(name))
                {
                    continue;
                }

                var current = star.Target.ResolveExportCore(name, new HashSet<ExportLookupKey>());
                if (current.Status != ExportLookupStatus.Found || current.Binding is not { } currentBinding)
                {
                    continue;
                }

                if (!firstExports.TryGetValue(name, out var first))
                {
                    firstExports[name] = new StarExportOrigin(star, currentBinding);
                    continue;
                }

                if (!SameExportBinding(first.Binding, currentBinding))
                {
                    Report(star.StatementSpan, 2308, DiagnosticMessages.Format(2308, first.Star.RawSpecifier, name));
                }
            }
        }
    }

    private bool IsExplicitlyExported(string name)
    {
        if (_directExports?.ContainsKey(name) == true)
        {
            return true;
        }

        if (_localExports is not null)
        {
            for (var i = 0; i < _localExports.Count; i++)
            {
                if (_localExports[i].ExportedName == name)
                {
                    return true;
                }
            }
        }

        if (_moduleExports is not null)
        {
            for (var i = 0; i < _moduleExports.Count; i++)
            {
                if (_moduleExports[i].ExportedName == name)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool SameExportBinding(ExportBinding left, ExportBinding right)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // extendExportSymbols compares resolveSymbol results. Syntactic re-export wrappers
        // (including type-only star wrappers and local import aliases) must not make the same
        // declaration look like two conflicting exports.
        var leftType = ResolveCanonicalExportTypeSymbol(left.TypeSymbol, new HashSet<TypeSymbol>(ReferenceEqualityComparer.Instance));
        var rightType = ResolveCanonicalExportTypeSymbol(right.TypeSymbol, new HashSet<TypeSymbol>(ReferenceEqualityComparer.Instance));
        if (!ReferenceEquals(leftType, rightType))
        {
            return false;
        }

        return SameCanonicalExportValueSymbol(
            ResolveCanonicalExportValueSymbol(left.ValueSymbol, new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance)),
            ResolveCanonicalExportValueSymbol(right.ValueSymbol, new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance)));
    }

    private static TypeSymbol? ResolveCanonicalExportTypeSymbol(
        TypeSymbol? symbol,
        HashSet<TypeSymbol> active)
    {
        while (symbol is ImportedTypeSymbol imported && active.Add(imported))
        {
            var result = imported.LookupTarget();
            if (result.Status != ExportLookupStatus.Found || result.Binding is not { } binding)
            {
                return symbol;
            }

            if (binding.TypeSymbol is null)
            {
                return null;
            }

            if (ReferenceEquals(binding.TypeSymbol, symbol))
            {
                return symbol;
            }

            symbol = binding.TypeSymbol;
        }

        return symbol;
    }

    private ValueSymbol? ResolveCanonicalExportValueSymbol(
        ValueSymbol? symbol,
        HashSet<ValueSymbol> active)
    {
        while (symbol is ImportedValueSymbol imported && active.Add(imported))
        {
            if (imported.Target is null)
            {
                return symbol;
            }

            var result = Context.LookupExport(imported.Target, imported.ExportName);
            if (result.Status != ExportLookupStatus.Found || result.Binding is not { } binding)
            {
                return symbol;
            }

            if (binding.ValueSymbol is null)
            {
                return null;
            }

            if (ReferenceEquals(binding.ValueSymbol, symbol))
            {
                return symbol;
            }

            symbol = binding.ValueSymbol;
        }

        return symbol;
    }

    private static bool SameCanonicalExportValueSymbol(ValueSymbol? left, ValueSymbol? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is NamespaceValueSymbol leftNamespace &&
            right is NamespaceValueSymbol rightNamespace &&
            leftNamespace.Target is not null &&
            rightNamespace.Target is not null)
        {
            return ReferenceEquals(leftNamespace.Target, rightNamespace.Target);
        }

        return false;
    }

    private static void CollectBoundIdentifierNames(NameSyntax name, List<IdentifierNameSyntax> names)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                if (!string.IsNullOrEmpty(identifier.Value))
                {
                    names.Add(identifier);
                }

                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    CollectBoundIdentifierNames(element.Name, names);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (DeclaredBindingPattern.IsOmittedArrayElement(element))
                    {
                        continue;
                    }

                    CollectBoundIdentifierNames(element.Name, names);
                }

                break;
        }
    }

    internal ExportLookupResult ResolveExportCore(string exportName, HashSet<ExportLookupKey> active)
    {
        var key = new ExportLookupKey(this, exportName);
        if (!active.Add(key))
        {
            return ExportLookupResult.Circular;
        }

        try
        {
            if (_directExports is not null && _directExports.TryGetValue(exportName, out var direct))
            {
                return new ExportLookupResult(ExportLookupStatus.Found, direct);
            }

            if (_localExports is not null)
            {
                foreach (var local in _localExports)
                {
                    if (local.ExportedName != exportName)
                    {
                        continue;
                    }

                    var typeSymbol = _module.Types.GetValueOrDefault(local.LocalName);
                    var valueSymbol = _module.Values.GetValueOrDefault(local.LocalName);
                    if (typeSymbol is not null || valueSymbol is not null)
                    {
                        return new ExportLookupResult(
                            ExportLookupStatus.Found,
                            new ExportBinding(this, typeSymbol, valueSymbol, local.IsTypeOnly));
                    }
                }
            }

            if (_moduleExports is not null)
            {
                foreach (var moduleExport in _moduleExports)
                {
                    if (moduleExport.ExportedName != exportName)
                    {
                        continue;
                    }

                    var result = moduleExport.Target.ResolveExportCore(moduleExport.ImportedName, active);
                    if (result.Status == ExportLookupStatus.NotFound &&
                        moduleExport.ImportedName == "default" &&
                        !moduleExport.IsTypeOnly &&
                        moduleExport.Target.CanHaveSyntheticDefault())
                    {
                        var synthetic = new ValueSymbol("default", moduleExport.Specifier.Span)
                        {
                            Type = new ModuleNamespaceType(
                                moduleExport.Target,
                                isTypeOnlyImport: false),
                            IsTypeResolved = true,
                        };
                        return new ExportLookupResult(
                            ExportLookupStatus.Found,
                            new ExportBinding(this, typeSymbol: null, synthetic, isTypeOnly: false));
                    }
                    if (result.Status == ExportLookupStatus.Found &&
                        result.Binding is not null &&
                        ShouldWrapNodeCjsDefaultForReExport(moduleExport))
                    {
                        // Re-exporting default from a CommonJS module into an ESM node16+ module
                        // preserves the CJS namespace wrapper seen by downstream ESM importers.
                        var wrapper = new ValueSymbol("default", moduleExport.Specifier.Span)
                        {
                            Type = new ModuleNamespaceType(moduleExport.Target, isTypeOnlyImport: false),
                            IsTypeResolved = true,
                        };
                        return new ExportLookupResult(
                            ExportLookupStatus.Found,
                            new ExportBinding(this, typeSymbol: null, wrapper, moduleExport.IsTypeOnly));
                    }

                    if (result.Status == ExportLookupStatus.Found && result.Binding is { } binding && moduleExport.IsTypeOnly)
                    {
                        return new ExportLookupResult(
                            ExportLookupStatus.Found,
                            new ExportBinding(binding.Owner, binding.TypeSymbol, binding.ValueSymbol, isTypeOnly: true));
                    }

                    return result;
                }
            }

            if (_mergedNamespaceBinders is not null)
            {
                foreach (var mergedNamespace in _mergedNamespaceBinders)
                {
                    var result = mergedNamespace.ResolveExportCore(exportName, active);
                    if (result.Status != ExportLookupStatus.NotFound)
                    {
                        return result;
                    }
                }
            }

            if (_exportEqualsUnknown)
            {
                var unknownBindings = UnknownExportBindings;
                if (!unknownBindings.TryGetValue(exportName, out var unknown))
                {
                    var anyType = new AnyTypeSymbol(exportName, _module.Syntax.Span);
                    var anyValue = new ValueSymbol(exportName, _module.Syntax.Span)
                    {
                        Type = PrimitiveType.Any,
                        IsTypeResolved = true,
                    };
                    unknown = new ExportBinding(this, anyType, anyValue, isTypeOnly: false);
                    unknownBindings[exportName] = unknown;
                }

                return new ExportLookupResult(ExportLookupStatus.Found, unknown);
            }

            if (exportName == "default")
            {
                return ExportLookupResult.NotFound;
            }

            var starMatch = default(ExportLookupResult);
            var hasStarMatch = false;
            var starMatchIsTypeOnly = false;
            var sawCycle = false;
            if (_starExports is not null)
            {
                foreach (var star in _starExports)
                {
                    var result = star.Target.ResolveExportCore(exportName, active);
                    if (result.Status == ExportLookupStatus.Found && result.Binding is { } starBinding)
                    {
                        var isTypeOnly = star.IsTypeOnly || starBinding.IsTypeOnly;
                        if (isTypeOnly && !starBinding.IsTypeOnly)
                        {
                            result = new ExportLookupResult(
                                ExportLookupStatus.Found,
                                new ExportBinding(starBinding.Owner, starBinding.TypeSymbol, starBinding.ValueSymbol, isTypeOnly: true));
                        }

                        if (!hasStarMatch)
                        {
                            starMatch = result;
                            hasStarMatch = true;
                            starMatchIsTypeOnly = isTypeOnly;
                        }
                        else if (starMatchIsTypeOnly && !isTypeOnly)
                        {
                            // Provenance: pinned typescript-go internal/checker/checker.go
                            // getExportsOfModuleWorker removes names reached through any non-type-only
                            // export star from typeOnlyExportStarMap, independent of declaration order.
                            starMatchIsTypeOnly = false;
                            if (starMatch.Binding is { } matched)
                            {
                                starMatch = new ExportLookupResult(
                                    ExportLookupStatus.Found,
                                    new ExportBinding(matched.Owner, matched.TypeSymbol, matched.ValueSymbol, isTypeOnly: false));
                            }
                        }
                    }
                    else if (result.Status == ExportLookupStatus.Circular)
                    {
                        sawCycle = true;
                    }
                }
            }

            if (hasStarMatch)
            {
                return starMatch;
            }

            return sawCycle ? ExportLookupResult.Circular : ExportLookupResult.NotFound;
        }
        finally
        {
            active.Remove(key);
        }
    }

    /// <summary>
    /// Returns the syntactically non-type-only export specifiers whose resolved bindings
    /// carry a runtime value. Unresolved identities remain present so emitter behavior stays
    /// conservative when diagnostics prevent complete linking.
    /// </summary>
    internal IReadOnlySet<ExportSpecifierSyntax> GetRuntimeValueExportSpecifiers()
    {
        HashSet<ExportSpecifierSyntax>? runtimeSpecifiers = null;
        var statements = _module.Syntax.Statements;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            if (statement is not ExportDeclarationSyntax exportDeclaration || exportDeclaration.IsTypeOnly)
            {
                continue;
            }

            var namedExports = exportDeclaration.NamedExports;
            for (var namedIndex = 0; namedIndex < namedExports.Count; namedIndex++)
            {
                var specifier = namedExports[namedIndex];
                if (!specifier.IsTypeOnly)
                {
                    (runtimeSpecifiers ??= []).Add(specifier);
                }
            }
        }

        if (runtimeSpecifiers is null)
        {
            return EmptyRuntimeValueExportSpecifiers;
        }

        if (_localExports is not null)
        {
            foreach (var directive in _localExports)
            {
                if (directive.IsTypeOnly)
                {
                    runtimeSpecifiers.Remove(directive.Specifier);
                    continue;
                }

                var typeSymbol = _module.Types.GetValueOrDefault(directive.LocalName);
                var valueSymbol = _module.Values.GetValueOrDefault(directive.LocalName);
                if (typeSymbol is null && valueSymbol is null)
                {
                    continue;
                }

                var binding = new ExportBinding(this, typeSymbol, valueSymbol, directive.IsTypeOnly);
                if (!Context.IsRuntimeValueExport(binding))
                {
                    runtimeSpecifiers.Remove(directive.Specifier);
                }
            }
        }

        if (_moduleExports is not null)
        {
            foreach (var directive in _moduleExports)
            {
                if (directive.IsTypeOnly)
                {
                    runtimeSpecifiers.Remove(directive.Specifier);
                    continue;
                }

                var lookup = Context.LookupExport(directive.Target, directive.ImportedName);
                if (lookup.Status == ExportLookupStatus.Found &&
                    lookup.Binding is { } binding &&
                    !Context.IsRuntimeValueExport(binding))
                {
                    runtimeSpecifiers.Remove(directive.Specifier);
                }
            }
        }

        return runtimeSpecifiers;
    }

    internal IReadOnlyList<string> GetNamedExportNames()
    {
        var names = new List<string>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var visitedModules = new HashSet<ModuleBinder>(ReferenceEqualityComparer.Instance);
        CollectExportedNames(this, names, seenNames, visitedModules);
        return names;
    }

    internal void AddMergedNamespaceBinder(ModuleBinder binder)
    {
        if (!ReferenceEquals(binder, this) &&
            (_mergedNamespaceBinders is null || !_mergedNamespaceBinders.Contains(binder)))
        {
            MergedNamespaceBinders.Add(binder);
        }
    }

    internal bool DeclaresLocally(string name)
    {
        if (_module.Types.ContainsKey(name) || _module.Values.ContainsKey(name))
        {
            return true;
        }

        if (_mergedNamespaceBinders is not null)
        {
            foreach (var merged in _mergedNamespaceBinders)
            {
                if (merged.DeclaresLocally(name))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void CollectExportedNames(
        ModuleBinder binder,
        List<string> names,
        HashSet<string> seenNames,
        HashSet<ModuleBinder> visitedModules)
    {
        if (!visitedModules.Add(binder))
        {
            return;
        }

        if (binder._directExports is not null)
        {
            foreach (var name in binder._directExports.Keys)
            {
                AddName(name);
            }
        }

        if (binder._localExports is not null)
        {
            foreach (var local in binder._localExports)
            {
                AddName(local.ExportedName);
            }
        }

        if (binder._moduleExports is not null)
        {
            foreach (var moduleExport in binder._moduleExports)
            {
                AddName(moduleExport.ExportedName);
            }
        }

        if (binder._mergedNamespaceBinders is not null)
        {
            foreach (var mergedNamespace in binder._mergedNamespaceBinders)
            {
                CollectExportedNames(mergedNamespace, names, seenNames, visitedModules);
            }
        }

        if (binder._starExports is not null)
        {
            foreach (var star in binder._starExports)
            {
                CollectExportedNames(star.Target, names, seenNames, visitedModules);
            }
        }

        void AddName(string name)
        {
            if (name != "default" && seenNames.Add(name))
            {
                names.Add(name);
            }
        }
    }

    private string? FindLocalExportAlias(string localName)
    {
        if (_localExports is not null)
        {
            foreach (var directive in _localExports)
            {
                if (directive.LocalName == localName && directive.ExportedName != localName)
                {
                    return directive.ExportedName;
                }
            }
        }

        return null;
    }

    private bool ShouldUseGlobalFallbackForImportedType(ModuleBinder? targetBinder, string importedName, string localName)
    {
        if (targetBinder is null || Context.Libraries?.TryGetValue(localName, out _) != true)
        {
            return false;
        }

        var result = targetBinder.ResolveExportCore(importedName, new HashSet<ExportLookupKey>());
        if (result.Status != ExportLookupStatus.Found || result.Binding is not { } binding)
        {
            return false;
        }

        if (binding.ValueSymbol is null)
        {
            return true;
        }

        return binding.TypeSymbol is null &&
               binding.ValueSymbol.Type is not ModuleNamespaceType &&
               IsTypeOnlyNamespaceExport(targetBinder.Module, importedName);
    }

    private bool ShouldExposeTypeOnlyNamespaceValue(ModuleBinder? targetBinder, string importedName, string localName)
    {
        if (targetBinder is null || Context.Libraries?.TryGetValue(localName, out _) != true)
        {
            return false;
        }

        var result = targetBinder.ResolveExportCore(importedName, new HashSet<ExportLookupKey>());
        return result.Status == ExportLookupStatus.Found &&
               result.Binding is { TypeSymbol: null, ValueSymbol: { Type: ModuleNamespaceType } } &&
               IsTypeOnlyNamespaceExport(targetBinder.Module, importedName);
    }

    private ImportedValueSymbol BindAlias(
        string localName,
        TextSpan span,
        string importedName,
        bool isTypeOnly,
        ModuleBinder? target,
        bool registerValue = true)
    {
        var typeSymbol = new ImportedTypeSymbol(this, target, importedName, localName, span, isTypeOnly);
        var valueSymbol = new ImportedValueSymbol(this, target, importedName, localName, span, isTypeOnly);
        if (registerValue)
        {
            RegisterImportedAlias(typeSymbol, valueSymbol);
        }
        else
        {
            RegisterImportedType(typeSymbol);
        }

        return valueSymbol;
    }

    internal bool CanHaveSyntheticDefault()
    {
        if (_module.IsDeclarationFile)
        {
            if (_module.IsEsmFormat)
            {
                return false;
            }

            return ResolveExportCore("__esModule", new HashSet<ExportLookupKey>()).Status != ExportLookupStatus.Found;
        }

        if (ModuleFormatHelpers.IsNodeModuleKind(Context.Options.Module) &&
            _module.ImpliedNodeFormat == ModuleFormat.CommonJs &&
            _module.Syntax.IsExternalModule)
        {
            return true;
        }

        var statements = _module.Syntax.Statements;
        for (var i = 0; i < statements.Count; i++)
        {
            if (statements[i] is ExportAssignmentSyntax { IsExportEquals: true })
            {
                return true;
            }
        }

        return false;
    }

    private void BindMissingModuleImports(ImportDeclarationSyntax import)
    {
        if (import.DefaultImport is { } defaultImport)
        {
            BindErrorBinding(defaultImport.Value, defaultImport.Span, import.IsTypeOnly);
        }

        var namedImports = import.NamedImports;
        for (var i = 0; i < namedImports.Count; i++)
        {
            var specifier = namedImports[i];
            BindErrorBinding(specifier.LocalName.Value, specifier.LocalName.Span, import.IsTypeOnly || specifier.IsTypeOnly);
        }

        if (import.NamespaceImport is { } namespaceImport)
        {
            var symbol = new NamespaceValueSymbol(null, namespaceImport.Value, namespaceImport.Span, import.IsTypeOnly)
            {
                Type = ErrorType.Instance,
                IsTypeResolved = true,
            };
            RegisterImportedValue(symbol);
        }
    }

    private void BindErrorBinding(string localName, TextSpan span, bool isTypeOnly)
    {
        RegisterImportedAlias(
            new ErrorTypeSymbol(localName, span),
            new ImportedValueSymbol(this, null, localName, localName, span, isTypeOnly)
            {
                Type = ErrorType.Instance,
                IsTypeResolved = true,
                Issue = ImportedValueIssue.Missing,
            });
    }

    private void RegisterType(TypeSymbol symbol, TextSpan span)
    {
        var isExported = IsExportedTypeSymbol(symbol);
        ExportBinding? existingExport = null;
        _directExports?.TryGetValue(symbol.Name, out existingExport);
        var existingExportedType = existingExport?.TypeSymbol;
        if (_module.Types.TryGetValue(symbol.Name, out var existing))
        {
            var existingFlags = SymbolFlagsAdapter.GetFlags(existing);
            var incomingFlags = SymbolFlagsAdapter.GetFlags(symbol);
            var existingLocalWasExported =
                (existingExportedType is not null && ReferenceEquals(existingExportedType, existing)) ||
                IsExportedTypeSymbol(existing);
            var mixedVisibility = existingLocalWasExported != isExported;
            // Provenance: pinned typescript-go internal/binder/binder.go declareModuleMember
            // splits default-exported declarations from the local symbol; intersecting spaces
            // are diagnosed by internal/checker/checker.go checkExportsOnMergedDeclarations
            // rather than as a binder duplicate.
            var defaultExportConflict =
                IsDefaultExportedTypeSymbol(existing) || IsDefaultExportedTypeSymbol(symbol);
            if (SymbolFlagsAdapter.CanMerge(existingFlags, incomingFlags))
            {
                if (mixedVisibility)
                {
                    // Provenance: pinned typescript-go internal/binder/binder.go declareModuleMember
                    // and internal/checker/checker.go checkExportsOnMergedDeclarations. Exported
                    // and local declarations occupy separate tables; mixing them is diagnosed as
                    // TS2395. The local binding remains the first declaration and an exported
                    // incoming declaration is added by AddDeclarationExport at the call site.
                    if (!defaultExportConflict)
                    {
                        ReportTypeConflict(existing, symbol, span, existingFlags, incomingFlags, 2395);
                    }

                    if (isExported)
                    {
                        foreach (var declaration in GetTypeDeclarations(symbol))
                        {
                            ConflictingDeclarationTypes[declaration] = symbol;
                        }
                    }
                    else
                    {
                        SuppressTypeValues(symbol);
                    }

                    return;
                }

                if (existing is EnumSymbol existingEnum && symbol is EnumSymbol incomingEnum)
                {
                    existingEnum.AddMergedDeclaration(incomingEnum.Declaration);
                    return;
                }

                if (existing is ClassSymbol existingClass && symbol is InterfaceSymbol incomingInterface)
                {
                    existingClass.AddMergedInterface(incomingInterface.Declaration, incomingInterface.Resolver);
                    return;
                }

                if (existing is InterfaceSymbol existingInterface && symbol is ClassSymbol incomingClass)
                {
                    foreach (var (declaration, resolver) in existingInterface.AllDeclarations)
                    {
                        incomingClass.AddMergedInterface(declaration, resolver, precedesClass: true);
                    }

                    ReplaceRegisteredType(existing, incomingClass);
                    return;
                }

                if (existing is InterfaceSymbol existingInterfaceSame && symbol is InterfaceSymbol incomingInterfaceSame)
                {
                    existingInterfaceSame.AddMergedDeclaration(incomingInterfaceSame.Declaration, incomingInterfaceSame.Resolver);
                    return;
                }
            }

            if (!defaultExportConflict)
            {
                var conflictCode = mixedVisibility
                    ? existingLocalWasExported
                        ? 2395
                        : NamespaceTypeConflictReporter.GetLocalExportConflictCode(existingFlags)
                    : (int?)null;
                ReportTypeConflict(existing, symbol, span, existingFlags, incomingFlags, conflictCode);
            }

            // Provenance: pinned typescript-go internal/binder/binder.go declareSymbolEx retains
            // the original table symbol and leaves the conflicting declaration unregistered in
            // the local table. Preserve an existing value; a fresh exported value is allowed only
            // when it fills an otherwise empty export table.
            var allowExportedValue = isExported && existingExportedType is null;
            foreach (var declaration in GetTypeDeclarations(symbol))
            {
                if (allowExportedValue)
                {
                    ExportableTypeConflictSymbols.Add(declaration);
                    ConflictingDeclarationTypes[declaration] = symbol;
                }
                else
                {
                    SuppressedValueDeclarations.Add(declaration);
                }
            }

            return;
        }

        _module.Types[symbol.Name] = symbol;

        static bool IsDefaultExportedTypeSymbol(TypeSymbol candidate) => candidate switch
        {
            InterfaceSymbol interfaceSymbol => IsDefaultExport(interfaceSymbol.Declaration.Modifiers),
            TypeAliasSymbol typeAliasSymbol => IsDefaultExport(typeAliasSymbol.Declaration.Modifiers),
            ClassSymbol classSymbol => IsDefaultExport(classSymbol.Declaration.Modifiers),
            EnumSymbol enumSymbol => IsDefaultExport(enumSymbol.Declaration.Modifiers),
            _ => false,
        };
    }

    private bool IsExportedTypeSymbol(TypeSymbol symbol) => symbol switch
    {
        InterfaceSymbol interfaceSymbol =>
            IsExported(interfaceSymbol.Declaration.Modifiers) || _module.IsImplicitlyExported(interfaceSymbol.Declaration),
        TypeAliasSymbol typeAliasSymbol =>
            IsExported(typeAliasSymbol.Declaration.Modifiers) || _module.IsImplicitlyExported(typeAliasSymbol.Declaration),
        ClassSymbol classSymbol =>
            IsExported(classSymbol.Declaration.Modifiers) || _module.IsImplicitlyExported(classSymbol.Declaration),
        EnumSymbol enumSymbol =>
            IsExported(enumSymbol.Declaration.Modifiers) || _module.IsImplicitlyExported(enumSymbol.Declaration),
        _ => false,
    };

    private void SuppressTypeValues(TypeSymbol symbol)
    {
        foreach (var declaration in GetTypeDeclarations(symbol))
        {
            SuppressedValueDeclarations.Add(declaration);
        }
    }

    private void ReplaceRegisteredType(TypeSymbol existing, TypeSymbol replacement)
    {
        _module.Types[replacement.Name] = replacement;
        if (_directExports is not null &&
            _directExports.TryGetValue(replacement.Name, out var exportBinding) &&
            ReferenceEquals(exportBinding.TypeSymbol, existing))
        {
            _directExports[replacement.Name] = new ExportBinding(
                exportBinding.Owner,
                replacement,
                exportBinding.ValueSymbol,
                exportBinding.IsTypeOnly);
        }
    }

    private void ReportTypeConflict(
        TypeSymbol existing,
        TypeSymbol incoming,
        TextSpan incomingSpan,
        SymbolFlags existingFlags,
        SymbolFlags incomingFlags,
        int? codeOverride = null)
    {
        var code = codeOverride ?? NamespaceTypeConflictReporter.GetConflictCode(existingFlags, incomingFlags);
        NamespaceTypeConflictReporter.ReportConflict(
            _module.Diagnostics,
            _module.Source,
            existing,
            incoming,
            incomingSpan,
            code);
    }

    private static IEnumerable<SyntaxNode> GetTypeDeclarations(TypeSymbol symbol) => symbol switch
    {
        InterfaceSymbol interfaceSymbol => interfaceSymbol.AllDeclarations.Select(static declaration => (SyntaxNode)declaration.Declaration),
        ClassSymbol classSymbol => [classSymbol.Declaration, .. classSymbol.MergedInterfaceDeclarations],
        EnumSymbol enumSymbol => enumSymbol.AllDeclarations,
        TypeAliasSymbol aliasSymbol => [aliasSymbol.Declaration],
        _ => [],
    };

    internal void MergeAugmentedModule(
        IReadOnlyList<StatementSyntax> statements,
        ModuleBinder augmentationOrigin)
    {
        var augmentationResolver = augmentationOrigin.Module.Checker.Resolver;

        // Declarations inside a module augmentation block resolve against the containing
        // augmentation file's scope plus the declarations merged into the target module.
        // A private namespace scope is attached to each declaration so ResolveInterfaceMembers
        // and ResolveClassMembers push the merged target symbols while resolving member types
        // (for example, `interface Foo { self: Foo }` resolves `Foo` to the augmented symbol).
        var scopeName = "\0augmentation:" + System.Threading.Interlocked.Increment(ref s_augmentationScopeSequence);
        var scope = augmentationResolver.GetOrCreateNamespace(scopeName);
        var scopeTypes = new Dictionary<string, TypeSymbol>(StringComparer.Ordinal);
        var scopeValues = new Dictionary<string, ValueSymbol>(StringComparer.Ordinal);
        var hasExportDeclarations = SourceModule.HasTopLevelExportDeclarations(statements);

        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            switch (statement)
            {
                case ExportDeclarationSyntax or ExportAssignmentSyntax:
                    augmentationOrigin.Module.Diagnostics.ReportError(
                        augmentationOrigin.Module.Source,
                        statement.Span,
                        2666,
                        DiagnosticMessages.Format(2666));
                    break;
                case ImportDeclarationSyntax:
                    augmentationOrigin.Module.Diagnostics.ReportError(
                        augmentationOrigin.Module.Source,
                        statement.Span,
                        2667,
                        DiagnosticMessages.Format(2667));
                    break;
                case ImportEqualsDeclarationSyntax externalImportEquals
                    when externalImportEquals.ModuleReference is ExternalModuleReferenceSyntax:
                    augmentationOrigin.Module.Diagnostics.ReportError(
                        augmentationOrigin.Module.Source,
                        statement.Span,
                        2667,
                        DiagnosticMessages.Format(2667));
                    break;
                case ImportEqualsDeclarationSyntax internalImportEquals
                    when internalImportEquals.ModuleReference is NameSyntax entityName:
                    // Provenance: pinned typescript-go internal/checker/checker.go
                    // isInternalModuleImportEqualsDeclaration permits internal import aliases
                    // inside module augmentations; retain them in the augmentation's private scope.
                    BindAugmentedEntityImportEquals(
                        internalImportEquals,
                        entityName,
                        augmentationOrigin,
                        augmentationResolver,
                        scopeName,
                        scopeTypes,
                        scopeValues);
                    break;
                case InterfaceDeclarationSyntax declaration:
                    var name = declaration.Name.Value;
                    var declarationIsExported = IsExported(declaration.Modifiers) || !hasExportDeclarations;
                    var declarationSymbol = new InterfaceSymbol(declaration, augmentationResolver);
                    scopeTypes[name] = declarationIsExported
                        ? MergeAugmentedInterface(name, declaration, augmentationResolver)
                        : declarationSymbol;
                    if (declarationIsExported && FindExportValueSymbol(name) is { } valueSymbol)
                    {
                        scopeValues[name] = valueSymbol;
                    }

                    augmentationResolver.RegisterNamespaceMember(
                        [scopeName],
                        declarationSymbol,
                        null);
                    break;
                case ModuleDeclarationSyntax { Keyword: not SyntaxKind.GlobalKeyword, Name: IdentifierNameSyntax namespaceName } moduleDeclaration
                    when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleDeclaration) is { } namespaceBlock:
                    if (IsExported(moduleDeclaration.Modifiers) || !hasExportDeclarations)
                    {
                        MergeAugmentedNamespace(namespaceName.Value, namespaceBlock, augmentationOrigin);
                    }

                    break;
            }
        }

        foreach (var pair in scopeTypes)
        {
            scope.Types[pair.Key] = pair.Value;
        }

        foreach (var pair in scopeValues)
        {
            scope.Values[pair.Key] = pair.Value;
        }
    }

    private void BindAugmentedEntityImportEquals(
        ImportEqualsDeclarationSyntax importEquals,
        NameSyntax entityName,
        ModuleBinder augmentationOrigin,
        TypeResolver augmentationResolver,
        string scopeName,
        Dictionary<string, TypeSymbol> scopeTypes,
        Dictionary<string, ValueSymbol> scopeValues)
    {
        var parts = new List<(string Name, TextSpan Span)>();
        CollectEntityNameParts(entityName, parts);
        if (parts.Count == 0)
        {
            return;
        }

        var root = parts[0];
        ModuleBinder? currentBinder = null;
        ValueSymbol? rootValue = null;
        if (augmentationOrigin._module.Values.TryGetValue(root.Name, out rootValue) && rootValue is not null)
        {
            currentBinder = ResolveNamespaceTarget(augmentationOrigin, rootValue);
        }

        currentBinder ??= augmentationOrigin.TryResolveOuterNamespaceTargetBinder(root.Name);
        if (currentBinder is null)
        {
            return;
        }

        var isTypeOnly = importEquals.IsTypeOnly ||
            rootValue is NamespaceValueSymbol { IsTypeOnlyImport: true } or ImportedValueSymbol { IsTypeOnlyImport: true };
        if (parts.Count == 1)
        {
            var namespaceSymbol = new NamespaceValueSymbol(
                currentBinder,
                importEquals.Name.Value,
                importEquals.Name.Span,
                isTypeOnly)
            {
                Type = new ModuleNamespaceType(currentBinder, isTypeOnly),
                IsTypeResolved = true,
            };
            scopeValues[namespaceSymbol.Name] = namespaceSymbol;
            augmentationResolver.RegisterNamespaceMember([scopeName], null, namespaceSymbol);
            return;
        }

        for (var i = 1; i < parts.Count - 1; i++)
        {
            var lookup = augmentationOrigin.Context.LookupExport(currentBinder, parts[i].Name);
            if (lookup.Status != ExportLookupStatus.Found ||
                lookup.Binding is not { ValueSymbol: { } namespaceValue } ||
                ResolveNamespaceTarget(lookup.Binding.Owner, namespaceValue) is not { } nestedBinder)
            {
                return;
            }

            currentBinder = nestedBinder;
        }

        var targetPart = parts[^1];
        var typeAlias = new ImportedTypeSymbol(
            augmentationOrigin,
            currentBinder,
            targetPart.Name,
            importEquals.Name.Value,
            importEquals.Name.Span,
            isTypeOnly);
        var valueAlias = new ImportedValueSymbol(
            augmentationOrigin,
            currentBinder,
            targetPart.Name,
            importEquals.Name.Value,
            importEquals.Name.Span,
            isTypeOnly);
        scopeTypes[typeAlias.Name] = typeAlias;
        scopeValues[valueAlias.Name] = valueAlias;
        augmentationResolver.RegisterNamespaceMember([scopeName], typeAlias, valueAlias);
    }

    private TypeSymbol MergeAugmentedInterface(
        string name,
        InterfaceDeclarationSyntax declaration,
        TypeResolver augmentationResolver)
    {
        // Mirror the pinned checker's module augmentation merge: an augmentation of a symbol
        // that reaches the target module through `export *` merges into the resolved export
        // symbol rather than shadowing it with a new direct export.
        var lookup = ResolveExportCore(name, new HashSet<ExportLookupKey>());
        if (lookup.Status == ExportLookupStatus.Found && lookup.Binding is { } binding)
        {
            switch (binding.TypeSymbol)
            {
                case InterfaceSymbol interfaceSymbol:
                    interfaceSymbol.AddMergedDeclaration(declaration, augmentationResolver);
                    return interfaceSymbol;
                case ClassSymbol classSymbol:
                    classSymbol.AddMergedInterface(declaration, augmentationResolver);
                    return classSymbol;
                case { } existingType:
                    return existingType;
                default:
                    var createdForValue = new InterfaceSymbol(declaration, augmentationResolver);
                    if (ReferenceEquals(binding.Owner, this) &&
                        _directExports is not null &&
                        _directExports.TryGetValue(name, out var direct))
                    {
                        _directExports[name] = new ExportBinding(direct.Owner, createdForValue, direct.ValueSymbol, direct.IsTypeOnly);
                        _module.Types[name] = createdForValue;
                    }

                    return createdForValue;
            }
        }

        if (_module.Types.TryGetValue(name, out var existing))
        {
            switch (existing)
            {
                case InterfaceSymbol interfaceSymbol:
                    interfaceSymbol.AddMergedDeclaration(declaration, augmentationResolver);
                    break;
                case ClassSymbol classSymbol:
                    classSymbol.AddMergedInterface(declaration, augmentationResolver);
                    break;
            }

            return existing;
        }

        var symbol = new InterfaceSymbol(declaration, augmentationResolver);
        _module.Types[name] = symbol;
        AddDirectExport(name, symbol, valueSymbol: null);
        return symbol;
    }

    private ValueSymbol? FindExportValueSymbol(string name)
    {
        var lookup = ResolveExportCore(name, new HashSet<ExportLookupKey>());
        if (lookup.Status == ExportLookupStatus.Found && lookup.Binding?.ValueSymbol is { } valueSymbol)
        {
            return valueSymbol;
        }

        return _module.Values.GetValueOrDefault(name);
    }

    private void MergeAugmentedNamespace(
        string name,
        ModuleBlockSyntax block,
        ModuleBinder augmentationOrigin)
    {
        var augmentationBinder = CreateAugmentationNamespaceBinder(name, block, augmentationOrigin);
        if (ResolveNamespaceTargetBinder(name) is { } targetBinder)
        {
            targetBinder.AddMergedNamespaceBinder(augmentationBinder);
            return;
        }

        NestedNamespaceBindersByName[name] = augmentationBinder;
        var namespaceValue = new ValueSymbol(name, block.Span)
        {
            Type = new ModuleNamespaceType(augmentationBinder, isTypeOnlyImport: false),
            IsTypeResolved = true,
        };
        NamespaceSymbolsByName[name] = namespaceValue;
        NamespaceValueSymbols.Add(namespaceValue);
        RegisterValue(namespaceValue);
        AddDirectExport(name, typeSymbol: null, valueSymbol: _module.Values.GetValueOrDefault(name) ?? namespaceValue);
    }

    private ModuleBinder? ResolveNamespaceTargetBinder(string name)
    {
        if (_nestedNamespaceBindersByName is not null &&
            _nestedNamespaceBindersByName.TryGetValue(name, out var nested))
        {
            return nested;
        }

        var lookup = ResolveExportCore(name, new HashSet<ExportLookupKey>());
        if (lookup.Status == ExportLookupStatus.Found &&
            lookup.Binding is { ValueSymbol: { } exportValue } &&
            ResolveNamespaceTarget(lookup.Binding.Owner, exportValue) is { } exportNamespace)
        {
            return exportNamespace;
        }

        if (_module.Values.TryGetValue(name, out var localValue) &&
            ResolveNamespaceTarget(this, localValue) is { } localNamespace)
        {
            return localNamespace;
        }

        return null;
    }

    private static ModuleBinder? ResolveNamespaceTarget(ModuleBinder owner, ValueSymbol value)
    {
        owner.Module.Checker.ResolveValueSymbolType(value, topLevel: false);
        return value.Type is ModuleNamespaceType namespaceType ? namespaceType.Target : null;
    }

    private ModuleBinder CreateAugmentationNamespaceBinder(
        string name,
        ModuleBlockSyntax block,
        ModuleBinder augmentationOrigin)
    {
        var syntax = new SourceFileSyntax(
            augmentationOrigin.Module.Source,
            block.Statements,
            isExternalModule: true,
            hasAnyExport: true);
        var nestedModule = new SourceModule(
            $"{_module.FilePath}::{name}::augmentation",
            augmentationOrigin.Module.Source,
            syntax,
            new DiagnosticBag(),
            isGeneratedLibrary: true)
        {
            ImpliedNodeFormat = _module.ImpliedNodeFormat,
            IsAmbientContext = true,
        };
        var checker = new Checker(nestedModule, Context, Context.Libraries);
        nestedModule.Checker = checker;
        checker.Resolver.SourceDiagnosticsLookup = Context.GetSourceDiagnostics;
        checker.Resolver.RouteDiagnosticsBySource = true;
        var binder = new ModuleBinder(nestedModule, Context, checker.Resolver, namespacePath: [name]);
        nestedModule.Binder = binder;
        binder.RegisterDeclarations();

        // Resolve names from the augmentation's containing file, then the target module's
        // outer scope. Inner declarations were registered first so they shadow outer names.
        foreach (var pair in augmentationOrigin.Module.Types)
        {
            nestedModule.Types.TryAdd(pair.Key, pair.Value);
        }

        foreach (var pair in augmentationOrigin.Module.Values)
        {
            nestedModule.Values.TryAdd(pair.Key, pair.Value);
        }

        foreach (var pair in _module.Types)
        {
            nestedModule.Types.TryAdd(pair.Key, pair.Value);
        }

        foreach (var pair in _module.Values)
        {
            nestedModule.Values.TryAdd(pair.Key, pair.Value);
        }

        binder.BindImports();
        binder.BindExports();
        binder.PropagateOuterScopeToNestedNamespaces();
        return binder;
    }

    private (bool SuppressTypeExports, bool SuppressValueExports) GetTopLevelMixedNamespaceExportSuppression(
        ModuleDeclarationSyntax declaration,
        string namespaceName)
    {
        var currentExported = IsExported(declaration.Modifiers) || _module.IsImplicitlyExported(declaration);
        var hasExported = false;
        var hasLocal = false;
        foreach (var statement in _module.Syntax.Statements)
        {
            if (statement is not ModuleDeclarationSyntax
                {
                    Keyword: not SyntaxKind.GlobalKeyword,
                    Name: IdentifierNameSyntax otherName,
                } other ||
                !string.Equals(otherName.Value, namespaceName, StringComparison.Ordinal))
            {
                continue;
            }

            var exported = IsExported(other.Modifiers) || _module.IsImplicitlyExported(other);
            hasExported |= exported;
            hasLocal |= !exported;
        }

        return hasExported && hasLocal
            ? (currentExported, !currentExported)
            : (false, false);
    }

    private void RegisterNamespaceDeclarations(
        IReadOnlyList<string> namespacePath,
        ModuleBlockSyntax block,
        bool isAmbientNamespace,
        bool localVisibilityOnly = false,
        NamespaceScope? enclosingBlockScope = null,
        bool suppressSharedTypeExports = false,
        bool suppressSharedValueExports = false)
    {
        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
        // internal/binder/binder.go bindModuleDeclaration, setExportContextFlag,
        // hasExportDeclarations, and declareModuleMember. Ambient namespaces without top-level
        // export declarations or assignments are export contexts where declarations are
        // implicitly exported; otherwise only declarations carrying `export` are exposed.
        var implicitlyExports = isAmbientNamespace &&
            !SourceModule.HasTopLevelExportDeclarations(block.Statements);
        var statements = block.Statements;
        var blockScope = _resolver.GetOrCreateNamespaceBlockScope(block, namespacePath, enclosingBlockScope);
        void RegisterBlockMember(TypeSymbol? typeSymbol, ValueSymbol? valueSymbol, bool exported)
        {
            if (exported)
            {
                _resolver.RegisterNamespaceMember(
                    namespacePath,
                    typeSymbol,
                    valueSymbol,
                    isExported: true,
                    suppressTypeExport: suppressSharedTypeExports,
                    suppressValueExport: suppressSharedValueExports);
                var shared = _resolver.FindNamespaceScope(namespacePath);
                if (typeSymbol is not null &&
                    shared is not null &&
                    shared.Types.TryGetValue(typeSymbol.Name, out var mergedType))
                {
                    typeSymbol = mergedType;
                }

                if (valueSymbol is not null && shared is not null)
                {
                    if (shared.Values.TryGetValue(valueSymbol.Name, out var mergedValue) ||
                        shared.NamespaceValueDeclarations.TryGetValue(valueSymbol.Name, out mergedValue))
                    {
                        valueSymbol = mergedValue;
                    }
                }
            }

            _resolver.RegisterNamespaceMember(blockScope, typeSymbol, valueSymbol, isExported: exported);
        }

        Dictionary<string, SymbolFlags>? blockDeclarations = null;
        void RecordBlockDeclaration(string name, SymbolFlags flags)
        {
            blockDeclarations ??= new Dictionary<string, SymbolFlags>(StringComparer.Ordinal);
            blockDeclarations[name] = blockDeclarations.GetValueOrDefault(name) | flags;
        }

        List<ModuleScopedVarDeclaration>? hoistedVars = null;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            switch (statement)
            {
                case InterfaceDeclarationSyntax interfaceDeclaration:
                    RecordBlockDeclaration(interfaceDeclaration.Name.Value, SymbolFlags.Interface);
                    RegisterBlockMember(
                        new InterfaceSymbol(interfaceDeclaration, _resolver),
                        null,
                        !localVisibilityOnly && (implicitlyExports || IsExported(interfaceDeclaration.Modifiers)));
                    break;
                case TypeAliasDeclarationSyntax typeAlias:
                    RecordBlockDeclaration(typeAlias.Name.Value, SymbolFlags.TypeAlias);
                    RegisterBlockMember(
                        new TypeAliasSymbol(typeAlias, _resolver),
                        null,
                        !localVisibilityOnly && (implicitlyExports || IsExported(typeAlias.Modifiers)));
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    var className = classDeclaration.Name?.Value ?? "default";
                    RecordBlockDeclaration(className, SymbolFlags.Class);
                    var classSymbol = new ClassSymbol(className, classDeclaration, _resolver, namespacePath);
                    var classValue = new ValueSymbol(className, classDeclaration.Name?.Span ?? classDeclaration.Span)
                    {
                        Modifiers = classDeclaration.Modifiers,
                        ClassDeclaration = classDeclaration,
                        DeclarationTypeSymbol = classSymbol,
                    };
                    TrackNamespaceOrderingForClassOrFunction(
                        GetNamespaceValueKey(namespacePath, className),
                        classValue.Span,
                        classDeclaration.Modifiers,
                        isAmbientNamespace);
                    RegisterBlockMember(
                        classSymbol,
                        classValue,
                        !localVisibilityOnly && (implicitlyExports || IsExported(classDeclaration.Modifiers)));
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    var enumSymbol = new EnumSymbol(enumDeclaration);
                    RecordBlockDeclaration(enumDeclaration.Name.Value, SymbolFlagsAdapter.GetFlags(enumSymbol));
                    RegisterBlockMember(
                        enumSymbol,
                        new ValueSymbol(enumDeclaration.Name.Value, enumDeclaration.Name.Span)
                        {
                            Modifiers = enumDeclaration.Modifiers,
                            EnumDeclaration = enumDeclaration,
                            DeclarationTypeSymbol = enumSymbol,
                        },
                        !localVisibilityOnly && (implicitlyExports || IsExported(enumDeclaration.Modifiers)));
                    break;
                case VariableStatementSyntax variableStatement:
                    var isConst = variableStatement.DeclarationList.DeclarationKind == SyntaxKind.ConstKeyword;
                    var declarations = variableStatement.DeclarationList.Declarations;
                    for (var declarationIndex = 0; declarationIndex < declarations.Count; declarationIndex++)
                    {
                        var declaration = declarations[declarationIndex];
                        var variableFlags = variableStatement.DeclarationList.DeclarationKind switch
                        {
                            SyntaxKind.VarKeyword => SymbolFlags.FunctionScopedVariable,
                            SyntaxKind.LetKeyword or SyntaxKind.ConstKeyword or SyntaxKind.UsingKeyword => SymbolFlags.BlockScopedVariable,
                            _ => SymbolFlags.None,
                        };
                        if (declaration.Name is IdentifierNameSyntax variableName)
                        {
                            RecordBlockDeclaration(variableName.Value, variableFlags);
                            if (NamespaceValueExists(namespacePath, variableName.Value))
                            {
                                NamespaceValuesOverriddenByValue.Add(
                                    GetNamespaceValueKey(namespacePath, variableName.Value));
                            }

                            RegisterBlockMember(
                                null,
                                new ValueSymbol(variableName.Value, variableName.Span)
                                {
                                    Modifiers = variableStatement.Modifiers,
                                    IsConst = isConst,
                                    DeclarationKind = variableStatement.DeclarationList.DeclarationKind,
                                    VariableDeclaration = declaration,
                                    Type = PrimitiveType.Any,
                                    IsTypeResolved = true,
                                },
                                !localVisibilityOnly && (implicitlyExports || IsExported(variableStatement.Modifiers)));
                        }
                        else
                        {
                            var boundNames = new List<IdentifierNameSyntax>();
                            CollectBoundIdentifierNames(declaration.Name, boundNames);
                            for (var boundIndex = 0; boundIndex < boundNames.Count; boundIndex++)
                            {
                                var boundName = boundNames[boundIndex];
                                RecordBlockDeclaration(boundName.Value, variableFlags);
                                if (NamespaceValueExists(namespacePath, boundName.Value))
                                {
                                    NamespaceValuesOverriddenByValue.Add(
                                        GetNamespaceValueKey(namespacePath, boundName.Value));
                                }
                            }
                        }
                    }

                    break;
                case FunctionDeclarationSyntax functionDeclaration:
                    var functionName = functionDeclaration.Name.Value;
                    RecordBlockDeclaration(functionName, SymbolFlags.Function);
                    var functionValue = new ValueSymbol(functionName, functionDeclaration.Name.Span)
                    {
                        Modifiers = functionDeclaration.Modifiers,
                        FunctionDeclaration = functionDeclaration,
                        IsFunction = true,
                        Type = PrimitiveType.Any,
                        IsTypeResolved = true,
                    };
                    TrackNamespaceOrderingForClassOrFunction(
                        GetNamespaceValueKey(namespacePath, functionName),
                        functionValue.Span,
                        functionDeclaration.Modifiers,
                        isAmbientNamespace);
                    RegisterBlockMember(
                        null,
                        functionValue,
                        !localVisibilityOnly && (implicitlyExports || IsExported(functionDeclaration.Modifiers)));
                    break;
                case ImportEqualsDeclarationSyntax importEquals
                    when importEquals.ModuleReference is NameSyntax entityName:
                    var entityParts = new List<(string Name, TextSpan Span)>();
                    CollectEntityNameParts(entityName, entityParts);
                    if (entityParts.Count > 0)
                    {
                        RecordBlockDeclaration(importEquals.Name.Value, SymbolFlags.Alias);
                        var aliasExported = !localVisibilityOnly &&
                            (implicitlyExports || IsExported(importEquals.Modifiers));
                        var entityNames = new string[entityParts.Count];
                        var entitySpans = new TextSpan[entityParts.Count];
                        for (var partIndex = 0; partIndex < entityParts.Count; partIndex++)
                        {
                            entityNames[partIndex] = entityParts[partIndex].Name;
                            entitySpans[partIndex] = entityParts[partIndex].Span;
                        }

                        _resolver.RegisterNamespaceAlias(
                            namespacePath,
                            importEquals.Name.Value,
                            entityNames,
                            aliasExported);
                        AddNamespaceAliasValidation(
                            namespacePath,
                            importEquals.Name.Value,
                            entityNames,
                            entitySpans,
                            IsExported(importEquals.Modifiers),
                            importEquals.Span,
                            blockDeclarations!,
                            blockScope);
                    }

                    break;
                case ModuleDeclarationSyntax { Keyword: not SyntaxKind.GlobalKeyword, Name: IdentifierNameSyntax nestedName } nestedDeclaration
                    when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(nestedDeclaration) is { } nestedBlock:
                    var nestedPath = new List<string>(namespacePath.Count + 1);
                    for (var pathIndex = 0; pathIndex < namespacePath.Count; pathIndex++)
                    {
                        nestedPath.Add(namespacePath[pathIndex]);
                    }

                    nestedPath.Add(nestedName.Value);
                    var nestedExported = !localVisibilityOnly &&
                                         (implicitlyExports || IsExported(nestedDeclaration.Modifiers));
                    var nestedLocalVisibilityOnly = localVisibilityOnly ||
                                                    !nestedExported &&
                                                    _exportedNamespacePaths?.Contains(GetNamespacePathKey(nestedPath)) == true;
                    var nestedAmbient = isAmbientNamespace || (nestedDeclaration.Modifiers & SyntaxModifiers.Declare) != 0;
                    var nestedInstantiated = SymbolFlagsAdapter.IsInstantiatedNamespace(
                        nestedBlock.Statements,
                        Context.Options.PreserveConstEnums == true || Context.Options.EffectiveIsolatedModules);
                    RecordBlockDeclaration(
                        nestedName.Value,
                        nestedInstantiated ? SymbolFlags.ValueModule : SymbolFlags.NamespaceModule);
                    _resolver.RegisterNestedNamespace(blockScope, nestedPath, nestedExported);
                    TrackNamespaceOrderingForNamespace(
                        GetNamespaceValueKey(namespacePath, nestedName.Value),
                        nestedName.Span,
                        nestedInstantiated,
                        nestedAmbient);
                    if (nestedInstantiated)
                    {
                        // Provenance: pinned typescript-go internal/binder/binder.go
                        // declareModuleSymbol binds instantiated module declarations with
                        // SymbolFlagsValueModule and ValueModuleExcludes; uninstantiated modules
                        // use SymbolFlagsNamespaceModule (not a value) and do not conflict with
                        // value declarations. Route the block through RegisterNamespaceMember so
                        // namespace/class/function/enum/var merging shares one binder table.
                        // Once a later value declaration has already conflicted with this
                        // namespace name, upstream keeps the namespace declarations merged
                        // into the original local symbol and does not report the same
                        // namespace-versus-variable conflict again.
                        var namespaceKey = GetNamespaceValueKey(namespacePath, nestedName.Value);
                        if (_namespaceValuesOverriddenByValue?.Contains(namespaceKey) != true)
                        {
                            RegisterBlockMember(
                                null,
                                new ValueSymbol(nestedName.Value, nestedName.Span)
                                {
                                    Modifiers = nestedDeclaration.Modifiers,
                                    Type = new ObjectType(nestedName.Value),
                                    IsTypeResolved = true,
                                },
                                nestedExported);
                        }
                    }

                    RegisterNamespaceDeclarations(
                        nestedPath,
                        nestedBlock,
                        nestedAmbient,
                        nestedLocalVisibilityOnly,
                        blockScope,
                        suppressSharedTypeExports,
                        suppressSharedValueExports);
                    break;
            }

            if (!ModuleScopeVarScanner.CanContainHoistedVarDeclarations(statement))
            {
                continue;
            }

            hoistedVars ??= [];
            hoistedVars.Clear();
            ModuleScopeVarScanner.CollectStatement(
                statement,
                isGlobalScript: false,
                isAmbientScope: isAmbientNamespace,
                hoistedVars);
            for (var hoistedIndex = 0; hoistedIndex < hoistedVars.Count; hoistedIndex++)
            {
                var item = hoistedVars[hoistedIndex];
                // Direct namespace variable statements are registered by the switch above.
                if (item.IsDirectVariableStatement)
                {
                    continue;
                }

                var boundNames = new List<IdentifierNameSyntax>();
                CollectBoundIdentifierNames(item.Declaration.Name, boundNames);
                for (var boundIndex = 0; boundIndex < boundNames.Count; boundIndex++)
                {
                    var boundName = boundNames[boundIndex];
                    RecordBlockDeclaration(boundName.Value, SymbolFlags.FunctionScopedVariable);
                    if (NamespaceValueExists(namespacePath, boundName.Value))
                    {
                        NamespaceValuesOverriddenByValue.Add(
                            GetNamespaceValueKey(namespacePath, boundName.Value));
                    }

                    var symbol = new ValueSymbol(boundName.Value, boundName.Span)
                    {
                        Modifiers = item.Modifiers,
                        DeclarationKind = SyntaxKind.VarKeyword,
                        VariableDeclaration = item.Declaration,
                    };
                    if (item.IsForInInitializer)
                    {
                        symbol.Type = PrimitiveType.String;
                        symbol.IsTypeResolved = true;
                    }

                    RegisterBlockMember(null, symbol, exported: false);
                }
            }
        }
    }

    private static string GetNamespaceValueKey(IReadOnlyList<string> namespacePath, string name) =>
        string.Join('\0', namespacePath) + "\0" + name;

    private static string GetNamespacePathKey(IReadOnlyList<string> namespacePath) =>
        string.Join('\0', namespacePath);

    private bool NamespaceValueExists(IReadOnlyList<string> namespacePath, string name)
    {
        var scope = _resolver.FindNamespaceScope(namespacePath);
        if (scope is null)
        {
            return false;
        }

        return scope.NamespaceValueDeclarations.ContainsKey(name) ||
               scope.Values.TryGetValue(name, out var existing) && ValueSymbol.IsNamespaceValueSymbol(existing);
    }

    private void TrackNamespaceOrderingForClassOrFunction(
        string key,
        TextSpan span,
        SyntaxModifiers modifiers,
        bool isAmbientNamespace)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // checkModuleDeclaration requires SymbolFlagsValueModule and compares the namespace
        // declaration position against getFirstNonAmbientClassOrFunctionDeclaration.
        if (isAmbientNamespace || _module.IsAmbientContext || (modifiers & SyntaxModifiers.Declare) != 0)
        {
            return;
        }

        var nestedNamespaceOrdering = NestedNamespaceOrdering;
        if (!nestedNamespaceOrdering.TryGetValue(key, out var ordering))
        {
            ordering = new NestedNamespaceOrderingState();
            nestedNamespaceOrdering[key] = ordering;
        }

        foreach (var namespaceSpan in ordering.InstantiatedNamespaceSpans)
        {
            if (namespaceSpan.Start < span.Start)
            {
                ReportNamespaceOrdering(namespaceSpan);
            }
        }

        ordering.InstantiatedNamespaceSpans.Clear();
        ordering.SawNonAmbientClassOrFunction = true;
    }

    private void TrackNamespaceOrderingForNamespace(
        string key,
        TextSpan span,
        bool isInstantiatedNamespace,
        bool isAmbientNamespace)
    {
        if (!isInstantiatedNamespace || isAmbientNamespace || _module.IsAmbientContext)
        {
            return;
        }

        var nestedNamespaceOrdering = NestedNamespaceOrdering;
        if (!nestedNamespaceOrdering.TryGetValue(key, out var ordering))
        {
            ordering = new NestedNamespaceOrderingState();
            nestedNamespaceOrdering[key] = ordering;
        }

        if (!ordering.SawNonAmbientClassOrFunction && !ordering.InstantiatedNamespaceSpans.Contains(span))
        {
            ordering.InstantiatedNamespaceSpans.Add(span);
        }
    }

    private bool RegisterValue(
        ValueSymbol symbol,
        TextSpan? declarationSpan = null,
        bool isNamespaceDeclaration = false,
        bool isInstantiatedNamespace = false,
        bool isAmbientNamespace = false)
    {
        var span = declarationSpan ?? symbol.Span;
        var declarationNode = (SyntaxNode?)symbol.ClassDeclaration ?? symbol.EnumDeclaration;
        if (declarationNode is not null &&
            _suppressedValueDeclarations?.Contains(declarationNode) == true)
        {
            return false;
        }

        if (declarationNode is not null &&
            _exportableTypeConflictSymbols?.Remove(declarationNode) == true)
        {
            // The local table keeps its original declaration; returning true lets the caller
            // attach this value to the fresh export symbol.
            return true;
        }

        if (isNamespaceDeclaration && isInstantiatedNamespace)
        {
            var instantiatedDeclarations = InstantiatedNamespaceDeclarations;
            if (!instantiatedDeclarations.TryGetValue(symbol.Name, out var namespaceSpans))
            {
                namespaceSpans = [];
                instantiatedDeclarations[symbol.Name] = namespaceSpans;
            }

            if (!namespaceSpans.Contains(span))
            {
                namespaceSpans.Add(span);
            }
        }

        if (_module.Values.TryGetValue(symbol.Name, out var existing))
        {
            var existingIsNamespace = ValueSymbol.IsNamespaceValueSymbol(existing) ||
                                      _namespaceValueSymbols?.Contains(existing) == true;
            var incomingIsNamespace = ValueSymbol.IsNamespaceValueSymbol(symbol) ||
                                      _namespaceValueSymbols?.Contains(symbol) == true ||
                                      isNamespaceDeclaration;
            ReportNamespaceOrderingIfNeeded(
                symbol,
                span,
                existing,
                existingIsNamespace,
                incomingIsNamespace,
                isNamespaceDeclaration,
                isInstantiatedNamespace,
                isAmbientNamespace);

            // Provenance: pinned typescript-go internal/binder/binder.go declareSymbolEx and
            // internal/checker/checker.go checkFunctionOrConstructorSymbolWorker. The shared
            // helper preserves the existing top-level branch order while RegisterNamespaceMember
            // applies the same rules to nested namespace scopes.
            var merge = NamespaceValueMerger.Merge(
                existing,
                symbol,
                span,
                existingIsNamespace,
                incomingIsNamespace);
            if (merge.IsConflict)
            {
                NamespaceValueMerger.ReportConflict(
                    _module.Diagnostics,
                    _module.Source,
                    existing,
                    symbol,
                    span,
                    merge.ConflictCode);
            }

            if (merge.ReplaceExisting)
            {
                _module.Values[symbol.Name] = symbol;
                UpdateDirectExportValue(existing, symbol);
            }

            return true;
        }

        _module.Values[symbol.Name] = symbol;
        return true;
    }

    private void UpdateDirectExportValue(ValueSymbol existing, ValueSymbol replacement)
    {
        if (_directExports is not null &&
            _directExports.TryGetValue(replacement.Name, out var exportBinding) &&
            ReferenceEquals(exportBinding.ValueSymbol, existing))
        {
            _directExports[replacement.Name] = new ExportBinding(
                exportBinding.Owner,
                exportBinding.TypeSymbol,
                replacement,
                exportBinding.IsTypeOnly);
        }
    }

    private void ReportNamespaceOrderingIfNeeded(
        ValueSymbol incoming,
        TextSpan incomingSpan,
        ValueSymbol existing,
        bool existingIsNamespace,
        bool incomingIsNamespace,
        bool isNamespaceDeclaration,
        bool isInstantiatedNamespace,
        bool isAmbientNamespace)
    {
        if (isNamespaceDeclaration)
        {
            if (isInstantiatedNamespace &&
                !isAmbientNamespace &&
                !existingIsNamespace &&
                IsNonAmbientClassOrFunction(existing) &&
                incomingSpan.Start < existing.Span.Start)
            {
                ReportNamespaceOrdering(incomingSpan);
            }

            return;
        }

        if (existingIsNamespace &&
            incomingIsNamespace == false &&
            IsNonAmbientClassOrFunction(incoming) &&
            _instantiatedNamespaceDeclarations is not null &&
            _instantiatedNamespaceDeclarations.TryGetValue(incoming.Name, out var namespaceSpans))
        {
            for (var i = 0; i < namespaceSpans.Count; i++)
            {
                var span = namespaceSpans[i];
                if (span.Start < incomingSpan.Start)
                {
                    ReportNamespaceOrdering(span);
                }
            }
        }
    }

    private void ReportNamespaceOrdering(TextSpan span)
    {
        if (ReportedNamespaceOrderingDiagnostics.Add(span.Start))
        {
            Report(span, 2434, DiagnosticMessages.Format(2434));
        }
    }

    private bool IsNonAmbientClassOrFunction(ValueSymbol symbol)
    {
        if (_module.IsAmbientContext || (symbol.Modifiers & SyntaxModifiers.Declare) != 0)
        {
            return false;
        }

        return symbol.IsFunction || symbol.ClassDeclaration is not null;
    }

    private void ReportDuplicateFunctionImplementations(HashSet<int>? alreadyReportedStarts)
    {
        foreach (var symbol in _module.Values.Values)
        {
            if (!symbol.IsFunction)
            {
                continue;
            }

            var declarations = symbol.FunctionDeclarations;
            var implementationCount = 0;
            for (var i = 0; i < declarations.Count; i++)
            {
                if (declarations[i].Body is not null && ++implementationCount > 1)
                {
                    break;
                }
            }

            if (implementationCount <= 1)
            {
                continue;
            }

            alreadyReportedStarts ??= [];
            for (var i = 0; i < declarations.Count; i++)
            {
                var declaration = declarations[i];
                if (alreadyReportedStarts.Add(declaration.Name.Span.Start))
                {
                    Report(declaration.Name.Span, 2393, DiagnosticMessages.Format(2393));
                }
            }
        }
    }

    private void RegisterImportedAlias(TypeSymbol typeSymbol, ValueSymbol valueSymbol)
    {
        var typeAdded = _module.Types.TryAdd(typeSymbol.Name, typeSymbol);
        var valueAdded = _module.Values.TryAdd(valueSymbol.Name, valueSymbol);
        if (!typeAdded || !valueAdded)
        {
            var existingSpan = !typeAdded
                ? _module.Types[typeSymbol.Name].Span
                : _module.Values[valueSymbol.Name].Span;
            Report(existingSpan, 2300, DiagnosticMessages.Format(2300, typeSymbol.Name));
            if (existingSpan != typeSymbol.Span)
            {
                Report(typeSymbol.Span, 2300, DiagnosticMessages.Format(2300, typeSymbol.Name));
            }
        }
    }

    private void RegisterImportedType(TypeSymbol typeSymbol)
    {
        if (_module.Types.TryAdd(typeSymbol.Name, typeSymbol))
        {
            return;
        }

        var existingSpan = _module.Types[typeSymbol.Name].Span;
        Report(existingSpan, 2300, DiagnosticMessages.Format(2300, typeSymbol.Name));
        if (existingSpan != typeSymbol.Span)
        {
            Report(typeSymbol.Span, 2300, DiagnosticMessages.Format(2300, typeSymbol.Name));
        }
    }

    private void RegisterImportedValue(ValueSymbol symbol)
    {
        if (!_module.Values.TryAdd(symbol.Name, symbol))
        {
            Report(symbol.Span, 2300, DiagnosticMessages.Format(2300, symbol.Name));
        }
    }

    private void AddDeclarationExport(
        SyntaxModifiers modifiers,
        TypeSymbol? typeSymbol,
        ValueSymbol? valueSymbol,
        bool? implicitlyExported = null)
    {
        if (!IsExported(modifiers) && !(implicitlyExported ?? _module.ImplicitlyExportsDeclarations))
        {
            return;
        }

        var exportName = IsDefaultExport(modifiers) ? "default" : (typeSymbol?.Name ?? valueSymbol!.Name);
        AddDirectExport(exportName, typeSymbol, valueSymbol);
    }

    private void AddDirectExport(string exportName, ExportBinding binding)
    {
        var directExports = DirectExports;
        if (directExports.TryGetValue(exportName, out var existing))
        {
            directExports[exportName] = new ExportBinding(
                existing.ValueSymbol is not null ? existing.Owner : binding.Owner,
                existing.TypeSymbol ?? binding.TypeSymbol,
                existing.ValueSymbol ?? binding.ValueSymbol,
                existing.IsTypeOnly || binding.IsTypeOnly);
            return;
        }

        directExports[exportName] = binding;
    }

    private void AddDirectExport(string exportName, TypeSymbol? typeSymbol, ValueSymbol? valueSymbol, bool isTypeOnly = false)
    {
        var directExports = DirectExports;
        if (directExports.TryGetValue(exportName, out var existing))
        {
            directExports[exportName] = new ExportBinding(
                this,
                existing.TypeSymbol ?? typeSymbol,
                existing.ValueSymbol ?? valueSymbol,
                isTypeOnly: existing.IsTypeOnly || isTypeOnly);
            return;
        }

        directExports[exportName] = new ExportBinding(this, typeSymbol, valueSymbol, isTypeOnly);
    }

    private void ReportMissingModule(ModuleEdge edge)
    {
        Report(edge.SpecifierSpan, 2307, DiagnosticMessages.Format(2307, edge.Specifier));
    }

    private void ReportNotAModule(ModuleEdge edge, SourceModule target)
    {
        Report(edge.SpecifierSpan, 2306, DiagnosticMessages.Format(2306, target.FilePath.Replace('\\', '/')));
    }

    private void Report(TextSpan span, int code, string message)
    {
        _module.Diagnostics.ReportError(_module.Source, span, code, message);
    }

    private void ValidateTypeScriptExtensionImport(ModuleEdge edge, bool isTypeOnly, bool isEmittable)
    {
        if (!Context.Options.HasExplicitJsx &&
            edge.Resolution?.FilePath is { } resolvedFilePath &&
            resolvedFilePath.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase))
        {
            if (ReportedTsExtensionImportSpans.Add(edge.SpecifierSpan.Start))
            {
                Report(
                    edge.SpecifierSpan,
                    6142,
                    DiagnosticMessages.Format(6142, edge.Specifier, resolvedFilePath.Replace('\\', '/')));
            }

            return;
        }

        if (isTypeOnly || !isEmittable || _module.IsAmbientContext)
        {
            return;
        }

        var specifier = edge.Specifier;
        if (edge.Resolution is not null &&
            TryGetDeclarationImportExtension(specifier, out var declarationExtension) &&
            edge.Resolution.FilePath.EndsWith(declarationExtension, StringComparison.OrdinalIgnoreCase))
        {
            Report(
                edge.SpecifierSpan,
                2846,
                DiagnosticMessages.Format(
                    2846,
                    GetSuggestedDeclarationImportSource(specifier, declarationExtension)));
            return;
        }

        if (Context.Options.AllowImportingTsExtensions ||
            Context.Options.RewriteRelativeImportExtensions ||
            !ReportedTsExtensionImportSpans.Add(edge.SpecifierSpan.Start))
        {
            return;
        }

        string? extension = null;
        if (edge.Resolution?.ResolvedUsingTsExtension == true)
        {
            var resolvedPath = edge.Resolution.FilePath;
            foreach (var candidate in SupportedTypeScriptExtensions)
            {
                if (resolvedPath.EndsWith(candidate, StringComparison.Ordinal) &&
                    !(candidate == ".ts" && resolvedPath.EndsWith(".d.ts", StringComparison.Ordinal)))
                {
                    extension = candidate;
                    break;
                }
            }
        }

        foreach (var candidate in SupportedTypeScriptExtensions)
        {
            if (extension is not null)
            {
                break;
            }

            if (!specifier.EndsWith(candidate, StringComparison.Ordinal) ||
                candidate == ".ts" && specifier.EndsWith(".d.ts", StringComparison.Ordinal))
            {
                continue;
            }

            extension = candidate;
            break;
        }

        if (extension is not null)
        {
            Report(edge.SpecifierSpan, 5097, DiagnosticMessages.Format(5097, extension));
        }
    }

    private static bool TryGetDeclarationImportExtension(string specifier, out string extension)
    {
        foreach (var candidate in new[] { ".d.mts", ".d.cts", ".d.ts" })
        {
            if (specifier.EndsWith(candidate, StringComparison.OrdinalIgnoreCase))
            {
                extension = candidate;
                return true;
            }
        }

        extension = string.Empty;
        return false;
    }

    private string GetSuggestedDeclarationImportSource(string specifier, string declarationExtension)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go getSuggestedImportSource.
        var importSourceWithoutExtension = specifier[..^declarationExtension.Length];
        var prefersEsmExtensions = ModuleFormatHelpers.IsNodeModuleKind(Context.Options.Module)
            ? !IsCjsEmitFormat()
            : IsNonNodeEsmModule(Context.Options.Module);
        if (!prefersEsmExtensions)
        {
            return importSourceWithoutExtension;
        }

        var preferTs = Context.Options.AllowImportingTsExtensions;
        var extension = declarationExtension switch
        {
            ".d.mts" => preferTs ? ".mts" : ".mjs",
            ".d.cts" => preferTs ? ".cts" : ".cjs",
            _ => preferTs ? ".ts" : ".js",
        };
        return importSourceWithoutExtension + extension;
    }

    private static bool IsNonNodeEsmModule(string moduleKind) =>
        moduleKind is "es6" or "es2015" or "es2020" or "es2022" or "esnext";

    private static bool IsExported(SyntaxModifiers modifiers) => (modifiers & SyntaxModifiers.Export) != 0;

    private static bool IsDefaultExport(SyntaxModifiers modifiers) => (modifiers & SyntaxModifiers.Default) != 0;

    private static string Quote(string value) => $"\"{value}\"";

    private sealed record LocalExportDirective(
        ExportSpecifierSyntax Specifier,
        string LocalName,
        string ExportedName,
        bool IsTypeOnly,
        TextSpan Span);

    private sealed record ModuleExportDirective(
        ModuleBinder Target,
        string ModuleSpecifier,
        string ImportedName,
        string ExportedName,
        bool IsTypeOnly,
        ExportSpecifierSyntax Specifier);

    private sealed record ImportBindingInfo(
        ModuleEdge Edge,
        SourceModule Target,
        string ImportedName,
        string LocalName,
        TextSpan NodeSpan,
        bool IsTypeOnly,
        bool IsDefault,
        bool IsNamespace,
        bool UseNodeCjsDefaultWrapper);

    private sealed record ImportEqualsBindingInfo(
        ModuleBinder Target,
        string LocalName,
        TextSpan NodeSpan,
        bool IsTypeOnly,
        bool IsExported);

    private readonly record struct AliasValueClassification(
        bool HasValueMeaning,
        bool HasTypeOnlyValueAlias);

    private readonly record struct ExportEqualsClassification(
        bool HasSymbol,
        bool HasValueMeaning,
        bool HasTypeOnlyValueAlias);

    private static readonly AliasValueClassification UnknownAliasValue =
        new(HasValueMeaning: true, HasTypeOnlyValueAlias: false);

    private sealed record EntityImportValidation(
        ModuleBinder Target,
        string ImportedName,
        TextSpan Span,
        string NamespacePath,
        string LocalName,
        TextSpan DeclarationSpan);

    private sealed record ImportValidation(
        ModuleEdge Edge,
        SourceModule Target,
        string ImportedName,
        TextSpan Span,
        bool IsDefault,
        ImportedValueSymbol? ValueAlias = null,
        string? LocalName = null,
        ImportBindingInfo? Binding = null);

    private sealed record StarExportDirective(ModuleBinder Target, string RawSpecifier, TextSpan StatementSpan, bool IsTypeOnly);

    private sealed record StarExportOrigin(StarExportDirective Star, ExportBinding Binding);

    private sealed class NestedNamespaceOrderingState
    {
        public List<TextSpan> InstantiatedNamespaceSpans { get; } = [];

        public bool SawNonAmbientClassOrFunction { get; set; }
    }

    private sealed class NamespaceBlockBuilder(string name)
    {
        public string Name { get; } = name;

        public List<StatementSyntax> Statements { get; } = [];

        public bool IsAmbient { get; set; }

        public HashSet<StatementSyntax> ImplicitExportStatements { get; } = new();
    }
}
