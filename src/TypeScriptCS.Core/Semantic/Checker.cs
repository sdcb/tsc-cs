using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;
using TypeScriptCS.StringUtil;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace TypeScriptCS.Semantic;

public sealed class SemanticModel
{
    public SemanticModel(
        SourceFileSyntax sourceFile,
        IReadOnlyDictionary<string, TypeSymbol> types,
        IReadOnlyDictionary<string, ValueSymbol> values,
        DiagnosticBag diagnostics,
        IReadOnlyList<ModuleImport>? imports = null,
        IReadOnlySet<ExportSpecifierSyntax>? runtimeExportSpecifiers = null)
    {
        SourceFile = sourceFile;
        Types = types;
        Values = values;
        Diagnostics = diagnostics;
        Imports = imports ?? [];
        RuntimeExportSpecifiers = runtimeExportSpecifiers;
    }

    public SourceFileSyntax SourceFile { get; }

    public IReadOnlyDictionary<string, TypeSymbol> Types { get; }

    public IReadOnlyDictionary<string, ValueSymbol> Values { get; }

    public DiagnosticBag Diagnostics { get; }

    public IReadOnlyList<ModuleImport> Imports { get; }

    /// <summary>
    /// Export specifiers that emit runtime bindings according to module binding and alias
    /// resolution. Null means semantic elision data is unavailable (for example, parse-only
    /// models or verbatimModuleSyntax, where emit keeps syntactically non-type-only exports).
    /// </summary>
    internal IReadOnlySet<ExportSpecifierSyntax>? RuntimeExportSpecifiers { get; }
}

internal sealed class NonNullReturnFunctionMetadata(IEnumerable<object> parameterIdentities)
{
    public HashSet<object> ParameterIdentities { get; } = new(parameterIdentities, ReferenceEqualityComparer.Instance);
}

internal static class FunctionReturnMetadataStore
{
    internal static readonly ConditionalWeakTable<FunctionType, NonNullReturnFunctionMetadata> Table = new();
}

// Implementation signatures are checked for body diagnostics and inferred returns, but
// overload call resolution must still use the public overload declarations.
internal static class FunctionOverloadMetadataStore
{
    internal static readonly ConditionalWeakTable<FunctionType, ObjectType> Table = new();
}

// Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
// internal/checker/checker.go getDefaultConstructSignatures marks a class's construct
// signature with SignatureFlagsAbstract when the class declaration is abstract.
// TypeScriptCS's ConstructorType is immutable, so mirror that signature flag in a weak
// table keyed by the constructor signature instance (as with non-null return metadata).
internal static class ClassConstructSignatureMetadataStore
{
    private static readonly ConditionalWeakTable<ConstructorType, object> AbstractConstructSignatures = new();
    private static readonly object Marker = new();

    internal static void MarkAbstract(ConstructorType signature) =>
        AbstractConstructSignatures.GetValue(signature, static _ => Marker);

    internal static bool IsAbstract(ConstructorType signature) =>
        AbstractConstructSignatures.TryGetValue(signature, out _);
}

public sealed partial class Checker
{
    private static readonly IReadOnlyDictionary<string, TsType> EmptyTypeEnvironment = ImmutableDictionary<string, TsType>.Empty;
    private static readonly ConditionalWeakTable<ModuleLinkContext, ProgramGlobalScope> ProgramGlobalScopes = new();
    private static readonly ConditionalWeakTable<ModuleLinkContext, ProgramDiagnosticState> ProgramDiagnosticStates = new();
    private static readonly InferTypePlaceholder InferenceContextPlaceholder = new("unknown");
    [ThreadStatic]
    private static int t_inferenceContextPlaceholderDepth;

    private readonly SourceFileSyntax _sourceFile;
    private readonly DiagnosticBag _diagnostics;
    private readonly int _preBindDiagnosticCount;
    private readonly Dictionary<string, TypeSymbol> _types;
    private readonly Dictionary<string, ValueSymbol> _values;
    private readonly Stack<Dictionary<string, ValueSymbol>> _localScopes = new();
    private readonly Stack<Dictionary<string, TypeSymbol>> _localTypeScopes = new();
    private readonly HashSet<Dictionary<string, ValueSymbol>> _functionBodyValueScopes =
        new(ReferenceEqualityComparer.Instance);
    private readonly TypeResolver _resolver;
    private readonly SourceModule? _module;
    private readonly ModuleLinkContext? _linkContext;
    private readonly BundledLibraryLoader? _libraries;
    private TsType _currentReturnType = PrimitiveType.Any;
    private TsType? _currentAsyncReturnType;
    private TsType? _currentAsyncReturnExpressionContext;
    private bool _currentReturnTypeIsContextual;
    private bool _currentReturnTypeWasInferred;
    private bool _hasReturnValue;
    private readonly Stack<ReturnTypeCollector> _returnTypeCollectors = new();
    private readonly Stack<IReadOnlyDictionary<string, TsType>> _typeEnvironments = new();
    private readonly Stack<Dictionary<VariableDeclarationSyntax, ValueSymbol>> _hoistedDeclarationScopes = new();
    private readonly Dictionary<VariableDeclarationSyntax, (TsType InitializerType, TsType FlowType)> _precheckedTopLevelInitializerTypes =
        new(SyntaxIdentityComparer<VariableDeclarationSyntax>.Instance);
    private readonly Dictionary<ValueSymbol, List<VariableDeclarationSyntax>> _secondaryTopLevelVarDeclarations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ValueSymbol, Dictionary<string, TsType>> _functionExpandoProperties = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ValueSymbol, List<PendingFunctionExpandoAssignment>> _pendingFunctionExpandoAssignments =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ValueSymbol> _activeFunctionExpandoBuilds = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ValueSymbol> _evolvingArraySymbols = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<VariableDeclarationSyntax> _deferredTopLevelInitializerBodies =
        new(SyntaxIdentityComparer<VariableDeclarationSyntax>.Instance);
    private ValueSymbol? _evolvingArrayOperationTargetSymbol;
    private FlowState _flow = new();
    private TsType? _currentThisType;
    // Readonly instance properties declared directly on the class whose constructor body is
    // being checked; assigning to them through `this` is allowed only there.
    private HashSet<string>? _constructorWritablePropertyNames;
    private ClassDeclarationSyntax? _currentStaticBlockClass;
    private bool _inStaticBlockControlContext;
    private bool _inEnumMemberInitializerContext;
    private int _iifeCallDepth;
    // Mirrors upstream getControlFlowContainer: sync, non-generator IIFEs share the
    // enclosing control flow container for evolving-any implicit-any diagnostics.
    private int _controlFlowNestingDepth;
    private SyntaxNode? _pendingIifeFunction;
    private CallExpressionSyntax? _pendingIifeCall;
    private int _diagnosticSuppressionDepth;
    private int _topLevelInitializerFlowDepth;
    private int _nonNullOperandDepth;
    private int _decoratorOuterFlowDepth;
    private int _functionNestingDepth;
    private int _namespaceBlockDepth;
    private bool _inGeneratorFunction;
    private bool _currentGeneratorHasReturnType;
    private bool _topLevelBindingPatternValuesRegistered;
    private int _suppressYieldImplicitAnyDepth;
    private JsxPragmas? _jsxPragmas;
    private bool _jsxImplicitImportResolved;
    private bool _jsxImplicitImportPresent;
    private ModuleBinder? _jsxImplicitImportBinder;
    private bool _jsxImplicitImportReported;
    private readonly Dictionary<ClassDeclarationSyntax, IReadOnlyList<TsProperty>> _classStaticMemberCache =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly Dictionary<string, TsType> _jsxManagedAttributesCache = new(StringComparer.Ordinal);
    private readonly Dictionary<ExpressionSyntax, TsType> _contextualExpressionTypes =
        new(SyntaxIdentityComparer<ExpressionSyntax>.Instance);
    private readonly HashSet<(int Start, int Length)> _reportedConstantEnumConditions = [];
    private readonly HashSet<int> _reportedRestrictedLexicalNames = [];
    private readonly HashSet<GetAccessorDeclarationSyntax> _checkedObjectLiteralGetters =
        new(SyntaxIdentityComparer<GetAccessorDeclarationSyntax>.Instance);
    private readonly Dictionary<ComputedPropertyNameSyntax, TsType> _bindingComputedPropertyKeyTypes =
        new(SyntaxIdentityComparer<ComputedPropertyNameSyntax>.Instance);
    private readonly Dictionary<ValueSymbol, Dictionary<string, ValueSymbol>> _lexicalDeclarationScopes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ValueSymbol, Func<TsType>> _predeclaredLexicalTypeResolvers = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ExpressionSyntax, TsType> _expandedPropertyOverloads =
        new(SyntaxIdentityComparer<ExpressionSyntax>.Instance);
    private readonly Dictionary<(ObjectType Owner, string PropertyName), TsType?> _classMethodOverloadCache = new();
    private readonly Dictionary<FunctionType, FunctionType> _resolvedGenericDefaultFunctions = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PropertyDeclarationSyntax> _usedPrivateProperties =
        new(SyntaxIdentityComparer<PropertyDeclarationSyntax>.Instance);
    private readonly UnionOrIntersectionPropertyResolver _unionOrIntersectionPropertyResolver;
    private TypeResolver? _silentDefaultTypeResolver;
    private SemanticModel? _checkedSemanticModel;
    private bool _isChecking;
    private int _onDemandCheckDepth;

    private readonly record struct PendingFunctionExpandoAssignment(string Name, TextSpan NameSpan, ExpressionSyntax Value);

    private sealed class ReturnTypeCollector
    {
        public List<TsType> Types { get; } = [];

        public List<ExpressionSyntax?> Expressions { get; } = [];

        public bool HasBareReturn { get; set; }
    }

    public Checker(SourceFileSyntax sourceFile, DiagnosticBag diagnostics)
        : this(sourceFile, diagnostics, libraries: null)
    {
    }

    internal Checker(SourceFileSyntax sourceFile, DiagnosticBag diagnostics, BundledLibraryLoader? libraries)
    {
        _sourceFile = sourceFile;
        _diagnostics = diagnostics;
        _preBindDiagnosticCount = diagnostics.Count;
        _libraries = libraries;
        _types = new Dictionary<string, TypeSymbol>(StringComparer.Ordinal);
        _values = new Dictionary<string, ValueSymbol>(StringComparer.Ordinal);
        _resolver = new TypeResolver(sourceFile.Source, diagnostics, _types, _values, resolveValueType: null, libraries);
        _resolver.IncludeLocalValuesInGlobalThis = true;
        _resolver.LocalValueLookup = LookupLocalValue;
        _resolver.ProgramGlobalValueLookup = name => TryLookupProgramGlobalValue(name, out var symbol) ? symbol : null;
        _resolver.LocalTypeLookup = LookupLocalType;
        _resolver.HeritageExpressionEvaluator = EvaluateHeritageExpression;
        _unionOrIntersectionPropertyResolver = CreateUnionOrIntersectionPropertyResolver();
        _resolver.UnionOrIntersectionPropertyResolver = _unionOrIntersectionPropertyResolver;
    }

    internal Checker(SourceModule module, ModuleLinkContext linkContext, BundledLibraryLoader? libraries)
    {
        _sourceFile = module.Syntax;
        _diagnostics = module.Diagnostics;
        _preBindDiagnosticCount = module.Diagnostics.Count;
        _module = module;
        _linkContext = linkContext;
        _libraries = libraries;
        _types = module.Types;
        _values = module.Values;
        _resolver = new TypeResolver(
            module.Source,
            module.Diagnostics,
            _types,
            _values,
            ResolveValueForTypeQuery,
            libraries,
            module.UmdNamespaceTargets);
        _resolver.LocalValueLookup = LookupLocalValue;
        _resolver.ProgramGlobalValueLookup = name => TryLookupProgramGlobalValue(name, out var symbol) ? symbol : null;
        _resolver.LocalTypeLookup = LookupLocalType;
        _resolver.HeritageExpressionEvaluator = EvaluateHeritageExpression;
        _unionOrIntersectionPropertyResolver = CreateUnionOrIntersectionPropertyResolver();
        _resolver.UnionOrIntersectionPropertyResolver = _unionOrIntersectionPropertyResolver;
        _ = GetProgramDiagnosticState(linkContext);
    }

    internal TypeResolver Resolver => _resolver;

    /// <summary>
    /// Set by Compilation before the module check loop. Modules that Compilation intentionally
    /// skips (syntax errors, skipped declaration files, option errors) must never be checked
    /// implicitly while another module resolves an imported symbol.
    /// </summary>
    internal bool OnDemandCheckAllowed { get; set; }

    internal bool IsChecking => _isChecking;

    internal void EnsureCheckedForImport()
    {
        if (!OnDemandCheckAllowed || _isChecking || _checkedSemanticModel is not null || _onDemandCheckDepth >= 64)
        {
            return;
        }

        _onDemandCheckDepth++;
        try
        {
            _ = Check();
        }
        finally
        {
            _onDemandCheckDepth--;
        }
    }

    private IReadOnlyDictionary<string, TsType> CurrentTypeEnvironment =>
        _typeEnvironments.Count > 0 ? _typeEnvironments.Peek() : EmptyTypeEnvironment;

    private CompilerOptions? Options => _libraries?.Options ?? _linkContext?.Options;

    private bool Strict => Options?.EffectiveStrict ?? false;

    private bool StrictNullChecks => Options?.EffectiveStrictNullChecks ?? false;

    // Pinned typescript-go core.CompilerOptions.NoUncheckedIndexedAccess: reads that
    // fall back to an index signature contribute undefined, while declared members keep
    // their original type.
    private bool NoUncheckedIndexedAccess => Options?.EffectiveNoUncheckedIndexedAccess ?? false;

    private bool NoImplicitReturns => Options?.NoImplicitReturns ?? false;

    private bool NoUnusedLocals => Options?.NoUnusedLocals ?? false;

    private bool ExactOptionalPropertyTypes =>
        StrictNullChecks && (Options?.EffectiveExactOptionalPropertyTypes ?? false);

    private TsType? EvaluateHeritageExpression(ExpressionSyntax expression, IReadOnlyDictionary<string, TsType> environment)
    {
        var previousFlow = _flow;
        _typeEnvironments.Push(environment);
        _flow = new FlowState();
        try
        {
            return CheckExpression(expression);
        }
        finally
        {
            _flow = previousFlow;
            _typeEnvironments.Pop();
        }
    }

    public SemanticModel Check()
    {
        if (_checkedSemanticModel is not null)
        {
            return _checkedSemanticModel;
        }

        if (_linkContext is not null && GetProgramDiagnosticState(_linkContext).HasBlockingSyntaxErrors)
        {
            // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
            // internal/compiler/program.go GetDiagnosticsOfAnyProgram returns the program's
            // syntactic diagnostics without running binding, global, or semantic checks when
            // any file has a syntactic error. Compilation already skips erroneous modules;
            // suppress the remaining modules' post-parse diagnostics and expose the binder's
            // partial symbol model here as well.
            if (_diagnostics.Count > _preBindDiagnosticCount)
            {
                _diagnostics.Truncate(_preBindDiagnosticCount);
            }

            _checkedSemanticModel = new SemanticModel(
                _sourceFile,
                _types,
                _values,
                _diagnostics,
                _module?.Imports);
            return _checkedSemanticModel;
        }

        _isChecking = true;
        var previousContext = SemanticDiagnosticContext.Push(_sourceFile.Source, _diagnostics);
        var previousExactOptional = TypeRelations.ExactOptionalPropertyTypes;
        var previousStrictNullChecks = TypeRelations.StrictNullChecks;
        TypeRelations.ExactOptionalPropertyTypes = ExactOptionalPropertyTypes;
        TypeRelations.StrictNullChecks = StrictNullChecks;
            SyncTypeRelationStrictness();
        try
        {
            if (_linkContext is not null)
            {
                _ = GetProgramGlobalScope();
            }

            if (_module is null)
            {
                RegisterTypeDeclarations();
                RegisterValueDeclarations();
            }

            var isBundledLibrary = _sourceFile.Source.FilePath.StartsWith("<bundled>/", StringComparison.Ordinal);
            if (!isBundledLibrary)
            {
                CollectSecondaryTopLevelVarDeclarations();
                CollectFunctionExpandoDeclarations();
                ResolveTopLevelTypeAliases();
                EnsureTopLevelBindingPatternValuesRegistered();
                ResolveTopLevelValueTypes();
                ResolveTopLevelInterfaces();
                CheckClassDeclarations();
                InitializeTopLevelFlow();
                CheckTopLevelStatements();
                ReportUnusedPrivateProperties();
                if (_module?.IsDeclarationFile != true &&
                    !_sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
                {
                    _resolver.ReportUnusedRenamedBindingElements();
                }
            }

            IReadOnlySet<ExportSpecifierSyntax>? runtimeExportSpecifiers = null;
            if (_module is not null &&
                _linkContext is not null &&
                !_linkContext.Options.EffectiveVerbatimModuleSyntax &&
                !IsJavaScriptSourceFile(_sourceFile))
            {
                runtimeExportSpecifiers = _module.Binder.GetRuntimeValueExportSpecifiers();
            }

            _checkedSemanticModel = new SemanticModel(
                _sourceFile,
                _types,
                _values,
                _diagnostics,
                _module?.Imports,
                runtimeExportSpecifiers);
            return _checkedSemanticModel;
        }
        finally
        {
            _isChecking = false;
            TypeRelations.ExactOptionalPropertyTypes = previousExactOptional;
            TypeRelations.StrictNullChecks = previousStrictNullChecks;
            SemanticDiagnosticContext.Restore(previousContext);
        }
    }

    private static bool IsJavaScriptSourceFile(SourceFileSyntax sourceFile)
    {
        var path = sourceFile.Source.FilePath;
        return path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".jsx", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase);
    }

    private void RegisterTypeDeclarations()
    {
        foreach (var statement in _sourceFile.Statements)
        {
            switch (statement)
            {
                case InterfaceDeclarationSyntax interfaceDeclaration:
                    RegisterType(new InterfaceSymbol(interfaceDeclaration, _resolver), interfaceDeclaration.Name.Span);
                    break;
                case TypeAliasDeclarationSyntax typeAlias:
                    RegisterType(new TypeAliasSymbol(typeAlias, _resolver), typeAlias.Name.Span);
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    var className = classDeclaration.Name?.Value ?? "default";
                    RegisterType(new ClassSymbol(className, classDeclaration, _resolver), classDeclaration.Name?.Span ?? classDeclaration.Span);
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    RegisterType(new EnumSymbol(enumDeclaration), enumDeclaration.Name.Span);
                    break;
                case ModuleDeclarationSyntax { Name: IdentifierNameSyntax namespaceName } moduleDeclaration
                    when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleDeclaration) is { } namespaceBlock:
                    RegisterNamespaceDeclarations([namespaceName.Value], namespaceBlock);
                    break;
            }
        }
    }

    private void RegisterType(TypeSymbol symbol, TextSpan span)
    {
        if (_types.TryGetValue(symbol.Name, out var existing))
        {
            if (existing is EnumSymbol || symbol is EnumSymbol)
            {
                if (existing is EnumSymbol existingEnum && symbol is EnumSymbol incomingEnum)
                {
                    existingEnum.AddMergedDeclaration(incomingEnum.Declaration);
                    return;
                }

                Report(existing.Span, 2567, DiagnosticMessages.Format(2567));
                Report(symbol.Span, 2567, DiagnosticMessages.Format(2567));
                return;
            }

            if (existing is ClassSymbol && symbol is InterfaceSymbol)
            {
                return;
            }

            if (existing is InterfaceSymbol && symbol is ClassSymbol)
            {
                _types[symbol.Name] = symbol;
                return;
            }

            if (existing is InterfaceSymbol && symbol is InterfaceSymbol)
            {
                // Standalone checker paths used for bundled libraries must also preserve
                // later interface declarations (for example lib.dom's two URLSearchParams
                // declarations) instead of discarding them on duplicate type symbols.
                ((InterfaceSymbol)existing).AddMergedDeclaration(
                    ((InterfaceSymbol)symbol).Declaration,
                    ((InterfaceSymbol)symbol).Resolver);
                return;
            }

            Report(span, 2300, DiagnosticMessages.Format(2300, symbol.Name));
            return;
        }

        _types[symbol.Name] = symbol;
    }

    private void RegisterNamespaceDeclarations(IReadOnlyList<string> namespacePath, ModuleBlockSyntax block)
    {
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case InterfaceDeclarationSyntax interfaceDeclaration:
                    _resolver.RegisterNamespaceMember(namespacePath, new InterfaceSymbol(interfaceDeclaration, _resolver), null);
                    break;
                case TypeAliasDeclarationSyntax typeAlias:
                    _resolver.RegisterNamespaceMember(namespacePath, new TypeAliasSymbol(typeAlias, _resolver), null);
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    var className = classDeclaration.Name?.Value ?? "default";
                    var classSymbol = new ClassSymbol(className, classDeclaration, _resolver);
                    _resolver.RegisterNamespaceMember(namespacePath, classSymbol, new ValueSymbol(className, classDeclaration.Name?.Span ?? classDeclaration.Span)
                    {
                        Modifiers = classDeclaration.Modifiers,
                        ClassDeclaration = classDeclaration,
                        DeclarationTypeSymbol = classSymbol,
                    });
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    var enumSymbol = new EnumSymbol(enumDeclaration);
                    _resolver.RegisterNamespaceMember(namespacePath, enumSymbol, new ValueSymbol(enumDeclaration.Name.Value, enumDeclaration.Name.Span)
                    {
                        Modifiers = enumDeclaration.Modifiers,
                        EnumDeclaration = enumDeclaration,
                        DeclarationTypeSymbol = enumSymbol,
                    });
                    break;
                case VariableStatementSyntax variableStatement:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        if (declaration.Name is IdentifierNameSyntax variableName)
                        {
                            _resolver.RegisterNamespaceMember(namespacePath, null, new ValueSymbol(variableName.Value, variableName.Span)
                            {
                                Modifiers = variableStatement.Modifiers,
                                VariableDeclaration = declaration,
                                Type = PrimitiveType.Any,
                                IsTypeResolved = true,
                            });
                        }
                    }

                    break;
                case FunctionDeclarationSyntax functionDeclaration:
                    _resolver.RegisterNamespaceMember(namespacePath, null, new ValueSymbol(functionDeclaration.Name.Value, functionDeclaration.Name.Span)
                    {
                        Modifiers = functionDeclaration.Modifiers,
                        FunctionDeclaration = functionDeclaration,
                        IsFunction = true,
                        Type = PrimitiveType.Any,
                        IsTypeResolved = true,
                    });
                    break;
                case ModuleDeclarationSyntax { Name: IdentifierNameSyntax nestedName } nestedDeclaration
                    when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(nestedDeclaration) is { } nestedBlock:
                    RegisterNamespaceDeclarations([.. namespacePath, nestedName.Value], nestedBlock);
                    break;
            }
        }
    }

    private void RegisterValueDeclarations()
    {
        foreach (var statement in _sourceFile.Statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax variableStatement:
                    var isConst = variableStatement.DeclarationList.DeclarationKind == SyntaxKind.ConstKeyword;
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        RegisterValue(new ValueSymbol(declaration.Name.Value, declaration.Name.Span)
                        {
                            Modifiers = variableStatement.Modifiers,
                            IsConst = isConst,
                            DeclarationKind = variableStatement.DeclarationList.DeclarationKind,
                            VariableDeclaration = declaration,
                        });
                    }

                    break;
                case FunctionDeclarationSyntax functionDeclaration:
                    RegisterValue(new ValueSymbol(functionDeclaration.Name.Value, functionDeclaration.Name.Span)
                    {
                        Modifiers = functionDeclaration.Modifiers,
                        IsFunction = true,
                        FunctionDeclaration = functionDeclaration,
                    });
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    var className = classDeclaration.Name?.Value ?? "default";
                    RegisterValue(new ValueSymbol(className, classDeclaration.Name?.Span ?? classDeclaration.Span)
                    {
                        Modifiers = classDeclaration.Modifiers,
                        ClassDeclaration = classDeclaration,
                        DeclarationTypeSymbol = _types.GetValueOrDefault(className),
                    });
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    RegisterValue(new ValueSymbol(enumDeclaration.Name.Value, enumDeclaration.Name.Span)
                    {
                        Modifiers = enumDeclaration.Modifiers,
                        EnumDeclaration = enumDeclaration,
                        DeclarationTypeSymbol = _types.GetValueOrDefault(enumDeclaration.Name.Value),
                    });
                    break;
                case ModuleDeclarationSyntax { Name: IdentifierNameSyntax namespaceName } moduleDeclaration
                    when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleDeclaration) is { } moduleBlock:
                    RegisterValue(CreateNamespaceValueSymbol(
                        namespaceName,
                        moduleBlock,
                        (moduleDeclaration.Modifiers & SyntaxModifiers.Declare) != 0 ||
                        _sourceFile.Source.FilePath.StartsWith("<bundled>/", StringComparison.Ordinal)));
                    break;
            }
        }
    }

    private ValueSymbol CreateNamespaceValueSymbol(IdentifierNameSyntax name, ModuleBlockSyntax block, bool isAmbient = false)
    {
        ObjectType? namespaceType = null;
        var namespacePath = new[] { name.Value };
        ObjectType ResolveNamespaceType() => namespaceType ??= new ObjectType(
            name.Value,
            () => CreateNamespaceProperties(block, isAmbient, namespacePath));

        return new ValueSymbol(name.Value, name.Span)
        {
            Type = ResolveNamespaceType(),
            IsTypeResolved = true,
            DeferredTypeResolver = ResolveNamespaceType,
        };
    }

    private IReadOnlyList<TsProperty> CreateNamespaceProperties(
        ModuleBlockSyntax block,
        bool isAmbient,
        IReadOnlyList<string> namespacePath)
    {
        var namespaceScopeCount = _resolver.PushNamespaceScopes(namespacePath);
        try
        {
            return CreateNamespacePropertiesCore(block, isAmbient, namespacePath);
        }
        finally
        {
            _resolver.PopNamespaceScopes(namespaceScopeCount);
        }
    }

    private IReadOnlyList<TsProperty> CreateNamespacePropertiesCore(
        ModuleBlockSyntax block,
        bool isAmbient,
        IReadOnlyList<string> namespacePath)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var properties = new List<TsProperty>();
        var functions = new Dictionary<string, List<FunctionDeclarationSyntax>>(StringComparer.Ordinal);
        var functionOrder = new List<string>();
        foreach (var statement in block.Statements)
        {
            if (!isAmbient && (statement switch
                {
                    VariableStatementSyntax variable => variable.Modifiers,
                    FunctionDeclarationSyntax function => function.Modifiers,
                    ClassDeclarationSyntax @class => @class.Modifiers,
                    EnumDeclarationSyntax @enum => @enum.Modifiers,
                    ModuleDeclarationSyntax module => module.Modifiers,
                    _ => SyntaxModifiers.None,
                } & SyntaxModifiers.Export) == 0)
            {
                continue;
            }

            switch (statement)
            {
                case VariableStatementSyntax variableStatement:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        var type = declaration.Type is not null
                            ? _resolver.ResolveType(declaration.Type, CurrentTypeEnvironment)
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
                    var functionName = functionDeclaration.Name.Value;
                    if (!functions.TryGetValue(functionName, out var declarations))
                    {
                        declarations = [];
                        functions[functionName] = declarations;
                        functionOrder.Add(functionName);
                    }

                    declarations.Add(functionDeclaration);
                    break;
                case ClassDeclarationSyntax classDeclaration when classDeclaration.Name is not null:
                    properties.Add(new TsProperty(classDeclaration.Name.Value, PrimitiveType.Any, false, false));
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    properties.Add(new TsProperty(enumDeclaration.Name.Value, PrimitiveType.Any, false, false));
                    break;
                case ModuleDeclarationSyntax { Name: IdentifierNameSyntax nestedName } nestedDeclaration
                    when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(nestedDeclaration) is { } nestedBlock:
                    var nestedAmbient = isAmbient || (nestedDeclaration.Modifiers & SyntaxModifiers.Declare) != 0;
                    var nestedProperties = CreateNamespaceProperties(
                        nestedBlock,
                        nestedAmbient,
                        [.. namespacePath, nestedName.Value]);
                    properties.Add(new TsProperty(
                        nestedName.Value,
                        new ObjectType(nestedName.Value, () => nestedProperties),
                        false,
                        false));
                    break;
            }
        }

        foreach (var functionName in functionOrder)
        {
            var declarations = functions[functionName];
            var overloads = declarations.Where(static declaration => declaration.Body is null).ToArray();
            TsType functionType;
            if (overloads.Length > 1 || overloads.Length == 1 && declarations.Count > 1)
            {
                var signatures = overloads
                    .Select(declaration => ResolveFunctionSignature(declaration, out _))
                    .ToArray();
                functionType = new ObjectType(functionName, callSignatures: signatures);
            }
            else
            {
                functionType = ResolveFunctionSignature(declarations[0], out _);
            }

            properties.Add(new TsProperty(functionName, functionType, false, false));
        }

        return properties;
    }

    private void RegisterValue(ValueSymbol symbol)
    {
        if (_values.TryGetValue(symbol.Name, out var existing))
        {
            if (existing.EnumDeclaration is not null && symbol.EnumDeclaration is not null)
            {
                existing.AddEnumDeclaration(symbol.EnumDeclaration);
                return;
            }

            if (existing is { IsFunction: true, FunctionDeclaration: not null } &&
                symbol is { IsFunction: true, FunctionDeclaration: not null })
            {
                existing.AddFunctionDeclaration(symbol.FunctionDeclaration);
                if (existing.FunctionDeclaration.Body is null && symbol.FunctionDeclaration.Body is not null)
                {
                    existing.FunctionDeclaration = symbol.FunctionDeclaration;
                }

                return;
            }

            if (existing.DeclarationKind == SyntaxKind.VarKeyword && symbol.DeclarationKind == SyntaxKind.VarKeyword)
            {
                return;
            }

            var existingIsNamespace = ValueSymbol.IsNamespaceValueSymbol(existing);
            var incomingIsNamespace = ValueSymbol.IsNamespaceValueSymbol(symbol);
            if (existingIsNamespace && !incomingIsNamespace)
            {
                symbol.AddMergedNamespaceValue(existing);
                _values[symbol.Name] = symbol;
                return;
            }

            if (incomingIsNamespace && !existingIsNamespace)
            {
                existing.AddMergedNamespaceValue(symbol);
                return;
            }

            if (existingIsNamespace && incomingIsNamespace)
            {
                existing.AddMergedNamespaceValue(symbol);
                return;
            }

            Report(symbol.Span, 2300, DiagnosticMessages.Format(2300, symbol.Name));
            return;
        }

        _values[symbol.Name] = symbol;
    }

    // Same-scope top-level var declarations merge into one primary symbol in both the script
    // binder path and the module binder path. Reconstruct the secondary declaration list from
    // the source file so TS2403 and flow assignment work uniformly for both paths.
    private void CollectSecondaryTopLevelVarDeclarations()
    {
        _secondaryTopLevelVarDeclarations.Clear();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in _sourceFile.Statements)
        {
            if (statement is not VariableStatementSyntax
                {
                    DeclarationList.DeclarationKind: SyntaxKind.VarKeyword,
                } variableStatement)
            {
                continue;
            }

            foreach (var declaration in variableStatement.DeclarationList.Declarations)
            {
                if (declaration.Name is not IdentifierNameSyntax identifier ||
                    !_values.TryGetValue(identifier.Value, out var symbol))
                {
                    continue;
                }

                if (seenNames.Add(identifier.Value))
                {
                    continue;
                }

                if (symbol.DeclarationKind != SyntaxKind.VarKeyword ||
                    symbol.VariableDeclaration is not { } primaryDeclaration ||
                    !ReferenceEquals(primaryDeclaration.Source, _sourceFile.Source) ||
                    ReferenceEquals(primaryDeclaration, declaration))
                {
                    continue;
                }

                if (!_secondaryTopLevelVarDeclarations.TryGetValue(symbol, out var declarations))
                {
                    _secondaryTopLevelVarDeclarations[symbol] = declarations = [];
                }

                declarations.Add(declaration);
            }
        }
    }

    private void CollectFunctionExpandoDeclarations()
    {
        for (var statementIndex = 0; statementIndex < _sourceFile.Statements.Count; statementIndex++)
        {
            if (_sourceFile.Statements[statementIndex] is not ExpressionStatementSyntax
                {
                    Expression: AssignmentExpressionSyntax
                    {
                        OperatorToken: SyntaxKind.EqualsToken,
                        Left: var left,
                        Right: var right,
                    },
                })
            {
                continue;
            }

            var unwrappedLeft = UnwrapParentheses(left);
            if (unwrappedLeft is PropertyAccessExpressionSyntax access &&
                TryGetFunctionExpandoTarget(access, out var symbol, out var propertyName) &&
                symbol.FunctionDeclaration is not null)
            {
                var declaredType = right switch
                {
                    ParenthesizedExpressionSyntax parenthesized => InferSimpleExpandoType(parenthesized.Expression),
                    _ => InferSimpleExpandoType(right),
                };
                if (!_functionExpandoProperties.TryGetValue(symbol, out var properties))
                {
                    properties = new Dictionary<string, TsType>(StringComparer.Ordinal);
                    _functionExpandoProperties[symbol] = properties;
                }

                properties.TryAdd(propertyName, declaredType);
            }
        }

        CollectConstFunctionExpandoAssignments(_sourceFile.Statements, shadowedNames: null, topLevel: true);
    }

    private static TsType InferSimpleExpandoType(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax literal => literal.Kind switch
        {
            SyntaxKind.NumericLiteralExpression => PrimitiveType.Number,
            SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral => PrimitiveType.String,
            SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression => PrimitiveType.Boolean,
            SyntaxKind.NullLiteralExpression => PrimitiveType.Null,
            SyntaxKind.BigIntLiteralExpression => PrimitiveType.BigInt,
            _ => PrimitiveType.Any,
        },
        _ => PrimitiveType.Any,
    };

    // Provenance: pinned typescript-go internal/binder/binder.go bindDeferredExpandoAssignment /
    // getInitializerSymbol. A const variable initialized with a function expression or arrow
    // function receives expando property declarations from direct property assignments in the
    // same binding container; declarations inside nested functions/classes do not participate.
    private void CollectConstFunctionExpandoAssignments(
        IReadOnlyList<StatementSyntax> statements,
        HashSet<string>? shadowedNames,
        bool topLevel)
    {
        foreach (var statement in statements)
        {
            CollectConstFunctionExpandoStatement(statement, shadowedNames, topLevel);
        }
    }

    private void CollectConstFunctionExpandoStatement(
        StatementSyntax statement,
        HashSet<string>? shadowedNames,
        bool topLevel)
    {
        switch (statement)
        {
            case ExpressionStatementSyntax
            {
                Expression: AssignmentExpressionSyntax
                {
                    OperatorToken: SyntaxKind.EqualsToken,
                    Left: var left,
                    Right: var right,
                },
            }:
                if (TryGetConstFunctionExpandoAssignmentTarget(
                        left,
                        shadowedNames,
                        topLevel,
                        out var symbol,
                        out var propertyName,
                        out var propertySpan))
                {
                    AddPendingConstFunctionExpandoAssignment(symbol, propertyName, propertySpan, right);
                }

                break;
            case BlockSyntax block:
                CollectConstFunctionExpandoAssignments(
                    block.Statements,
                    AddBlockShadowedNames(shadowedNames, block.Statements),
                    topLevel);
                break;
            case IfStatementSyntax ifStatement:
                CollectConstFunctionExpandoStatement(ifStatement.ThenStatement, shadowedNames, topLevel);
                if (ifStatement.ElseStatement is { } elseStatement)
                {
                    CollectConstFunctionExpandoStatement(elseStatement, shadowedNames, topLevel);
                }

                break;
            case WhileStatementSyntax whileStatement:
                CollectConstFunctionExpandoStatement(whileStatement.Statement, shadowedNames, topLevel);
                break;
            case DoStatementSyntax doStatement:
                CollectConstFunctionExpandoStatement(doStatement.Statement, shadowedNames, topLevel);
                break;
            case ForStatementSyntax forStatement:
                CollectConstFunctionExpandoStatement(
                    forStatement.Statement,
                    AddVariableDeclarationListShadowedNames(shadowedNames, forStatement.InitializerDeclaration),
                    topLevel);
                break;
            case ForInStatementSyntax forInStatement:
                CollectConstFunctionExpandoStatement(
                    forInStatement.Statement,
                    AddVariableDeclarationListShadowedNames(shadowedNames, forInStatement.InitializerDeclaration),
                    topLevel);
                break;
            case ForOfStatementSyntax forOfStatement:
                CollectConstFunctionExpandoStatement(
                    forOfStatement.Statement,
                    AddVariableDeclarationListShadowedNames(shadowedNames, forOfStatement.InitializerDeclaration),
                    topLevel);
                break;
            case TryStatementSyntax tryStatement:
                CollectConstFunctionExpandoStatement(tryStatement.TryBlock, shadowedNames, topLevel);
                if (tryStatement.CatchClause is { } catchClause)
                {
                    var catchShadowed = catchClause.VariableDeclaration is { } catchDeclaration
                        ? AddBindingShadowedNames(shadowedNames, catchDeclaration.Name)
                        : shadowedNames;
                    CollectConstFunctionExpandoStatement(catchClause.Block, catchShadowed, topLevel);
                }

                if (tryStatement.FinallyBlock is { } finallyBlock)
                {
                    CollectConstFunctionExpandoStatement(finallyBlock, shadowedNames, topLevel);
                }

                break;
            case SwitchStatementSyntax switchStatement:
                var switchShadowed = AddBlockShadowedNames(
                    shadowedNames,
                    switchStatement.Clauses.SelectMany(static clause => clause.Statements).ToArray());
                foreach (var clause in switchStatement.Clauses)
                {
                    CollectConstFunctionExpandoAssignments(clause.Statements, switchShadowed, topLevel);
                }

                break;
            case LabeledStatementSyntax labeledStatement:
                CollectConstFunctionExpandoStatement(labeledStatement.Statement, shadowedNames, topLevel);
                break;
            case WithStatementSyntax withStatement:
                CollectConstFunctionExpandoStatement(withStatement.Statement, shadowedNames, topLevel);
                break;
        }
    }

    private bool TryGetConstFunctionExpandoAssignmentTarget(
        ExpressionSyntax rawLeft,
        HashSet<string>? shadowedNames,
        bool topLevel,
        out ValueSymbol symbol,
        out string propertyName,
        out TextSpan propertySpan)
    {
        symbol = null!;
        propertyName = string.Empty;
        propertySpan = default;
        string? identifierName = null;
        var left = UnwrapParentheses(rawLeft);
        if (left is PropertyAccessExpressionSyntax access &&
            UnwrapParentheses(access.Expression) is IdentifierExpressionSyntax accessIdentifier)
        {
            identifierName = accessIdentifier.Value;
            propertyName = access.Name.Value;
            propertySpan = access.Name.Span;
        }
        else if (left is ElementAccessExpressionSyntax element &&
            UnwrapParentheses(element.Expression) is IdentifierExpressionSyntax elementIdentifier &&
            TryGetStaticElementAccessName(element, out var staticName, out var staticSpan))
        {
            identifierName = elementIdentifier.Value;
            propertyName = staticName;
            propertySpan = staticSpan;
        }

        if (identifierName is null || shadowedNames?.Contains(identifierName) == true)
        {
            return false;
        }

        var found = topLevel
            ? _values.TryGetValue(identifierName, out symbol!)
            : TryLookupValue(identifierName, out symbol!);
        if (!found || !IsConstFunctionExpressionHost(symbol))
        {
            symbol = null!;
            return false;
        }

        return true;
    }

    private static bool TryGetStaticElementAccessName(
        ElementAccessExpressionSyntax element,
        out string name,
        out TextSpan span)
    {
        if (UnwrapParentheses(element.ArgumentExpression) is LiteralExpressionSyntax literal)
        {
            switch (literal.Kind)
            {
                case SyntaxKind.StringLiteralExpression:
                case SyntaxKind.NoSubstitutionTemplateLiteral:
                    name = literal.CookedValue;
                    span = literal.Span;
                    return true;
                case SyntaxKind.NumericLiteralExpression:
                    name = literal.Text;
                    span = literal.Span;
                    return true;
            }
        }

        name = string.Empty;
        span = default;
        return false;
    }

    private void AddPendingConstFunctionExpandoAssignment(
        ValueSymbol symbol,
        string propertyName,
        TextSpan propertySpan,
        ExpressionSyntax value)
    {
        if (!_pendingFunctionExpandoAssignments.TryGetValue(symbol, out var assignments))
        {
            assignments = [];
            _pendingFunctionExpandoAssignments[symbol] = assignments;
        }

        if (assignments.Any(existing => ReferenceEquals(existing.Value, value)))
        {
            return;
        }

        assignments.Add(new PendingFunctionExpandoAssignment(propertyName, propertySpan, value));
    }

    private static bool IsConstFunctionExpressionHost(ValueSymbol symbol) =>
        symbol.IsConst &&
        symbol.VariableDeclaration is { Initializer: { } initializer } &&
        UnwrapParentheses(initializer) is ArrowFunctionSyntax or FunctionExpressionSyntax;

    private TsType ApplyConstFunctionExpandoProperties(
        ValueSymbol? symbol,
        ExpressionSyntax? initializer,
        TsType initializerType)
    {
        if (symbol is null ||
            initializer is null ||
            !IsConstFunctionExpressionHost(symbol) ||
            UnwrapParentheses(initializer) is not (ArrowFunctionSyntax or FunctionExpressionSyntax) ||
            !_pendingFunctionExpandoAssignments.TryGetValue(symbol, out var assignments) ||
            assignments.Count == 0 ||
            !_activeFunctionExpandoBuilds.Add(symbol))
        {
            return initializerType;
        }

        try
        {
            var materializedInitializer = TypeRelations.Materialize(initializerType);
            var properties = new List<TsProperty>();
            var propertyIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
            if (materializedInitializer is ObjectType existingObject)
            {
                foreach (var existing in existingObject.Properties)
                {
                    propertyIndexByName[existing.Name] = properties.Count;
                    properties.Add(existing);
                }
            }

            if (!_functionExpandoProperties.TryGetValue(symbol, out var recorded))
            {
                recorded = new Dictionary<string, TsType>(StringComparer.Ordinal);
                _functionExpandoProperties[symbol] = recorded;
            }

            var previousFlow = _flow;
            try
            {
                foreach (var assignment in assignments)
                {
                    _flow = previousFlow.Clone();
                    _diagnosticSuppressionDepth++;
                    TsType valueType;
                    try
                    {
                        valueType = WidenMutableLiteralType(CheckExpression(assignment.Value));
                    }
                    finally
                    {
                        _diagnosticSuppressionDepth--;
                        _flow = previousFlow;
                    }

                    if (propertyIndexByName.TryGetValue(assignment.Name, out var propertyIndex))
                    {
                        var existingProperty = properties[propertyIndex];
                        properties[propertyIndex] = existingProperty with
                        {
                            Type = CreateCollapsedUnion([existingProperty.Type, valueType]),
                        };
                    }
                    else
                    {
                        propertyIndexByName[assignment.Name] = properties.Count;
                        properties.Add(new TsProperty(
                            assignment.Name,
                            valueType,
                            IsOptional: false,
                            IsReadonly: false,
                            DeclarationName: assignment.Name,
                            NameSpan: assignment.NameSpan,
                            Declaration: assignment.Value));
                    }
                }
            }
            finally
            {
                _flow = previousFlow;
            }

            if (properties.Count == 0)
            {
                return initializerType;
            }

            foreach (var property in properties)
            {
                recorded[property.Name] = property.Type;
            }

            IReadOnlyList<FunctionType>? callSignatures = materializedInitializer switch
            {
                FunctionType function => [function],
                ObjectType existingCallable => existingCallable.CallSignatures,
                _ => null,
            };
            IReadOnlyList<ConstructorType>? constructSignatures = materializedInitializer is ObjectType existingConstructable
                ? existingConstructable.ConstructSignatures
                : null;
            IReadOnlyList<IndexSignatureType>? indexSignatures =
                materializedInitializer is ObjectType { IndexSignatures.Count: > 0 } existingIndexed
                    ? existingIndexed.IndexSignatures
                    : null;
            return new ObjectType(
                null,
                () => properties,
                constructSignatures: constructSignatures,
                callSignatures: callSignatures,
                indexSignatures: indexSignatures);
        }
        finally
        {
            _activeFunctionExpandoBuilds.Remove(symbol);
        }
    }

    private static HashSet<string>? AddShadowedName(HashSet<string>? existing, string name)
    {
        if (existing?.Contains(name) == true)
        {
            return existing;
        }

        var shadowed = existing is not null
            ? new HashSet<string>(existing, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        shadowed.Add(name);
        return shadowed;
    }

    private static HashSet<string>? AddBindingShadowedNames(HashSet<string>? existing, NameSyntax name)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                return AddShadowedName(existing, identifier.Value);
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    existing = AddBindingShadowedNames(existing, element.Name);
                }

                return existing;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    existing = AddBindingShadowedNames(existing, element.Name);
                }

                return existing;
            default:
                return existing;
        }
    }

    private static HashSet<string>? AddVariableDeclarationListShadowedNames(
        HashSet<string>? existing,
        VariableDeclarationListSyntax? list)
    {
        if (list is null)
        {
            return existing;
        }

        foreach (var declaration in list.Declarations)
        {
            existing = AddBindingShadowedNames(existing, declaration.Name);
        }

        return existing;
    }

    private static HashSet<string>? AddBlockShadowedNames(
        HashSet<string>? existing,
        IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax
                {
                    DeclarationList.DeclarationKind: SyntaxKind.ConstKeyword or SyntaxKind.LetKeyword or SyntaxKind.UsingKeyword,
                } variableStatement:
                    existing = AddVariableDeclarationListShadowedNames(existing, variableStatement.DeclarationList);
                    break;
                case FunctionDeclarationSyntax { Name: { } functionName }:
                    existing = AddShadowedName(existing, functionName.Value);
                    break;
                case ClassDeclarationSyntax { Name: { } className }:
                    existing = AddShadowedName(existing, className.Value);
                    break;
                case EnumDeclarationSyntax { Name: { } enumName }:
                    existing = AddShadowedName(existing, enumName.Value);
                    break;
            }
        }

        return existing;
    }

    private void ResolveTopLevelValueTypes()
    {
        foreach (var symbol in _values.Values)
        {
            if (symbol is ImportedValueSymbol or NamespaceValueSymbol)
            {
                continue;
            }

            ResolveValueSymbolType(symbol, topLevel: true);
        }
    }

    private void ResolveSecondaryTopLevelVariableStatement(VariableStatementSyntax statement)
    {
        for (var declarationIndex = 0; declarationIndex < statement.DeclarationList.Declarations.Count; declarationIndex++)
        {
            var declaration = statement.DeclarationList.Declarations[declarationIndex];
            if (declaration.Name is not IdentifierNameSyntax identifier ||
                !_values.TryGetValue(identifier.Value, out var symbol) ||
                !_secondaryTopLevelVarDeclarations.TryGetValue(symbol, out var secondaryDeclarations) ||
                !secondaryDeclarations.Contains(declaration))
            {
                continue;
            }

            ResolveSecondaryTopLevelVarDeclaration(symbol, declaration);
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go checkVariableLikeDeclaration
    // secondary-declaration branch. Same-scope var declarations share one primary symbol, but each
    // secondary declaration still computes its own widened type for TS2403 and checks its own
    // initializer. The primary declaration's type remains the symbol type used by reads.
    private void ResolveSecondaryTopLevelVarDeclaration(
        ValueSymbol primarySymbol,
        VariableDeclarationSyntax declaration)
    {
        if (declaration.Name is not IdentifierNameSyntax identifier)
        {
            return;
        }

        var declaredType = declaration.Type is null
            ? null
            : _resolver.ResolveType(declaration.Type, CurrentTypeEnvironment);
        TsType? initializerType = null;
        var hadContextualError = false;
        if (declaration.Initializer is { } initializer)
        {
            if (declaredType is not null)
            {
                var contextual = CheckExpressionWithContextPropagated(initializer, declaredType);
                initializerType = contextual.Type;
                hadContextualError = contextual.HadError;
            }
            else
            {
                initializerType = CheckExpression(initializer);
            }
        }

        var nullishInitializedEvolvingAny = declaredType is null &&
            !primarySymbol.IsConst &&
            IsNullishFlowInitializer(declaration.Initializer);
        var declarationType = declaredType ?? (initializerType is null || nullishInitializedEvolvingAny
            ? PrimitiveType.Any
            : WidenInferredVariableType(declaration.Initializer, initializerType, primarySymbol.IsConst));

        var primaryType = TypeRelations.Materialize(primarySymbol.Type);
        var nextType = TypeRelations.Materialize(declarationType);
        if (primaryType is not ErrorType &&
            nextType is not ErrorType &&
            !AreSecondaryDeclarationTypesIdentical(primaryType, nextType))
        {
            Report(
                identifier.Span,
                2403,
                DiagnosticMessages.Format(2403, identifier.Value, primaryType.DisplayName, nextType.DisplayName));
        }

        var checkedInitializerType = declaredType is not null && initializerType is not null
            ? WidenForAssignmentPreservingUniqueSymbols(initializerType, declaredType)
            : initializerType;
        if (declaredType is not null && checkedInitializerType is not null && !hadContextualError &&
            !IsSameInstantiationOrAssignable(checkedInitializerType, declaredType))
        {
            var displayedInitializerType = GetFreshLiteralRelationDisplayType(
                checkedInitializerType,
                declaredType,
                declaration.Initializer);
            ReportRelationFailure(displayedInitializerType, declaredType, identifier.Span, 2322);
        }

        if (initializerType is not null)
        {
            var targetType = primaryType;
            var flowType = WidenFlowInitializerType(initializerType, targetType, preserveInitializer: false);
            if (TypeRelations.Materialize(initializerType).IsAny ||
                !IsSameInstantiationOrAssignable(initializerType, targetType))
            {
                flowType = targetType;
            }

            _precheckedTopLevelInitializerTypes[declaration] = (initializerType, flowType);
        }
    }

    private static bool AreSecondaryDeclarationTypesIdentical(TsType primaryType, TsType nextType)
    {
        if (AreKnownIdentical(primaryType, nextType))
        {
            return true;
        }

        // Array and generic Array<T> spellings can materialize as different internal
        // representations while printing identically (for example augmented interface Array).
        // Treat mutually assignable types with the same printed name as identical here.
        return string.Equals(primaryType.DisplayName, nextType.DisplayName, StringComparison.Ordinal) &&
            TypeRelations.IsAssignableTo(primaryType, nextType) &&
            TypeRelations.IsAssignableTo(nextType, primaryType);
    }

    private void ResolveTopLevelTypeAliases()
    {
        // Resolve generic aliases symbolically before non-generic aliases can instantiate
        // them with concrete arguments. This keeps type-argument constraint diagnostics on
        // the declaration's own type parameters, matching the pinned checker's AST pass.
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var statement in _sourceFile.Statements)
            {
                if (statement is not TypeAliasDeclarationSyntax declaration ||
                    (declaration.TypeParameters.Count > 0) != (pass == 0))
                {
                    continue;
                }

                if (_types.TryGetValue(declaration.Name.Value, out var symbol) &&
                    symbol is TypeAliasSymbol alias)
                {
                    _ = alias.Type;
                }
            }
        }
    }

    private void ResolveTopLevelInterfaces()
    {
        foreach (var statement in _sourceFile.Statements)
        {
            // Checking an interface declaration resolves its own member annotations under the
            // interface type-parameter environment; method type parameters remain scoped to
            // their signatures and must not leak into sibling property types.
            if (statement is InterfaceDeclarationSyntax declaration &&
                _types.TryGetValue(declaration.Name.Value, out var symbol) &&
                symbol is InterfaceSymbol { Type: ObjectType interfaceType })
            {
                _ = interfaceType.Properties;
            }
        }
    }

    internal void ResolveValueSymbolType(ValueSymbol symbol, bool topLevel)
    {
        if (symbol.IsTypeResolved)
        {
            return;
        }

        if (_module is not null)
        {
            // Imported symbols can be resolved before this module reaches Check(). Register
            // destructured top-level bindings first so exported initializers and their nested
            // arrows resolve against the same lexical names as ordinary checking.
            EnsureTopLevelBindingPatternValuesRegistered();
            // Registration projects the winning property type onto each destructured binding.
            // Do not resolve the whole pattern initializer over that projected type below.
            if (symbol.IsTypeResolved)
            {
                return;
            }
        }

        if (_predeclaredLexicalTypeResolvers.TryGetValue(symbol, out var lexicalTypeResolver))
        {
            symbol.IsTypeResolved = true;
            symbol.Type = lexicalTypeResolver();
            return;
        }

        symbol.IsTypeResolved = true;
        var namespaceScopeCount = _resolver.PushDeclarationNamespaceScopes(symbol);
        try
        {
            ResolveValueSymbolTypeCore(symbol, topLevel);
            if (symbol.HasMergedNamespaces)
            {
                symbol.Type = symbol.ApplyMergedNamespaces(symbol.Type);
            }
        }
        finally
        {
            _resolver.PopNamespaceScopes(namespaceScopeCount);
        }
    }

    private void ResolveValueSymbolTypeCore(ValueSymbol symbol, bool topLevel)
    {
        if (symbol is ImportedValueSymbol imported)
        {
            ResolveImportedValueSymbol(imported);
            return;
        }

        if (symbol is NamespaceValueSymbol namespaceSymbol)
        {
            symbol.Type = namespaceSymbol.NamespaceType is { } namespaceType ? namespaceType : ErrorType.Instance;
            return;
        }

        if (symbol.DeferredTypeResolver is { } deferredTypeResolver)
        {
            symbol.Type = deferredTypeResolver();
            return;
        }

        if (symbol.ExportExpressionDeclaration is { } exportExpression)
        {
            symbol.Type = CheckExpression(exportExpression);
            return;
        }

        if (symbol.ClassDeclaration is { } classDeclaration)
        {
            ResolveClassValueType(symbol, classDeclaration);
            return;
        }

        if (symbol.EnumDeclaration is { } enumDeclaration)
        {
            ResolveEnumValueType(symbol, enumDeclaration);
            return;
        }

        if (symbol.VariableDeclaration is { } declaration)
        {
            var declaredType = declaration.Type is null ? null : _resolver.ResolveType(declaration.Type, CurrentTypeEnvironment);
            TsType? initializerType = null;
            var hadContextualError = false;
            var contextualAssignableCertificate = false;
            if (declaration.Initializer is { } initializer)
            {
                if (declaredType is ObjectType { Properties.Count: > 1 } targetObject &&
                    initializer is ObjectLiteralExpressionSyntax literal &&
                    topLevel && symbol.IsConst)
                {
                    if (IsCertifiedObjectLiteralMatch(literal, targetObject))
                    {
                        // Every direct property is a statically validated literal value with an
                        // exact target property match; no contextual side effects or relation
                        // fallback remains for this declaration.
                        initializerType = targetObject;
                        hadContextualError = false;
                        contextualAssignableCertificate = true;
                    }
                    else
                    {
                        // Top-level const object declarations retain whole-object mismatch reporting
                        // for member relation errors while still contextually typing function-valued
                        // properties and reporting object-literal grammar/spread-overwrite errors.
                        RegisterContextualExpressionTypes(literal, targetObject);
                        var contextual = CheckObjectLiteralWithContext(
                            literal,
                            targetObject,
                            reportMemberErrors: false,
                            reportDirectExcessErrors: true,
                            reportSpreadOverwriteErrors: true);
                        initializerType = contextual.Type;
                        hadContextualError = false;
                        contextualAssignableCertificate = contextual.IsCertifiedAssignableToContext;
                    }
                }
                else if (declaredType is not null)
                {
                    var contextual = CheckExpressionWithContextPropagated(initializer, declaredType);
                    initializerType = contextual.Type;
                    hadContextualError = contextual.HadError;
                }
                else if ((topLevel || IsTopLevelVariableDeclaration(declaration)) &&
                    initializer is ArrowFunctionSyntax { ReturnType: not null } arrow)
                {
                    // A top-level arrow with an explicit return annotation has a complete
                    // signature without checking its body. Defer body checking to the normal
                    // statement pass so calls to earlier function declarations observe their
                    // checked return types rather than provisional inference.
                    _deferredTopLevelInitializerBodies.Add(declaration);
                    initializerType = CheckArrow(arrow, contextualType: null, checkBody: false);
                }
                else
                {
                    initializerType = CheckExpression(initializer);
                }
            }

            if (initializerType is not null && declaration.Initializer is { } expandoInitializer)
            {
                initializerType = ApplyConstFunctionExpandoProperties(symbol, expandoInitializer, initializerType);
            }

            var nullishInitializedEvolvingAny = declaredType is null &&
                !symbol.IsConst &&
                declaration.Name is IdentifierNameSyntax &&
                IsNullishFlowInitializer(declaration.Initializer);
            symbol.Type = declaredType ?? (initializerType is null || nullishInitializedEvolvingAny
                ? PrimitiveType.Any
                : WidenInferredVariableType(declaration.Initializer, initializerType, symbol.IsConst));
            if (TryCreateUniqueSymbolLiteral(symbol, declaration, declaredType, out var uniqueSymbolType))
            {
                symbol.Type = uniqueSymbolType;
            }
            if (CanUseEvolvingArrayType(symbol, declaration, symbol.Modifiers))
            {
                _evolvingArraySymbols.Add(symbol);
            }
            if (declaredType is null && declaration.Name is IdentifierNameSyntax &&
                (declaration.Initializer is null || nullishInitializedEvolvingAny))
            {
                var isAmbientVariableDeclaration =
                    (symbol.Modifiers & SyntaxModifiers.Declare) != 0 ||
                    _module?.IsAmbientContext == true ||
                    _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase);
                if (declaration.Initializer is null && isAmbientVariableDeclaration)
                {
                    if (Strict && !_sourceFile.Source.FilePath.StartsWith("<bundled>/", StringComparison.Ordinal))
                    {
                        Report(declaration.Name.Span, 7005, DiagnosticMessages.Format(7005, declaration.Name.Value, "any"));
                    }
                }
                else
                {
                    symbol.IsEvolvingAny = true;
                    symbol.ImplicitAnyDeclarationDepth = _controlFlowNestingDepth;
                }
            }

            TsType? checkedInitializerType;
            var initializerAssignable = true;
            if (declaredType is not null && initializerType is not null)
            {
                if (contextualAssignableCertificate)
                {
                    // The contextual object-literal checker already proved every exact property
                    // value assignable. Keep the declared flow type without repeating the
                    // whole-object relation through widening and assignment checking.
                    checkedInitializerType = declaredType;
                }
                else
                {
                    checkedInitializerType = WidenForAssignmentPreservingUniqueSymbols(initializerType, declaredType);
                    initializerAssignable = initializerType.IsAny ||
                        (declaredType is ObjectType
                            ? ReferenceEquals(checkedInitializerType, declaredType) || ReferenceEquals(initializerType, declaredType) || initializerType.IsAny
                            : TypeRelations.IsAssignableTo(initializerType, declaredType)) ||
                        checkedInitializerType is not null && HaveSameGenericInstantiation(checkedInitializerType, declaredType);
                }
            }
            else
            {
                checkedInitializerType = initializerType;
            }

            if (initializerType is not null &&
                CanReusePrecheckedTopLevelInitializer(declaration.Initializer) &&
                declaration.Name is IdentifierNameSyntax)
            {
                TsType flowType;
                if (declaredType is null &&
                    _evolvingArraySymbols.Contains(symbol) &&
                    IsEmptyArrayLiteral(declaration.Initializer))
                {
                    flowType = CreateEvolvingArrayFlowType(PrimitiveType.Never);
                }
                else if (declaredType is null)
                {
                    flowType = WidenFlowInitializerType(initializerType, symbol.Type, preserveInitializer: false);
                    if (TypeRelations.Materialize(initializerType).IsAny ||
                        !IsSameInstantiationOrAssignable(initializerType, symbol.Type))
                    {
                        flowType = symbol.Type;
                    }
                }
                else if (initializerType.IsAny || !initializerAssignable)
                {
                    flowType = declaredType;
                }
                else if (declaredType is IntersectionType)
                {
                    flowType = declaredType;
                }
                else if (TypeRelations.Materialize(declaredType) is UnionType)
                {
                    // Provenance: pinned typescript-go internal/checker/flow.go
                    // getAssignmentReducedType. Keep an annotated union binding narrowed to
                    // the declared constituents satisfied by the initializer instead of the
                    // fresh object literal shape, which can omit optional properties.
                    flowType = WidenFlowInitializerType(initializerType, declaredType, preserveInitializer: false);
                }
                else
                {
                    flowType = checkedInitializerType ?? initializerType;
                }

                _precheckedTopLevelInitializerTypes[declaration] = (initializerType, flowType);
            }

            if (declaredType is not null && checkedInitializerType is not null && !hadContextualError && !initializerAssignable)
            {
                // Provenance: pinned typescript-go internal/checker/checker.go
                // checkVariableLikeDeclaration reports initializer mismatches on the variable
                // declaration node (its name span in this AST), including top-level const.
                var displayedInitializerType = GetFreshLiteralRelationDisplayType(
                    checkedInitializerType,
                    declaredType,
                    declaration.Initializer);
                ReportRelationFailure(displayedInitializerType, declaredType, declaration.Name.Span, 2322);
            }

            return;
        }

        if (symbol.FunctionDeclaration is { } function)
        {
            symbol.Type = ResolveValueFunctionType(symbol, function);
            return;
        }

        symbol.Type = PrimitiveType.Any;
    }

    private void ResolveClassValueType(ValueSymbol symbol, ClassDeclarationSyntax declaration)
    {
        var instanceType = symbol.DeclarationTypeSymbol?.Type ?? PrimitiveType.Any;
        // Reuse the instance's type-argument environment so the constructor's type parameter
        // identities match the ones referenced by the instance members. Heritage clauses that
        // resolve a namespaced class value substitute through those identities.
        var environment = instanceType is ObjectType { TypeArguments: { } instanceEnvironment }
            ? instanceEnvironment
            : _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
        var constructSignatures = ResolveClassConstructSignatures(
            declaration,
            instanceType,
            environment,
            symbol.Name);

        IReadOnlyList<FunctionType>? callSignatures = null;
        if (symbol.IsFunction && symbol.FunctionDeclarations.Count > 0)
        {
            var functionType = ResolveValueFunctionType(
                symbol,
                symbol.FunctionDeclaration ?? symbol.FunctionDeclarations[0]);
            callSignatures = functionType switch
            {
                FunctionType function => [function],
                ObjectType callable => callable.CallSignatures,
                _ => null,
            };
        }

        // Flow's instanceof target lookup prefers the constructor's prototype instance
        // type. Expose the erased prototype for overloaded class values so multiple
        // construct signatures are not combined into a duplicate flow union, which would
        // lose nominal class identity in the instanceof false branch.
        symbol.Type = new ObjectType(
            $"typeof {symbol.Name}",
            constructSignatures.Count > 1
                ? () => ResolveClassValueProperties(declaration, instanceType, environment)
                : () => ResolveClassStaticProperties(declaration, environment),
            environment,
            constructSignatures: constructSignatures,
            callSignatures: callSignatures,
            indexSignatureResolver: () => ResolveClassStaticIndexSignatures(declaration, environment));
    }

    private IReadOnlyList<TsProperty> ResolveClassValueProperties(
        ClassDeclarationSyntax declaration,
        TsType instanceType,
        IReadOnlyDictionary<string, TsType> environment)
    {
        var staticProperties = ResolveClassStaticProperties(declaration, environment);
        if (staticProperties.Any(static property => property.Name == "prototype"))
        {
            return staticProperties;
        }

        var properties = new List<TsProperty>(staticProperties.Count + 1)
        {
            new("prototype", GetErasedClassInstanceType(declaration, instanceType, environment), IsOptional: false, IsReadonly: false),
        };
        properties.AddRange(staticProperties);
        return properties;
    }

    private static TsType GetErasedClassInstanceType(
        ClassDeclarationSyntax declaration,
        TsType instanceType,
        IReadOnlyDictionary<string, TsType> environment)
    {
        var typeParameters = TypeResolver.GetTypeParameters(environment, declaration.TypeParameters);
        if (typeParameters.Count == 0)
        {
            return instanceType;
        }

        var substitutions = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        foreach (var typeParameter in typeParameters)
        {
            substitutions[typeParameter.Identity] = PrimitiveType.Any;
        }

        return TypeRelations.Materialize(TypeRelations.Substitute(instanceType, substitutions));
    }

    private IReadOnlyList<ParameterType> ResolveClassConstructorParameters(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment,
        HashSet<ClassDeclarationSyntax>? visited)
    {
        var constructor = declaration.Members
            .OfType<ConstructorDeclarationSyntax>()
            .FirstOrDefault(static constructor => constructor.Body is not null) ??
            declaration.Members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault();
        if (constructor is not null)
        {
            var valueBindings = TypeResolver.CreateTypeQueryBindings();
            var parameters = new ParameterType[constructor.Parameters.Count];
            for (var i = 0; i < constructor.Parameters.Count; i++)
            {
                parameters[i] = _resolver.ResolveParameterWithTypeQueryBindings(
                    constructor.Parameters[i],
                    environment,
                    valueBindings,
                    reportUnusedRenames: constructor.Body is null);
            }

            return parameters;
        }

        visited ??= new HashSet<ClassDeclarationSyntax>(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
        if (!visited.Add(declaration))
        {
            return [];
        }

        foreach (var clause in declaration.HeritageClauses)
        {
            if (clause.Token != SyntaxKind.ExtendsKeyword)
            {
                continue;
            }

            foreach (var heritage in clause.Types)
            {
                if (heritage.Expression is IdentifierExpressionSyntax baseName &&
                    TryLookupValueIncludingGlobals(baseName.Value, out var baseValue))
                {
                    var baseArguments = heritage.TypeArguments
                        .Select(argument => _resolver.ResolveType(argument, environment))
                        .ToArray();
                    if (baseValue.DeclarationTypeSymbol is ClassSymbol baseClass)
                    {
                        var baseEnvironment = _resolver.CreateEnvironment(baseClass.Declaration.TypeParameters, baseArguments);
                        return ResolveClassConstructorParameters(baseClass.Declaration, baseEnvironment, visited);
                    }

                    if (baseValue is ImportedValueSymbol imported && _linkContext is not null)
                    {
                        var resolution = _linkContext.ResolveImportedValue(imported);
                        if (resolution.Owner is { } owner &&
                            resolution.Symbol?.DeclarationTypeSymbol is ClassSymbol importedBase)
                        {
                            var ownerChecker = owner.Module.Checker;
                            var baseEnvironment = ownerChecker._resolver.CreateEnvironment(
                                importedBase.Declaration.TypeParameters,
                                baseArguments);
                            return ownerChecker.ResolveClassConstructorParameters(
                                importedBase.Declaration,
                                baseEnvironment,
                                visited);
                        }
                    }
                }
            }
        }

        return [];
    }

    private IReadOnlyList<ConstructorType> ResolveClassConstructSignatures(
        ClassDeclarationSyntax declaration,
        TsType instanceType,
        IReadOnlyDictionary<string, TsType> environment,
        string? name)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // getSignaturesOfSymbol / getDefaultConstructSignatures. A class value exposes every
        // syntactic constructor overload; only when no constructor is declared does it inherit
        // the base constructor's construct signatures.
        var parameterLists = ResolveClassConstructorParameterLists(declaration, environment, null);
        var typeParameters = TypeResolver.GetTypeParameters(environment, declaration.TypeParameters);
        var isAbstract = (declaration.Modifiers & SyntaxModifiers.Abstract) != 0;
        var signatures = new ConstructorType[parameterLists.Count];
        for (var i = 0; i < signatures.Length; i++)
        {
            var signature = new ConstructorType(
                parameterLists[i],
                instanceType,
                name,
                typeParameters: typeParameters,
                isAbstract: isAbstract);
            if (isAbstract)
            {
                ClassConstructSignatureMetadataStore.MarkAbstract(signature);
            }

            signatures[i] = signature;
        }

        return signatures;
    }

    private IReadOnlyList<IReadOnlyList<ParameterType>> ResolveClassConstructorParameterLists(
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment,
        HashSet<ClassDeclarationSyntax>? visited)
    {
        var visibleConstructors = new List<ConstructorDeclarationSyntax>();
        var previousMemberWasConstructor = false;
        foreach (var member in declaration.Members)
        {
            if (member is not ConstructorDeclarationSyntax constructor)
            {
                previousMemberWasConstructor = false;
                continue;
            }

            // Provenance: pinned typescript-go getSignaturesOfSymbol. An implementation
            // declaration immediately following overload declarations is not part of the
            // externally visible overload set.
            if (constructor.Body is not null && previousMemberWasConstructor)
            {
                previousMemberWasConstructor = true;
                continue;
            }

            visibleConstructors.Add(constructor);
            previousMemberWasConstructor = true;
        }

        if (visibleConstructors.Count > 0)
        {
            var result = new List<IReadOnlyList<ParameterType>>(visibleConstructors.Count);
            foreach (var constructor in visibleConstructors)
            {
                var valueBindings = TypeResolver.CreateTypeQueryBindings();
                var parameters = new ParameterType[constructor.Parameters.Count];
                for (var i = 0; i < constructor.Parameters.Count; i++)
                {
                    parameters[i] = _resolver.ResolveParameterWithTypeQueryBindings(
                        constructor.Parameters[i],
                        environment,
                        valueBindings,
                        reportUnusedRenames: constructor.Body is null);
                }

                result.Add(parameters);
            }

            return result;
        }

        visited ??= new HashSet<ClassDeclarationSyntax>(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
        if (!visited.Add(declaration))
        {
            return [Array.Empty<ParameterType>()];
        }

        foreach (var clause in declaration.HeritageClauses)
        {
            if (clause.Token != SyntaxKind.ExtendsKeyword)
            {
                continue;
            }

            foreach (var heritage in clause.Types)
            {
                var baseArguments = heritage.TypeArguments
                    .Select(argument => _resolver.ResolveType(argument, environment))
                    .ToArray();
                if (heritage.Expression is IdentifierExpressionSyntax baseName &&
                    TryLookupValueIncludingGlobals(baseName.Value, out var baseValue))
                {
                    if (baseValue.DeclarationTypeSymbol is ClassSymbol baseClass)
                    {
                        var baseEnvironment = _resolver.CreateEnvironment(
                            baseClass.Declaration.TypeParameters,
                            baseArguments);
                        return ResolveClassConstructorParameterLists(
                            baseClass.Declaration,
                            baseEnvironment,
                            visited);
                    }

                    if (baseValue is ImportedValueSymbol imported && _linkContext is not null)
                    {
                        var resolution = _linkContext.ResolveImportedValue(imported);
                        if (resolution.Owner is { } owner && resolution.Symbol is { } resolvedSymbol)
                        {
                            var ownerChecker = owner.Module.Checker;
                            if (resolvedSymbol.DeclarationTypeSymbol is ClassSymbol importedBase)
                            {
                                var baseEnvironment = ownerChecker._resolver.CreateEnvironment(
                                    importedBase.Declaration.TypeParameters,
                                    baseArguments);
                                return ownerChecker.ResolveClassConstructorParameterLists(
                                    importedBase.Declaration,
                                    baseEnvironment,
                                    visited);
                            }

                            ownerChecker.ResolveValueSymbolType(resolvedSymbol, topLevel: false);
                            return ResolveInheritedConstructParameterLists(
                                resolvedSymbol.Type,
                                baseArguments);
                        }
                    }

                    if (!baseValue.IsTypeResolved)
                    {
                        ResolveValueSymbolType(baseValue, topLevel: false);
                    }

                    return ResolveInheritedConstructParameterLists(baseValue.Type, baseArguments);
                }
            }
        }

        return [Array.Empty<ParameterType>()];
    }

    private IReadOnlyList<IReadOnlyList<ParameterType>> ResolveInheritedConstructParameterLists(
        TsType rawBaseType,
        IReadOnlyList<TsType> baseArguments)
    {
        var baseType = TypeRelations.Materialize(rawBaseType);
        IReadOnlyList<ConstructorType> baseSignatures;
        switch (baseType)
        {
            case ConstructorType constructor:
                baseSignatures = [constructor];
                break;
            case ObjectType { ConstructSignatures.Count: > 0 } constructable:
                baseSignatures = constructable.ConstructSignatures;
                break;
            case UnionType or IntersectionType when TryCollectConstructSignatures(baseType, out var collected):
                baseSignatures = collected;
                break;
            default:
                return [Array.Empty<ParameterType>()];
        }

        var result = new List<IReadOnlyList<ParameterType>>(baseSignatures.Count);
        foreach (var signature in baseSignatures)
        {
            if (!TryInstantiateInheritedConstructSignature(signature, baseArguments, out var parameters))
            {
                continue;
            }

            result.Add(parameters);
        }

        return result.Count == 0 ? [Array.Empty<ParameterType>()] : result;
    }

    private static bool TryInstantiateInheritedConstructSignature(
        ConstructorType signature,
        IReadOnlyList<TsType> baseArguments,
        out IReadOnlyList<ParameterType> parameters)
    {
        parameters = Array.Empty<ParameterType>();
        if (signature.TypeParameters.Count == 0)
        {
            parameters = signature.Parameters;
            return true;
        }

        var minimumTypeArguments = signature.TypeParameters.Count(static parameter => parameter.DefaultType is null);
        if (baseArguments.Count < minimumTypeArguments || baseArguments.Count > signature.TypeParameters.Count)
        {
            return false;
        }

        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < signature.TypeParameters.Count; i++)
        {
            var typeParameter = signature.TypeParameters[i];
            TsType argument;
            if (i < baseArguments.Count)
            {
                argument = baseArguments[i];
            }
            else
            {
                var fallback = typeParameter.DefaultType ?? typeParameter.Constraint;
                argument = fallback is null
                    ? PrimitiveType.Unknown
                    : TypeRelations.Materialize(TypeRelations.Substitute(fallback, mapping));
            }

            mapping[typeParameter.Identity] = argument;
        }

        var substituted = new ParameterType[signature.Parameters.Count];
        for (var i = 0; i < substituted.Length; i++)
        {
            var parameter = signature.Parameters[i];
            substituted[i] = parameter with
            {
                Type = TypeRelations.Materialize(TypeRelations.Substitute(parameter.Type, mapping)),
            };
        }

        parameters = substituted;
        return true;
    }

    private void ResolveEnumValueType(ValueSymbol symbol, EnumDeclarationSyntax declaration)
    {
        var enumType = symbol.DeclarationTypeSymbol?.Type ?? new OpaqueType(symbol.Name);
        var declarations = symbol.DeclarationTypeSymbol is EnumSymbol enumSymbol
            ? enumSymbol.AllDeclarations
            : symbol.EnumDeclarations.Count > 0
                ? symbol.EnumDeclarations
                : [declaration];
        var properties = declarations
            .SelectMany(static item => item.Members)
            .Select(member =>
            {
                var memberName = Unquote(member.Name.Value);
                var memberType = symbol.DeclarationTypeSymbol is EnumSymbol enumTypeSymbol
                    ? _resolver.GetEnumValueMemberType(enumTypeSymbol, memberName)
                    : enumType;
                return new TsProperty(memberName, memberType, false, true);
            })
            .ToArray();
        symbol.Type = new ObjectType(symbol.Name, () => properties);
    }

    private void ResolveImportedValueSymbol(ImportedValueSymbol imported)
    {
        if (_linkContext is null)
        {
            imported.Issue = ImportedValueIssue.Missing;
            imported.Type = ErrorType.Instance;
            return;
        }

        var resolution = _linkContext.ResolveImportedValue(imported);
        switch (resolution.Status)
        {
            case ValueResolutionStatus.Found when resolution.Owner is not null && resolution.Symbol is not null:
                var ownerChecker = resolution.Owner.Module.Checker;
                // Reading an imported symbol before its owner module reaches Check() sees only
                // the provisional type from ResolveValueFunctionType, whose simplified return
                // inference drops template literals, generic calls, local-variable returns, and
                // other full-checker semantics (producing `any` or partial object types). Finish
                // the owner module's normal check before caching an unannotated function so the
                // imported alias is independent of module check order.
                if (!resolution.Owner.Module.IsGeneratedLibrary &&
                    !resolution.Owner.Module.IsDeclarationFile &&
                    resolution.Symbol.IsFunction &&
                    resolution.Symbol.FunctionDeclarations.Any(static declaration =>
                        declaration.Body is not null && declaration.ReturnType is null))
                {
                    ownerChecker.EnsureCheckedForImport();
                }

                if (resolution.Symbol.VariableDeclaration?.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                {
                    ownerChecker.EnsureTopLevelBindingPatternValuesRegistered();
                }

                if (!resolution.Symbol.IsTypeResolved &&
                    resolution.Symbol.VariableDeclaration is
                    {
                        Name: IdentifierNameSyntax,
                        Type: { } importedTypeSyntax,
                    } importedVariable &&
                    importedTypeSyntax is not TypeOperatorSyntax
                    {
                        OperatorToken: SyntaxKind.UniqueKeyword,
                    })
                {
                    // Importing an annotated variable only needs its declared type. Checking
                    // the owner's initializer eagerly here recursively descends through
                    // dependency chains and can exhaust the stack on deep module graphs; the
                    // owner module still checks its initializer on its own pass because the
                    // symbol remains unresolved.
                    imported.Type = ownerChecker.ResolveDeclaredVariableTypeForImport(
                        resolution.Symbol,
                        importedVariable);
                }
                else
                {
                    ownerChecker.ResolveValueSymbolType(resolution.Symbol, topLevel: false);
                    imported.Type = resolution.Symbol.Type;
                }
                if (IsOpaqueExportEqualsNamespaceProperty(resolution.Symbol) &&
                    TryResolveExportEqualsNamespaceMember(resolution.Owner, imported.ExportName) is { } member)
                {
                    member.Owner.Module.Checker.ResolveValueSymbolType(member.Symbol, topLevel: false);
                    imported.Type = member.Symbol.Type;
                }

                break;
            case ValueResolutionStatus.SyntheticDefault when resolution.Owner is not null:
                imported.Type = new ModuleNamespaceType(
                    resolution.Owner,
                    imported.IsTypeOnlyImport,
                    isCjsModuleExports: imported.UseNodeCjsDefaultWrapper);
                break;
            case ValueResolutionStatus.OnlyType:
                imported.Issue = ImportedValueIssue.OnlyType;
                imported.Type = ErrorType.Instance;
                break;
            case ValueResolutionStatus.ExportedTypeOnly:
                if (resolution.Owner is not null && resolution.Symbol is not null)
                {
                    resolution.Owner.Module.Checker.ResolveValueSymbolType(resolution.Symbol, topLevel: false);
                    imported.Type = resolution.Symbol.Type;
                }
                else
                {
                    imported.Type = ErrorType.Instance;
                }

                imported.Issue = ImportedValueIssue.ExportedTypeOnly;
                break;
            case ValueResolutionStatus.Circular:
                imported.Issue = ImportedValueIssue.Circular;
                imported.Type = ErrorType.Instance;
                break;
            default:
                imported.Issue = ImportedValueIssue.Missing;
                imported.Type = ErrorType.Instance;
                break;
        }
    }

    internal TsType ResolveDeclaredVariableTypeForImport(
        ValueSymbol symbol,
        VariableDeclarationSyntax declaration)
    {
        var namespaceScopeCount = _resolver.PushDeclarationNamespaceScopes(symbol);
        try
        {
            return declaration.Type is { } declaredType
                ? _resolver.ResolveType(declaredType, CurrentTypeEnvironment)
                : PrimitiveType.Any;
        }
        finally
        {
            _resolver.PopNamespaceScopes(namespaceScopeCount);
        }
    }

    private bool TryCreateUniqueSymbolLiteral(
        ValueSymbol symbol,
        VariableDeclarationSyntax declaration,
        TsType? declaredType,
        out TsType uniqueSymbolType)
    {
        uniqueSymbolType = null!;
        if (!symbol.IsConst ||
            declaration.Name is not IdentifierNameSyntax ||
            declaration.Initializer is null ||
            declaration.Type is not (null or TypeOperatorSyntax { OperatorToken: SyntaxKind.UniqueKeyword }) ||
            (declaredType is not null && declaredType is not PrimitiveType { DisplayName: "symbol" }))
        {
            return false;
        }

        var initializer = UnwrapParentheses(declaration.Initializer);
        if (initializer is not CallExpressionSyntax call ||
            call.TypeArguments.Count > 0)
        {
            return false;
        }

        var callee = UnwrapParentheses(call.Expression);
        var isSymbolCall = callee is IdentifierExpressionSyntax { Value: "Symbol" };
        var isSymbolForCall = callee is PropertyAccessExpressionSyntax
        {
            Name.Value: "for",
            Expression: IdentifierExpressionSyntax { Value: "Symbol" }
        };
        if ((!isSymbolCall && !isSymbolForCall) ||
            (isSymbolCall && call.Arguments.Count > 1) ||
            (isSymbolForCall && call.Arguments.Count != 1) ||
            !TryLookupValueIncludingGlobals("Symbol", out var symbolValue) ||
            _libraries is null ||
            !_libraries.TryGetValue("Symbol", out var librarySymbol))
        {
            return false;
        }

        var isGlobalSymbol = ReferenceEquals(symbolValue, librarySymbol) ||
            symbolValue.FunctionDeclaration is { Source.FilePath: var sourcePath } &&
            sourcePath.StartsWith("<bundled>/", StringComparison.Ordinal) ||
            symbolValue.VariableDeclaration is { Source.FilePath: var variablePath } &&
            variablePath.StartsWith("<bundled>/", StringComparison.Ordinal);
        if (!isGlobalSymbol)
        {
            return false;
        }

        uniqueSymbolType = new LiteralType(
            new ExpressionSyntaxValue($"typeof {symbol.Name}"),
            PrimitiveType.Symbol);
        return true;
    }

    // Export-assignment namespaces expose synthetic runtime members. The module binder creates
    // placeholder `any` properties for callable/class members; recover the declared member from
    // the nested namespace binder so imported callbacks retain their real signatures.
    private static bool IsOpaqueExportEqualsNamespaceProperty(ValueSymbol symbol) =>
        TypeRelations.Materialize(symbol.Type) is PrimitiveType { IsAny: true } &&
        symbol.VariableDeclaration is null &&
        symbol.FunctionDeclaration is null &&
        symbol.ClassDeclaration is null &&
        symbol.EnumDeclaration is null &&
        symbol.ExportExpressionDeclaration is null &&
        symbol is not ImportedValueSymbol and not NamespaceValueSymbol;

    private static (ModuleBinder Owner, ValueSymbol Symbol)? TryResolveExportEqualsNamespaceMember(
        ModuleBinder owner,
        string exportName)
    {
        foreach (var statement in owner.Module.Syntax.Statements)
        {
            if (statement is not ExportAssignmentSyntax
                {
                    IsExportEquals: true,
                    Expression: IdentifierExpressionSyntax identifier,
                })
            {
                continue;
            }

            var namespaceBinder = owner.GetNestedNamespaceBinder(identifier.Value);
            if (namespaceBinder is null)
            {
                continue;
            }

            var lookup = namespaceBinder.ResolveExportCore(exportName, new HashSet<ExportLookupKey>());
            if (lookup.Status == ExportLookupStatus.Found &&
                lookup.Binding is { Owner: { } memberOwner, ValueSymbol: { } member })
            {
                return (memberOwner, member);
            }
        }

        return null;
    }

    private TsType ResolveValueForTypeQuery(ValueSymbol symbol)
    {
        if (!symbol.IsTypeResolved)
        {
            ResolveValueSymbolType(symbol, topLevel: false);
        }

        return symbol.Type;
    }

    private FunctionType ResolveFunctionSignature(
        FunctionDeclarationSyntax declaration,
        out IReadOnlyDictionary<string, TsType> environment,
        IReadOnlyDictionary<string, TsType>? outerEnvironment = null,
        FunctionType? contextualType = null,
        IReadOnlyList<ParameterType>? contextualParameters = null)
    {
        var resolvedEnvironment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters, outerEnvironment);
        environment = resolvedEnvironment;
        var isAsync = (declaration.Modifiers & SyntaxModifiers.Async) != 0 && !declaration.IsGenerator;
        var runtimeParameters = TypeResolver.GetRuntimeParameters(declaration.Parameters);
        var parameters = new ParameterType[runtimeParameters.Count];
        var parameterValueBindings = TypeResolver.CreateTypeQueryBindings();
        for (var runtimeParameterIndex = 0; runtimeParameterIndex < runtimeParameters.Count; runtimeParameterIndex++)
        {
            var parameter = runtimeParameters[runtimeParameterIndex];
            var contextualParameter = contextualType is not null && runtimeParameterIndex < contextualType.Parameters.Count
                ? contextualType.Parameters[runtimeParameterIndex]
                : contextualParameters is not null && runtimeParameterIndex < contextualParameters.Count
                    ? contextualParameters[runtimeParameterIndex]
                    : null;
            parameters[runtimeParameterIndex] = _resolver.ResolveParameterWithTypeQueryBindings(
                parameter,
                resolvedEnvironment,
                parameterValueBindings,
                reportUnusedRenames: declaration.Body is null,
                contextualParameter);
        }
        TypePredicateInfo? typePredicate = null;
        TsType returnType;
        if (declaration.ReturnType is TypePredicateSyntax predicate)
        {
            typePredicate = TypePredicateInfo.FromSyntax(
                predicate,
                predicate.Type is null
                    ? null
                    : _resolver.ResolveTypeWithTypeQueryBindings(predicate.Type, resolvedEnvironment, parameterValueBindings));
            returnType = predicate.IsAsserts ? PrimitiveType.Void : PrimitiveType.Boolean;
        }
        else if (declaration.ReturnType is not null)
        {
            returnType = _resolver.ResolveTypeWithTypeQueryBindings(
                declaration.ReturnType,
                resolvedEnvironment,
                parameterValueBindings);
        }
        else if (isAsync && contextualType is not null && !contextualType.ReturnType.IsAny)
        {
            returnType = contextualType.ReturnType;
        }
        else
        {
            var inferredReturnType = _resolver.InferFunctionReturnType(declaration, resolvedEnvironment);
            returnType = isAsync
                ? WrapPromiseType(inferredReturnType)
                : declaration.IsGenerator
                    ? WrapGeneratorReturnType(PrimitiveType.Any, inferredReturnType)
                    : inferredReturnType;
        }

        var functionTypeParameters = TypeResolver.GetTypeParameters(resolvedEnvironment, declaration.TypeParameters);
        var functionType = new FunctionType(
            parameters,
            returnType,
            declaration.Name.Value,
            typeParameters: functionTypeParameters,
            typePredicate: typePredicate);
        AttachNonNullReturnMetadata(functionType, declaration.ReturnType, functionTypeParameters);
        AttachNestedNonNullReturnMetadata(returnType, declaration.ReturnType);
        return functionType;
    }

    private FunctionType CheckFunctionExpression(
        FunctionExpressionSyntax expression,
        FunctionType? contextualType = null,
        IReadOnlyList<ParameterType>? contextualParameters = null)
    {
        var outerEnvironment = CurrentTypeEnvironment;
        var inferredFunctionType = CheckFunctionDeclaration(
            expression.Declaration,
            outerEnvironment,
            contextualType,
            isFunctionExpression: true,
            contextualParameters: contextualParameters);
        return inferredFunctionType ?? ResolveFunctionSignature(
            expression.Declaration,
            out _,
            outerEnvironment,
            contextualType,
            contextualParameters);
    }

    private TsType ResolveValueFunctionType(ValueSymbol symbol, FunctionDeclarationSyntax function)
    {
        var declarations = symbol.FunctionDeclarations;
        var overloads = declarations.Where(static declaration => declaration.Body is null).ToArray();
        if (overloads.Length > 1 || overloads.Length == 1 && declarations.Count > 1)
        {
            var signatures = overloads
                .Select(declaration => ResolveFunctionSignature(declaration, out _))
                .ToArray();
            return new ObjectType(symbol.Name, callSignatures: signatures);
        }

        return ResolveFunctionSignature(function, out _);
    }

    private void CheckTopLevelStatements()
    {
        var topLevelDeclarations = new HashSet<VariableDeclarationSyntax>(
            SyntaxIdentityComparer<VariableDeclarationSyntax>.Instance);
        foreach (var statement in _sourceFile.Statements)
        {
            if (statement is not VariableStatementSyntax variableStatement)
            {
                continue;
            }

            foreach (var declaration in variableStatement.DeclarationList.Declarations)
            {
                topLevelDeclarations.Add(declaration);
            }
        }

        var topLevelLexicalScope = new Dictionary<string, ValueSymbol>(StringComparer.Ordinal);
        foreach (var symbol in _values.Values)
        {
            if (symbol.VariableDeclaration is { } declaration &&
                topLevelDeclarations.Contains(declaration))
            {
                // A top-level binding is not initialized until its declaration is reached.
                // Resetting here overrides the conservative initialized-by-initializer seed
                // from InitializeTopLevelFlow now that sequential statement checking begins.
                var assigned = declaration.HasExclamation ||
                    (symbol.Modifiers & SyntaxModifiers.Declare) != 0;
                _flow.Assigned[symbol] = assigned;
                if (!assigned)
                {
                    _flow.Narrowed.Remove(symbol);
                }
            }

            if (symbol.VariableDeclaration is not { } lexicalDeclaration ||
                !topLevelDeclarations.Contains(lexicalDeclaration) ||
                (symbol.Modifiers & SyntaxModifiers.Declare) != 0 ||
                symbol.DeclarationKind is not (SyntaxKind.LetKeyword or SyntaxKind.ConstKeyword or SyntaxKind.UsingKeyword))
            {
                continue;
            }

            topLevelLexicalScope.TryAdd(symbol.Name, symbol);
            _lexicalDeclarationScopes[symbol] = topLevelLexicalScope;
        }

        _localScopes.Push(topLevelLexicalScope);
        try
        {
            foreach (var statement in _sourceFile.Statements)
            {
                switch (statement)
                {
                    case FunctionDeclarationSyntax function:
                        CheckIllegalStatementDecorators(function);
                        CheckFunctionDeclaration(function);
                        break;
                    case ClassDeclarationSyntax classDeclaration:
                        CheckLegacyClassMemberDecorators(classDeclaration.Members, classDeclaration.TypeParameters);
                        CheckClassStaticBlocks(classDeclaration);
                        break;
                    case EnumDeclarationSyntax enumDeclaration:
                        CheckIllegalStatementDecorators(enumDeclaration);
                        var topLevelEnumSymbol = _types.TryGetValue(enumDeclaration.Name.Value, out var enumTypeSymbol)
                            ? enumTypeSymbol as EnumSymbol
                            : null;
                        CheckEnumDeclaration(enumDeclaration, topLevelEnumSymbol);
                        break;
                    case InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax:
                        CheckIllegalStatementDecorators(statement);
                        break;
                    case VariableStatementSyntax variableStatement:
                        CheckIllegalStatementDecorators(variableStatement);
                        ResolveSecondaryTopLevelVariableStatement(variableStatement);
                        CheckTopLevelVariableStatement(variableStatement);
                        break;
                    case ModuleDeclarationSyntax { Name: IdentifierNameSyntax namespaceName } moduleDeclaration
                        when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleDeclaration) is { } namespaceBlock:
                        CheckIllegalStatementDecorators(moduleDeclaration);
                        CheckNamespaceBlock(namespaceBlock, [namespaceName.Value]);
                        break;
                    default:
                        _flow = _flow.Clone();
                        var result = CheckStatement(statement);
                        _flow = MergeStates(result.Normals) ?? new FlowState { IsUnreachable = true };
                        break;
                }
            }
        }
        finally
        {
            _localScopes.Pop();
        }
    }

    private void CheckTopLevelVariableStatement(VariableStatementSyntax statement)
    {
        ReportRestrictedLexicalBindingNames(statement.DeclarationList);
        _topLevelInitializerFlowDepth++;
        try
        {
            foreach (var declaration in statement.DeclarationList.Declarations)
            {
                ValueSymbol? symbol = null;
                TsType? declaredType = null;
                var isSecondaryVarDeclaration = false;
                if (declaration.Name is IdentifierNameSyntax declaredIdentifier &&
                    _values.TryGetValue(declaredIdentifier.Value, out var declaredSymbol) &&
                    (ReferenceEquals(declaredSymbol.VariableDeclaration, declaration) ||
                     (_secondaryTopLevelVarDeclarations.TryGetValue(declaredSymbol, out var mergedVarDeclarations) &&
                      mergedVarDeclarations.Contains(declaration))))
                {
                    symbol = declaredSymbol;
                    isSecondaryVarDeclaration = !ReferenceEquals(declaredSymbol.VariableDeclaration, declaration);
                    if (!symbol.IsTypeResolved)
                    {
                        ResolveValueSymbolType(symbol, topLevel: false);
                    }

                    declaredType = symbol.Type;
                }

                TsType? initializerType = null;
                var hasPrecheckedInitializer = false;
                TsType? precheckedFlowType = null;
                if (declaration.Initializer is { } initializer)
                {
                    if (_precheckedTopLevelInitializerTypes.TryGetValue(declaration, out var prechecked))
                    {
                        initializerType = prechecked.InitializerType;
                        precheckedFlowType = prechecked.FlowType;
                        hasPrecheckedInitializer = true;
                    }
                    else
                    {
                        var emitDeferredInitializerDiagnostics =
                            _deferredTopLevelInitializerBodies.Contains(declaration);
                        if (emitDeferredInitializerDiagnostics)
                        {
                            _topLevelInitializerFlowDepth--;
                        }

                        try
                        {
                            initializerType = declaredType is null
                                ? CheckExpression(initializer)
                                : CheckExpressionWithContextPropagated(initializer, declaredType).Type;
                        }
                        finally
                        {
                            if (emitDeferredInitializerDiagnostics)
                            {
                                _topLevelInitializerFlowDepth++;
                            }
                        }
                    }
                }

                if (symbol is not null)
                {
                    if (CanUseEvolvingArrayType(symbol, declaration, statement.Modifiers))
                    {
                        _evolvingArraySymbols.Add(symbol);
                    }

                    var assigned = declaration.Initializer is not null ||
                        declaration.HasExclamation ||
                        (symbol.Modifiers & SyntaxModifiers.Declare) != 0;
                    if (isSecondaryVarDeclaration && !assigned)
                    {
                        // A secondary var declaration without an initializer does not clear a
                        // prior assignment in the flow graph.
                        continue;
                    }

                    _flow.Assigned[symbol] = assigned;
                    if (assigned && initializerType is not null)
                    {
                        var targetType = symbol.Type;
                        TsType flowType;
                        if (_evolvingArraySymbols.Contains(symbol) &&
                            IsEmptyArrayLiteral(declaration.Initializer))
                        {
                            flowType = CreateEvolvingArrayFlowType(PrimitiveType.Never);
                        }
                        else if (hasPrecheckedInitializer && precheckedFlowType is not null)
                        {
                            flowType = precheckedFlowType;
                        }
                        else
                        {
                            flowType = WidenFlowInitializerType(initializerType, targetType, preserveInitializer: false);
                            if (TypeRelations.Materialize(initializerType).IsAny ||
                                !IsSameInstantiationOrAssignable(initializerType, targetType))
                            {
                                flowType = targetType;
                            }
                        }

                        SetFlowType(_flow, symbol, flowType);
                    }
                    else if (!assigned)
                    {
                        _flow.Narrowed.Remove(symbol);
                    }
                }
                else if (declaration.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                {
                    var assigned = declaration.Initializer is not null ||
                        declaration.HasExclamation ||
                        (statement.Modifiers & SyntaxModifiers.Declare) != 0;
                    foreach (var boundSymbol in _values.Values)
                    {
                        if (!ReferenceEquals(boundSymbol.VariableDeclaration, declaration))
                        {
                            continue;
                        }

                        _flow.Assigned[boundSymbol] = assigned;
                        if (assigned)
                        {
                            SetFlowType(_flow, boundSymbol, boundSymbol.Type);
                        }
                        else
                        {
                            _flow.Narrowed.Remove(boundSymbol);
                        }
                    }
                }
            }
        }
        finally
        {
            _topLevelInitializerFlowDepth--;
        }
    }

    private static bool CanReusePrecheckedTopLevelInitializer(ExpressionSyntax? expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression switch
        {
            LiteralExpressionSyntax => true,
            ArrayLiteralExpressionSyntax array => array.Elements.All(
                static element => element is not SpreadElementSyntax && CanReusePrecheckedTopLevelInitializer(element)),
            ObjectLiteralExpressionSyntax obj => obj.Properties.Count > 0 && obj.Properties.All(
                static property => property is PropertyAssignmentSyntax assignment &&
                                   CanReusePrecheckedTopLevelInitializer(assignment.Initializer)),
            _ => false,
        };
    }

    private void CheckNamespaceBlock(ModuleBlockSyntax block, IReadOnlyList<string> namespacePath)
    {
        _localScopes.Push(CreateNamespaceBlockScope(namespacePath));
        var pushedScopes = _resolver.PushNamespaceScopes(namespacePath);
        _namespaceBlockDepth++;
        try
        {
            PredeclareNamespaceBlockValues(block);
            foreach (var statement in block.Statements)
            {
                switch (statement)
                {
                    case FunctionDeclarationSyntax functionDeclaration:
                        CheckIllegalStatementDecorators(functionDeclaration);
                        CheckFunctionDeclaration(functionDeclaration);
                        break;
                    case VariableStatementSyntax variableStatement:
                        CheckIllegalStatementDecorators(variableStatement);
                        CheckLocalVariableStatement(variableStatement);
                        break;
                    case EnumDeclarationSyntax enumDeclaration:
                        CheckIllegalStatementDecorators(enumDeclaration);
                        var namespaceScope = _resolver.FindNamespaceScope(namespacePath);
                        var enumSymbol = namespaceScope is not null &&
                                         namespaceScope.Types.TryGetValue(enumDeclaration.Name.Value, out var enumType)
                            ? enumType as EnumSymbol
                            : null;
                        CheckEnumDeclaration(enumDeclaration, enumSymbol);
                        break;
                    case ClassDeclarationSyntax classDeclaration:
                        CheckLegacyClassMemberDecorators(classDeclaration.Members, classDeclaration.TypeParameters);
                        CheckClassStaticBlocks(classDeclaration);
                        break;
                    case ExpressionStatementSyntax:
                        _ = CheckStatement(statement);
                        break;
                    case ExportAssignmentSyntax exportAssignment:
                        CheckIllegalStatementDecorators(exportAssignment);
                        _ = CheckExpression(exportAssignment.Expression);
                        break;
                    case ImportEqualsDeclarationSyntax importEquals:
                        CheckIllegalStatementDecorators(importEquals);
                        break;
                    case ModuleDeclarationSyntax { Name: IdentifierNameSyntax nestedName } nestedDeclaration
                        when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(nestedDeclaration) is { } nestedBlock:
                        CheckIllegalStatementDecorators(nestedDeclaration);
                        CheckNamespaceBlock(nestedBlock, [.. namespacePath, nestedName.Value]);
                        break;
                }
            }
        }
        finally
        {
            _namespaceBlockDepth--;
            _resolver.PopNamespaceScopes(pushedScopes);
            _localScopes.Pop();
        }
    }

    private void PredeclareNamespaceBlockValues(ModuleBlockSyntax block)
    {
        if (_localScopes.Count == 0)
        {
            return;
        }

        var scope = _localScopes.Peek();
        var functions = new Dictionary<string, List<FunctionDeclarationSyntax>>(StringComparer.Ordinal);
        var functionOrder = new List<string>();
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax variableStatement:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        if (declaration.Name is not IdentifierNameSyntax name || declaration.Type is null)
                        {
                            continue;
                        }

                        if (!scope.TryGetValue(name.Value, out var symbol))
                        {
                            symbol = new ValueSymbol(name.Value, default);
                            scope[name.Value] = symbol;
                        }

                        symbol.Type = _resolver.ResolveType(declaration.Type, CurrentTypeEnvironment);
                        symbol.IsTypeResolved = true;
                    }

                    break;
                case FunctionDeclarationSyntax functionDeclaration:
                    if (!functions.TryGetValue(functionDeclaration.Name.Value, out var declarations))
                    {
                        declarations = [];
                        functions[functionDeclaration.Name.Value] = declarations;
                        functionOrder.Add(functionDeclaration.Name.Value);
                    }

                    declarations.Add(functionDeclaration);
                    break;
            }
        }

        foreach (var functionName in functionOrder)
        {
            var declarations = functions[functionName];
            var overloads = declarations.Where(static declaration => declaration.Body is null).ToArray();
            TsType functionType;
            if (overloads.Length > 1 || overloads.Length == 1 && declarations.Count > 1)
            {
                functionType = new ObjectType(
                    functionName,
                    callSignatures: overloads
                        .Select(declaration => ResolveFunctionSignature(declaration, out _))
                        .ToArray());
            }
            else
            {
                functionType = ResolveFunctionSignature(declarations[0], out _);
            }

            if (!scope.TryGetValue(functionName, out var symbol))
            {
                symbol = new ValueSymbol(functionName, default);
                scope[functionName] = symbol;
            }

            symbol.Type = functionType;
            symbol.IsTypeResolved = true;
        }
    }

    private Dictionary<string, ValueSymbol> CreateNamespaceBlockScope(IReadOnlyList<string> namespacePath)
    {
        var scope = new Dictionary<string, ValueSymbol>(StringComparer.Ordinal);
        for (var length = 1; length <= namespacePath.Count; length++)
        {
            var currentPath = namespacePath.Take(length).ToArray();
            var namespaceScope = _resolver.FindNamespaceScope(currentPath);
            if (namespaceScope is null)
            {
                continue;
            }

            foreach (var type in namespaceScope.Types.Keys)
            {
                scope.TryAdd(type, new ValueSymbol(type, default) { Type = PrimitiveType.Any, IsTypeResolved = true });
            }

            foreach (var value in namespaceScope.Values.Keys)
            {
                scope.TryAdd(value, new ValueSymbol(value, default) { Type = PrimitiveType.Any, IsTypeResolved = true });
            }

            foreach (var nestedName in namespaceScope.Namespaces.Keys)
            {
                if (namespaceScope.Namespaces.TryGetValue(nestedName, out var nestedScope))
                {
                    scope.TryAdd(
                        nestedName,
                        new ValueSymbol(nestedName, default)
                        {
                            Type = CreateNamespaceScopeObjectType(nestedName, nestedScope),
                            IsTypeResolved = true,
                        });
                }
            }
        }

        return scope;
    }

    private static ObjectType CreateNamespaceScopeObjectType(string name, NamespaceScope scope)
    {
        return new ObjectType(name, () =>
        {
            var properties = new List<TsProperty>();
            foreach (var member in scope.ExportedTypes.Keys.Concat(scope.ExportedValues.Keys))
            {
                properties.Add(new TsProperty(member, PrimitiveType.Any, false, false));
            }

            foreach (var nestedName in scope.ExportedNamespaces)
            {
                if (scope.Namespaces.TryGetValue(nestedName, out var nestedScope))
                {
                    properties.Add(new TsProperty(
                        nestedName,
                        CreateNamespaceScopeObjectType(nestedName, nestedScope),
                        false,
                        false));
                }
            }

            return properties;
        });
    }

    private FunctionType? CheckFunctionDeclaration(
        FunctionDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType>? outerEnvironment = null,
        FunctionType? contextualType = null,
        TsType? thisType = null,
        bool isConstructor = false,
        bool isFunctionExpression = false,
        bool isMethod = false,
        IReadOnlyList<ParameterType>? contextualParameters = null)
    {
        if (declaration.Body is null)
        {
            return null;
        }

        var isImmediatelyInvoked = ReferenceEquals(_pendingIifeFunction, declaration);
        if (isImmediatelyInvoked)
        {
            _pendingIifeFunction = null;
        }

        var parameters = ResolveFunctionSignature(
            declaration,
            out var environment,
            outerEnvironment,
            contextualType,
            contextualParameters);
        var isAsync = (declaration.Modifiers & SyntaxModifiers.Async) != 0 && !declaration.IsGenerator;
        var asyncReturnType = isAsync && IsPromiseReturnType(parameters.ReturnType) ? parameters.ReturnType : null;
        var asyncReturnDiagnosticSpan = isAsync && declaration.ReturnType is not null && asyncReturnType is not null
            ? declaration.Name.Value.Length > 0 ? declaration.Name.Span : declaration.Span
            : (TextSpan?)null;
        var bodyReturnType = isAsync
            ? UnwrapAwaitType(parameters.ReturnType, asyncReturnDiagnosticSpan, asyncReturn: true)
            : parameters.ReturnType;
        var asyncReturnExpressionContext = isAsync &&
            asyncReturnType is not null &&
            (declaration.ReturnType is not null || contextualType is not null)
            ? CreateAsyncReturnExpressionContext(bodyReturnType)
            : null;
        // Provenance: upstream checks function expression return expressions against the
        // contextual signature return type (checkFunctionExpression -> getContextualType).
        // Arrows already propagate this context; apply the same rule to unannotated
        // non-async function expressions so new Promise((resolve) => ...) in a
        // () => Promise<T> context receives T and declared defaults such as
        // Promise.then's TResult2 = never remain meaningful.
        var contextualReturnType = !isConstructor &&
            !isAsync &&
            !declaration.IsGenerator &&
            declaration.ReturnType is null &&
            contextualType?.ReturnType is { } declaredContextualReturn
            ? declaredContextualReturn
            : null;
        if (isAsync && declaration.ReturnType is not null && asyncReturnType is null)
        {
            Report(declaration.ReturnType.Span, 1064, DiagnosticMessages.Format(1064, parameters.ReturnType.DisplayName));
        }
        if (Strict)
        {
            var contextualParameterIndex = 0;
            for (var i = 0; i < declaration.Parameters.Count; i++)
            {
                var parameterSyntax = declaration.Parameters[i];
                var isThisParameter = parameterSyntax.Name is IdentifierNameSyntax { Value: "this" };
                var hasContextualParameter = !isThisParameter &&
                    (contextualType is not null && contextualParameterIndex < contextualType.Parameters.Count ||
                     contextualParameters is not null && contextualParameterIndex < contextualParameters.Count);
                if (!isThisParameter)
                {
                    contextualParameterIndex++;
                }

                if (!isThisParameter && parameterSyntax.Type is null && parameterSyntax.Initializer is null && !hasContextualParameter && parameterSyntax.Name is IdentifierNameSyntax parameterName)
                {
                    Report(parameterSyntax.Span, 7006, DiagnosticMessages.Format(7006, parameterName.Value, "any"));
                }
            }
        }

        var collectInferredReturns = !isConstructor &&
            !isAsync &&
            !declaration.IsGenerator &&
            declaration.ReturnType is null &&
            contextualType is null;
        ValueSymbol? inferredFunctionSymbol = null;
        // Class member names are not lexical bindings in method bodies. Skip outer-symbol
        // lookup for methods so an inferred method return type cannot replace a same-named
        // imported or module-level value used by other members.
        if (collectInferredReturns && !isMethod && declaration.Name.Value.Length > 0)
        {
            if (TryLookupLocalValue(declaration.Name.Value, out var localFunction) &&
                !IsLocalEnumValueSymbol(localFunction) &&
                SymbolOwnsFunctionDeclaration(localFunction, declaration))
            {
                inferredFunctionSymbol = localFunction;
            }
            else if (_values.TryGetValue(declaration.Name.Value, out var globalFunction) &&
                     SymbolOwnsFunctionDeclaration(globalFunction, declaration))
            {
                inferredFunctionSymbol = globalFunction;
            }
        }

        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        var functionScope = _localScopes.Peek();
        var functionFlow = new FlowState();
        if (_sourceFile.IsExternalModule)
        {
            var capturedVariables = new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
            var skipFunctionScope = true;
            foreach (var scope in _localScopes)
            {
                if (skipFunctionScope)
                {
                    skipFunctionScope = false;
                    continue;
                }

                foreach (var captured in scope.Values)
                {
                    capturedVariables.Add(captured);
                }
            }

            foreach (var topLevel in _values.Values)
            {
                capturedVariables.Add(topLevel);
            }

            functionFlow.OuterVariables = capturedVariables;
            foreach (var assignment in _flow.Assigned)
            {
                if (capturedVariables.Contains(assignment.Key) &&
                    _values.TryGetValue(assignment.Key.Name, out var topLevel) &&
                    ReferenceEquals(topLevel, assignment.Key) &&
                    assignment.Key.VariableDeclaration is { Initializer: null, HasExclamation: false } &&
                    (assignment.Key.Modifiers & SyntaxModifiers.Declare) == 0)
                {
                    functionFlow.Assigned[assignment.Key] = assignment.Value;
                }
            }
        }

        var runtimeParameterOffset = 0;
        TsType? explicitThisType = null;
        if (declaration.Parameters.Count > 0 &&
            declaration.Parameters[0].Name is IdentifierNameSyntax { Value: "this" })
        {
            var thisParameter = declaration.Parameters[0];
            runtimeParameterOffset = 1;
            explicitThisType = thisParameter.Type is not null
                ? _resolver.ResolveType(thisParameter.Type, environment)
                : PrimitiveType.Any;
        }

        var thisTypeBeforeParameterBinding = _currentThisType;
        _currentThisType = explicitThisType ?? thisType ?? thisTypeBeforeParameterBinding;
        _typeEnvironments.Push(environment);
        try
        {
            if (explicitThisType is not null)
            {
                BindParameterPattern(declaration.Parameters[0].Name, explicitThisType, functionScope, functionFlow);
            }

            for (var i = 0; i < parameters.Parameters.Count; i++)
            {
                var parameter = parameters.Parameters[i];
                var parameterSyntax = declaration.Parameters[i + runtimeParameterOffset];
                var contextualParameter = contextualType is not null && i < contextualType.Parameters.Count
                    ? contextualType.Parameters[i]
                    : contextualParameters is not null && i < contextualParameters.Count
                        ? contextualParameters[i]
                        : null;
                var parameterType = ResolveFunctionBodyParameterType(
                    parameterSyntax,
                    parameter,
                    contextualParameter,
                    environment);
                BindParameterPattern(parameterSyntax.Name, parameterType, functionScope, functionFlow);
            }
        }
        finally
        {
            _typeEnvironments.Pop();
            _currentThisType = thisTypeBeforeParameterBinding;
        }

        PushBlockScopes(declaration.Body, isFunctionBody: true, lexicalTypeEnvironment: environment);
        Dictionary<VariableDeclarationSyntax, ValueSymbol> hoisted;
        try
        {
            hoisted = HoistFunctionScope(declaration.Body, functionScope, environment);
        }
        catch
        {
            PopBlockScopes();
            _localScopes.Pop();
            throw;
        }

        ReportFunctionBodyEnumScopeConflicts(declaration.Body, functionScope);

        // Every non-arrow function has a runtime `arguments` binding. Arrow functions keep
        // looking it up through the enclosing function scope because they do not own one.
        functionScope.TryAdd(
            "arguments",
            new ValueSymbol("arguments", declaration.Name.Span)
            {
                IsTypeResolved = false,
                DeferredTypeResolver = ResolveImplicitArgumentsType,
            });
        _hoistedDeclarationScopes.Push(hoisted);
        _typeEnvironments.Push(environment);
        var previousFlow = _flow;
        var previousReturn = _currentReturnType;
        var previousAsyncReturn = _currentAsyncReturnType;
        var previousAsyncReturnExpressionContext = _currentAsyncReturnExpressionContext;
        var previousContextualReturn = _currentReturnTypeIsContextual;
        var previousInferredReturn = _currentReturnTypeWasInferred;
        var previousHasReturn = _hasReturnValue;
        var previousThis = _currentThisType;
        var previousConstructorWritablePropertyNames = _constructorWritablePropertyNames;
        var previousStaticBlockClass = _currentStaticBlockClass;
        var previousStaticBlockControlContext = _inStaticBlockControlContext;
        var previousEnumMemberInitializerContext = _inEnumMemberInitializerContext;
        var previousInGenerator = _inGeneratorFunction;
        var previousGeneratorHasReturnType = _currentGeneratorHasReturnType;
        _flow = functionFlow;
        SeedCapturedParameterNarrowings(previousFlow, functionFlow, functionScope, hoisted.Values);
        _currentReturnType = isConstructor ? PrimitiveType.Any : contextualReturnType ?? bodyReturnType;
        _currentAsyncReturnType = isConstructor ? null : asyncReturnType;
        _currentAsyncReturnExpressionContext = isConstructor ? null : asyncReturnExpressionContext;
        _currentReturnTypeIsContextual = contextualReturnType is not null;
        _currentReturnTypeWasInferred = collectInferredReturns;
        ReturnTypeCollector? returnTypeCollector = null;
        if (collectInferredReturns)
        {
            returnTypeCollector = new ReturnTypeCollector();
            _returnTypeCollectors.Push(returnTypeCollector);
        }
        _inGeneratorFunction = declaration.IsGenerator;
        _currentGeneratorHasReturnType = declaration.IsGenerator && declaration.ReturnType is not null;
        _currentThisType = explicitThisType ?? thisType ?? previousThis;
        _constructorWritablePropertyNames = isConstructor
            ? CollectConstructorWritablePropertyNames(thisType)
            : null;
        _currentStaticBlockClass = null;
        _inStaticBlockControlContext = false;
        _inEnumMemberInitializerContext = false;
        _hasReturnValue = false;
        _functionNestingDepth++;
        if (!isImmediatelyInvoked)
        {
            _controlFlowNestingDepth++;
        }

        _jumpContexts.Push(new JumpContext(JumpContextKind.FunctionBoundary));
        FunctionType? checkedInferredFunctionType = null;
        FlowState? propagationFlow = null;
        try
        {
            var bodyResult = CheckBlockContents(declaration.Body);
            _flow = MergeStates(bodyResult.Normals) ?? new FlowState { IsUnreachable = true };
            if (_iifeCallDepth > 0)
            {
                propagationFlow = MergeStates(bodyResult.Normals.Concat(bodyResult.Terminating)) ?? _flow;
            }

            if (collectInferredReturns)
            {
                var inferredReturnType = FinalizeInferredReturnType(
                    returnTypeCollector!,
                    hasReachableEnd: bodyResult.Normals.Count > 0,
                    contextualReturnType: contextualType is null ? null : bodyReturnType,
                    isAsync: false,
                    inferNeverForUnreachableEnd: isFunctionExpression);
                checkedInferredFunctionType = new FunctionType(
                    parameters.Parameters,
                    inferredReturnType,
                    parameters.Name,
                    typeParameters: parameters.TypeParameters,
                    typePredicate: parameters.TypePredicate,
                    aliasDisplayName: parameters.AliasDisplayName);
                if (inferredFunctionSymbol is not null)
                {
                    if (inferredFunctionSymbol.Type is ObjectType overloads &&
                        inferredFunctionSymbol.FunctionDeclarations.Any(static candidate => candidate.Body is null))
                    {
                        FunctionOverloadMetadataStore.Table.Remove(checkedInferredFunctionType);
                        FunctionOverloadMetadataStore.Table.Add(checkedInferredFunctionType, overloads);
                    }

                    inferredFunctionSymbol.Type = checkedInferredFunctionType;
                    inferredFunctionSymbol.IsTypeResolved = true;
                }
            }

            if (!isConstructor &&
                !declaration.IsGenerator &&
                declaration.ReturnType is not null &&
                !ReturnTypeAllowsMissingValue(declaration.ReturnType, bodyReturnType) &&
                bodyResult.Normals.Count > 0)
            {
                if (!_hasReturnValue)
                {
                    Report(declaration.Name.Span, 2355, DiagnosticMessages.Format(2355));
                }
                else
                {
                    Report(declaration.ReturnType?.Span ?? declaration.Name.Span, 2366, DiagnosticMessages.Format(2366));
                }
            }
        }
        finally
        {
            _jumpContexts.Pop();
            _functionNestingDepth--;
            if (!isImmediatelyInvoked)
            {
                _controlFlowNestingDepth--;
            }

            if (_iifeCallDepth > 0)
            {
                PropagateIifeAssignments(previousFlow, propagationFlow ?? _flow);
            }

            _flow = previousFlow;
            _currentReturnType = previousReturn;
            _currentAsyncReturnType = previousAsyncReturn;
            _currentAsyncReturnExpressionContext = previousAsyncReturnExpressionContext;
            _currentReturnTypeIsContextual = previousContextualReturn;
            _currentReturnTypeWasInferred = previousInferredReturn;
            if (collectInferredReturns)
            {
                _returnTypeCollectors.Pop();
            }
            _hasReturnValue = previousHasReturn;
            _currentThisType = previousThis;
            _constructorWritablePropertyNames = previousConstructorWritablePropertyNames;
            _currentStaticBlockClass = previousStaticBlockClass;
            _inStaticBlockControlContext = previousStaticBlockControlContext;
            _inEnumMemberInitializerContext = previousEnumMemberInitializerContext;
            _inGeneratorFunction = previousInGenerator;
            _currentGeneratorHasReturnType = previousGeneratorHasReturnType;
            _typeEnvironments.Pop();
            _hoistedDeclarationScopes.Pop();
            PopBlockScopes();
            _localScopes.Pop();
        }

        return checkedInferredFunctionType;
    }

    private static bool SymbolOwnsFunctionDeclaration(
        ValueSymbol symbol,
        FunctionDeclarationSyntax declaration) =>
        ReferenceEquals(symbol.FunctionDeclaration, declaration) ||
        symbol.FunctionDeclarations.Any(candidate => ReferenceEquals(candidate, declaration));

    private static bool ReturnTypeAllowsMissingValue(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type.IsAny || type is ErrorType || type is PrimitiveType { DisplayName: "void" or "undefined" or "any" })
        {
            return true;
        }

        return type is UnionType union && union.Types.Any(ReturnTypeAllowsMissingValue);
    }

    private static bool AllowsMissingContextualAsyncReturn(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (ReturnTypeAllowsMissingValue(type) ||
            type is PrimitiveType { DisplayName: "unknown" } ||
            type is TypeParameterType { ActualConstraint: null })
        {
            return true;
        }

        return type is UnionType union && union.Types.Any(AllowsMissingContextualAsyncReturn);
    }

    private static bool ReturnTypeAllowsMissingValue(TypeSyntax? syntax, TsType rawType)
    {
        // Assertion signatures have an effective void return and may fall through without
        // a return statement, even though their predicate is not represented as void.
        return syntax is TypePredicateSyntax { IsAsserts: true } || ReturnTypeAllowsMissingValue(rawType);
    }

    private TsType WrapPromiseType(TsType rawBodyType)
    {
        var awaited = UnwrapAwaitType(rawBodyType);
        if (_libraries is not null &&
            _libraries.TryGetType("Promise", out var promiseType) &&
            promiseType is InterfaceSymbol promiseInterface)
        {
            return promiseInterface.Instantiate([awaited]);
        }

        return new ObjectType(
            $"Promise<{awaited.DisplayName}>",
            typeArguments: new Dictionary<string, TsType>(StringComparer.Ordinal)
            {
                ["T"] = awaited,
            });
    }

    private TsType CreateAsyncReturnExpressionContext(TsType awaitedType)
    {
        TsType promiseLikeType;
        if (_libraries is not null &&
            _libraries.TryGetType("PromiseLike", out var libraryPromiseLike) &&
            libraryPromiseLike is InterfaceSymbol promiseLikeInterface)
        {
            promiseLikeType = promiseLikeInterface.Instantiate([awaitedType]);
        }
        else
        {
            promiseLikeType = new ObjectType(
                $"PromiseLike<{awaitedType.DisplayName}>",
                typeArguments: new Dictionary<string, TsType>(StringComparer.Ordinal)
                {
                    ["T"] = awaitedType,
                });
        }

        return new UnionType([awaitedType, promiseLikeType]);
    }

    private TsType? CreateAwaitOperandContext(TsType? contextualType)
    {
        if (contextualType is null)
        {
            return null;
        }

        var context = TypeRelations.Materialize(contextualType);
        if (context.IsAny || context is PrimitiveType { DisplayName: "unknown" })
        {
            return null;
        }

        if ((TryGetPromisedTypeOfPromise(context, out _, out _)) ||
            context is UnionType union &&
            union.Types.Any(member =>
            {
                var materialized = TypeRelations.Materialize(member);
                return materialized is not UnionType &&
                    TryGetPromisedTypeOfPromise(materialized, out _, out _);
            }))
        {
            return context;
        }

        return CreateAsyncReturnExpressionContext(context);
    }

    private static bool IsPromiseReturnType(TsType rawType)
    {
        if (TypeRelations.Materialize(rawType) is not ObjectType { Name: { } name })
        {
            return false;
        }

        var genericStart = name.IndexOf('<');
        var baseName = genericStart < 0 ? name : name[..genericStart];
        return baseName == "Promise";
    }

    private TsType ResolveImplicitArgumentsType()
    {
        if (_libraries is not null && _libraries.TryGetType("IArguments", out var argumentsType))
        {
            return argumentsType is InterfaceSymbol interfaceSymbol
                ? interfaceSymbol.Instantiate([])
                : argumentsType.Type;
        }

        return PrimitiveType.Any;
    }

    private bool IsNullishFlowInitializer(ExpressionSyntax? initializer)
    {
        while (initializer is ParenthesizedExpressionSyntax parenthesized)
        {
            initializer = parenthesized.Expression;
        }

        return initializer is LiteralExpressionSyntax { Kind: SyntaxKind.NullLiteralExpression } ||
            initializer is IdentifierExpressionSyntax { Value: "undefined" } &&
            !TryLookupValueIncludingGlobals("undefined", out _);
    }

    private Dictionary<VariableDeclarationSyntax, ValueSymbol> HoistFunctionScope(
        BlockSyntax body,
        Dictionary<string, ValueSymbol> functionScope,
        IReadOnlyDictionary<string, TsType> typeEnvironment)
    {
        var hoisted = new Dictionary<VariableDeclarationSyntax, ValueSymbol>(SyntaxIdentityComparer<VariableDeclarationSyntax>.Instance);

        void Visit(StatementSyntax statement)
        {
            switch (statement)
            {
                case VariableStatementSyntax { DeclarationList.DeclarationKind: SyntaxKind.VarKeyword } variableStatement:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        var symbol = new ValueSymbol(declaration.Name.Value, declaration.Name.Span)
                        {
                            Type = PrimitiveType.Any,
                            IsTypeResolved = true,
                            VariableDeclaration = declaration,
                            Modifiers = variableStatement.Modifiers,
                        };
                        hoisted[declaration] = symbol;
                        functionScope.TryAdd(symbol.Name, symbol);
                    }

                    break;
                case BlockSyntax block:
                    var hasLocalTypeDeclarations = false;
                    foreach (var child in block.Statements)
                    {
                        if (child is InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax or EnumDeclarationSyntax)
                        {
                            hasLocalTypeDeclarations = true;
                            break;
                        }
                    }

                    if (!hasLocalTypeDeclarations)
                    {
                        foreach (var child in block.Statements)
                        {
                            Visit(child);
                        }

                        break;
                    }

                    PushBlockScopes(
                        block,
                        reportConflicts: false,
                        recordEnumSymbols: false,
                        lexicalTypeEnvironment: typeEnvironment);
                    try
                    {
                        foreach (var child in block.Statements)
                        {
                            Visit(child);
                        }
                    }
                    finally
                    {
                        PopBlockScopes();
                    }

                    break;
                case IfStatementSyntax ifStatement:
                    Visit(ifStatement.ThenStatement);
                    if (ifStatement.ElseStatement is not null)
                    {
                        Visit(ifStatement.ElseStatement);
                    }

                    break;
                case WhileStatementSyntax whileStatement:
                    Visit(whileStatement.Statement);
                    break;
                case DoStatementSyntax doStatement:
                    Visit(doStatement.Statement);
                    break;
                case ForStatementSyntax forStatement:
                    if (forStatement.InitializerDeclaration is { DeclarationKind: SyntaxKind.VarKeyword } initializerList)
                    {
                        foreach (var declaration in initializerList.Declarations)
                        {
                            var symbol = new ValueSymbol(declaration.Name.Value, declaration.Name.Span)
                            {
                                Type = PrimitiveType.Any,
                                IsTypeResolved = true,
                                VariableDeclaration = declaration,
                            };
                            hoisted[declaration] = symbol;
                            functionScope.TryAdd(symbol.Name, symbol);
                        }
                    }

                    Visit(forStatement.Statement);
                    break;
                case FunctionDeclarationSyntax nestedFunction:
                    if (!functionScope.ContainsKey(nestedFunction.Name.Value))
                    {
                        functionScope[nestedFunction.Name.Value] = new ValueSymbol(nestedFunction.Name.Value, nestedFunction.Name.Span)
                        {
                            Type = ResolveFunctionSignature(nestedFunction, out _, typeEnvironment),
                            IsTypeResolved = true,
                            FunctionDeclaration = nestedFunction,
                            IsFunction = true,
                            Modifiers = nestedFunction.Modifiers,
                        };
                    }

                    break;
            }
        }

        foreach (var child in body.Statements)
        {
            Visit(child);
        }

        return hoisted;
    }

    private FlowResult CheckStatement(StatementSyntax statement)
    {
        CheckIllegalStatementDecorators(statement);
        switch (statement)
        {
            case BlockSyntax block:
                return CheckBlock(block);
            case VariableStatementSyntax variableStatement:
                return CheckLocalVariableStatement(variableStatement);
            case FunctionDeclarationSyntax nestedFunction:
                if (_localScopes.Count > 0 &&
                    _localScopes.Peek().TryGetValue(nestedFunction.Name.Value, out var conflictingFunctionEnum) &&
                    IsLocalEnumValueSymbol(conflictingFunctionEnum))
                {
                    if (!_functionBodyValueScopes.Contains(_localScopes.Peek()))
                    {
                        var functionSymbol = new ValueSymbol(nestedFunction.Name.Value, nestedFunction.Name.Span)
                        {
                            Type = ResolveFunctionSignature(nestedFunction, out _, CurrentTypeEnvironment),
                            IsTypeResolved = true,
                            FunctionDeclaration = nestedFunction,
                            IsFunction = true,
                            Modifiers = nestedFunction.Modifiers,
                        };
                        NamespaceValueMerger.ReportConflict(
                            _diagnostics,
                            _sourceFile.Source,
                            conflictingFunctionEnum,
                            functionSymbol,
                            nestedFunction.Name.Span,
                            2567);
                    }

                    CheckFunctionDeclaration(nestedFunction, CurrentTypeEnvironment);
                    return FlowResult.FallThrough(_flow.Clone());
                }

                if (!TryLookupLocalValue(nestedFunction.Name.Value, out var symbol))
                {
                    symbol = new ValueSymbol(nestedFunction.Name.Value, nestedFunction.Name.Span)
                    {
                        Type = ResolveFunctionSignature(nestedFunction, out _, CurrentTypeEnvironment),
                        IsTypeResolved = true,
                        FunctionDeclaration = nestedFunction,
                        IsFunction = true,
                        Modifiers = nestedFunction.Modifiers,
                    };
                    DeclareLocal(symbol);
                }

                _flow.Assigned[symbol] = true;
                CheckFunctionDeclaration(nestedFunction, CurrentTypeEnvironment);
                return FlowResult.FallThrough(_flow.Clone());
            case ExpressionStatementSyntax expressionStatement:
                var suppressYieldDiagnostic = UnwrapParentheses(expressionStatement.Expression) is YieldExpressionSyntax;
                TsType expressionStatementType;
                if (suppressYieldDiagnostic)
                {
                    _suppressYieldImplicitAnyDepth++;
                }

                try
                {
                    expressionStatementType = TypeRelations.Materialize(CheckExpression(expressionStatement.Expression));
                }
                finally
                {
                    if (suppressYieldDiagnostic)
                    {
                        _suppressYieldImplicitAnyDepth--;
                    }
                }

                if (expressionStatementType is PrimitiveType { IsNever: true })
                {
                    return FlowResult.Terminate(_flow.Clone());
                }

                return FlowResult.FallThrough(_flow.Clone());
            case EnumDeclarationSyntax enumDeclaration:
                _ = _localEnumSymbols.TryGetValue(enumDeclaration, out var localEnumSymbol);
                CheckEnumDeclaration(enumDeclaration, localEnumSymbol);
                return FlowResult.FallThrough(_flow.Clone());
            case ClassDeclarationSyntax nestedClass:
                if (nestedClass.Name is { } nestedClassName)
                {
                    if (_localScopes.Count > 0 &&
                        _localScopes.Peek().TryGetValue(nestedClassName.Value, out var conflictingClassEnum) &&
                        IsLocalEnumValueSymbol(conflictingClassEnum))
                    {
                        var classValue = new ValueSymbol(nestedClassName.Value, nestedClassName.Span)
                        {
                            Type = PrimitiveType.Any,
                            IsTypeResolved = true,
                            ClassDeclaration = nestedClass,
                        };
                        NamespaceValueMerger.ReportConflict(
                            _diagnostics,
                            _sourceFile.Source,
                            conflictingClassEnum,
                            classValue,
                            nestedClassName.Span,
                            2567);
                    }
                    else if (TryLookupLocalValue(nestedClassName.Value, out var predeclaredClassValue) &&
                        ReferenceEquals(predeclaredClassValue.ClassDeclaration, nestedClass))
                    {
                        _flow.Assigned[predeclaredClassValue] = true;
                    }
                    else if (!TryLookupLocalValue(nestedClassName.Value, out _))
                    {
                        var classValue = new ValueSymbol(nestedClassName.Value, nestedClassName.Span)
                        {
                            Type = PrimitiveType.Any,
                            IsTypeResolved = true,
                            ClassDeclaration = nestedClass,
                        };
                        DeclareLocal(classValue);
                        _flow.Assigned[classValue] = true;
                    }
                }

                CheckLegacyClassMemberDecorators(nestedClass.Members, nestedClass.TypeParameters);
                CheckClassStaticBlocks(nestedClass);
                return FlowResult.FallThrough(_flow.Clone());
            case LabeledStatementSyntax labeledStatement:
                return CheckLabeledStatement(labeledStatement);
            case SwitchStatementSyntax switchStatement:
                return CheckSwitchStatement(switchStatement);
            case ReturnStatementSyntax returnStatement:
                CheckReturnStatement(returnStatement);
                return FlowResult.Terminate(_flow.Clone());
            case TryStatementSyntax tryStatement:
                return CheckTryStatement(tryStatement);
            case ThrowStatementSyntax throwStatement:
                CheckExpression(throwStatement.Expression);
                return FlowResult.Terminate(_flow.Clone());
            case IfStatementSyntax ifStatement:
                return CheckIfStatement(ifStatement);
            case WhileStatementSyntax whileStatement:
                return CheckWhileStatement(whileStatement);
            case ForStatementSyntax forStatement:
                return CheckForStatement(forStatement);
            case DoStatementSyntax doStatement:
                return CheckDoStatement(doStatement);
            case ForInStatementSyntax forInStatement:
                return CheckForInStatement(forInStatement);
            case ForOfStatementSyntax forOfStatement:
                return CheckForOfStatement(forOfStatement);
            case BreakStatementSyntax breakStatement:
                ValidateJumpStatement(breakStatement, breakStatement.Label, isContinue: false);
                return new FlowResult { Breaks = { _flow.Clone() } };
            case ContinueStatementSyntax continueStatement:
                ValidateJumpStatement(continueStatement, continueStatement.Label, isContinue: true);
                return new FlowResult { Continues = { _flow.Clone() } };
            default:
                return FlowResult.FallThrough(_flow.Clone());
        }
    }

    private FlowResult CheckBlock(BlockSyntax block)
    {
        PushBlockScopes(block);
        try
        {
            return CheckBlockContents(block);
        }
        finally
        {
            PopBlockScopes();
        }
    }

    private void PushBlockScopes(
        BlockSyntax block,
        bool reportConflicts = true,
        bool recordEnumSymbols = true,
        bool isFunctionBody = false,
        IReadOnlyDictionary<string, TsType>? lexicalTypeEnvironment = null)
    {
        var valueScope = new Dictionary<string, ValueSymbol>(StringComparer.Ordinal);
        var typeScope = new Dictionary<string, TypeSymbol>(StringComparer.Ordinal);
        _localScopes.Push(valueScope);
        _localTypeScopes.Push(typeScope);
        if (isFunctionBody)
        {
            _functionBodyValueScopes.Add(valueScope);
        }

        try
        {
            PredeclareBlockDeclarations(
                block,
                valueScope,
                typeScope,
                reportConflicts,
                recordEnumSymbols,
                lexicalTypeEnvironment);
        }
        catch
        {
            foreach (var symbol in valueScope.Values)
            {
                _predeclaredLexicalTypeResolvers.Remove(symbol);
            }

            _functionBodyValueScopes.Remove(valueScope);
            _localTypeScopes.Pop();
            _localScopes.Pop();
            throw;
        }
    }

    private void PopBlockScopes()
    {
        _localTypeScopes.Pop();
        var valueScope = _localScopes.Pop();
        if (_predeclaredLexicalTypeResolvers.Count > 0)
        {
            foreach (var symbol in valueScope.Values)
            {
                _predeclaredLexicalTypeResolvers.Remove(symbol);
            }
        }

        _functionBodyValueScopes.Remove(valueScope);
    }

    private void ReportFunctionBodyEnumScopeConflicts(
        BlockSyntax body,
        Dictionary<string, ValueSymbol> functionScope)
    {
        if (_localScopes.Count == 0)
        {
            return;
        }

        var bodyScope = _localScopes.Peek();
        if (!_functionBodyValueScopes.Contains(bodyScope))
        {
            return;
        }

        foreach (var pair in bodyScope)
        {
            if (!IsLocalEnumValueSymbol(pair.Value) ||
                !functionScope.TryGetValue(pair.Key, out var conflictingSymbol))
            {
                continue;
            }

            var isDirectFunction = conflictingSymbol.FunctionDeclarations.Any(
                declaration => body.Statements.Any(statement => ReferenceEquals(statement, declaration)));
            var isHoistedVar = conflictingSymbol.VariableDeclaration is not null;
            var isParameter = conflictingSymbol.VariableDeclaration is null &&
                              conflictingSymbol.FunctionDeclaration is null &&
                              conflictingSymbol.ClassDeclaration is null &&
                              conflictingSymbol.ExportExpressionDeclaration is null &&
                              !IsLocalEnumValueSymbol(conflictingSymbol);
            if (!isDirectFunction && !isHoistedVar && !isParameter)
            {
                continue;
            }

            NamespaceValueMerger.ReportConflict(
                _diagnostics,
                _sourceFile.Source,
                pair.Value,
                conflictingSymbol,
                conflictingSymbol.Span,
                2567);
        }
    }

    private void PredeclareBlockDeclarations(
        BlockSyntax block,
        Dictionary<string, ValueSymbol> valueScope,
        Dictionary<string, TypeSymbol> typeScope,
        bool reportConflicts,
        bool recordEnumSymbols,
        IReadOnlyDictionary<string, TsType>? blockTypeEnvironment = null)
    {
        var declarationEnvironment = blockTypeEnvironment ?? CurrentTypeEnvironment;
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case InterfaceDeclarationSyntax interfaceDeclaration:
                    RegisterBlockInterfaceDeclaration(interfaceDeclaration, typeScope, reportConflicts);
                    break;
                case TypeAliasDeclarationSyntax typeAlias:
                    RegisterBlockTypeAliasDeclaration(typeAlias, typeScope, reportConflicts);
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    RegisterBlockEnumDeclaration(
                        enumDeclaration,
                        valueScope,
                        typeScope,
                        reportConflicts,
                        recordEnumSymbols);
                    break;
            }
        }

        foreach (var symbol in valueScope.Values)
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }
        }

        // ECMAScript lexical declarations bind their names for the whole block. Keep their
        // inferred types lazy until a declaration is checked or an earlier closure refers to
        // the binding, so forward references resolve without moving initialization or flow.
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax
                {
                    DeclarationList:
                    {
                        DeclarationKind: SyntaxKind.ConstKeyword or SyntaxKind.LetKeyword or SyntaxKind.UsingKeyword,
                    } declarationList,
                } variableStatement:
                    foreach (var declaration in declarationList.Declarations)
                    {
                        PredeclareBlockLexicalBinding(
                            declaration,
                            declarationList.DeclarationKind,
                            variableStatement.Modifiers,
                            valueScope,
                            declarationEnvironment);
                    }

                    break;
                case ClassDeclarationSyntax { Name: { } className } classDeclaration:
                    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
                    // internal/binder/binder.go bindBlockScopedDeclaration (KindClassDeclaration):
                    // block-scoped class declarations bind both a class value and a class type,
                    // so `new`, `typeof`, and heritage resolve against the declaration.
                    var classSymbol = new ClassSymbol(className.Value, classDeclaration, _resolver);
                    var classValue = new ValueSymbol(className.Value, className.Span)
                    {
                        Modifiers = classDeclaration.Modifiers,
                        DeclarationKind = SyntaxKind.ClassKeyword,
                        ClassDeclaration = classDeclaration,
                        DeclarationTypeSymbol = classSymbol,
                        Type = PrimitiveType.Any,
                        IsTypeResolved = false,
                    };
                    if (valueScope.TryAdd(className.Value, classValue))
                    {
                        _lexicalDeclarationScopes[classValue] = valueScope;
                        typeScope.TryAdd(className.Value, classSymbol);
                    }

                    break;
            }
        }
    }

    private void PredeclareBlockLexicalBinding(
        VariableDeclarationSyntax declaration,
        SyntaxKind declarationKind,
        SyntaxModifiers modifiers,
        Dictionary<string, ValueSymbol> valueScope,
        IReadOnlyDictionary<string, TsType> declarationEnvironment)
    {
        var isConst = declarationKind == SyntaxKind.ConstKeyword;
        if (declaration.Name is IdentifierNameSyntax identifier)
        {
            var symbol = new ValueSymbol(identifier.Value, identifier.Span)
            {
                Modifiers = modifiers,
                IsConst = isConst,
                DeclarationKind = declarationKind,
                VariableDeclaration = declaration,
                Type = PrimitiveType.Any,
                IsTypeResolved = false,
            };
            if (valueScope.TryAdd(identifier.Value, symbol))
            {
                _lexicalDeclarationScopes[symbol] = valueScope;
                _predeclaredLexicalTypeResolvers[symbol] = () =>
                    ResolvePredeclaredLexicalBindingType(declaration, isConst, declarationEnvironment);
            }

            return;
        }

        if (declaration.Name is not (ObjectBindingPatternSyntax or ArrayBindingPatternSyntax))
        {
            return;
        }

        TsType? sourceType = null;
        TsType ResolveSourceType() => sourceType ??=
            ResolvePredeclaredLexicalPatternSourceType(declaration, declarationEnvironment);

        void VisitPattern(NameSyntax pattern, Func<TsType, TsType> project)
        {
            if (pattern is ObjectBindingPatternSyntax objectPattern)
            {
                foreach (var element in objectPattern.Elements)
                {
                    var propertyName = Unquote(element.PropertyName?.Value ?? element.Name.Value);
                    var hasDefault = element.Initializer is not null;
                    VisitPattern(element.Name, type =>
                    {
                        var elementType = ResolveObjectBindingElementType(project(type), propertyName);
                        return hasDefault ? RemoveUndefinedType(elementType) : elementType;
                    });
                }

                return;
            }

            if (pattern is ArrayBindingPatternSyntax arrayPattern)
            {
                for (var index = 0; index < arrayPattern.Elements.Count; index++)
                {
                    var element = arrayPattern.Elements[index];
                    var elementIndex = index;
                    var hasDefault = element.Initializer is not null;
                    VisitPattern(element.Name, type =>
                    {
                        var elementType = ResolveArrayBindingElementType(project(type), elementIndex);
                        return hasDefault ? RemoveUndefinedType(elementType) : elementType;
                    });
                }

                return;
            }

            if (pattern is not IdentifierNameSyntax identifier)
            {
                return;
            }

            var symbol = new ValueSymbol(identifier.Value, identifier.Span)
            {
                Modifiers = modifiers,
                IsConst = isConst,
                DeclarationKind = declarationKind,
                VariableDeclaration = declaration,
                Type = PrimitiveType.Any,
                IsTypeResolved = false,
            };
            if (valueScope.TryAdd(identifier.Value, symbol))
            {
                _lexicalDeclarationScopes[symbol] = valueScope;
                var symbolProjection = project;
                _predeclaredLexicalTypeResolvers[symbol] = () => symbolProjection(ResolveSourceType());
            }
        }

        VisitPattern(declaration.Name, static type => type);
    }

    private TsType ResolvePredeclaredLexicalBindingType(
        VariableDeclarationSyntax declaration,
        bool isConst,
        IReadOnlyDictionary<string, TsType> declarationEnvironment)
    {
        var previousFlow = _flow;
        _flow = previousFlow.Clone();
        _diagnosticSuppressionDepth++;
        try
        {
            if (declaration.Type is not null)
            {
                return _resolver.ResolveType(declaration.Type, declarationEnvironment);
            }

            if (declaration.Initializer is not { } initializer ||
                !isConst && IsNullishFlowInitializer(initializer))
            {
                return PrimitiveType.Any;
            }

            var initializerType = CheckExpression(initializer);
            return WidenInferredVariableType(initializer, initializerType, isConst);
        }
        finally
        {
            _diagnosticSuppressionDepth--;
            _flow = previousFlow;
        }
    }

    private TsType ResolvePredeclaredLexicalPatternSourceType(
        VariableDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> declarationEnvironment)
    {
        var previousFlow = _flow;
        _flow = previousFlow.Clone();
        _diagnosticSuppressionDepth++;
        try
        {
            if (declaration.Type is not null)
            {
                return _resolver.ResolveType(declaration.Type, declarationEnvironment);
            }

            return declaration.Initializer is { } initializer
                ? CheckExpression(initializer)
                : PrimitiveType.Any;
        }
        finally
        {
            _diagnosticSuppressionDepth--;
            _flow = previousFlow;
        }
    }

    private void RegisterBlockInterfaceDeclaration(
        InterfaceDeclarationSyntax interfaceDeclaration,
        Dictionary<string, TypeSymbol> typeScope,
        bool reportConflicts)
    {
        var name = interfaceDeclaration.Name.Value;
        if (typeScope.TryGetValue(name, out var existing))
        {
            if (existing is InterfaceSymbol existingInterface)
            {
                existingInterface.AddMergedDeclaration(interfaceDeclaration, _resolver);
                return;
            }

            if (existing is EnumSymbol existingEnum)
            {
                if (reportConflicts)
                {
                    NamespaceTypeConflictReporter.ReportConflict(
                        _diagnostics,
                        _sourceFile.Source,
                        existingEnum,
                        new InterfaceSymbol(interfaceDeclaration, _resolver),
                        interfaceDeclaration.Name.Span,
                        2567);
                }

                return;
            }
        }

        typeScope[name] = new InterfaceSymbol(interfaceDeclaration, _resolver);
    }

    private void RegisterBlockTypeAliasDeclaration(
        TypeAliasDeclarationSyntax typeAlias,
        Dictionary<string, TypeSymbol> typeScope,
        bool reportConflicts)
    {
        var name = typeAlias.Name.Value;
        if (typeScope.TryGetValue(name, out var existing) && existing is EnumSymbol existingEnum)
        {
            if (reportConflicts)
            {
                NamespaceTypeConflictReporter.ReportConflict(
                    _diagnostics,
                    _sourceFile.Source,
                    existingEnum,
                    new TypeAliasSymbol(typeAlias, _resolver),
                    typeAlias.Name.Span,
                    2567);
            }

            return;
        }

        typeScope[name] = new TypeAliasSymbol(typeAlias, _resolver);
    }

    private FlowResult CheckBlockContents(BlockSyntax block)
    {
        CollectConstFunctionExpandoAssignments(block.Statements, shadowedNames: null, topLevel: false);
        var result = new FlowResult();
        var currentNormals = new List<FlowState> { _flow.Clone() };
        foreach (var child in block.Statements)
        {
            var childResult = new FlowResult();
            foreach (var state in currentNormals)
            {
                _flow = state.Clone();
                var branch = CheckStatement(child);
                result.Breaks.AddRange(branch.Breaks);
                result.Continues.AddRange(branch.Continues);
                result.Terminating.AddRange(branch.Terminating);
                childResult.Normals.AddRange(branch.Normals);
            }

            var merged = MergeStates(childResult.Normals);
            currentNormals = merged is null ? [] : [merged];
            if (currentNormals.Count == 0)
            {
                break;
            }
        }

        result.Normals.AddRange(currentNormals);
        _flow = currentNormals.FirstOrDefault() ?? new FlowState { IsUnreachable = true };
        return result;
    }

    private TypeSymbol? LookupLocalType(string name)
    {
        foreach (var scope in _localTypeScopes)
        {
            if (scope.TryGetValue(name, out var symbol))
            {
                return symbol;
            }
        }

        var separator = name.IndexOf('.');
        if (separator <= 0 || separator == name.Length - 1)
        {
            return null;
        }

        var rootName = name[..separator];
        var memberName = name[(separator + 1)..];
        foreach (var scope in _localTypeScopes)
        {
            if (!scope.TryGetValue(rootName, out var rootSymbol))
            {
                continue;
            }

            if (rootSymbol is EnumSymbol enumSymbol && HasEnumMember(enumSymbol, memberName))
            {
                return new LocalEnumMemberTypeSymbol(
                    name,
                    enumSymbol.Span,
                    _resolver.GetEnumMemberType(enumSymbol, memberName));
            }

            return null;
        }

        return null;
    }

    private FlowResult CheckIfStatement(IfStatementSyntax ifStatement)
    {
        _flow = _flow.Clone();
        CheckExpression(ifStatement.Condition);
        var afterCondition = _flow.Clone();
        _flow = NarrowCheckerStateForCondition(afterCondition, ifStatement.Condition, true);
        var thenResult = CheckStatement(ifStatement.ThenStatement);
        FlowResult elseResult;
        if (ifStatement.ElseStatement is not null)
        {
            _flow = NarrowCheckerStateForCondition(afterCondition, ifStatement.Condition, false);
            elseResult = CheckStatement(ifStatement.ElseStatement);
        }
        else
        {
            elseResult = FlowResult.FallThrough(NarrowCheckerStateForCondition(afterCondition, ifStatement.Condition, false));
        }

        var result = new FlowResult();
        result.AddBranches(thenResult);
        result.AddBranches(elseResult);
        _flow = MergeStates(result.Normals) ?? new FlowState { IsUnreachable = true };
        return result;
    }

    private FlowState NarrowCheckerStateForCondition(FlowState state, ExpressionSyntax condition, bool whenTrue)
    {
        var narrowed = NarrowStateForCondition(state, condition, whenTrue);
        ApplyCheckerConditionNarrowing(narrowed, condition, whenTrue);
        return narrowed;
    }

    // Residual flow cases are applied after the shared condition narrowers so this checker can
    // remain within its assigned file while feeding the same FlowState into statement/expression
    // checks. Each case is sound only on the corresponding true/false branch.
    private void ApplyCheckerConditionNarrowing(FlowState state, ExpressionSyntax condition, bool whenTrue)
    {
        condition = UnwrapParentheses(condition);
        if (condition is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated)
        {
            ApplyCheckerConditionNarrowing(state, negated.Operand, !whenTrue);
            return;
        }

        if (condition is BinaryExpressionSyntax binary)
        {
            switch (binary.OperatorToken)
            {
                case SyntaxKind.AmpersandAmpersandToken:
                    if (whenTrue)
                    {
                        ApplyCheckerConditionNarrowing(state, binary.Left, true);
                        ApplyCheckerConditionNarrowing(state, binary.Right, true);
                    }

                    return;
                case SyntaxKind.BarBarToken:
                    if (!whenTrue)
                    {
                        ApplyCheckerConditionNarrowing(state, binary.Left, false);
                        ApplyCheckerConditionNarrowing(state, binary.Right, false);
                    }
                    else if (IsFalseLiteral(binary.Left))
                    {
                        ApplyCheckerConditionNarrowing(state, binary.Right, true);
                    }
                    else if (IsFalseLiteral(binary.Right))
                    {
                        ApplyCheckerConditionNarrowing(state, binary.Left, true);
                    }

                    return;
                case SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken or
                    SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken:
                    ApplyCheckerEqualityNarrowing(state, binary, whenTrue);
                    return;
            }
        }

        if (whenTrue && condition is CallExpressionSyntax predicateCall)
        {
            ApplyCheckerObjectPredicateNarrowing(state, predicateCall);
            return;
        }

        if (whenTrue && TryGetStructuralFlowPath(condition, out var path) && path.Root is not null)
        {
            NarrowFlowPath(state, path, type => NarrowCheckerTruthyType(type, truthy: true));
        }
    }

    private void ApplyCheckerEqualityNarrowing(FlowState state, BinaryExpressionSyntax binary, bool conditionTrue)
    {
        var isEquality = binary.OperatorToken is SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.EqualsEqualsToken;
        var equal = conditionTrue == isEquality;
        var loose = binary.OperatorToken is SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken;
        var leftIsValue = TryEvalComparisonValue(binary.Left, out var leftValue);
        var rightIsValue = TryEvalComparisonValue(binary.Right, out var rightValue);

        if (equal)
        {
            if (IsOptionalChainParticipant(binary.Left) &&
                TryGetCheckerComparisonOperandType(state, binary.Right, rightIsValue, rightValue, out var rightType) &&
                !CouldBeNullishChecker(rightType))
            {
                NarrowOptionalChainReceivers(state, binary.Left);
            }
            else if (IsOptionalChainParticipant(binary.Right) &&
                TryGetCheckerComparisonOperandType(state, binary.Left, leftIsValue, leftValue, out var leftType) &&
                !CouldBeNullishChecker(leftType))
            {
                NarrowOptionalChainReceivers(state, binary.Right);
            }
        }

        if (IsCheckerBooleanLiteral(rightValue) &&
            TryGetStructuralFlowPath(binary.Left, out var leftPath) &&
            leftPath.Root is not null)
        {
            NarrowFlowPath(state, leftPath, type => NarrowCheckerEqualityType(type, rightValue, equal, loose));
        }

        if (IsCheckerBooleanLiteral(leftValue) &&
            TryGetStructuralFlowPath(binary.Right, out var rightPath) &&
            rightPath.Root is not null)
        {
            NarrowFlowPath(state, rightPath, type => NarrowCheckerEqualityType(type, leftValue, equal, loose));
        }
    }

    private static bool IsCheckerBooleanLiteral(TsType type) =>
        TypeRelations.Materialize(type) is LiteralType { BaseType.DisplayName: "boolean" } literal &&
        literal.Value is "true" or "false";

    private bool TryGetCheckerComparisonOperandType(
        FlowState state,
        ExpressionSyntax expression,
        bool evaluated,
        TsType evaluatedValue,
        out TsType type)
    {
        if (evaluated)
        {
            type = TypeRelations.Materialize(evaluatedValue);
            return true;
        }

        return TryGetFlowExpressionType(state, expression, out type);
    }

    private static bool CouldBeNullishChecker(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type is PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } ||
            ContainsNullish(type);
    }

    private static TsType NarrowCheckerEqualityType(TsType rawType, TsType rawLiteral, bool equal, bool loose)
    {
        var type = TypeRelations.Materialize(rawType);
        var literal = TypeRelations.Materialize(rawLiteral);
        if (type is UnionType union)
        {
            var kept = new List<TsType>(union.Types.Count);
            var changed = false;
            foreach (var member in union.Types)
            {
                var narrowed = NarrowCheckerEqualityType(member, literal, equal, loose);
                changed |= !ReferenceEquals(narrowed, TypeRelations.Materialize(member));
                if (narrowed is not PrimitiveType { IsNever: true })
                {
                    kept.Add(narrowed);
                }
            }

            if (!changed)
            {
                return type;
            }

            return kept.Count == 0
                ? PrimitiveType.Never
                : kept.Count == 1 ? kept[0] : new UnionType(kept);
        }

        if (type is PrimitiveType { DisplayName: "boolean" } &&
            literal is LiteralType { BaseType.DisplayName: "boolean" } booleanLiteral &&
            booleanLiteral.Value is "true" or "false")
        {
            var matchesTrue = booleanLiteral.Value == "true";
            var narrowedToTrue = equal == matchesTrue;
            return new LiteralType(
                new ExpressionSyntaxValue(narrowedToTrue ? "true" : "false"),
                PrimitiveType.Boolean);
        }

        return type;
    }

    private TsType NarrowCheckerTruthyType(TsType rawType, bool truthy)
    {
        var narrowed = NarrowTypeForTruthy(rawType, truthy);
        if (!truthy)
        {
            return narrowed;
        }

        if (narrowed is PrimitiveType { DisplayName: "unknown" })
        {
            return new ObjectType(null);
        }

        if (narrowed is UnionType union)
        {
            var memberHasUnknown = false;
            for (var i = 0; i < union.Types.Count; i++)
            {
                if (TypeRelations.Materialize(union.Types[i]) is PrimitiveType { DisplayName: "unknown" })
                {
                    memberHasUnknown = true;
                    break;
                }
            }

            if (!memberHasUnknown)
            {
                return narrowed;
            }

            var members = union.Types
                .Select(member => TypeRelations.Materialize(member) is PrimitiveType { DisplayName: "unknown" }
                    ? new ObjectType(null)
                    : member)
                .ToArray();
            return members.Length == 1 ? members[0] : new UnionType(members);
        }

        return narrowed;
    }

    private void ApplyCheckerObjectPredicateNarrowing(FlowState state, CallExpressionSyntax call)
    {
        if (!TryGetTypePredicateCall(state, call, out var argument, out var assertedType) ||
            assertedType is not PrimitiveType { DisplayName: "object" } ||
            !TryGetStructuralFlowPath(argument, out var path) ||
            path.Root is null)
        {
            return;
        }

        NarrowFlowPath(state, path, type => NarrowCheckerObjectPredicateType(type, assertedType));
    }

    private static TsType NarrowCheckerObjectPredicateType(TsType rawType, TsType assertedType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is UnionType union)
        {
            var kept = new List<TsType>(union.Types.Count);
            var changed = false;
            foreach (var member in union.Types)
            {
                var narrowed = NarrowCheckerObjectPredicateType(member, assertedType);
                changed |= !ReferenceEquals(narrowed, TypeRelations.Materialize(member));
                if (narrowed is not PrimitiveType { IsNever: true })
                {
                    kept.Add(narrowed);
                }
            }

            if (!changed)
            {
                return type;
            }

            return kept.Count == 0
                ? PrimitiveType.Never
                : kept.Count == 1 ? kept[0] : new UnionType(kept);
        }

        if (type is TypeParameterType parameter &&
            (parameter.Constraint is null ||
             !IsDisjointPredicateIntersection([parameter.Constraint, assertedType])))
        {
            return parameter.Narrow(assertedType);
        }

        if (type is IntersectionType intersection)
        {
            var intersectionParameter = intersection.Types
                .Select(TypeRelations.Materialize)
                .OfType<TypeParameterType>()
                .FirstOrDefault(candidate =>
                    candidate.Constraint is null ||
                    !IsDisjointPredicateIntersection([candidate.Constraint, assertedType]));
            if (intersectionParameter is not null &&
                intersection.Types.Any(static member =>
                    TypeRelations.Materialize(member) is PrimitiveType { DisplayName: "object" }))
            {
                return intersectionParameter.Narrow(assertedType);
            }
        }

        return type;
    }

    private FlowResult CheckWhileStatement(WhileStatementSyntax whileStatement)
    {
        _jumpContexts.Push(new JumpContext(JumpContextKind.Iteration));
        try
        {
            var loopEntry = ComputeWhileLoopEntry(_flow.Clone(), whileStatement);
            _flow = loopEntry.Clone();
            CheckExpression(whileStatement.Condition);
            var afterCondition = _flow.Clone();
            _flow = NarrowCheckerStateForCondition(afterCondition, whileStatement.Condition, true);
            var bodyResult = CheckStatement(whileStatement.Statement);
            var result = new FlowResult();
            result.Terminating.AddRange(bodyResult.Terminating);
            result.Breaks.AddRange(bodyResult.Breaks);
            result.Normals.AddRange(bodyResult.Normals);
            result.Normals.AddRange(bodyResult.Breaks);
            foreach (var continueState in bodyResult.Continues)
            {
                _flow = continueState.Clone();
                CheckExpression(whileStatement.Condition);
                result.Normals.Add(_flow.Clone());
            }

            result.Normals.Add(NarrowCheckerStateForCondition(afterCondition, whileStatement.Condition, false));
            _flow = MergeStates(result.Normals) ?? new FlowState { IsUnreachable = true };
            return result;
        }
        finally
        {
            _jumpContexts.Pop();
        }
    }

    private FlowState ComputeWhileLoopEntry(FlowState entryState, WhileStatementSyntax whileStatement)
    {
        var probeEntry = entryState.Clone();
        var savedFlow = _flow;
        var savedHasReturnValue = _hasReturnValue;
        var savedReturnType = _currentReturnType;
        _diagnosticSuppressionDepth++;
        try
        {
            for (var iteration = 0; iteration < 8; iteration++)
            {
                _flow = probeEntry.Clone();
                CheckExpression(whileStatement.Condition);
                var afterCondition = _flow.Clone();
                _flow = NarrowCheckerStateForCondition(afterCondition, whileStatement.Condition, true);
                var bodyResult = CheckStatement(whileStatement.Statement);
                var backStates = bodyResult.Normals
                    .Concat(bodyResult.Continues)
                    .Where(static state => !state.IsUnreachable)
                    .ToArray();
                if (backStates.Length == 0)
                {
                    break;
                }

                var nextEntry = JoinLoopFlowStates(probeEntry, backStates);
                var converged = FlowStatesEquivalent(probeEntry, nextEntry);
                probeEntry = nextEntry;
                if (converged)
                {
                    break;
                }
            }
        }
        finally
        {
            _flow = savedFlow;
            _hasReturnValue = savedHasReturnValue;
            _currentReturnType = savedReturnType;
            _diagnosticSuppressionDepth--;
        }

        return probeEntry;
    }

    private static FlowState JoinLoopFlowStates(FlowState entry, IReadOnlyList<FlowState> backStates)
    {
        var joined = entry.Clone();
        var symbols = new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
        foreach (var symbol in entry.Narrowed.Keys)
        {
            symbols.Add(symbol);
        }

        foreach (var backState in backStates)
        {
            foreach (var symbol in backState.Narrowed.Keys)
            {
                symbols.Add(symbol);
            }
        }

        foreach (var symbol in symbols)
        {
            var types = new List<TsType> { GetFlowTypeForState(entry, symbol) };
            foreach (var backState in backStates)
            {
                types.Add(GetFlowTypeForState(backState, symbol));
            }

            if (types.All(static type => type is EvolvingArrayFlowType))
            {
                TsType combinedElementType = PrimitiveType.Never;
                foreach (var evolving in types.Cast<EvolvingArrayFlowType>())
                {
                    combinedElementType = CombineEvolvingArrayElements(
                        combinedElementType,
                        evolving.ElementType);
                }

                var combined = CreateEvolvingArrayFlowType(combinedElementType);
                if (FlowTypesMatch(combined, symbol.Type))
                {
                    joined.Narrowed.Remove(symbol);
                }
                else
                {
                    joined.Narrowed[symbol] = combined;
                }

                continue;
            }

            var materializedTypes = types
                .Select(static type => type is EvolvingArrayFlowType
                    ? TypeRelations.Materialize(type)
                    : type)
                .ToArray();
            TsType union;
            if (materializedTypes.Any(static type => type.IsAny))
            {
                union = PrimitiveType.Any;
            }
            else if (materializedTypes.Any(type => FlowTypesMatch(type, symbol.Type)))
            {
                union = symbol.Type;
            }
            else
            {
                union = new UnionType(materializedTypes);
            }

            if (FlowTypesMatch(union, symbol.Type))
            {
                joined.Narrowed.Remove(symbol);
            }
            else
            {
                joined.Narrowed[symbol] = TypeRelations.Materialize(union);
            }
        }

        return joined;
    }

    private static TsType GetFlowTypeForState(FlowState state, ValueSymbol symbol) =>
        state.Narrowed.TryGetValue(symbol, out var narrowed) ? narrowed : symbol.Type;

    private static bool FlowStatesEquivalent(FlowState left, FlowState right)
    {
        if (left.Narrowed.Count != right.Narrowed.Count)
        {
            return false;
        }

        foreach (var pair in left.Narrowed)
        {
            if (!right.Narrowed.TryGetValue(pair.Key, out var rightType) ||
                !FlowTypesMatch(pair.Value, rightType))
            {
                return false;
            }
        }

        return true;
    }

    private FlowResult CheckDoStatement(DoStatementSyntax doStatement)
    {
        _jumpContexts.Push(new JumpContext(JumpContextKind.Iteration));
        try
        {
            _flow = _flow.Clone();
            var bodyResult = CheckStatement(doStatement.Statement);
            var result = new FlowResult();
            result.Terminating.AddRange(bodyResult.Terminating);
            result.Normals.AddRange(bodyResult.Breaks);
            foreach (var state in bodyResult.Normals.Concat(bodyResult.Continues))
            {
                _flow = state.Clone();
                CheckExpression(doStatement.Condition);
                var afterCondition = _flow.Clone();
                result.Normals.Add(NarrowCheckerStateForCondition(afterCondition, doStatement.Condition, false));
                var truthy = NarrowCheckerStateForCondition(afterCondition, doStatement.Condition, true);
                if (!truthy.IsUnreachable)
                {
                    result.Normals.Add(truthy);
                }
            }

            _flow = MergeStates(result.Normals) ?? new FlowState { IsUnreachable = true };
            return result;
        }
        finally
        {
            _jumpContexts.Pop();
        }
    }

    private FlowResult CheckForStatement(ForStatementSyntax forStatement)
    {
        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        _jumpContexts.Push(new JumpContext(JumpContextKind.Iteration));
        try
        {
            _flow = _flow.Clone();
            if (forStatement.InitializerDeclaration is not null)
            {
                CheckLocalVariableDeclarationList(forStatement.InitializerDeclaration);
            }
            else if (forStatement.InitializerExpression is not null)
            {
                CheckExpression(forStatement.InitializerExpression);
            }

            var loopEntry = ComputeForLoopEntry(_flow.Clone(), forStatement);
            _flow = loopEntry.Clone();
            if (forStatement.Condition is not null)
            {
                CheckExpression(forStatement.Condition);
            }

            var afterCondition = _flow.Clone();
            _flow = forStatement.Condition is null ? afterCondition.Clone() : NarrowCheckerStateForCondition(afterCondition, forStatement.Condition, true);
            var bodyResult = CheckStatement(forStatement.Statement);
            var result = new FlowResult();
            result.Terminating.AddRange(bodyResult.Terminating);
            result.Normals.AddRange(bodyResult.Breaks);
            if (forStatement.Condition is not null)
            {
                result.Normals.Add(NarrowCheckerStateForCondition(afterCondition, forStatement.Condition, false));
            }

            foreach (var state in bodyResult.Normals.Concat(bodyResult.Continues))
            {
                _flow = state.Clone();
                if (forStatement.Incrementor is not null)
                {
                    CheckExpression(forStatement.Incrementor);
                }

                if (forStatement.Condition is not null)
                {
                    CheckExpression(forStatement.Condition);
                }

                result.Normals.Add(_flow.Clone());
            }

            _flow = MergeStates(result.Normals) ?? new FlowState { IsUnreachable = true };
            return result;
        }
        finally
        {
            _jumpContexts.Pop();
            _localScopes.Pop();
        }
    }

    private FlowResult CheckForInStatement(ForInStatementSyntax forInStatement)
    {
        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        _jumpContexts.Push(new JumpContext(JumpContextKind.Iteration));
        try
        {
            _flow = _flow.Clone();
            CheckExpression(forInStatement.Expression);
            if (forInStatement.InitializerDeclaration is { } declarationList)
            {
                foreach (var declaration in declarationList.Declarations)
                {
                    var type = declaration.Type is null
                        ? PrimitiveType.String
                        : _resolver.ResolveType(declaration.Type, CurrentTypeEnvironment);
                    var symbol = new ValueSymbol(declaration.Name.Value, declaration.Name.Span)
                    {
                        Type = type,
                        IsTypeResolved = true,
                        IsConst = declarationList.DeclarationKind == SyntaxKind.ConstKeyword,
                        DeclarationKind = declarationList.DeclarationKind,
                        VariableDeclaration = declaration,
                    };
                    DeclareLocal(symbol);
                    _flow.Assigned[symbol] = true;
                    _flow.Narrowed[symbol] = type;
                }
            }
            else if (forInStatement.InitializerExpression is IdentifierExpressionSyntax identifier &&
                TryLookupValueIncludingGlobals(identifier.Value, out var targetSymbol))
            {
                _flow.Assigned[targetSymbol] = true;
                SetFlowType(_flow, targetSymbol, PrimitiveType.String);
            }

            var bodyResult = CheckStatement(forInStatement.Statement);
            var result = new FlowResult();
            result.Terminating.AddRange(bodyResult.Terminating);
            result.Normals.AddRange(bodyResult.Normals);
            result.Normals.AddRange(bodyResult.Breaks);
            result.Normals.AddRange(bodyResult.Continues);
            _flow = MergeStates(result.Normals) ?? new FlowState { IsUnreachable = true };
            return result;
        }
        finally
        {
            _jumpContexts.Pop();
            _localScopes.Pop();
        }
    }

    private FlowResult CheckForOfStatement(ForOfStatementSyntax forOfStatement)
    {
        if (forOfStatement.IsAwait)
        {
            if (_inStaticBlockControlContext)
            {
                Report(GetKeywordSpan(forOfStatement.Span, "await"), 18038, DiagnosticMessages.Format(18038));
            }
            else
            {
                CheckTopLevelAwait(GetKeywordSpan(forOfStatement.Span, "await"), isForAwait: true);
            }
        }

        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        _jumpContexts.Push(new JumpContext(JumpContextKind.Iteration));
        try
        {
            _flow = _flow.Clone();
            var collectionType = TypeRelations.Materialize(CheckExpression(forOfStatement.Expression));
            var isIterable = collectionType is ArrayType or TupleType ||
                collectionType is PrimitiveType { DisplayName: "string" } ||
                collectionType is LiteralType { BaseType.DisplayName: "string" } ||
                TryGetIterableElementType(collectionType, out _);
            if (!isIterable && IsDefinitelyNonIterableForOfType(collectionType))
            {
                Report(
                    forOfStatement.Expression.Span,
                    2488,
                    DiagnosticMessages.Format(2488, collectionType.DisplayName));
            }

            var elementType = collectionType switch
            {
                ArrayType array => array.ElementType,
                TupleType tuple when tuple.ElementTypes.Count > 0 => new UnionType(tuple.ElementTypes),
                PrimitiveType { DisplayName: "string" } => PrimitiveType.String,
                LiteralType { BaseType.DisplayName: "string" } => PrimitiveType.String,
                _ when TryGetIterableElementType(collectionType, out var iterableElement) => iterableElement,
                _ => PrimitiveType.Any,
            };

            if (forOfStatement.InitializerDeclaration is { } declarationList)
            {
                foreach (var declaration in declarationList.Declarations)
                {
                    var declaredType = declaration.Type is null
                        ? elementType
                        : _resolver.ResolveType(declaration.Type, CurrentTypeEnvironment);
                    if (declaration.Name is not IdentifierNameSyntax)
                    {
                        if (_localScopes.Count > 0)
                        {
                            BindParameterPattern(declaration.Name, declaredType, _localScopes.Peek(), _flow);
                        }

                        continue;
                    }

                    var symbol = new ValueSymbol(declaration.Name.Value, declaration.Name.Span)
                    {
                        Type = declaredType,
                        IsTypeResolved = true,
                        IsConst = declarationList.DeclarationKind == SyntaxKind.ConstKeyword,
                        DeclarationKind = declarationList.DeclarationKind,
                        VariableDeclaration = declaration,
                    };
                    DeclareLocal(symbol);
                    _flow.Assigned[symbol] = true;
                    SetFlowType(_flow, symbol, WidenForAssignmentPreservingUniqueSymbols(elementType, declaredType, reduceToDeclared: true));
                }
            }
            else if (forOfStatement.InitializerExpression is IdentifierExpressionSyntax identifier &&
                TryLookupValueIncludingGlobals(identifier.Value, out var targetSymbol))
            {
                _flow.Assigned[targetSymbol] = true;
                SetFlowType(_flow, targetSymbol, WidenForAssignmentPreservingUniqueSymbols(elementType, targetSymbol.Type, reduceToDeclared: true));
            }

            var bodyResult = CheckStatement(forOfStatement.Statement);
            var result = new FlowResult();
            result.Terminating.AddRange(bodyResult.Terminating);
            result.Normals.AddRange(bodyResult.Normals);
            result.Normals.AddRange(bodyResult.Breaks);
            result.Normals.AddRange(bodyResult.Continues);
            _flow = MergeStates(result.Normals) ?? new FlowState { IsUnreachable = true };
            return result;
        }
        finally
        {
            _jumpContexts.Pop();
            _localScopes.Pop();
        }
    }

    private FlowResult CheckLocalVariableStatement(VariableStatementSyntax statement)
    {
        CheckLocalVariableDeclarationList(statement.DeclarationList, statement.Modifiers);
        return FlowResult.FallThrough(_flow.Clone());
    }

    private void CheckLocalVariableDeclarationList(
        VariableDeclarationListSyntax list,
        SyntaxModifiers modifiers = SyntaxModifiers.None)
    {
        ReportRestrictedLexicalBindingNames(list);
        foreach (var declaration in list.Declarations)
        {
            ValueSymbol? predeclaredSymbol = null;
            if (declaration.Name is IdentifierNameSyntax predeclaredName)
            {
                if (_hoistedDeclarationScopes.Count > 0 &&
                    _hoistedDeclarationScopes.Peek().TryGetValue(declaration, out var hoistedPredeclared))
                {
                    predeclaredSymbol = hoistedPredeclared;
                }
                else if (_localScopes.Count > 0)
                {
                    var currentScope = _localScopes.Peek();
                    if (currentScope.TryGetValue(predeclaredName.Value, out var lexicalPredeclared) &&
                        ReferenceEquals(lexicalPredeclared.VariableDeclaration, declaration) &&
                        lexicalPredeclared.DeclarationKind == list.DeclarationKind)
                    {
                        predeclaredSymbol = lexicalPredeclared;
                        _predeclaredLexicalTypeResolvers.Remove(lexicalPredeclared);
                    }
                    else if (currentScope.TryGetValue(predeclaredName.Value, out var namespacePlaceholder) &&
                        namespacePlaceholder.Span.Start == 0 && namespacePlaceholder.Span.Length == 0 &&
                        namespacePlaceholder.VariableDeclaration is null &&
                        namespacePlaceholder.FunctionDeclaration is null &&
                        namespacePlaceholder.ClassDeclaration is null)
                    {
                        predeclaredSymbol = namespacePlaceholder;
                    }
                    else
                    {
                        var variableSymbol = new ValueSymbol(predeclaredName.Value, predeclaredName.Span)
                        {
                            Type = PrimitiveType.Any,
                            IsTypeResolved = true,
                            IsConst = list.DeclarationKind == SyntaxKind.ConstKeyword,
                            VariableDeclaration = declaration,
                        };
                        if (currentScope.TryGetValue(predeclaredName.Value, out var existingBlockValue) &&
                            IsLocalEnumValueSymbol(existingBlockValue))
                        {
                            NamespaceValueMerger.ReportConflict(
                                _diagnostics,
                                _sourceFile.Source,
                                existingBlockValue,
                                variableSymbol,
                                predeclaredName.Span,
                                2567);
                            predeclaredSymbol = variableSymbol;
                            if (predeclaredName.Span.Start < existingBlockValue.Span.Start)
                            {
                                currentScope[predeclaredName.Value] = variableSymbol;
                                if (_localTypeScopes.Count > 0 &&
                                    _localTypeScopes.Peek().TryGetValue(predeclaredName.Value, out var blockType) &&
                                    blockType is EnumSymbol enumSymbol &&
                                    ReferenceEquals(existingBlockValue.DeclarationTypeSymbol, enumSymbol))
                                {
                                    _localTypeScopes.Peek().Remove(predeclaredName.Value);
                                }
                            }
                        }
                        else
                        {
                            predeclaredSymbol = variableSymbol;
                            DeclareLocal(predeclaredSymbol);
                        }
                    }
                }
            }

            var declaredType = declaration.Type is null ? null : _resolver.ResolveType(declaration.Type, CurrentTypeEnvironment);
            TsType? initializerType = null;
            var hadContextualError = false;
            var suppressYieldImplicitAny = declaration.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax;
            if (suppressYieldImplicitAny)
            {
                _suppressYieldImplicitAnyDepth++;
            }

            try
            {
                if (declaration.Initializer is { } initializer)
                {
                    if (declaredType is not null)
                    {
                        var contextual = CheckExpressionWithContextPropagated(initializer, declaredType);
                        initializerType = contextual.Type;
                        hadContextualError = contextual.HadError;
                    }
                    else
                    {
                        initializerType = CheckExpression(initializer);
                    }
                }
            }
            finally
            {
                if (suppressYieldImplicitAny)
                {
                    _suppressYieldImplicitAnyDepth--;
                }
            }

            if (declaration.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
            {
                var patternType = initializerType ?? declaredType ?? PrimitiveType.Any;
                if (declaredType is not null && initializerType is not null && !hadContextualError && !IsSameInstantiationOrAssignable(initializerType, declaredType))
                {
                    var displayedInitializerType = GetFreshLiteralRelationDisplayType(
                        initializerType,
                        declaredType,
                        declaration.Initializer);
                    ReportRelationFailure(displayedInitializerType, declaredType, declaration.Name.Span, 2322);
                }

                if (_localScopes.Count > 0)
                {
                    CheckBindingPatternExpressions(declaration.Name);
                    BindDeclaredBindingPattern(
                        declaration.Name,
                        patternType,
                        _localScopes.Peek(),
                        _flow,
                        list.DeclarationKind == SyntaxKind.ConstKeyword,
                        declaration,
                        list.DeclarationKind);
                }

                continue;
            }

            ValueSymbol symbol;
            if (predeclaredSymbol is not null)
            {
                symbol = predeclaredSymbol;
            }
            else if (_hoistedDeclarationScopes.Count > 0 &&
                _hoistedDeclarationScopes.Peek().TryGetValue(declaration, out var hoistedSymbol))
            {
                symbol = hoistedSymbol;
            }
            else
            {
                symbol = new ValueSymbol(declaration.Name.Value, declaration.Name.Span)
                {
                    IsTypeResolved = true,
                    IsConst = list.DeclarationKind == SyntaxKind.ConstKeyword,
                    VariableDeclaration = declaration,
                };
                DeclareLocal(symbol);
            }

            _predeclaredLexicalTypeResolvers.Remove(symbol);
            symbol.IsTypeResolved = true;

            if (initializerType is not null && declaration.Initializer is { } localExpandoInitializer)
            {
                initializerType = ApplyConstFunctionExpandoProperties(symbol, localExpandoInitializer, initializerType);
            }

            var nullishInitializedEvolvingAny = declaredType is null &&
                !symbol.IsConst &&
                declaration.Name is IdentifierNameSyntax &&
                IsNullishFlowInitializer(declaration.Initializer);
            symbol.Type = declaredType ?? (initializerType is null || nullishInitializedEvolvingAny
                ? PrimitiveType.Any
                : WidenInferredVariableType(declaration.Initializer, initializerType, symbol.IsConst));
            RecordNarrowingConditionAlias(symbol, declaration.Initializer, symbol.IsConst);
            if (CanUseEvolvingArrayType(symbol, declaration, modifiers))
            {
                _evolvingArraySymbols.Add(symbol);
            }
            if (declaredType is null && declaration.Name is IdentifierNameSyntax &&
                (initializerType is null || nullishInitializedEvolvingAny))
            {
                symbol.IsEvolvingAny = true;
                symbol.ImplicitAnyDeclarationDepth = _controlFlowNestingDepth;
            }

            var checkedInitializerType = declaredType is not null && initializerType is not null
                ? WidenForAssignmentPreservingUniqueSymbols(initializerType, declaredType)
                : initializerType;
            if (declaredType is not null && checkedInitializerType is not null && !hadContextualError && !IsSameInstantiationOrAssignable(checkedInitializerType, declaredType))
            {
                var displayedInitializerType = GetFreshLiteralRelationDisplayType(
                    checkedInitializerType,
                    declaredType,
                    declaration.Initializer);
                ReportRelationFailure(displayedInitializerType, declaredType, declaration.Name.Span, 2322);
            }

            if (initializerType is not null)
            {
                _flow.Assigned[symbol] = true;
                var flowInitializerType = _evolvingArraySymbols.Contains(symbol) &&
                    IsEmptyArrayLiteral(declaration.Initializer)
                    ? CreateEvolvingArrayFlowType(PrimitiveType.Never)
                    : WidenFlowInitializerType(
                        initializerType,
                        symbol.Type,
                        nullishInitializedEvolvingAny);
                if (declaredType is not null &&
                    (TypeRelations.Materialize(initializerType).IsAny ||
                     checkedInitializerType is not null &&
                     !IsSameInstantiationOrAssignable(checkedInitializerType, declaredType)))
                {
                    // Provenance: flow analysis must not narrow an explicitly typed
                    // declaration to an incompatible or any initializer type. An any
                    // initializer is assignable to every target but does not erase the
                    // declared type of the binding, and bad initializers are diagnosed
                    // above while reads keep the declared type.
                    flowInitializerType = declaredType;
                }

                SetFlowType(_flow, symbol, flowInitializerType);
            }
            else
            {
                _flow.Assigned[symbol] = declaration.HasExclamation ||
                    (modifiers & SyntaxModifiers.Declare) != 0;
                _flow.Narrowed.Remove(symbol);
            }
        }
    }

    private void DeclareLocal(ValueSymbol symbol)
    {
        var scope = _localScopes.Count == 0 ? null : _localScopes.Peek();
        if (scope is null)
        {
            return;
        }

        if (!scope.TryAdd(symbol.Name, symbol))
        {
            Report(symbol.Span, 2300, DiagnosticMessages.Format(2300, symbol.Name));
        }
    }

    private void CheckReturnStatement(ReturnStatementSyntax statement)
    {
        if (_inStaticBlockControlContext)
        {
            Report(statement.Span, 18041, DiagnosticMessages.Format(18041));
            if (statement.Expression is not null)
            {
                _ = CheckExpression(statement.Expression);
            }

            return;
        }

        var hasReliableReturnType = !CurrentReturnTypeContainsForeignTypeParameter() && !_currentReturnTypeIsContextual;
        var returnTargetType = _inGeneratorFunction
            ? GetGeneratorValueReturnType(_currentReturnType)
            : _currentReturnType;
        var returnExpressionContext = _currentAsyncReturnExpressionContext ?? returnTargetType;
        if (statement.Expression is null)
        {
            if (_currentReturnTypeWasInferred)
            {
                if (_returnTypeCollectors.Count > 0)
                {
                    _returnTypeCollectors.Peek().HasBareReturn = true;
                }

                ReportNoImplicitReturnForBareReturn(statement);
                return;
            }

            if (hasReliableReturnType &&
                !TypeRelations.IsAssignableTo(PrimitiveType.Undefined, returnTargetType) &&
                returnTargetType != PrimitiveType.Void)
            {
                Report(statement.Span, 2322, DiagnosticMessages.Format(2322, "undefined", returnTargetType.DisplayName));
                return;
            }

            ReportNoImplicitReturnForBareReturn(statement);
            return;
        }

        _hasReturnValue = true;
        var returnExpression = statement.Expression;
        while (returnExpression is ParenthesizedExpressionSyntax parenthesized)
        {
            returnExpression = parenthesized.Expression;
        }

        var checkExpressionDirectly = returnTargetType.IsAny ||
            _currentReturnTypeWasInferred && !_currentReturnTypeIsContextual;
        var returnCheckHadError = false;
        TsType expressionType;
        if (checkExpressionDirectly)
        {
            expressionType = CheckExpression(statement.Expression);
        }
        else if (!_currentReturnTypeIsContextual &&
                 _currentAsyncReturnType is null &&
                 returnExpression is ConditionalExpressionSyntax)
        {
            var conditionalResult = CheckReturnExpressionAgainstType(returnExpression, returnTargetType);
            expressionType = conditionalResult.Type;
            returnCheckHadError = conditionalResult.HadError;
        }
        else
        {
            var contextualResult = CheckExpressionWithContextPropagated(
                statement.Expression,
                returnExpressionContext,
                reportContextualMismatches: !_currentReturnTypeIsContextual);
            expressionType = contextualResult.Type;
            returnCheckHadError = contextualResult.HadError;
        }
        if (_currentReturnTypeWasInferred && _returnTypeCollectors.Count > 0)
        {
            var collector = _returnTypeCollectors.Peek();
            collector.Types.Add(expressionType);
            collector.Expressions.Add(statement.Expression);
        }

        var matchesDeclaredReturn = IsAssignableToConsideringUnconstrainedTypeParameter(expressionType, returnTargetType);
        var matchesAsyncPromiseReturn = _currentAsyncReturnType is not null &&
            IsAssignableToConsideringUnconstrainedTypeParameter(expressionType, _currentAsyncReturnType);
        if (hasReliableReturnType && !_currentReturnTypeWasInferred && !returnCheckHadError && !matchesDeclaredReturn && !matchesAsyncPromiseReturn)
        {
            var failureType = _currentAsyncReturnType is not null && IsPromiseReturnType(expressionType)
                ? UnwrapAwaitType(expressionType)
                : expressionType;
            ReportRelationFailure(WidenType(failureType), returnTargetType, statement.Span, 2322);
        }
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkReturnStatement: when strictNullChecks is disabled and
    // noImplicitReturns is enabled, a return statement without an expression is reported at
    // the return statement itself unless the containing function's unwrapped return type is
    // `void`, `any`, or (exactly) `undefined`.
    private void ReportNoImplicitReturnForBareReturn(ReturnStatementSyntax statement)
    {
        if (!NoImplicitReturns || StrictNullChecks)
        {
            return;
        }

        var returnType = TypeRelations.Materialize(_currentReturnType);
        if (returnType.IsNever || IsUnwrappedReturnTypeUndefinedVoidOrAny(returnType))
        {
            return;
        }

        Report(statement.Span, 7030, DiagnosticMessages.Format(7030));
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go isUnwrappedReturnTypeUndefinedVoidOrAny and maybeTypeOfKind.
    // The void check recursively searches union/intersection constituents, whereas the
    // `any`/`undefined` check only inspects the top-level type flags (so `number | undefined`
    // is intentionally not treated as undefined here, matching the pinned oracle).
    private static bool IsUnwrappedReturnTypeUndefinedVoidOrAny(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type.IsAny || type is PrimitiveType { DisplayName: "undefined" })
        {
            return true;
        }

        return MaybeTypeOfKindVoid(type);
    }

    private static bool MaybeTypeOfKindVoid(TsType type)
    {
        type = TypeRelations.Materialize(type);
        if (type is PrimitiveType { DisplayName: "void" })
        {
            return true;
        }

        return type switch
        {
            UnionType union => union.Types.Any(MaybeTypeOfKindVoid),
            IntersectionType intersection => intersection.Types.Any(MaybeTypeOfKindVoid),
            _ => false,
        };
    }

    private TsType CheckExpression(ExpressionSyntax expression) => CheckExpression(expression, contextualType: null);

    private TsType CheckExpression(
        ExpressionSyntax expression,
        TsType? contextualType,
        bool inConstContext = false)
    {
        // Unwrap arbitrarily deep parenthesized chains iteratively so malformed or generated
        // inputs cannot exhaust the checker stack. Contextual-type registration already
        // stores the innermost expression key, so stripping here preserves lookup behavior.
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (contextualType is null &&
            CanUseRegisteredContextualType(expression) &&
            _contextualExpressionTypes.TryGetValue(expression, out var registeredContext))
        {
            contextualType = registeredContext;
        }

        if (contextualType is IntersectionType)
        {
            contextualType = NormalizeContextualType(contextualType);
        }

        return expression switch
        {
            IdentifierExpressionSyntax identifier => ResolveIdentifier(identifier),
            IdentifierNameSyntax identifierName => ResolveJsxTagIdentifier(identifierName),
            LiteralExpressionSyntax literal => ResolveLiteral(literal, inConstContext),
            ThisExpressionSyntax => _currentThisType ?? ResolveIdentifierName("this", expression.Span),
            SuperExpressionSyntax => PrimitiveType.Any,
            MetaPropertySyntax => PrimitiveType.Any,
            ObjectLiteralExpressionSyntax objectLiteral => contextualType is not null &&
                TryGetContextualObjectType(contextualType, out var objectContext, objectLiteral)
                ? CheckObjectLiteralWithContext(objectLiteral, objectContext, inConstContext: inConstContext).Type
                : CheckObjectLiteral(objectLiteral, inConstContext),
            ArrayLiteralExpressionSyntax arrayLiteral => CheckArrayLiteral(arrayLiteral, inConstContext),
            PrefixUnaryExpressionSyntax prefix => CheckPrefixUnaryOrChain(prefix, contextualType),
            PostfixUnaryExpressionSyntax postfix => CheckPostfixUnary(postfix),
            BinaryExpressionSyntax binary => CheckBinary(binary, contextualType),
            ConditionalExpressionSyntax conditional => CheckConditionalExpression(conditional, contextualType),
            CallExpressionSyntax call => CheckCall(call, contextualType),
            PropertyAccessExpressionSyntax propertyAccess => CheckPropertyAccess(propertyAccess),
            ElementAccessExpressionSyntax elementAccess => CheckElementAccess(elementAccess),
            NewExpressionSyntax newExpression => CheckNew(newExpression, contextualType),
            AssignmentExpressionSyntax assignment => CheckAssignment(assignment, contextualType),
            ArrowFunctionSyntax arrow => contextualType is not null &&
                FindContextualFunctionType(contextualType) is { } contextualFunction
                ? CheckArrow(arrow, contextualFunction)
                : CheckArrow(
                    arrow,
                    allowUncontextualizedBlockReturnInference: contextualType is null,
                    contextualParameters: contextualType is null
                        ? TryGetIifeContextualParameters(arrow, arrow.Parameters)
                        : null),
            AsExpressionSyntax assertion => CheckAssertion(assertion, contextualType),
            NonNullExpressionSyntax nonNull => CheckNonNullExpressionType(nonNull, contextualType),
            FunctionExpressionSyntax functionExpression => contextualType is not null &&
                FindContextualFunctionType(contextualType) is { } functionContext
                ? CheckFunctionExpression(functionExpression, functionContext)
                : CheckFunctionExpression(
                    functionExpression,
                    contextualParameters: contextualType is null
                        ? TryGetIifeContextualParameters(functionExpression, functionExpression.Declaration.Parameters)
                        : null),
            TypeAssertionExpressionSyntax typeAssertion => CheckTypeAssertion(typeAssertion),
            ClassExpressionSyntax classExpression => CheckClassExpression(classExpression),
            YieldExpressionSyntax yieldExpression => CheckYieldExpression(yieldExpression, contextualType),
            TemplateExpressionSyntax templateExpression => CheckTemplateExpression(templateExpression, contextualType),
            SpreadElementSyntax spreadElement => CheckSpreadElement(spreadElement, contextualType),
            JsxElementSyntax jsxElement => CheckJsxElement(jsxElement),
            JsxSelfClosingElementSyntax jsxSelfClosing => CheckJsxSelfClosingElement(jsxSelfClosing),
            JsxFragmentSyntax jsxFragment => CheckJsxFragment(jsxFragment),
            JsxExpressionSyntax jsxExpression => CheckJsxExpression(jsxExpression),
            JsxTextSyntax => PrimitiveType.String,
            _ => PrimitiveType.Any,
        };
    }

    private static bool CanUseRegisteredContextualType(ExpressionSyntax expression) =>
        // These are the only non-parenthesized CheckExpression arms that receive
        // contextualType; registration unwraps parentheses before storing keys.
        expression is ObjectLiteralExpressionSyntax or
            BinaryExpressionSyntax or
            ConditionalExpressionSyntax or
            CallExpressionSyntax or
            NewExpressionSyntax or
            AssignmentExpressionSyntax or
            ArrowFunctionSyntax or
            AsExpressionSyntax or
            FunctionExpressionSyntax or
            YieldExpressionSyntax or
            SpreadElementSyntax or
            TemplateExpressionSyntax or
            NonNullExpressionSyntax;

    private ContextCheckResult CheckExpressionWithContextPropagated(
        ExpressionSyntax expression,
        TsType? context,
        bool reportContextualMismatches = true)
    {
        if (context is not null)
        {
            context = NormalizeContextualType(context);
        }

        RegisterContextualExpressionTypes(expression, context);
        return CheckExpressionWithContextResult(expression, context, reportContextualMismatches);
    }

    private void RegisterContextualExpressionTypes(
        ExpressionSyntax expression,
        TsType? rawContext,
        bool registerExpression = true)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is not (
                ObjectLiteralExpressionSyntax or
                ConditionalExpressionSyntax or
                BinaryExpressionSyntax or
                CallExpressionSyntax or
                NewExpressionSyntax or
                AssignmentExpressionSyntax or
                ArrowFunctionSyntax or
                AsExpressionSyntax or
                FunctionExpressionSyntax or
                YieldExpressionSyntax or
                SpreadElementSyntax or
                ArrayLiteralExpressionSyntax or
                TemplateExpressionSyntax or
                NonNullExpressionSyntax))
        {
            return;
        }

        if (rawContext is null)
        {
            return;
        }

        var context = NormalizeContextualType(rawContext);
        if (context is PrimitiveType { IsAny: true } || context is ErrorType)
        {
            return;
        }

        if (registerExpression && CanUseRegisteredContextualType(expression))
        {
            _contextualExpressionTypes[expression] = context;
        }

        var contextualObject = TryGetContextualObjectType(
            context,
            out var objectContext,
            expression as ObjectLiteralExpressionSyntax)
            ? objectContext
            : null;
        switch (expression)
        {
            case ConditionalExpressionSyntax conditional:
                RegisterContextualExpressionTypes(conditional.WhenTrue, context);
                RegisterContextualExpressionTypes(conditional.WhenFalse, context);
                return;
            case BinaryExpressionSyntax binary when binary.OperatorToken is
                SyntaxKind.AmpersandAmpersandToken or SyntaxKind.BarBarToken or SyntaxKind.QuestionQuestionToken:
                RegisterContextualExpressionTypes(binary.Right, context);
                return;
            case SpreadElementSyntax spreadElement:
                RegisterContextualExpressionTypes(spreadElement.Expression, context);
                return;
            case NonNullExpressionSyntax nonNull:
                RegisterContextualExpressionTypes(nonNull.Expression, context);
                return;
            case ObjectLiteralExpressionSyntax literal when contextualObject is not null:
                foreach (var property in literal.Properties)
                {
                    if (property is SpreadAssignmentSyntax spreadAssignment)
                    {
                        RegisterContextualExpressionTypes(spreadAssignment.Expression, contextualObject);
                        continue;
                    }

                    if (property is not PropertyAssignmentSyntax assignment)
                    {
                        continue;
                    }

                    var name = GetPropertyName(assignment.Name);
                    var targetProperty = contextualObject.Properties.FirstOrDefault(candidate => candidate.Name == name);
                    var targetType = targetProperty is not null
                        ? GetContextualPropertyType(targetProperty)
                        : contextualObject.GetIndexValueType(PrimitiveType.String) ?? contextualObject.IndexValueType;
                    if (targetType is not null)
                    {
                        RegisterContextualExpressionTypes(assignment.Initializer, targetType);
                    }
                }

                return;
            case ArrayLiteralExpressionSyntax arrayLiteral when TryGetContextualArrayType(context, out var arrayContext):
                foreach (var element in arrayLiteral.Elements)
                {
                    if (element is SpreadElementSyntax spread)
                    {
                        RegisterContextualExpressionTypes(spread, arrayContext);
                    }
                    else
                    {
                        RegisterContextualExpressionTypes(element, arrayContext.ElementType);
                    }
                }

                return;
            case ArrayLiteralExpressionSyntax tupleLiteral when context is TupleType tupleContext:
                for (var i = 0; i < tupleLiteral.Elements.Count; i++)
                {
                    var element = tupleLiteral.Elements[i];
                    if (i >= tupleContext.ElementTypes.Count)
                    {
                        break;
                    }

                    var elementContext = GetContextualTupleElementType(tupleContext, i);
                    RegisterContextualExpressionTypes(element, elementContext);
                }

                return;
            case ArrayLiteralExpressionSyntax derivedArrayLiteral when
                context is ObjectType { ArrayElementType: { } derivedElementContext } arrayDerivedContext &&
                CanContextualizeArrayLiteralForDerivedObject(derivedArrayLiteral, arrayDerivedContext):
                foreach (var element in derivedArrayLiteral.Elements)
                {
                    if (element is SpreadElementSyntax spread)
                    {
                        RegisterContextualExpressionTypes(spread.Expression, new ArrayType(derivedElementContext));
                    }
                    else
                    {
                        RegisterContextualExpressionTypes(element, derivedElementContext);
                    }
                }

                return;
        }
    }

    private TsType CheckSpreadElement(SpreadElementSyntax spreadElement, TsType? contextualType = null)
    {
        var innerContext = contextualType is not null && TypeRelations.Materialize(contextualType) is ArrayType arrayContext
            ? arrayContext
            : null;
        var innerType = innerContext is null
            ? CheckExpression(spreadElement.Expression)
            : CheckExpressionWithContextPropagated(spreadElement.Expression, innerContext).Type;
        var materialized = TypeRelations.Materialize(innerType);
        if (TryGetIterableElementType(materialized, out var iterableElement))
        {
            return iterableElement;
        }

        return materialized is TupleType tuple && tuple.ElementTypes.Count > 0
            ? new UnionType(tuple.ElementTypes)
            : materialized;
    }

    private TsType ResolveIdentifier(IdentifierExpressionSyntax identifier)
    {
        if (identifier.Value == "yield" && _inStaticBlockControlContext)
        {
            Report(identifier.Span, 1163, DiagnosticMessages.Format(1163));
            return PrimitiveType.Any;
        }

        if (TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            if (IsBlockScopedUsedBeforeDeclaration(symbol, identifier.Span))
            {
                Report(identifier.Span, 2448, DiagnosticMessages.Format(2448, identifier.Value));
            }

            if (symbol.IsEvolvingAny && _controlFlowNestingDepth > symbol.ImplicitAnyDeclarationDepth)
            {
                if (Strict)
                {
                    if (!symbol.ImplicitAnyDeclarationReported)
                    {
                        symbol.ImplicitAnyDeclarationReported = true;
                        Report(symbol.Span, 7034, DiagnosticMessages.Format(7034, symbol.Name, "any"));
                    }

                    Report(identifier.Span, 7005, DiagnosticMessages.Format(7005, symbol.Name, "any"));
                }

                return PrimitiveType.Any;
            }

            if (_nonNullOperandDepth == 0 &&
                _decoratorOuterFlowDepth == 0 &&
                _flow.Assigned.TryGetValue(symbol, out var assigned) &&
                !assigned &&
                !IsBenignUnassigned(symbol))
            {
                Report(identifier.Span, 2454, DiagnosticMessages.Format(2454, identifier.Value));
            }

            if (ReferenceEquals(_evolvingArrayOperationTargetSymbol, symbol) &&
                _flow.Narrowed.TryGetValue(symbol, out var evolvingFlowType) &&
                evolvingFlowType is EvolvingArrayFlowType)
            {
                // Operations on an evolving array see the provisional any[] receiver so
                // pushes/unshifts and numeric element writes can add new element types.
                return new ArrayType(PrimitiveType.Any);
            }

            return ResolveValueUse(symbol, identifier.Value, identifier.Span, applyFlow: true);
        }

        switch (identifier.Value)
        {
            case "undefined":
                return PrimitiveType.Undefined;
            case "NaN":
            case "Infinity":
                return PrimitiveType.Number;
            case "globalThis":
                return PrimitiveType.Any;
        }

        if (_module is { Syntax.IsExternalModule: true } &&
            _module.UmdNamespaceTargets.TryGetValue(identifier.Value, out var umdTarget))
        {
            Report(identifier.Span, 2686, DiagnosticMessages.Format(2686, identifier.Value));
            return new ModuleNamespaceType(umdTarget, isTypeOnlyImport: false);
        }

        if (TryLookupTypeIncludingGlobals(identifier.Value, out _))
        {
            if (IsES2015OrLaterConstructorName(identifier.Value))
            {
                Report(identifier.Span, 2585, DiagnosticMessages.Format(2585, identifier.Value));
            }
            else
            {
                Report(identifier.Span, 2693, DiagnosticMessages.Format(2693, identifier.Value));
            }

            return ErrorType.Instance;
        }

        if (GetSuggestedLibForNonExistentName(identifier.Value) is { } suggestedLib)
        {
            Report(identifier.Span, 2583, DiagnosticMessages.Format(2583, identifier.Value, suggestedLib));
            return ErrorType.Instance;
        }

        var missingNameCode = identifier.Value is "console" or "document" ? 2584 : 2304;
        var suggestion = missingNameCode == 2304 ? FindIdentifierSpellingSuggestion(identifier.Value) : null;
        if (suggestion is not null)
        {
            Report(identifier.Span, 2552, DiagnosticMessages.Format(2552, identifier.Value, suggestion));
        }
        else
        {
            Report(identifier.Span, missingNameCode, DiagnosticMessages.Format(missingNameCode, identifier.Value));
        }

        return ErrorType.Instance;
    }

    private string? FindIdentifierSpellingSuggestion(string name)
    {
        foreach (var scope in _localScopes)
        {
            foreach (var candidate in scope.Keys)
            {
                if (!string.Equals(candidate, name, StringComparison.Ordinal) &&
                    string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }

        foreach (var symbol in _types.Values)
        {
            if (!string.Equals(symbol.Name, name, StringComparison.Ordinal) &&
                string.Equals(symbol.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return symbol.Name;
            }
        }

        foreach (var symbol in _values.Values)
        {
            if (!string.Equals(symbol.Name, name, StringComparison.Ordinal) &&
                string.Equals(symbol.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return symbol.Name;
            }
        }

        return null;
    }

    private TsType CheckNonNullAssertion(NonNullExpressionSyntax nonNull, TsType? contextualType = null)
    {
        if (nonNull.Expression is not IdentifierExpressionSyntax)
        {
            return CheckExpression(nonNull.Expression, contextualType);
        }

        _nonNullOperandDepth++;
        try
        {
            return CheckExpression(nonNull.Expression, contextualType);
        }
        finally
        {
            _nonNullOperandDepth--;
        }
    }

    private TsType CheckNonNullExpressionType(NonNullExpressionSyntax nonNull, TsType? contextualType = null)
    {
        // Provenance: pinned typescript-go checkNonNullType returns errorType when removing
        // nullish constituents leaves nullish/never, preventing property-access cascades.
        var nonNullType = RemoveNullish(CheckNonNullAssertion(nonNull, contextualType));
        return nonNullType is PrimitiveType { IsNever: true }
            ? ErrorType.Instance
            : nonNullType;
    }

    private bool IsBenignUnassigned(ValueSymbol symbol)
    {
        if (!StrictNullChecks || symbol.VariableDeclaration is { HasExclamation: true })
        {
            return true;
        }

        var type = TypeRelations.Materialize(symbol.Type);
        if (AllowsUnassignedValue(type))
        {
            return true;
        }

        if (_topLevelInitializerFlowDepth > 0)
        {
            return false;
        }

        if (!_values.TryGetValue(symbol.Name, out var topLevel) || !ReferenceEquals(topLevel, symbol))
        {
            return false;
        }

        // Preserve the existing conservative handling for top-level named object/tuple
        // bindings while allowing uninitialized top-level arrays to report TS2454 (for
        // example when used as a for-of collection).
        return type is ObjectType { Name: not null } or TupleType;
    }

    private static bool AllowsUnassignedValue(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        return type.IsAny ||
            type is ErrorType ||
            type is PrimitiveType { DisplayName: "unknown" or "void" or "undefined" } ||
            type is UnionType union && union.Types.Any(member => AllowsUnassignedValue(member, depth + 1)) ||
            type is TypeParameterType { Constraint: not null } parameter &&
                AllowsUnassignedValue(parameter.Constraint, depth + 1);
    }

    private static TsType WidenFlowInitializerType(
        TsType initializerType,
        TsType declaredType,
        bool preserveInitializer)
    {
        if (preserveInitializer)
        {
            return initializerType;
        }

        if (TypeRelations.Materialize(declaredType) is IntersectionType &&
            TypeRelations.IsAssignableTo(initializerType, declaredType))
        {
            // Keep an annotated intersection binding at its declared type once the initializer
            // is compatible; narrowing to the fresh object literal would lose the declared
            // intersection identity and misclassify later assertions.
            return declaredType;
        }

        return WidenForAssignmentPreservingUniqueSymbols(initializerType, declaredType, reduceToDeclared: true);
    }

    private static TsType WidenForAssignmentPreservingUniqueSymbols(
        TsType source,
        TsType target,
        bool reduceToDeclared = false,
        HashSet<TsType>? active = null)
    {
        source = TypeRelations.Materialize(source);
        target = TypeRelations.Materialize(target);
        if (reduceToDeclared && target is UnionType)
        {
            // Provenance: pinned typescript-go internal/checker/flow.go
            // getAssignmentReducedType. Narrow a declared union to the constituents that
            // accept the assigned type instead of using a fresh initializer shape that
            // omits optional properties declared by the target union.
            return GetAssignmentReducedType(target, source);
        }

        if (target.IsAny ||
            (target is ObjectType || reduceToDeclared && target is not UnionType) &&
            TypeRelations.IsAssignableTo(source, target) ||
            !ContainsUniqueSymbolLiteral(source))
        {
            return WidenForAssignment(source, target, reduceToDeclared);
        }

        active ??= new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        if (!active.Add(source))
        {
            return source;
        }

        try
        {
            if (source is ArrayType sourceArray && target is ArrayType targetArray)
            {
                return new ArrayType(
                    WidenForAssignmentPreservingUniqueSymbols(
                        sourceArray.ElementType,
                        targetArray.ElementType,
                        reduceToDeclared,
                        active),
                    sourceArray.IsReadonly);
            }

            if (source is LiteralType { BaseType.DisplayName: "symbol" })
            {
                // Unique symbol literals are nominal, not fresh literal expressions: assignment
                // widening must preserve their identity even when the target union also contains
                // non-literal primitives such as string, number, or undefined.
                return source;
            }

            if (source is UnionType union)
            {
                var ordinaryMembers = union.Types
                    .Where(static member =>
                        TypeRelations.Materialize(member) is not LiteralType { BaseType.DisplayName: "symbol" })
                    .ToArray();
                if (ordinaryMembers.Length == 0)
                {
                    return source;
                }

                var widenedOrdinary = WidenForAssignment(
                    CreateCollapsedUnion(ordinaryMembers),
                    target,
                    reduceToDeclared);
                var members = new List<TsType>(union.Types.Count);
                if (widenedOrdinary is UnionType widenedUnion)
                {
                    members.AddRange(widenedUnion.Types);
                }
                else
                {
                    members.Add(widenedOrdinary);
                }

                members.AddRange(union.Types.Where(static member =>
                    TypeRelations.Materialize(member) is LiteralType { BaseType.DisplayName: "symbol" }));
                return CreateCollapsedUnion(members);
            }

            return source;
        }
        finally
        {
            active.Remove(source);
        }
    }

    private static TsType GetAssignmentReducedType(TsType declaredType, TsType assignedType)
    {
        assignedType = TypeRelations.Materialize(assignedType);
        if (assignedType.IsAny || assignedType.IsNever)
        {
            // Preserve the existing any/never assignment flow; explicitly typed declaration
            // initializers already override an any initializer with their declared type.
            return assignedType;
        }

        if (TypeRelations.Materialize(declaredType) is not UnionType)
        {
            return declaredType;
        }

        var declaredMembers = FlattenUnionMembers(declaredType).ToArray();
        var kept = new List<TsType>(declaredMembers.Length);
        foreach (var constituent in declaredMembers)
        {
            if (TypeMaybeAssignableTo(assignedType, constituent))
            {
                kept.Add(constituent);
            }
        }

        TsType reducedType = kept.Count switch
        {
            0 => PrimitiveType.Never,
            1 => kept[0],
            _ => new UnionType(kept),
        };
        return IsSameInstantiationOrAssignable(assignedType, reducedType)
            ? reducedType
            : declaredType;
    }

    private static bool TypeMaybeAssignableTo(TsType source, TsType target)
    {
        source = TypeRelations.Materialize(source);
        if (source is UnionType)
        {
            return FlattenUnionMembers(source).Any(member => IsSameInstantiationOrAssignable(member, target));
        }

        return IsSameInstantiationOrAssignable(source, target);
    }

    private static bool ContainsUniqueSymbolLiteral(TsType type)
    {
        type = TypeRelations.Materialize(type);
        if (type is LiteralType { BaseType.DisplayName: "symbol" })
        {
            return true;
        }

        if (type is not (ArrayType or UnionType))
        {
            return false;
        }

        var pending = new Stack<TsType>();
        var visited = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        pending.Push(type);
        while (pending.Count > 0)
        {
            var current = TypeRelations.Materialize(pending.Pop());
            if (current is LiteralType { BaseType.DisplayName: "symbol" })
            {
                return true;
            }

            if (current is not (ArrayType or UnionType) || !visited.Add(current))
            {
                continue;
            }

            switch (current)
            {
                case ArrayType array:
                    pending.Push(array.ElementType);
                    break;
                case UnionType union:
                    foreach (var member in union.Types)
                    {
                        pending.Push(member);
                    }

                    break;
            }
        }

        return false;
    }

    private TsType ResolveValueUse(ValueSymbol symbol, string name, TextSpan span, bool applyFlow = false)
    {
        if (!symbol.IsTypeResolved)
        {
            ResolveValueSymbolType(symbol, topLevel: false);
        }

        if (symbol is ImportedValueSymbol imported)
        {
            if (imported.Issue is ImportedValueIssue.Missing or ImportedValueIssue.Circular)
            {
                return ErrorType.Instance;
            }

            if (imported.IsTypeOnlyImport)
            {
                Report(span, 1361, DiagnosticMessages.Format(1361, name));
                return ErrorType.Instance;
            }

            if (imported.Issue == ImportedValueIssue.OnlyType)
            {
                Report(span, 2693, DiagnosticMessages.Format(2693, name));
                return ErrorType.Instance;
            }

            if (imported.Issue == ImportedValueIssue.ExportedTypeOnly)
            {
                Report(span, 1362, DiagnosticMessages.Format(1362, name));
                return ErrorType.Instance;
            }
        }
        else if (symbol is NamespaceValueSymbol { IsTypeOnlyImport: true, Target: not null })
        {
            Report(span, 1361, DiagnosticMessages.Format(1361, name));
            return ErrorType.Instance;
        }

        if (!applyFlow)
        {
            return symbol.Type;
        }

        var flowType = GetFlowType(symbol);
        return HasImpossibleRequiredFlowPath(symbol, flowType) ? PrimitiveType.Never : flowType;
    }

    private bool HasImpossibleRequiredFlowPath(ValueSymbol symbol, TsType rawFlowType)
    {
        if (TypeRelations.Materialize(rawFlowType) is not ObjectType objectType)
        {
            return false;
        }

        foreach (var pair in _flow.Paths)
        {
            if (!ReferenceEquals(pair.Key.Root, symbol) ||
                pair.Key.Property is not { Length: > 0 } propertyPath ||
                TypeRelations.Materialize(pair.Value) is not PrimitiveType { IsNever: true })
            {
                continue;
            }

            var firstSeparator = propertyPath.IndexOf(FlowPathSeparator);
            var firstProperty = firstSeparator < 0 ? propertyPath : propertyPath[..firstSeparator];
            var property = objectType.Properties.FirstOrDefault(candidate => candidate.Name == firstProperty);
            if (property is { IsOptional: false })
            {
                return true;
            }
        }

        return false;
    }

    private TsType ResolveIdentifierName(string name, TextSpan span) => TryLookupValue(name, out var symbol)
        ? GetFlowType(symbol)
        : ErrorType.Instance;

    private static TsType ResolveLiteral(LiteralExpressionSyntax literal, bool inConstContext = false) => literal.Kind switch
    {
        SyntaxKind.StringLiteralExpression => new LiteralType(new ExpressionSyntaxValue(JsStringCodec.Quote(literal.CookedValue)), PrimitiveType.String, isFresh: !inConstContext),
        SyntaxKind.NumericLiteralExpression => new LiteralType(new ExpressionSyntaxValue(literal.Text ?? string.Empty), PrimitiveType.Number, isFresh: !inConstContext),
        SyntaxKind.BigIntLiteralExpression => PrimitiveType.BigInt,
        SyntaxKind.TrueLiteralExpression => new LiteralType(new ExpressionSyntaxValue("true"), PrimitiveType.Boolean, isFresh: !inConstContext),
        SyntaxKind.FalseLiteralExpression => new LiteralType(new ExpressionSyntaxValue("false"), PrimitiveType.Boolean, isFresh: !inConstContext),
        SyntaxKind.NullLiteralExpression => PrimitiveType.Null,
        SyntaxKind.NoSubstitutionTemplateLiteral => new LiteralType(
            new ExpressionSyntaxValue(JsStringCodec.Quote(literal.CookedValue)),
            PrimitiveType.String,
            isFresh: !inConstContext),
        _ => PrimitiveType.Any,
    };

    private TsType CheckObjectLiteral(ObjectLiteralExpressionSyntax literal, bool inConstContext = false) =>
        CheckObjectLiteralWithContext(literal, null, inConstContext: inConstContext).Type;

    private TsType CheckArrayLiteral(ArrayLiteralExpressionSyntax literal, bool inConstContext = false)
    {
        var elementTypes = literal.Elements
            .Select(element => inConstContext
                ? CheckExpression(element, contextualType: null, inConstContext: true)
                : WidenType(CheckExpression(element)))
            .ToArray();
        if (inConstContext)
        {
            return new TupleType(elementTypes, isReadonly: true);
        }

        TsType elementType = elementTypes.Length == 0 ? PrimitiveType.Any : new UnionType(elementTypes);
        return new ArrayType(elementType);
    }

    private TsType CheckPrefixUnary(PrefixUnaryExpressionSyntax expression, TsType? contextualType = null)
    {
        if (expression.OperatorToken == SyntaxKind.DeleteKeyword)
        {
            return CheckDelete(expression.Operand);
        }

        var invalidAwaitContext = false;
        if (expression.OperatorToken == SyntaxKind.AwaitKeyword)
        {
            if (_inStaticBlockControlContext)
            {
                Report(expression.Span, 18037, DiagnosticMessages.Format(18037));
                invalidAwaitContext = true;
            }
            else if (_inEnumMemberInitializerContext)
            {
                Report(expression.Span, 1308, DiagnosticMessages.Format(1308));
                invalidAwaitContext = true;
            }
            else
            {
                CheckTopLevelAwait(GetKeywordSpan(expression.Span, "await"), isForAwait: false);
            }
        }

        var operandContext = expression.OperatorToken == SyntaxKind.AwaitKeyword
            ? CreateAwaitOperandContext(contextualType)
            : null;
        var operand = operandContext is null
            ? CheckExpression(expression.Operand)
            : CheckExpressionWithContextPropagated(expression.Operand, operandContext).Type;
        if (invalidAwaitContext)
        {
            return ErrorType.Instance;
        }

        if (expression.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
        {
            _ = ValidateReferenceExpression(expression.Operand, 2357, 2777);
        }

        if (expression.OperatorToken == SyntaxKind.ExclamationToken)
        {
            ReportVoidTruthiness(operand, expression.Operand);
        }

        return expression.OperatorToken switch
        {
            SyntaxKind.ExclamationToken => PrimitiveType.Boolean,
            SyntaxKind.TypeOfKeyword => PrimitiveType.String,
            SyntaxKind.VoidKeyword => PrimitiveType.Undefined,
            SyntaxKind.AwaitKeyword => UnwrapAwaitType(operand, expression.Span),
            SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken => operand,
            SyntaxKind.MinusToken when TypeRelations.Materialize(operand) is LiteralType { BaseType.DisplayName: "number", Value: var numericValue } =>
                new LiteralType(
                    new ExpressionSyntaxValue(numericValue.StartsWith('-') ? numericValue[1..] : "-" + numericValue),
                    PrimitiveType.Number,
                    isFresh: true),
            _ => PrimitiveType.Number,
        };
    }

    private enum AwaitUnwrapFailure
    {
        None,
        InvalidThenable,
        RecursiveFulfillment,
    }

    private readonly record struct AwaitUnwrapResult(
        TsType Type,
        bool Changed,
        AwaitUnwrapFailure Failure);

    // Provenance: pinned typescript-go internal/checker/checker.go getAwaitedTypeNoAliasEx,
    // getPromisedTypeOfPromiseEx, and isThenableType. Awaiting follows the callable `then`
    // property structurally rather than matching library type names, recursively unwraps
    // promised types, distributes over unions, and rejects recursive fulfillment cycles.
    private TsType UnwrapAwaitType(
        TsType rawType,
        TextSpan? diagnosticSpan = null,
        bool asyncReturn = false)
    {
        var result = UnwrapAwaitTypeCore(
            rawType,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            depth: 0);
        if (result.Failure == AwaitUnwrapFailure.None)
        {
            return result.Type;
        }

        if (diagnosticSpan is { } span)
        {
            var code = result.Failure == AwaitUnwrapFailure.RecursiveFulfillment
                ? 1062
                : asyncReturn ? 1058 : 1320;
            Report(span, code, DiagnosticMessages.Format(code));
        }

        return ErrorType.Instance;
    }

    private AwaitUnwrapResult UnwrapAwaitTypeCore(
        TsType rawType,
        HashSet<TsType> active,
        int depth)
    {
        var type = TypeRelations.Materialize(rawType);
        if (depth > 64 || type.IsAny)
        {
            return new AwaitUnwrapResult(type, Changed: false, AwaitUnwrapFailure.None);
        }

        if (type is UnionType union)
        {
            if (!active.Add(union))
            {
                return new AwaitUnwrapResult(type, Changed: false, AwaitUnwrapFailure.RecursiveFulfillment);
            }

            try
            {
                var changed = false;
                var awaitedMembers = new List<TsType>(union.Types.Count);
                foreach (var member in union.Types)
                {
                    var memberResult = UnwrapAwaitTypeCore(member, active, depth + 1);
                    if (memberResult.Failure != AwaitUnwrapFailure.None)
                    {
                        return new AwaitUnwrapResult(type, Changed: false, memberResult.Failure);
                    }

                    awaitedMembers.Add(memberResult.Type);
                    changed |= memberResult.Changed;
                }

                return changed
                    ? new AwaitUnwrapResult(new UnionType(awaitedMembers), Changed: true, AwaitUnwrapFailure.None)
                    : new AwaitUnwrapResult(type, Changed: false, AwaitUnwrapFailure.None);
            }
            finally
            {
                active.Remove(union);
            }
        }

        if (type is TypeParameterType { Constraint: not null } parameter)
        {
            if (!active.Add(type))
            {
                return new AwaitUnwrapResult(type, Changed: false, AwaitUnwrapFailure.RecursiveFulfillment);
            }

            try
            {
                var constraintResult = UnwrapAwaitTypeCore(parameter.Constraint, active, depth + 1);
                if (constraintResult.Failure != AwaitUnwrapFailure.None)
                {
                    return new AwaitUnwrapResult(type, Changed: false, constraintResult.Failure);
                }

                return constraintResult.Changed
                    ? constraintResult
                    : new AwaitUnwrapResult(type, Changed: false, AwaitUnwrapFailure.None);
            }
            finally
            {
                active.Remove(type);
            }
        }

        if (IsPrimitiveAwaitBase(type))
        {
            return new AwaitUnwrapResult(type, Changed: false, AwaitUnwrapFailure.None);
        }

        if (!TryGetPromisedTypeOfPromise(type, out var promisedType, out var invalidThenable))
        {
            return new AwaitUnwrapResult(
                type,
                Changed: false,
                invalidThenable ? AwaitUnwrapFailure.InvalidThenable : AwaitUnwrapFailure.None);
        }

        promisedType = TypeRelations.Materialize(promisedType);
        if (ReferenceEquals(type, promisedType) || active.Contains(promisedType))
        {
            return new AwaitUnwrapResult(type, Changed: false, AwaitUnwrapFailure.RecursiveFulfillment);
        }

        if (!active.Add(type))
        {
            return new AwaitUnwrapResult(type, Changed: false, AwaitUnwrapFailure.RecursiveFulfillment);
        }

        try
        {
            var promisedResult = UnwrapAwaitTypeCore(promisedType, active, depth + 1);
            return promisedResult.Failure != AwaitUnwrapFailure.None
                ? new AwaitUnwrapResult(type, Changed: false, promisedResult.Failure)
                : new AwaitUnwrapResult(promisedResult.Type, Changed: true, AwaitUnwrapFailure.None);
        }
        finally
        {
            active.Remove(type);
        }
    }

    private static bool IsPrimitiveAwaitBase(TsType type) =>
        type is PrimitiveType or LiteralType or EnumType or OpaqueType;

    private bool TryGetPromisedTypeOfPromise(
        TsType rawType,
        out TsType promisedType,
        out bool invalidThenable)
    {
        promisedType = PrimitiveType.Never;
        invalidThenable = false;
        var type = TypeRelations.Materialize(rawType);
        if (type.IsAny || IsPrimitiveAwaitBase(type))
        {
            return false;
        }

        if (TryGetGlobalPromiseAwaitType(type, out promisedType))
        {
            return true;
        }

        if (!TryGetAwaitPropertyType(type, "then", out var thenFunction))
        {
            return false;
        }

        thenFunction = TypeRelations.Materialize(thenFunction);
        if (thenFunction.IsAny)
        {
            return false;
        }

        var thenSignatures = new List<FunctionType>();
        if (!TryGetCallSignaturesOfType(thenFunction, thenSignatures))
        {
            invalidThenable = IsThenableType(type);
            return false;
        }

        var onfulfilledParameterTypes = new List<TsType>(thenSignatures.Count);
        foreach (var signature in thenSignatures)
        {
            onfulfilledParameterTypes.Add(
                TryGetSignatureParameterTypeAtPosition(signature, 0) ?? PrimitiveType.Never);
        }

        var onfulfilledParameterType = RemoveNullOrUndefined(
            onfulfilledParameterTypes.Count == 1
                ? onfulfilledParameterTypes[0]
                : new UnionType(onfulfilledParameterTypes));
        if (onfulfilledParameterType.IsAny)
        {
            invalidThenable = true;
            return false;
        }

        var fulfilledSignatures = new List<FunctionType>();
        if (!TryGetCallSignaturesOfType(onfulfilledParameterType, fulfilledSignatures))
        {
            invalidThenable = true;
            return false;
        }

        var promisedTypes = new List<TsType>(fulfilledSignatures.Count);
        foreach (var signature in fulfilledSignatures)
        {
            promisedTypes.Add(
                TypeRelations.Materialize(
                    TryGetSignatureParameterTypeAtPosition(signature, 0) ?? PrimitiveType.Never));
        }

        promisedType = promisedTypes.Count == 1
            ? promisedTypes[0]
            : new UnionType(promisedTypes);
        return true;
    }

    private bool TryGetGlobalPromiseAwaitType(TsType type, out TsType promisedType)
    {
        promisedType = PrimitiveType.Never;
        if (type is not ObjectType promise)
        {
            return false;
        }

        var hasGlobalPromise = _libraries is not null && _libraries.TryGetType("Promise", out _);
        var isGlobalPromise = hasGlobalPromise &&
            _libraries!.TryGetType("Promise", out var promiseSymbol) &&
            promiseSymbol is InterfaceSymbol promiseInterface &&
            ReferenceEquals(promise.GenericSymbol, promiseInterface);
        if (!isGlobalPromise && hasGlobalPromise)
        {
            return false;
        }

        if (!isGlobalPromise)
        {
            var name = promise.Name;
            if (name is null || !name.StartsWith("Promise", StringComparison.Ordinal) ||
                name.Length > "Promise".Length && name["Promise".Length] != '<')
            {
                return false;
            }
        }

        var argument = promise.GenericArguments is { Count: > 0 } genericArguments
            ? genericArguments[0]
            : promise.TypeArguments is { Count: > 0 } typeArguments
                ? typeArguments.Values.FirstOrDefault()
                : null;
        if (argument is null)
        {
            return false;
        }

        promisedType = argument;
        return true;
    }

    private bool TryGetAwaitPropertyType(
        TsType rawType,
        string propertyName,
        out TsType propertyType,
        int depth = 0)
    {
        propertyType = PrimitiveType.Any;
        if (depth > 16)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case ErrorType or PrimitiveType:
                return false;
            case ObjectType objectType:
                var property = objectType.GetProperty(propertyName);
                if (property is not null)
                {
                    var boundType = WithResolvedDeclaredDefaults(
                        TypeRelations.SubstituteThis(property.Type, type),
                        type);
                    propertyType = property.IsOptional
                        ? new UnionType([boundType, PrimitiveType.Undefined])
                        : boundType;
                    return true;
                }

                if ((objectType.CallSignatures.Count > 0 || objectType.ConstructSignatures.Count > 0) &&
                    TryGetFunctionLikePropertyType(propertyName, out var functionLikeType))
                {
                    propertyType = functionLikeType;
                    return true;
                }

                if (TryGetObjectPrototypePropertyType(propertyName, out var objectPrototypeType))
                {
                    propertyType = objectPrototypeType;
                    return true;
                }

                return false;
            case MappedType mappedType when
                TypeOperations.TryResolveMappedProperty(mappedType, propertyName, out var mappedProperty):
                propertyType = mappedProperty.IsOptional
                    ? new UnionType([mappedProperty.Type, PrimitiveType.Undefined])
                    : mappedProperty.Type;
                return true;
            case UnionType union:
                if (_unionOrIntersectionPropertyResolver.GetPropertyOfUnionOrIntersectionType(union, propertyName) is { } unionProperty)
                {
                    propertyType = GetResolvedPropertyReadType(unionProperty);
                    return true;
                }

                return false;
            case IntersectionType intersection:
                if (_unionOrIntersectionPropertyResolver.GetPropertyOfUnionOrIntersectionType(intersection, propertyName) is { } intersectionProperty)
                {
                    propertyType = GetResolvedPropertyReadType(intersectionProperty);
                    return true;
                }

                return false;
            case TypeParameterType { Constraint: not null } parameter:
                return TryGetAwaitPropertyType(parameter.Constraint, propertyName, out propertyType, depth + 1);
            case ArrayType or TupleType or FunctionType or ConstructorType or ModuleNamespaceType:
                return TryGetPropertyType(type, propertyName, out propertyType);
            default:
                return false;
        }
    }

    private bool IsThenableType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type.IsAny || IsPrimitiveAwaitBase(type))
        {
            return false;
        }

        if (!TryGetAwaitPropertyType(type, "then", out var thenFunction))
        {
            return false;
        }

        var signatures = new List<FunctionType>();
        return TryGetCallSignaturesOfType(RemoveNullOrUndefined(thenFunction), signatures);
    }

    private static TsType RemoveNullOrUndefined(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is PrimitiveType { DisplayName: "null" or "undefined" })
        {
            return PrimitiveType.Never;
        }

        if (type is not UnionType union)
        {
            return type;
        }

        var kept = union.Types
            .Where(static member =>
                TypeRelations.Materialize(member) is not PrimitiveType { DisplayName: "null" or "undefined" })
            .ToArray();
        return kept.Length switch
        {
            0 => PrimitiveType.Never,
            1 => kept[0],
            _ => new UnionType(kept),
        };
    }

    // Provenance: pinned typescript-go internal/checker/checker.go getSignaturesOfType,
    // resolveUnionTypeMembers/getUnionSignatures, and resolveIntersectionTypeMembers.
    private static bool TryGetCallSignaturesOfType(
        TsType rawType,
        List<FunctionType> signatures,
        HashSet<TsType>? active = null,
        int depth = 0)
    {
        if (depth > 32)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case TypeParameterType { Constraint: not null } parameter:
                return TryGetCallSignaturesOfType(parameter.Constraint, signatures, active, depth + 1);
            case FunctionType function:
                signatures.Add(function);
                return true;
            case ObjectType objectType:
                var callSignatures = objectType.CallSignatures;
                if (ReferenceEquals(callSignatures, ProvisionalTypeList<FunctionType>.Instance) ||
                    callSignatures.Count == 0)
                {
                    return false;
                }

                signatures.AddRange(callSignatures);
                return true;
            case IntersectionType intersection:
                active ??= new HashSet<TsType>(ReferenceEqualityComparer.Instance);
                if (!active.Add(intersection))
                {
                    return false;
                }

                try
                {
                    var initialCount = signatures.Count;
                    foreach (var member in intersection.Types)
                    {
                        var memberSignatures = new List<FunctionType>();
                        if (TryGetCallSignaturesOfType(member, memberSignatures, active, depth + 1))
                        {
                            signatures.AddRange(memberSignatures);
                        }
                    }

                    return signatures.Count > initialCount;
                }
                finally
                {
                    active.Remove(intersection);
                }
            case UnionType union:
                active ??= new HashSet<TsType>(ReferenceEqualityComparer.Instance);
                if (!active.Add(union))
                {
                    return false;
                }

                try
                {
                    var signatureLists = new List<List<FunctionType>>(union.Types.Count);
                    foreach (var member in union.Types)
                    {
                        var memberSignatures = new List<FunctionType>();
                        if (!TryGetCallSignaturesOfType(member, memberSignatures, active, depth + 1) ||
                            memberSignatures.Count == 0)
                        {
                            return false;
                        }

                        signatureLists.Add(memberSignatures);
                    }

                    var combinedSignatures = CombineUnionCallSignatures(signatureLists);
                    if (combinedSignatures.Count == 0)
                    {
                        return false;
                    }

                    signatures.AddRange(combinedSignatures);
                    return true;
                }
                finally
                {
                    active.Remove(union);
                }
            default:
                return false;
        }
    }

    private static List<FunctionType> CombineUnionCallSignatures(
        IReadOnlyList<List<FunctionType>> signatureLists)
    {
        var combined = new List<FunctionType>();
        if (signatureLists.Count == 0)
        {
            return combined;
        }

        var overloadedLists = new List<int>();
        for (var i = 0; i < signatureLists.Count; i++)
        {
            if (signatureLists[i].Count == 0)
            {
                return combined;
            }

            if (signatureLists[i].Count > 1)
            {
                overloadedLists.Add(i);
            }
        }

        if (overloadedLists.Count <= 1)
        {
            var masterIndex = overloadedLists.Count == 1 ? overloadedLists[0] : 0;
            foreach (var masterSignature in signatureLists[masterIndex])
            {
                var candidate = masterSignature;
                var compatible = true;
                for (var i = 0; i < signatureLists.Count; i++)
                {
                    if (i == masterIndex)
                    {
                        continue;
                    }

                    var other = signatureLists[i][0];
                    if (!AreAwaitSignaturesCompatibleForUnion(candidate, other))
                    {
                        compatible = false;
                        break;
                    }

                    candidate = CombineUnionOrIntersectionMemberSignatures(candidate, other, isUnion: true);
                }

                if (compatible)
                {
                    combined.Add(candidate);
                }
            }

            return combined;
        }

        foreach (var firstSignature in signatureLists[0])
        {
            var candidate = firstSignature;
            var compatible = true;
            for (var i = 1; i < signatureLists.Count; i++)
            {
                var match = signatureLists[i].FirstOrDefault(signature =>
                    AreAwaitSignaturesCompatibleForUnion(candidate, signature));
                if (match is null)
                {
                    compatible = false;
                    break;
                }

                candidate = CombineUnionOrIntersectionMemberSignatures(candidate, match, isUnion: true);
            }

            if (compatible)
            {
                combined.Add(candidate);
            }
        }

        return combined;
    }

    private static bool AreAwaitSignaturesCompatibleForUnion(
        FunctionType left,
        FunctionType right)
    {
        if (left.TypeParameters.Count > 0 &&
            right.TypeParameters.Count > 0 &&
            !CompareTypeParametersIdentical(left.TypeParameters, right.TypeParameters))
        {
            return false;
        }

        return left.TypeParameters.Count == right.TypeParameters.Count ||
            left.TypeParameters.Count == 0 ||
            right.TypeParameters.Count == 0;
    }

    private TsType CheckYieldExpression(YieldExpressionSyntax expression, TsType? contextualType = null)
    {
        var invalidYieldContext = _inStaticBlockControlContext || _inEnumMemberInitializerContext;
        if (invalidYieldContext)
        {
            Report(expression.Span, 1163, DiagnosticMessages.Format(1163));
        }

        TsType? yieldOperandType = null;
        if (expression.Expression is not null)
        {
            yieldOperandType = CheckExpression(expression.Expression);
        }

        if (invalidYieldContext)
        {
            return ErrorType.Instance;
        }

        if (expression.IsStar)
        {
            if (expression.Expression is not null &&
                yieldOperandType is not null &&
                IsDefinitelyNonIterableYieldOperand(yieldOperandType))
            {
                Report(
                    expression.Expression.Span,
                    2488,
                    DiagnosticMessages.Format(2488, yieldOperandType.DisplayName));
            }

            return PrimitiveType.Any;
        }

        if (_inGeneratorFunction && _currentGeneratorHasReturnType)
        {
            return GetGeneratorNextType(_currentReturnType);
        }

        if (contextualType is null || contextualType.IsAny)
        {
            if (_inGeneratorFunction &&
                Strict &&
                !_currentGeneratorHasReturnType &&
                _suppressYieldImplicitAnyDepth == 0)
            {
                Report(expression.Span, 7057, DiagnosticMessages.Format(7057));
            }

            return PrimitiveType.Any;
        }

        return contextualType;
    }

    private static bool IsDefinitelyNonIterableYieldOperand(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is ErrorType or PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" })
        {
            return false;
        }

        if (type is FunctionType or ConstructorType)
        {
            return true;
        }

        if (TryGetIterableElementType(type, out _))
        {
            return false;
        }

        return type switch
        {
            UnionType union => union.Types.Any(IsDefinitelyNonIterableYieldOperand),
            PrimitiveType or LiteralType => IsDefinitelyNonIterableForOfType(type),
            _ => false,
        };
    }

    private static TsType GetGeneratorNextType(TsType rawReturnType)
    {
        var returnType = TypeRelations.Materialize(rawReturnType);
        if (returnType is ObjectType { TypeArguments: { } typeArguments })
        {
            var arguments = typeArguments.Values.ToArray();
            if (arguments.Length >= 3)
            {
                return arguments[2];
            }
        }

        return PrimitiveType.Any;
    }

    private static TsType GetGeneratorValueReturnType(TsType rawReturnType)
    {
        var returnType = TypeRelations.Materialize(rawReturnType);
        if (returnType is ObjectType { TypeArguments: { } typeArguments })
        {
            var arguments = typeArguments.Values.ToArray();
            if (arguments.Length >= 2)
            {
                return arguments[1];
            }
        }

        return PrimitiveType.Any;
    }

    private TsType WrapGeneratorReturnType(TsType yieldType, TsType returnType)
    {
        if (_libraries is not null &&
            _libraries.TryGetType("Generator", out var generatorType) &&
            generatorType is InterfaceSymbol generatorInterface)
        {
            return generatorInterface.Instantiate([yieldType, returnType, PrimitiveType.Unknown]);
        }

        return new ObjectType($"Generator<{yieldType.DisplayName}, {returnType.DisplayName}, unknown>");
    }

    private TextSpan GetKeywordSpan(TextSpan span, string keyword)
    {
        var text = _sourceFile.Source.ToString(span);
        var index = text.IndexOf(keyword, StringComparison.Ordinal);
        if (index < 0)
        {
            return span;
        }

        var byteOffset = System.Text.Encoding.UTF8.GetByteCount(text[..index]);
        return new TextSpan(span.Start + byteOffset, keyword.Length);
    }

    private TsType CheckDelete(ExpressionSyntax operand)
    {
        if (operand is IdentifierExpressionSyntax)
        {
            Report(operand.Span, 1102, DiagnosticMessages.Format(1102));
            Report(operand.Span, 2703, DiagnosticMessages.Format(2703));
            return PrimitiveType.Boolean;
        }

        if (operand is PropertyAccessExpressionSyntax access)
        {
            var baseType = TypeRelations.Materialize(CheckExpression(access.Expression));
            if (baseType is ErrorType || baseType.IsAny || baseType is PrimitiveType { DisplayName: "unknown" })
            {
                return PrimitiveType.Boolean;
            }

            if (baseType is UnionType union && union.Types.Any(static member => member is PrimitiveType { DisplayName: "null" or "undefined" }))
            {
                baseType = RemoveNullish(baseType);
            }

            RecordPrivatePropertyRead(baseType, access.Name.Value);

            if (baseType is ObjectType obj)
            {
                var property = obj.Properties.FirstOrDefault(item => item.Name == access.Name.Value);
                if (property is not null)
                {
                    if (StrictNullChecks && !IsDeleteOptional(property))
                    {
                        Report(operand.Span, 2790, DiagnosticMessages.Format(2790));
                    }
                }
                else if (obj.IndexSignatures.Count == 0 &&
                         obj.GetIndexValueType(PrimitiveType.String) is null &&
                         obj.GetIndexValueType(PrimitiveType.Number) is null)
                {
                    ReportMissingProperty(access.Name.Span, access.Name.Value, obj);
                }
            }

            return PrimitiveType.Boolean;
        }

        CheckExpression(operand);
        return PrimitiveType.Boolean;
    }

    private bool IsDeleteOptional(TsProperty property)
    {
        // Mirrors checkDeleteExpressionMustBeOptional in the pinned typescript-go checker:
        // strictNullChecks gates TS2790; exactOptionalPropertyTypes considers only declared
        // optionality, otherwise undefined/void in the property type makes deletion legal.
        var type = TypeRelations.Materialize(property.Type);
        if (type is ErrorType || type.IsAny || type is PrimitiveType { DisplayName: "unknown" or "never" })
        {
            return true;
        }

        if (property.IsOptional)
        {
            return true;
        }

        if (ExactOptionalPropertyTypes)
        {
            return false;
        }

        return ContainsUndefinedOrVoid(type);
    }

    private static bool ContainsUndefinedOrVoid(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ErrorType => true,
            PrimitiveType { IsAny: true } => true,
            PrimitiveType { DisplayName: "unknown" or "never" or "undefined" or "void" } => true,
            UnionType union => union.Types.Any(ContainsUndefinedOrVoid),
            TypeParameterType { Constraint: not null } parameter => ContainsUndefinedOrVoid(parameter.Constraint),
            _ => false,
        };
    }

    private TsType CheckPostfixUnary(PostfixUnaryExpressionSyntax expression)
    {
        var operand = CheckExpression(expression.Operand);
        _ = ValidateReferenceExpression(expression.Operand, 2357, 2777);
        return operand;
    }

    private TsType CheckBinary(BinaryExpressionSyntax expression, TsType? contextualType = null)
    {
        CheckNullishCoalescingParentheses(expression);
        switch (expression.OperatorToken)
        {
            case SyntaxKind.AmpersandAmpersandToken:
                return CheckLogicalAnd(expression, contextualType);
            case SyntaxKind.BarBarToken:
                return CheckLogicalOr(expression, contextualType);
            case SyntaxKind.QuestionQuestionToken:
                return CheckNullishCoalesce(expression, contextualType);
        }

        // Flatten left-associative binary chains iteratively so extreme generated
        // expressions cannot exhaust the checker stack.
        var nodes = new List<BinaryExpressionSyntax>();
        var current = expression;
        while (true)
        {
            nodes.Add(current);
            if (current.Left is BinaryExpressionSyntax leftBinary &&
                leftBinary.OperatorToken is not (
                    SyntaxKind.AmpersandAmpersandToken or
                    SyntaxKind.BarBarToken or
                    SyntaxKind.QuestionQuestionToken))
            {
                current = leftBinary;
                continue;
            }

            break;
        }

        var left = CheckExpression(nodes[^1].Left);
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            left = CheckNonLogicalBinaryWithLeft(nodes[i], left);
        }

        return left;
    }

    private TsType CheckNonLogicalBinaryWithLeft(BinaryExpressionSyntax expression, TsType left)
    {
        var right = CheckExpression(expression.Right);
        if (expression.OperatorToken == SyntaxKind.CommaToken)
        {
            if (IsSideEffectFreeExpression(expression.Left))
            {
                Report(expression.Left.Span, 2695, DiagnosticMessages.Format(2695));
            }

            return right;
        }

        switch (expression.OperatorToken)
        {
            case SyntaxKind.MinusToken or SyntaxKind.AsteriskToken or SyntaxKind.AsteriskAsteriskToken or
                SyntaxKind.SlashToken or SyntaxKind.PercentToken or SyntaxKind.AmpersandToken or SyntaxKind.BarToken or
                SyntaxKind.CaretToken or SyntaxKind.LessThanLessThanToken or SyntaxKind.GreaterThanGreaterThanToken or
                SyntaxKind.GreaterThanGreaterThanGreaterThanToken:
                left = CheckNonNullishBinaryOperand(expression.Left, left);
                right = CheckNonNullishBinaryOperand(expression.Right, right);
                break;
            case SyntaxKind.PlusToken when !IsStringLike(left) && !IsStringLike(right):
                left = CheckNonNullishBinaryOperand(expression.Left, left);
                right = CheckNonNullishBinaryOperand(expression.Right, right);
                break;
        }

        if (IsArithmeticBinaryOperator(expression.OperatorToken))
        {
            if (!TryReportBooleanBitwiseOperator(
                    expression.Left,
                    expression.OperatorToken,
                    expression.Right,
                    left,
                    right))
            {
                if (!IsArithmeticOperandTypeAllowed(left))
                {
                    Report(expression.Left.Span, 2362, DiagnosticMessages.Format(2362));
                }

                if (!IsArithmeticOperandTypeAllowed(right))
                {
                    Report(expression.Right.Span, 2363, DiagnosticMessages.Format(2363));
                }
            }
        }

        if (expression.OperatorToken is SyntaxKind.LessThanToken or SyntaxKind.LessThanEqualsToken or
            SyntaxKind.GreaterThanToken or SyntaxKind.GreaterThanEqualsToken)
        {
            CheckRelationalComparison(expression, left, right);
        }

        if (expression.OperatorToken is SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken or
            SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken)
        {
            // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
            // internal/checker/checker.go checkBinaryLikeExpression equality branch and
            // internal/checker/utilities.go isLiteralExpressionOfObject.
            var isStrictEquality = expression.OperatorToken is SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken;
            var isEquality = expression.OperatorToken is SyntaxKind.EqualsEqualsToken or SyntaxKind.EqualsEqualsEqualsToken;
            if ((IsLiteralExpressionOfObject(expression.Left) || IsLiteralExpressionOfObject(expression.Right)) &&
                (!IsJavaScriptSourceFile(_sourceFile) || isStrictEquality))
            {
                Report(
                    expression.Span,
                    2839,
                    DiagnosticMessages.Format(2839, isEquality ? "false" : "true"));
            }

            if (!AreTypesComparableForBinaryComparison(left, right))
            {
                Report(expression.Span, 2367, DiagnosticMessages.Format(2367, left.DisplayName, right.DisplayName));
            }
        }

        return expression.OperatorToken switch
        {
            SyntaxKind.PlusToken when IsStringLike(left) || IsStringLike(right) => PrimitiveType.String,
            SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.AsteriskToken or SyntaxKind.AsteriskAsteriskToken or
                SyntaxKind.SlashToken or SyntaxKind.PercentToken or SyntaxKind.AmpersandToken or SyntaxKind.BarToken or
                SyntaxKind.CaretToken or SyntaxKind.LessThanLessThanToken or SyntaxKind.GreaterThanGreaterThanToken or
                SyntaxKind.GreaterThanGreaterThanGreaterThanToken
                when IsAnyBinaryOperand(left) || IsAnyBinaryOperand(right) => PrimitiveType.Any,
            SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.AsteriskToken or SyntaxKind.AsteriskAsteriskToken or
                SyntaxKind.SlashToken or SyntaxKind.PercentToken or SyntaxKind.AmpersandToken or SyntaxKind.BarToken or
                SyntaxKind.CaretToken or SyntaxKind.LessThanLessThanToken or SyntaxKind.GreaterThanGreaterThanToken or
                SyntaxKind.GreaterThanGreaterThanGreaterThanToken
                when IsBigIntBinaryOperand(left) && IsBigIntBinaryOperand(right) => PrimitiveType.BigInt,
            SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.AsteriskToken or SyntaxKind.SlashToken or SyntaxKind.PercentToken or
                SyntaxKind.AsteriskAsteriskToken or SyntaxKind.AmpersandToken or SyntaxKind.BarToken or SyntaxKind.CaretToken or
                SyntaxKind.LessThanLessThanToken or SyntaxKind.GreaterThanGreaterThanToken or SyntaxKind.GreaterThanGreaterThanGreaterThanToken => PrimitiveType.Number,
            SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken or SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken or
                SyntaxKind.LessThanToken or SyntaxKind.LessThanEqualsToken or SyntaxKind.GreaterThanToken or SyntaxKind.GreaterThanEqualsToken or
                SyntaxKind.InKeyword or SyntaxKind.InstanceOfKeyword => PrimitiveType.Boolean,
            SyntaxKind.CommaToken => right,
            _ => PrimitiveType.Any,
        };
    }

    // Provenance: pinned typescript-go internal/checker/utilities.go isLiteralExpressionOfObject.
    private static bool IsLiteralExpressionOfObject(ExpressionSyntax expression) =>
        expression is ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax or RegularExpressionLiteralSyntax or
            FunctionExpressionSyntax or ClassExpressionSyntax;

    private static bool IsBigIntBinaryOperand(TsType rawType) => TypeRelations.Materialize(rawType) switch
    {
        PrimitiveType { DisplayName: "bigint" } => true,
        LiteralType { BaseType.DisplayName: "bigint" } => true,
        TypeParameterType { Constraint: not null } parameter => IsBigIntBinaryOperand(parameter.Constraint),
        UnionType union => union.Types.Count > 0 && union.Types.All(IsBigIntBinaryOperand),
        _ => false,
    };

    private static bool IsAnyBinaryOperand(TsType rawType) =>
        TypeRelations.Materialize(rawType) is PrimitiveType { IsAny: true };

    private static readonly UnionType NumberOrBigIntType = new([PrimitiveType.Number, PrimitiveType.BigInt]);

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkBinaryLikeExpression (relational comparison branch),
    // checkForDisallowedESSymbolOperand, getBaseTypeOfLiteralTypeForComparison,
    // reportOperatorErrorUnless, and internal/checker/relater.go comparableRelation.
    private void CheckRelationalComparison(BinaryExpressionSyntax expression, TsType leftType, TsType rightType)
    {
        if (!CheckForDisallowedESSymbolOperand(
                expression.Left,
                expression.Right,
                leftType,
                rightType,
                expression.OperatorToken))
        {
            return;
        }

        leftType = GetBaseTypeOfLiteralTypeForComparison(
            CheckNonNullishComparisonOperand(expression.Left, leftType));
        rightType = GetBaseTypeOfLiteralTypeForComparison(
            CheckNonNullishComparisonOperand(expression.Right, rightType));
        if (AreRelationalOperandsComparable(leftType, rightType))
        {
            return;
        }

        Report(
            expression.Span,
            2365,
            DiagnosticMessages.Format(
                2365,
                expression.OperatorToken.GetText(),
                leftType.DisplayName,
                rightType.DisplayName));
    }

    private TsType CheckNonNullishComparisonOperand(ExpressionSyntax operand, TsType rawType)
    {
        var original = TypeRelations.Materialize(rawType);
        var checkedType = CheckNonNullishBinaryOperand(operand, original);
        // Provenance: pinned typescript-go checkNonNullTypeWithReporter returns errorType
        // when removing nullability leaves a nullable or never type. Preserve that so a
        // nullish-only operand does not cascade into TS2365 after TS18047/TS18048/TS18049.
        if (StrictNullChecks &&
            checkedType is PrimitiveType { IsNever: true } &&
            original is not PrimitiveType { IsNever: true })
        {
            return ErrorType.Instance;
        }

        return checkedType;
    }

    private bool CheckForDisallowedESSymbolOperand(
        ExpressionSyntax left,
        ExpressionSyntax right,
        TsType leftType,
        TsType rightType,
        SyntaxKind operatorToken)
    {
        ExpressionSyntax? offendingOperand = null;
        if (MaybeTypeOfKindConsideringBaseConstraint(leftType, TypeFlags.ESSymbolLike))
        {
            offendingOperand = left;
        }
        else if (MaybeTypeOfKindConsideringBaseConstraint(rightType, TypeFlags.ESSymbolLike))
        {
            offendingOperand = right;
        }

        if (offendingOperand is null)
        {
            return true;
        }

        Report(offendingOperand.Span, 2469, DiagnosticMessages.Format(2469, operatorToken.GetText()));
        return false;
    }

    private static bool MaybeTypeOfKindConsideringBaseConstraint(TsType rawType, TypeFlags kind, int depth = 0)
    {
        var type = TypeRelations.Materialize(rawType);
        if (MaybeTypeOfKind(type, kind))
        {
            return true;
        }

        return depth < 48 &&
            type is TypeParameterType { ActualConstraint: { } constraint } &&
            MaybeTypeOfKindConsideringBaseConstraint(constraint, kind, depth + 1);
    }

    private static bool MaybeTypeOfKind(TsType rawType, TypeFlags kind)
    {
        var type = TypeRelations.Materialize(rawType);
        if ((TypeFlagsClassifier.GetFlags(type) & kind) != 0)
        {
            return true;
        }

        return type switch
        {
            UnionType union => union.Types.Any(member => MaybeTypeOfKind(member, kind)),
            IntersectionType intersection => intersection.Types.Any(member => MaybeTypeOfKind(member, kind)),
            _ => false,
        };
    }

    private static TsType GetBaseTypeOfLiteralTypeForComparison(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            LiteralType { BaseType.DisplayName: "string" } => PrimitiveType.String,
            TemplateLiteralType => PrimitiveType.String,
            LiteralType { BaseType.DisplayName: "number" } => PrimitiveType.Number,
            EnumType => PrimitiveType.Number,
            LiteralType { BaseType.DisplayName: "bigint" } => PrimitiveType.BigInt,
            LiteralType { BaseType.DisplayName: "boolean" } => PrimitiveType.Boolean,
            UnionType union => CreateCollapsedUnion(union.Types.Select(GetBaseTypeOfLiteralTypeForComparison)),
            _ => type,
        };
    }

    private static bool AreRelationalOperandsComparable(TsType left, TsType right)
    {
        if (IsAnyOrErrorBinaryOperand(left) || IsAnyOrErrorBinaryOperand(right) ||
            TypeRelations.Materialize(left) is OpaqueType || TypeRelations.Materialize(right) is OpaqueType)
        {
            return true;
        }

        var leftAssignableToNumber = TypeRelations.IsAssignableTo(left, NumberOrBigIntType);
        var rightAssignableToNumber = TypeRelations.IsAssignableTo(right, NumberOrBigIntType);
        if (leftAssignableToNumber && rightAssignableToNumber)
        {
            return true;
        }

        if (leftAssignableToNumber || rightAssignableToNumber)
        {
            return false;
        }

        return AreTypesComparableForBinaryComparison(left, right);
    }

    private static bool IsAnyOrErrorBinaryOperand(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type is ErrorType or PrimitiveType { IsAny: true };
    }

    private static bool AreTypesComparableForBinaryComparison(TsType rawLeft, TsType rawRight)
    {
        var left = TypeRelations.Materialize(rawLeft);
        var right = TypeRelations.Materialize(rawRight);
        if (left is not TypeParameterType && right is not TypeParameterType)
        {
            return TypeRelations.AreComparable(left, right);
        }

        // Provenance: pinned typescript-go internal/checker/relater.go
        // structuredTypeRelatedToWorker comparableRelation carve-out: a type parameter is
        // comparable to another type parameter only when its constraint contains a top-level
        // type parameter (or the reverse direction satisfies that rule).
        return AreComparableDirectionalForRelationalComparison(left, right, 0) ||
            AreComparableDirectionalForRelationalComparison(right, left, 0);
    }

    private static bool AreComparableDirectionalForRelationalComparison(
        TsType rawSource,
        TsType rawTarget,
        int depth)
    {
        if (depth >= 48)
        {
            return true;
        }

        var source = TypeRelations.Materialize(rawSource);
        var target = TypeRelations.Materialize(rawTarget);
        if (source is TypeParameterType sourceParameter && target is TypeParameterType targetParameter)
        {
            if (ReferenceEquals(sourceParameter.Identity, targetParameter.Identity))
            {
                return true;
            }

            if (sourceParameter.ActualConstraint is { } constraint)
            {
                var materializedConstraint = TypeRelations.Materialize(constraint);
                if (ContainsTopLevelTypeParameter(materializedConstraint))
                {
                    return AreComparableDirectionalForRelationalComparison(
                        materializedConstraint,
                        targetParameter,
                        depth + 1);
                }
            }

            return false;
        }

        return TypeRelations.AreComparable(source, target);
    }

    private static bool ContainsTopLevelTypeParameter(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            TypeParameterType => true,
            UnionType union => union.Types.Any(static member =>
                TypeRelations.Materialize(member) is TypeParameterType),
            _ => false,
        };
    }

    private static bool IsArithmeticBinaryOperator(SyntaxKind operatorToken) =>
        operatorToken is SyntaxKind.MinusToken or SyntaxKind.AsteriskToken or SyntaxKind.AsteriskAsteriskToken or
            SyntaxKind.SlashToken or SyntaxKind.PercentToken or SyntaxKind.AmpersandToken or SyntaxKind.BarToken or
            SyntaxKind.CaretToken or SyntaxKind.LessThanLessThanToken or SyntaxKind.GreaterThanGreaterThanToken or
            SyntaxKind.GreaterThanGreaterThanGreaterThanToken;

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkBinaryLikeExpression and getSuggestedBooleanOperator.
    // After checkNonNullType, two boolean-like operands on a bitwise operator produce TS2447
    // at the operator token and return numberType without running checkArithmeticOperandType.
    private bool TryReportBooleanBitwiseOperator(
        ExpressionSyntax leftExpression,
        SyntaxKind operatorToken,
        ExpressionSyntax rightExpression,
        TsType leftType,
        TsType rightType)
    {
        if (!IsBooleanLike(leftType) || !IsBooleanLike(rightType))
        {
            return false;
        }

        var suggestedOperator = GetSuggestedBooleanOperator(operatorToken);
        if (suggestedOperator == SyntaxKind.Unknown)
        {
            return false;
        }

        var operatorSpan = new TextSpan(
            SourceMapRanges.SkipTrivia(
                leftExpression.Source,
                leftExpression.Span.End,
                rightExpression.Span.Start),
            operatorToken.GetText().Length);
        Report(
            operatorSpan,
            2447,
            DiagnosticMessages.Format(
                2447,
                operatorToken.GetText(),
                suggestedOperator.GetText()));
        return true;
    }

    private static bool IsBooleanLike(TsType rawType) => TypeRelations.Materialize(rawType) switch
    {
        PrimitiveType { DisplayName: "boolean" } => true,
        LiteralType { BaseType.DisplayName: "boolean" } => true,
        UnionType union => union.Types.Count > 0 && union.Types.All(IsBooleanLike),
        _ => false,
    };

    private static SyntaxKind GetSuggestedBooleanOperator(SyntaxKind operatorToken) => operatorToken switch
    {
        SyntaxKind.BarToken or SyntaxKind.BarEqualsToken => SyntaxKind.BarBarToken,
        SyntaxKind.CaretToken or SyntaxKind.CaretEqualsToken => SyntaxKind.ExclamationEqualsEqualsToken,
        SyntaxKind.AmpersandToken or SyntaxKind.AmpersandEqualsToken => SyntaxKind.AmpersandAmpersandToken,
        _ => SyntaxKind.Unknown,
    };

    // Provenance: pinned typescript-go internal/checker/checker.go checkBinaryLikeExpression.
    // In the pinned AST compound assignments are binary expressions, so arithmetic and bitwise
    // compound assignments share the same operand checks as their binary counterparts.
    private static bool IsArithmeticCompoundAssignmentOperator(SyntaxKind operatorToken) =>
        operatorToken is SyntaxKind.MinusEqualsToken or SyntaxKind.AsteriskEqualsToken or SyntaxKind.AsteriskAsteriskEqualsToken or
            SyntaxKind.SlashEqualsToken or SyntaxKind.PercentEqualsToken or SyntaxKind.AmpersandEqualsToken or SyntaxKind.BarEqualsToken or
            SyntaxKind.CaretEqualsToken or SyntaxKind.LessThanLessThanEqualsToken or SyntaxKind.GreaterThanGreaterThanEqualsToken or
            SyntaxKind.GreaterThanGreaterThanGreaterThanEqualsToken;

    private void CheckArithmeticCompoundAssignmentOperands(
        AssignmentExpressionSyntax assignment,
        TsType? rawLeftType,
        TsType rawRightType)
    {
        var leftType = rawLeftType is null ? ErrorType.Instance : TypeRelations.Materialize(rawLeftType);
        var rightType = TypeRelations.Materialize(rawRightType);
        leftType = CheckNonNullishBinaryOperand(assignment.Left, leftType);
        rightType = CheckNonNullishBinaryOperand(assignment.Right, rightType);
        if (TryReportBooleanBitwiseOperator(
                assignment.Left,
                assignment.OperatorToken,
                assignment.Right,
                leftType,
                rightType))
        {
            return;
        }

        if (!IsArithmeticOperandTypeAllowed(leftType))
        {
            Report(assignment.Left.Span, 2362, DiagnosticMessages.Format(2362));
        }

        if (!IsArithmeticOperandTypeAllowed(rightType))
        {
            Report(assignment.Right.Span, 2363, DiagnosticMessages.Format(2363));
        }
    }

    private bool IsArithmeticOperandTypeAllowed(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // checkArithmeticOperandType uses isTypeAssignableTo(t, numberOrBigIntType).
            // The error type is assignable to every type, so unresolved operands do not produce
            // a cascading TS2362/TS2363.
            ErrorType => true,
            PrimitiveType { IsAny: true } or PrimitiveType { IsNever: true } => true,
            PrimitiveType { DisplayName: "number" or "bigint" } => true,
            PrimitiveType { DisplayName: "null" or "undefined" } => !StrictNullChecks,
            LiteralType { BaseType.DisplayName: "number" or "bigint" } => true,
            EnumType => true,
            UnionType union => union.Types.All(IsArithmeticOperandTypeAllowed),
            IntersectionType intersection => intersection.Types.Any(IsArithmeticOperandTypeAllowed),
            TypeParameterType { Constraint: not null } parameter => IsArithmeticOperandTypeAllowed(parameter.Constraint),
            DeferredType or OpaqueType => true,
            _ => false,
        };
    }

    private TsType CheckNonNullishBinaryOperand(ExpressionSyntax operand, TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (!StrictNullChecks || type.IsAny || type is ErrorType || type is PrimitiveType { DisplayName: "unknown" })
        {
            return type;
        }

        var members = type is UnionType union ? union.Types : [type];
        var hasUndefined = false;
        var hasNull = false;
        foreach (var member in members)
        {
            var materialized = TypeRelations.Materialize(member);
            if (materialized is PrimitiveType { DisplayName: "undefined" })
            {
                hasUndefined = true;
            }
            else if (materialized is PrimitiveType { DisplayName: "null" })
            {
                hasNull = true;
            }
        }

        if (!hasUndefined && !hasNull)
        {
            return type;
        }

        if (!TryReportNullishLiteralOperand(operand))
        {
            var displayName = GetExpressionDisplayName(operand);
            if (!NoUncheckedIndexedAccess)
            {
                var code = hasUndefined && hasNull ? 18049 : hasUndefined ? 18048 : 18047;
                Report(operand.Span, code, DiagnosticMessages.Format(code, displayName));
            }
            else
            {
                ReportPossiblyNullishAccess(operand, operand.Span, hasUndefined, hasNull, displayName);
            }
        }

        return RemoveNullish(type);
    }

    private TsType CheckLogicalAnd(BinaryExpressionSyntax expression, TsType? contextualType = null)
    {
        var nodes = CollectLeftAssociativeBinaryChain(expression, SyntaxKind.AmpersandAmpersandToken);
        if (nodes.Count > 256)
        {
            return CheckLongLogicalChain(nodes, SyntaxKind.AmpersandAmpersandToken, contextualType);
        }

        var left = contextualType is null
            ? CheckExpression(nodes[^1].Left)
            : CheckExpressionWithContextPropagated(nodes[^1].Left, contextualType).Type;
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            left = CheckLogicalAndWithLeft(nodes[i], left, i == 0 ? contextualType : null);
        }

        return left;
    }

    private TsType CheckLogicalAndWithLeft(
        BinaryExpressionSyntax expression,
        TsType left,
        TsType? contextualType)
    {
        ReportVoidTruthiness(left, expression.Left);
        var afterLeft = _flow.Clone();
        var definitelyTruthy = IsDefinitelyTruthyLogicalOperand(left);
        var truthyLeft = definitelyTruthy ? left : NarrowTypeForTruthy(left, true);
        var falsyLeft = definitelyTruthy ? PrimitiveType.Never : NarrowTypeForTruthy(left, false);
        var truthyState = NarrowCheckerStateForCondition(afterLeft, expression.Left, true);
        var falsyState = NarrowCheckerStateForCondition(afterLeft, expression.Left, false);
        _flow = truthyState;
        var right = contextualType is null
            ? CheckExpression(expression.Right)
            : CheckExpressionWithContextPropagated(expression.Right, contextualType).Type;
        var afterRight = _flow.Clone();
        if (left.IsAny)
        {
            _flow = MergeStates([falsyState, afterRight]) ?? new FlowState { IsUnreachable = true };
            return PrimitiveType.Any;
        }

        if (truthyLeft is PrimitiveType { IsNever: true })
        {
            _flow = falsyState;
            return falsyLeft;
        }

        if (falsyLeft is PrimitiveType { IsNever: true })
        {
            _flow = afterRight;
            return right;
        }

        _flow = MergeStates([falsyState, afterRight]) ?? new FlowState { IsUnreachable = true };
        return CollapseSingleMemberUnion(new UnionType([falsyLeft, right]));
    }

    private TsType CheckLogicalOr(BinaryExpressionSyntax expression, TsType? contextualType = null)
    {
        var nodes = CollectLeftAssociativeBinaryChain(expression, SyntaxKind.BarBarToken);
        if (nodes.Count > 256)
        {
            return CheckLongLogicalChain(nodes, SyntaxKind.BarBarToken, contextualType);
        }

        var left = contextualType is null
            ? CheckExpression(nodes[^1].Left)
            : CheckExpressionWithContextPropagated(nodes[^1].Left, contextualType).Type;
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            left = CheckLogicalOrWithLeft(nodes[i], left, i == 0 ? contextualType : null);
        }

        return left;
    }

    private TsType CheckLogicalOrWithLeft(
        BinaryExpressionSyntax expression,
        TsType left,
        TsType? contextualType)
    {
        ReportVoidTruthiness(left, expression.Left);
        var afterLeft = _flow.Clone();
        var definitelyTruthy = IsDefinitelyTruthyLogicalOperand(left);
        var truthyLeft = definitelyTruthy ? left : NarrowTypeForTruthy(left, true);
        var falsyLeft = definitelyTruthy ? PrimitiveType.Never : NarrowTypeForTruthy(left, false);
        var truthyState = NarrowCheckerStateForCondition(afterLeft, expression.Left, true);
        var falsyState = NarrowCheckerStateForCondition(afterLeft, expression.Left, false);
        _flow = falsyState;
        var rightContext = contextualType ?? (truthyLeft is ErrorType or
            PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "never" }
            ? null
            : truthyLeft);
        var right = rightContext is null
            ? CheckExpression(expression.Right)
            : CheckExpressionWithContextPropagated(expression.Right, rightContext).Type;
        var afterRight = _flow.Clone();
        if (left.IsAny)
        {
            _flow = MergeStates([truthyState, afterRight]) ?? new FlowState { IsUnreachable = true };
            return PrimitiveType.Any;
        }

        if (falsyLeft is PrimitiveType { IsNever: true })
        {
            _flow = truthyState;
            return left;
        }

        if (truthyLeft is PrimitiveType { IsNever: true })
        {
            _flow = afterRight;
            return right;
        }

        _flow = MergeStates([truthyState, afterRight]) ?? new FlowState { IsUnreachable = true };
        return CollapseSingleMemberUnion(new UnionType([truthyLeft, right]));
    }

    private static TsType CollapseSingleMemberUnion(TsType type) =>
        type is UnionType { Types.Count: 1 } union ? union.Types[0] : type;

    private TsType CheckLongLogicalChain(
        List<BinaryExpressionSyntax> nodes,
        SyntaxKind operatorToken,
        TsType? contextualType)
    {
        var operands = new List<ExpressionSyntax>(nodes.Count + 1) { nodes[^1].Left };
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            operands.Add(nodes[i].Right);
        }

        var continuingState = _flow;
        var branches = new List<FlowState>(operands.Count);
        TsType? accumulatedType = null;
        for (var i = 0; i < operands.Count; i++)
        {
            _flow = continuingState;
            var isLast = i + 1 == operands.Count;
            var operandType = isLast && contextualType is not null
                ? CheckExpressionWithContextPropagated(operands[i], contextualType).Type
                : CheckExpression(operands[i]);
            var afterOperand = _flow.Clone();
            if (!isLast)
            {
                ReportVoidTruthiness(operandType, operands[i]);
            }

            accumulatedType = accumulatedType is null
                ? operandType
                : operatorToken == SyntaxKind.AmpersandAmpersandToken
                    ? CombineLogicalAndTypes(accumulatedType, operandType)
                    : CombineLogicalOrTypes(accumulatedType, operandType);
            if (!isLast)
            {
                if (operatorToken == SyntaxKind.AmpersandAmpersandToken)
                {
                    branches.Add(NarrowCheckerStateForCondition(afterOperand, operands[i], false));
                    continuingState = NarrowCheckerStateForCondition(afterOperand, operands[i], true);
                }
                else
                {
                    branches.Add(NarrowCheckerStateForCondition(afterOperand, operands[i], true));
                    continuingState = NarrowCheckerStateForCondition(afterOperand, operands[i], false);
                }
            }
            else
            {
                branches.Add(afterOperand);
            }
        }

        _flow = MergeStates(branches) ?? new FlowState { IsUnreachable = true };
        return accumulatedType!;
    }

    private TsType CombineLogicalAndTypes(TsType left, TsType right)
    {
        if (left.IsAny)
        {
            return PrimitiveType.Any;
        }

        if (IsDefinitelyTruthyLogicalOperand(left))
        {
            return right;
        }

        var truthyLeft = NarrowTypeForTruthy(left, true);
        var falsyLeft = NarrowTypeForTruthy(left, false);
        if (truthyLeft is PrimitiveType { IsNever: true })
        {
            return falsyLeft;
        }

        if (falsyLeft is PrimitiveType { IsNever: true })
        {
            return right;
        }

        return new UnionType([falsyLeft, right]);
    }

    private TsType CombineLogicalOrTypes(TsType left, TsType right)
    {
        if (left.IsAny)
        {
            return PrimitiveType.Any;
        }

        if (IsDefinitelyTruthyLogicalOperand(left))
        {
            return left;
        }

        var truthyLeft = NarrowTypeForTruthy(left, true);
        var falsyLeft = NarrowTypeForTruthy(left, false);
        if (falsyLeft is PrimitiveType { IsNever: true })
        {
            return left;
        }

        if (truthyLeft is PrimitiveType { IsNever: true })
        {
            return right;
        }

        return new UnionType([truthyLeft, right]);
    }

    // Provenance: pinned typescript-go internal/checker/checker.go getTypeFacts treats
    // object and mapped types as definitely truthy. Their C# mapped-type wrapper is deferred,
    // so NarrowTypeForTruthy alone cannot distinguish it from a conditional that may be nullish.
    private static bool IsDefinitelyTruthyLogicalOperand(TsType rawType) =>
        (TypeFlagsClassifier.GetFlags(rawType) & TypeFlags.Object) != 0;

    private static List<BinaryExpressionSyntax> CollectLeftAssociativeBinaryChain(
        BinaryExpressionSyntax expression,
        SyntaxKind operatorToken)
    {
        var nodes = new List<BinaryExpressionSyntax>();
        var current = expression;
        while (true)
        {
            nodes.Add(current);
            if (current.Left is BinaryExpressionSyntax leftBinary &&
                leftBinary.OperatorToken == operatorToken)
            {
                current = leftBinary;
                continue;
            }

            return nodes;
        }
    }

    private TsType CheckNullishCoalesce(BinaryExpressionSyntax expression, TsType? contextualType = null)
    {
        var left = contextualType is null
            ? CheckExpression(expression.Left)
            : CheckExpressionWithContextPropagated(expression.Left, contextualType).Type;
        var nonNullishLeft = RemoveNullish(left);
        var afterLeft = _flow.Clone();
        _flow = NarrowToNullish(afterLeft, expression.Left);
        var rightContext = contextualType ?? (!nonNullishLeft.IsAny && nonNullishLeft is not ErrorType
            ? nonNullishLeft
            : null);
        var right = rightContext is null
            ? CheckExpression(expression.Right)
            : CheckExpressionWithContextPropagated(expression.Right, rightContext).Type;
        var afterRight = _flow.Clone();
        var nonNullishState = NarrowToNonNullish(afterLeft, expression.Left);
        _flow = MergeStates([nonNullishState, afterRight]) ?? new FlowState { IsUnreachable = true };
        return left.IsAny ? PrimitiveType.Any : CreateCollapsedUnion([nonNullishLeft, right]);
    }

    private TsType CheckConditionalExpression(ConditionalExpressionSyntax conditional, TsType? contextualType = null)
    {
        CheckExpression(conditional.Condition);
        var afterCondition = _flow.Clone();
        _flow = NarrowCheckerStateForCondition(afterCondition, conditional.Condition, true);
        var trueType = contextualType is null
            ? CheckExpression(conditional.WhenTrue)
            : CheckExpressionWithContextPropagated(conditional.WhenTrue, contextualType).Type;
        var trueExit = _flow.Clone();
        _flow = NarrowCheckerStateForCondition(afterCondition, conditional.Condition, false);
        var falseContext = contextualType;
        if (falseContext is null &&
            conditional.WhenFalse is ArrayLiteralExpressionSyntax { Elements.Count: 0 } &&
            conditional.WhenTrue is not ArrayLiteralExpressionSyntax { Elements.Count: 0 } &&
            trueType is not ErrorType and not PrimitiveType { IsAny: true })
        {
            falseContext = trueType;
        }

        var falseType = falseContext is null
            ? CheckExpression(conditional.WhenFalse)
            : CheckExpressionWithContextPropagated(conditional.WhenFalse, falseContext).Type;
        var falseExit = _flow.Clone();
        _flow = MergeStates([trueExit, falseExit]) ?? new FlowState { IsUnreachable = true };
        if (ContainsAnyType(trueType) || ContainsAnyType(falseType))
        {
            return PrimitiveType.Any;
        }

        return CreateCollapsedUnion([trueType, falseType]);
    }

    private enum DynamicImportCallKind
    {
        None,
        Standard,
        Deferred,
    }

    private static DynamicImportCallKind GetDynamicImportCallKind(ExpressionSyntax expression) =>
        UnwrapParentheses(expression) switch
        {
            IdentifierExpressionSyntax { Value: "import" } => DynamicImportCallKind.Standard,
            MetaPropertySyntax { IsDeferredImport: true } => DynamicImportCallKind.Deferred,
            _ => DynamicImportCallKind.None,
        };

    // Provenance: pinned typescript-go internal/checker/grammarchecks.go
    // checkGrammarImportCallExpression and internal/checker/checker.go checkImportCallExpression.
    private TsType CheckDynamicImportCall(CallExpressionSyntax call, bool isDeferred)
    {
        var options = Options;
        var moduleKind = options?.Module;
        var grammarReported = false;
        if (options is not null)
        {
            if (options.EffectiveVerbatimModuleSyntax && moduleKind == "commonjs")
            {
                var verbatimCode = ModuleFormatHelpers.HasExtension(_sourceFile.Source.FilePath, ".cts") ||
                    ModuleFormatHelpers.HasExtension(_sourceFile.Source.FilePath, ".cjs")
                    ? 1286
                    : 1295;
                ReportGrammar(call.Span, verbatimCode);
                grammarReported = true;
            }
            else if (isDeferred)
            {
                if (moduleKind != "esnext" && moduleKind != "preserve")
                {
                    ReportGrammar(call.Span, 18060);
                    grammarReported = true;
                }
            }
            else if (moduleKind == "es2015")
            {
                ReportGrammar(call.Span, 1323);
                grammarReported = true;
            }
        }

        if (!grammarReported)
        {
            if (call.TypeArguments.Count > 0)
            {
                ReportGrammar(call.Span, 1326);
                grammarReported = true;
            }
            else if (options is not null &&
                !ModuleFormatHelpers.IsNodeModuleKind(moduleKind!) &&
                moduleKind != "esnext" &&
                moduleKind != "preserve")
            {
                if (call.TrailingCommaSpan is { } trailingCommaSpan)
                {
                    ReportGrammar(trailingCommaSpan, 1009);
                }

                if (call.Arguments.Count > 1)
                {
                    ReportGrammar(call.Arguments[1].Span, 1324);
                    grammarReported = true;
                }
            }

            if (!grammarReported)
            {
                if (call.Arguments.Count == 0 || call.Arguments.Count > 2)
                {
                    ReportGrammar(call.Span, 1450);
                }
                else
                {
                    for (var i = 0; i < call.Arguments.Count; i++)
                    {
                        if (call.Arguments[i] is SpreadElementSyntax spread)
                        {
                            ReportGrammar(spread.Span, 1325);
                            break;
                        }
                    }
                }
            }
        }

        foreach (var argument in call.Arguments)
        {
            CheckExpression(argument);
        }

        // Provenance: pinned typescript-go internal/checker/checker.go checkImportCallExpression.
        // Literal targets expose the resolved module namespace (including synthetic-default
        // wrappers where applicable); missing and non-literal specifiers retain Promise<any>.
        if (_module is null ||
            _linkContext is null ||
            call.Arguments.Count == 0 ||
            call.Arguments[0] is not LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            } ||
            !_module.Edges.TryGetValue(call, out var edge))
        {
            return PrimitiveType.Any;
        }

        var target = _linkContext.GetAmbientModule(edge.Specifier);
        if (target is null &&
            edge.Resolution is { } resolution)
        {
            target = _linkContext.GetModule(resolution.FilePath);
        }

        return target is not null && target.Syntax.IsExternalModule
            ? CreateDynamicImportNamespaceType(target)
            : PrimitiveType.Any;
    }

    private TsType CreateDynamicImportNamespaceType(SourceModule target)
    {
        var namespaceType = new ModuleNamespaceType(target.Binder, isTypeOnlyImport: false);
        if (target.IsJsonFile && target.Binder.JsonRootType is { } jsonRootType)
        {
            return CreateDynamicJsonImportNamespaceType(target, jsonRootType);
        }

        if (HasExportEquals(target))
        {
            return CreateDynamicExportEqualsNamespaceType(namespaceType);
        }

        if (target.Binder.CanHaveSyntheticDefault() &&
            _linkContext is not null &&
            _linkContext.LookupExport(target.Binder, "default").Status != ExportLookupStatus.Found)
        {
            return CreateDynamicNamespaceObjectType(namespaceType, defaultType: namespaceType);
        }

        return namespaceType;
    }

    private TsType CreateDynamicExportEqualsNamespaceType(ModuleNamespaceType namespaceType)
    {
        return new ObjectType(null, () =>
        {
            var properties = new List<TsProperty>();
            var propertyNames = new HashSet<string>(StringComparer.Ordinal);
            var exportNames = namespaceType.Target.GetNamedExportNames();
            for (var i = 0; i < exportNames.Count; i++)
            {
                var exportName = exportNames[i];
                if (exportName == "default" ||
                    !TryGetNamespaceMemberType(namespaceType, exportName, out var memberType) ||
                    !propertyNames.Add(exportName))
                {
                    continue;
                }

                properties.Add(new TsProperty(exportName, memberType, false, false));
            }

            TsType? defaultType = null;
            if (TryGetNamespaceMemberType(namespaceType, "default", out var memberDefaultType))
            {
                defaultType = memberDefaultType;
                if (memberDefaultType is ObjectType defaultObjectType)
                {
                    var defaultProperties = defaultObjectType.Properties;
                    for (var i = 0; i < defaultProperties.Count; i++)
                    {
                        var property = defaultProperties[i];
                        if (property.Name != "default" && propertyNames.Add(property.Name))
                        {
                            properties.Add(property);
                        }
                    }
                }
            }

            if (defaultType is not null && propertyNames.Add("default"))
            {
                properties.Add(new TsProperty("default", defaultType, false, false));
            }

            return properties;
        });
    }

    private TsType CreateDynamicJsonImportNamespaceType(SourceModule target, TsType jsonRootType)
    {
        if (_module?.Binder.IsOnlyImportableAsDefault(target) == true || jsonRootType is not ObjectType rootObject)
        {
            return new ObjectType(
                name: null,
                propertyResolver: () => [new TsProperty("default", jsonRootType, false, false)]);
        }

        return new ObjectType(null, () =>
        {
            var rootProperties = rootObject.Properties;
            var properties = new List<TsProperty>(rootProperties.Count + 1);
            for (var i = 0; i < rootProperties.Count; i++)
            {
                if (rootProperties[i].Name != "default")
                {
                    properties.Add(rootProperties[i]);
                }
            }

            properties.Add(new TsProperty("default", jsonRootType, false, false));
            return properties;
        });
    }

    private TsType CreateDynamicNamespaceObjectType(ModuleNamespaceType namespaceType, TsType? defaultType)
    {
        return new ObjectType(null, () =>
        {
            var exportNames = namespaceType.Target.GetNamedExportNames();
            var properties = new List<TsProperty>(exportNames.Count + 1);
            for (var i = 0; i < exportNames.Count; i++)
            {
                var exportName = exportNames[i];
                if (exportName == "default")
                {
                    continue;
                }

                if (TryGetNamespaceMemberType(namespaceType, exportName, out var memberType))
                {
                    properties.Add(new TsProperty(exportName, memberType, false, false));
                }
            }

            if (defaultType is not null)
            {
                properties.Add(new TsProperty("default", defaultType, false, false));
            }
            else if (TryGetNamespaceMemberType(namespaceType, "default", out var memberDefaultType))
            {
                properties.Add(new TsProperty("default", memberDefaultType, false, false));
            }

            return properties;
        });
    }

    private static bool HasExportEquals(SourceModule module)
    {
        var statements = module.Syntax.Statements;
        for (var i = 0; i < statements.Count; i++)
        {
            if (statements[i] is ExportAssignmentSyntax { IsExportEquals: true })
            {
                return true;
            }
        }

        return false;
    }

    private bool IsTopLevelContext =>
        _functionNestingDepth == 0 &&
        _namespaceBlockDepth == 0 &&
        !_inStaticBlockControlContext &&
        !_inEnumMemberInitializerContext;

    private bool IsEffectiveExternalModule()
    {
        if (_sourceFile.IsExternalModule)
        {
            return true;
        }

        return _module is not null &&
            Options is { } options &&
            ModuleFormatHelpers.IsNodeModuleKind(options.Module) &&
            (_module.ImpliedNodeFormat == ModuleFormat.EsModule ||
             ModuleFormatHelpers.HasExtension(_module.FilePath, ".cts", ".cjs"));
    }

    // Provenance: pinned typescript-go internal/checker/grammarchecks.go
    // checkGrammarAwaitOrAwaitUsing and checkGrammarForInOrForOfStatement.
    private void CheckTopLevelAwait(TextSpan awaitSpan, bool isForAwait)
    {
        if (!IsTopLevelContext || Options is not { } options)
        {
            return;
        }

        if (!IsEffectiveExternalModule())
        {
            ReportGrammar(awaitSpan, isForAwait ? 1431 : 1375);
        }

        var moduleKind = options.Module;
        if (ModuleFormatHelpers.IsNodeModuleKind(moduleKind))
        {
            if (_module?.ImpliedNodeFormat == ModuleFormat.CommonJs)
            {
                ReportGrammar(awaitSpan, 1309);
                return;
            }
        }
        else if (moduleKind != "es2022" &&
                 moduleKind != "esnext" &&
                 moduleKind != "preserve" &&
                 moduleKind != "system")
        {
            ReportGrammar(awaitSpan, isForAwait ? 1432 : 1378);
            return;
        }

        if (!options.IsTargetAtLeast(2017))
        {
            ReportGrammar(awaitSpan, isForAwait ? 1432 : 1378);
        }
    }

    private void ReportGrammar(TextSpan span, int code)
    {
        if (_diagnosticSuppressionDepth > 0)
        {
            return;
        }

        var template = DiagnosticMessages.Get(code);
        _diagnostics.Report(_sourceFile.Source, span, template.Severity, code, DiagnosticMessages.Format(code));
    }

    private TsType CheckCall(CallExpressionSyntax call, TsType? contextualReturnType = null)
    {
        // `import("...")` and `import.defer("...")` are dynamic import calls whose callee
        // must not be resolved as a source-level value (TS2304).
        var dynamicImportKind = GetDynamicImportCallKind(call.Expression);
        if (dynamicImportKind != DynamicImportCallKind.None)
        {
            var namespaceType = CheckDynamicImportCall(
                call,
                dynamicImportKind == DynamicImportCallKind.Deferred);
            return WrapPromiseType(namespaceType);
        }

        if (call.Expression is CallExpressionSyntax)
        {
            var nodeCount = 1;
            var probe = call;
            while (probe.Expression is CallExpressionSyntax nested)
            {
                nodeCount++;
                probe = nested;
            }

            if (nodeCount > 256)
            {
                var nodes = new List<CallExpressionSyntax>(nodeCount);
                var current = call;
                while (true)
                {
                    nodes.Add(current);
                    if (current.Expression is CallExpressionSyntax nested)
                    {
                        current = nested;
                        continue;
                    }

                    break;
                }

                var chainedType = CheckCall(nodes[^1], contextualReturnType: null);
                for (var i = nodes.Count - 2; i >= 0; i--)
                {
                    chainedType = CheckCallWithCallee(
                        nodes[i],
                        WithResolvedDeclaredDefaults(chainedType, receiverType: null),
                        i == 0 ? contextualReturnType : null);
                }

                return chainedType;
            }
        }

        // Provenance: pinned typescript-go internal/binder/binder.go isImmediatelyInvoked:
        // only sync, non-generator function expressions and arrows share enclosing control flow.
        var iifeTarget = UnwrapParentheses(call.Expression);
        var isIife = iifeTarget switch
        {
            ArrowFunctionSyntax arrow => (arrow.Modifiers & SyntaxModifiers.Async) == 0,
            FunctionExpressionSyntax function =>
                (function.Declaration.Modifiers & SyntaxModifiers.Async) == 0 &&
                !function.Declaration.IsGenerator,
            _ => false,
        };
        var previousPendingIifeFunction = _pendingIifeFunction;
        var previousPendingIifeCall = _pendingIifeCall;
        if (isIife)
        {
            _iifeCallDepth++;
            _pendingIifeFunction = iifeTarget is ArrowFunctionSyntax
                ? iifeTarget
                : ((FunctionExpressionSyntax)iifeTarget).Declaration;
            _pendingIifeCall = call;
        }

        TsType callee;
        try
        {
            callee = CheckCallCallee(call.Expression);
        }
        finally
        {
            if (isIife)
            {
                _pendingIifeFunction = previousPendingIifeFunction;
                _pendingIifeCall = previousPendingIifeCall;
                _iifeCallDepth--;
            }
        }

        return CheckCallWithCallee(
            call,
            WithResolvedDeclaredDefaults(callee, receiverType: null),
            contextualReturnType);
    }

    private TsType CheckCallWithCallee(
        CallExpressionSyntax call,
        TsType callee,
        TsType? contextualReturnType)
    {
        var explicitTypeArguments = call.TypeArguments.Select(type => _resolver.ResolveType(type, CurrentTypeEnvironment)).ToArray();
        TsType[] argumentTypes;
        IReadOnlyDictionary<object, TsType> inferredTypeArguments;
        IReadOnlyList<ExpressionSyntax> invocationArguments = call.Arguments;
        var handledSingleSpread = false;
        if (call.Arguments.Count == 1 && call.Arguments[0] is SpreadElementSyntax spreadArgument)
        {
            var spreadType = TypeRelations.Materialize(CheckExpression(spreadArgument.Expression));
            if (!StrictNullChecks)
            {
                spreadType = RemoveNullish(spreadType);
            }

            handledSingleSpread = true;
            if (spreadType is TupleType tupleSpread)
            {
                argumentTypes = tupleSpread.ElementTypes.ToArray();
                invocationArguments = tupleSpread.ElementTypes
                    .Select(_ => (ExpressionSyntax)spreadArgument.Expression)
                    .ToArray();
                inferredTypeArguments = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
            }
            else
            {
                argumentTypes = [spreadType is TypeParameterType
                    ? spreadType
                    : TryGetIterableElementType(spreadType, out var spreadElement)
                        ? spreadElement
                        : spreadType];
                inferredTypeArguments = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
            }
        }
        else
        {
            argumentTypes = [];
            inferredTypeArguments = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        }

        if (!handledSingleSpread && _expandedPropertyOverloads.TryGetValue(UnwrapParentheses(call.Expression), out var expandedCallee))
        {
            _diagnosticSuppressionDepth++;
            (TsType[] ArgumentTypes, IReadOnlyDictionary<object, TsType> InferredTypeArguments) initial;
            try
            {
                initial = CheckArgumentsWithContext(callee, call.Arguments, explicitTypeArguments, contextualReturnType, isNew: false);
            }
            finally
            {
                _diagnosticSuppressionDepth--;
            }

            if (CanInvokeWithoutReporting(callee, initial.ArgumentTypes, explicitTypeArguments, initial.InferredTypeArguments, isNew: false))
            {
                (argumentTypes, inferredTypeArguments) = CheckArgumentsWithContext(callee, call.Arguments, explicitTypeArguments, contextualReturnType, isNew: false);
            }
            else
            {
                TsType[] expandedArgumentTypes;
                IReadOnlyDictionary<object, TsType> expandedInferredTypeArguments;
                _diagnosticSuppressionDepth++;
                try
                {
                    (expandedArgumentTypes, expandedInferredTypeArguments) = CheckArgumentsWithContext(expandedCallee, call.Arguments, explicitTypeArguments, contextualReturnType, isNew: false);
                }
                finally
                {
                    _diagnosticSuppressionDepth--;
                }

                if (CanInvokeWithoutReporting(expandedCallee, expandedArgumentTypes, explicitTypeArguments, expandedInferredTypeArguments, isNew: false))
                {
                    callee = expandedCallee;
                    (argumentTypes, inferredTypeArguments) = CheckArgumentsWithContext(callee, call.Arguments, explicitTypeArguments, contextualReturnType, isNew: false);
                }
                else
                {
                    (argumentTypes, inferredTypeArguments) = CheckArgumentsWithContext(callee, call.Arguments, explicitTypeArguments, contextualReturnType, isNew: false);
                }
            }
        }
        else if (!handledSingleSpread)
        {
            (argumentTypes, inferredTypeArguments) = CheckArgumentsWithContext(callee, call.Arguments, explicitTypeArguments, contextualReturnType, isNew: false);
        }

        var mismatchCode = IsImportedCallee(call.Expression) ? 2322 : 2345;
        var invocationType = CheckInvocation(
            callee,
            call.Span,
            GetCallErrorSpan(call.Expression),
            invocationArguments,
            argumentTypes,
            explicitTypeArguments,
            inferredTypeArguments,
            mismatchCode,
            isNew: false,
            contextualReturnType);
        ApplyAssertionCallFlowEffects(
            callee,
            invocationArguments,
            argumentTypes,
            explicitTypeArguments,
            inferredTypeArguments);
        var resultType = NarrowTruthinessFilterResult(call, invocationType);
        RecordEvolvingArrayCallMutation(call, argumentTypes);
        return resultType;
    }

    private TsType NarrowTruthinessFilterResult(CallExpressionSyntax call, TsType rawResultType)
    {
        if (call.Arguments.Count != 1 ||
            UnwrapParentheses(call.Expression) is not PropertyAccessExpressionSyntax { Name.Value: "filter" } ||
            UnwrapParentheses(call.Arguments[0]) is not ArrowFunctionSyntax arrow ||
            arrow.Parameters.Count != 1 ||
            arrow.Parameters[0].Name is not IdentifierNameSyntax { Value: var parameterName } ||
            arrow.Body is not ExpressionSyntax body ||
            UnwrapParentheses(body) is not { } predicate ||
            TypeRelations.Materialize(rawResultType) is not ArrayType resultArray)
        {
            return rawResultType;
        }

        var negationCount = 0;
        while (predicate is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negation)
        {
            negationCount++;
            predicate = UnwrapParentheses(negation.Operand);
        }

        if (negationCount % 2 != 0 ||
            predicate is not IdentifierExpressionSyntax identifier ||
            identifier.Value != parameterName)
        {
            return rawResultType;
        }

        var narrowedElement = NarrowTypeForTruthy(resultArray.ElementType, truthy: true);
        return new ArrayType(narrowedElement, resultArray.IsReadonly);
    }

    private static TsType ResolveOverloadCallTarget(TsType rawCallee)
    {
        var callee = TypeRelations.Materialize(rawCallee);
        return callee is FunctionType function &&
            FunctionOverloadMetadataStore.Table.TryGetValue(function, out var overloads)
                ? overloads
                : callee;
    }

    private bool CanInvokeWithoutReporting(
        TsType rawCallee,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        bool isNew)
    {
        var callee = ResolveOverloadCallTarget(rawCallee);
        if (callee is ErrorType || callee.IsAny || callee is PrimitiveType { DisplayName: "unknown" })
        {
            return true;
        }

        bool Accepts(
            IReadOnlyList<TypeParameterType> typeParameters,
            IReadOnlyList<ParameterType> parameters) =>
            TryMatchSignature(
                typeParameters,
                parameters,
                argumentTypes,
                explicitTypeArguments,
                inferredTypeArguments,
                out _,
                out var substituted) &&
            ArgumentsAssignable(substituted, argumentTypes);

        return callee switch
        {
            FunctionType function when !isNew => Accepts(function.TypeParameters, function.Parameters),
            ConstructorType constructor when isNew => Accepts(constructor.TypeParameters, constructor.Parameters),
            ObjectType { CallSignatures.Count: > 0 } callable when !isNew =>
                callable.CallSignatures.Any(signature => Accepts(signature.TypeParameters, signature.Parameters)),
            ObjectType { ConstructSignatures.Count: > 0 } constructable when isNew =>
                constructable.ConstructSignatures.Any(signature => Accepts(signature.TypeParameters, signature.Parameters)),
            _ => false,
        };
    }

    private (TsType[] ArgumentTypes, IReadOnlyDictionary<object, TsType> InferredTypeArguments) CheckArgumentsWithContext(
        TsType rawCallee,
        IReadOnlyList<ExpressionSyntax> arguments,
        IReadOnlyList<TsType> explicitTypeArguments,
        TsType? contextualReturnType,
        bool isNew)
    {
        var callee = ResolveOverloadCallTarget(rawCallee);
        if (callee is UnionType calleeUnion)
        {
            var nonNullish = calleeUnion.Types
                .Where(static member => member is not PrimitiveType { DisplayName: "null" or "undefined" })
                .ToArray();
            if (nonNullish.Length == 1)
            {
                // Optional-chain call receivers arrive as `callable | undefined`; overload and
                // contextual-signature lookup still needs the callable constituent so callback
                // parameters keep their contextual types.
                callee = TypeRelations.Materialize(nonNullish[0]);
            }
        }

        var signature = FindContextualSignature(callee, isNew);
        if (signature is null && callee is ObjectType overloadedCallee)
        {
            signature = SelectOverloadCandidateForContext(
                overloadedCallee,
                arguments,
                explicitTypeArguments,
                isNew);
        }

        if (signature is null)
        {
            return (arguments.Select(CheckExpression).ToArray(), new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance));
        }

        var (parameters, typeParameters, returnType) = signature.Value;
        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        var contextualReturnMapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        if (typeParameters.Count > 0)
        {
            for (var i = 0; i < typeParameters.Count && i < explicitTypeArguments.Count; i++)
            {
                mapping[typeParameters[i].Identity] = explicitTypeArguments[i];
            }

            var contextualReturnReferencesOwnParameter = contextualReturnType is not null &&
                ContainsAnyTypeParameterIdentity(contextualReturnType, typeParameters);
            if (contextualReturnType is not null && !contextualReturnReferencesOwnParameter)
            {
                var deferContextualReturnInference = callee is FunctionType directFunction &&
                    typeParameters.Count == 1 &&
                    parameters.Count == 1 &&
                    parameters[0].Type is TypeParameterType directParameter &&
                    ReferenceEquals(directParameter.Identity, typeParameters[0].Identity) &&
                    FunctionReturnMetadataStore.Table.TryGetValue(directFunction, out var nonNullMetadata) &&
                    nonNullMetadata.ParameterIdentities.Contains(typeParameters[0].Identity);
                if (!deferContextualReturnInference)
                {
                    var provisionalMapping = new Dictionary<object, TsType>(
                        mapping,
                        ReferenceEqualityComparer.Instance);
                    // Provenance: upstream inferTypeArguments (internal/checker/checker.go)
                    // infers from the contextual return type with InferencePriorityReturnType.
                    InferTypeArguments(
                        returnType,
                        SelectMatchingGenericReturnContext(returnType, contextualReturnType),
                        provisionalMapping,
                        typeParameters,
                        preserveGenericFunctionParameters: true,
                        priority: InferencePriority.ReturnType);
                    DiscardInvalidContextualReturnTypeArguments(
                        provisionalMapping,
                        mapping,
                        typeParameters);
                    foreach (var pair in provisionalMapping)
                    {
                        if (mapping.ContainsKey(pair.Key))
                        {
                            continue;
                        }

                        mapping[pair.Key] = pair.Value;
                        contextualReturnMapping[pair.Key] = pair.Value;
                    }
                }
            }
        }

        var useTwoPassInference = false;
        var firstPassApplicable = false;
        HashSet<int>? firstPassExcludedArguments = null;
        if (!isNew &&
            callee is FunctionType { TypeParameters.Count: > 0 } &&
            typeParameters.Count > 0 &&
            parameters.LastOrDefault()?.IsRest != true &&
            !arguments.Any(static argument => argument is SpreadElementSyntax) &&
            contextualReturnMapping.Count == 0 &&
            mapping.Count < typeParameters.Count &&
            TryPreInferFirstPassArguments(
                parameters,
                typeParameters,
                returnType,
                arguments,
                mapping,
                out var firstPassMapping,
                out var excludedArguments,
                out var applicable))
        {
            useTwoPassInference = true;
            firstPassApplicable = applicable;
            firstPassExcludedArguments = excludedArguments;
            foreach (var pair in firstPassMapping)
            {
                if (!mapping.ContainsKey(pair.Key))
                {
                    mapping[pair.Key] = pair.Value;
                }
            }
        }

        var hasRest = parameters.LastOrDefault()?.IsRest == true;
        var restParameterIndex = hasRest ? parameters.Count - 1 : -1;
        var inferenceIdentities = typeParameters.Count > 0
            ? new HashSet<object>(typeParameters.Select(static parameter => parameter.Identity), ReferenceEqualityComparer.Instance)
            : null;
        var argumentInferredIdentities = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void InferArgument(
            TsType parameterType,
            TsType argumentType,
            bool replaceReturnIntersectionProvisional = false,
            bool argumentIsContextIndependent = false,
            bool replaceContextSensitiveDirectProvisional = false,
            bool argumentIsNestedCall = false)
        {
            var existingKeys = new HashSet<object>(mapping.Keys, ReferenceEqualityComparer.Instance);
            InferArgumentTypeArguments(
                parameterType,
                argumentType,
                mapping,
                contextualReturnMapping,
                typeParameters,
                replaceReturnIntersectionProvisional,
                argumentInferredIdentities,
                argumentIsContextIndependent,
                replaceContextSensitiveDirectProvisional,
                argumentIsNestedCall);
            foreach (var key in mapping.Keys)
            {
                if (!existingKeys.Contains(key))
                {
                    argumentInferredIdentities.Add(key);
                }
            }
        }
        if (!useTwoPassInference && inferenceIdentities is not null)
        {
            // Contextual callbacks can mention an unresolved callee type parameter in both
            // their parameters and inferred return type (for example reduce's accumulator U).
            // Bind from context-independent arguments that follow the callback before
            // checking it so the callback receives the concrete parameter type rather than a
            // circular candidate such as `number | U`.
            for (var i = 0; i < arguments.Count; i++)
            {
                var parameter = i < parameters.Count ? parameters[i] : null;
                if (parameter is null ||
                    parameter.IsRest ||
                    !ContainsAnyTypeParameterIdentity(parameter.Type, typeParameters) ||
                    !NeedsContextualParameterInference(arguments[i], parameter.Type, typeParameters))
                {
                    continue;
                }

                for (var deferredIndex = i + 1; deferredIndex < arguments.Count && deferredIndex < parameters.Count; deferredIndex++)
                {
                    var deferredParameter = parameters[deferredIndex];
                    if (deferredParameter.IsRest ||
                        !ContainsAnyTypeParameterIdentity(deferredParameter.Type, typeParameters) ||
                        !IsContextIndependentArgument(arguments[deferredIndex]))
                    {
                        continue;
                    }

                    TsType deferredType;
                    _diagnosticSuppressionDepth++;
                    try
                    {
                        deferredType = CheckExpression(arguments[deferredIndex]);
                    }
                    finally
                    {
                        _diagnosticSuppressionDepth--;
                    }

                    InferArgument(
                        GetInferenceParameterType(deferredParameter),
                        deferredType,
                        argumentIsContextIndependent: true,
                        argumentIsNestedCall: UnwrapParentheses(arguments[deferredIndex]) is CallExpressionSyntax);
                }
            }
        }

        var argumentTypes = new TsType[arguments.Count];
        for (var i = 0; i < arguments.Count; i++)
        {
            ParameterType? parameter = i < parameters.Count ? parameters[i] : hasRest ? parameters[^1] : null;
            if (parameter is { IsRest: true } && i == restParameterIndex && IsTupleRestParameter(parameter.Type))
            {
                for (var j = i; j < arguments.Count; j++)
                {
                    var elementContext = TryGetRestTupleElementType(parameter.Type, mapping, j - i);
                    if (elementContext is not null &&
                        ContainsAnyTypeParameterIdentity(elementContext, typeParameters))
                    {
                        elementContext = null;
                    }

                    argumentTypes[j] = elementContext is not null
                        ? CheckExpressionWithContextPropagated(arguments[j], elementContext).Type
                        : CheckExpression(arguments[j]);
                }

                if (parameter is not null && typeParameters.Count > 0)
                {
                    InferArgument(parameter.Type, new TupleType(argumentTypes[i..]));
                }

                break;
            }

            if (useTwoPassInference &&
                firstPassApplicable &&
                firstPassExcludedArguments is not null &&
                firstPassExcludedArguments.Contains(i) &&
                parameter is not null)
            {
                // Provenance: upstream instantiateType / contextuallyCheckFunctionExpression...
                // fixes type parameters referenced by the contextual signature when checking the
                // deferred argument. Fixing widens fresh literal candidates before substitution.
                WidenFixedTypeParametersInContext(parameter.Type, mapping, typeParameters);
            }

            TsType? parameterType = parameter is null
                ? null
                : TypeRelations.Materialize(parameter.IsRest && parameter.Type is ArrayType array ? array.ElementType : parameter.Type);
            if (parameterType is not null && mapping.Count > 0)
            {
                parameterType = NormalizeRestTupleFunctionType(TypeRelations.Materialize(TypeRelations.Substitute(parameterType, mapping)));
            }
            var replaceReturnIntersectionProvisional = parameter?.Type is TypeParameterType directParameter &&
                directParameter.ActualConstraint is null &&
                UnwrapParentheses(arguments[i]) is ObjectLiteralExpressionSyntax &&
                contextualReturnMapping.TryGetValue(directParameter.Identity, out var directProvisional) &&
                mapping.TryGetValue(directParameter.Identity, out var directBound) &&
                ReferenceEquals(directBound, directProvisional) &&
                ReturnIntersectionContainsTypeParameter(returnType, directParameter);

            // Check for the callee's own unresolved type parameters specifically; the
            // conservative deferred-member traversal would drop context for a substituted
            // parameter whose object members still contain deferred types (for example
            // NonEmptyArray<A>), preventing nested calls from receiving their return context.
            if (parameterType is not null && inferenceIdentities is not null &&
                ContainsAnyTypeParameterIdentity(parameterType, typeParameters))
            {
                var usesInferenceContextPlaceholder = false;
                if (parameterType is TypeParameterType { Constraint: TupleType constraintTuple } &&
                    UnwrapParentheses(arguments[i]) is ArrayLiteralExpressionSyntax tupleLiteral &&
                    tupleLiteral.Elements.All(static element => element is not SpreadElementSyntax))
                {
                    // Tuple-constrained inference (for example U extends [T, ...T[]]
                    // used by array-to-enum helpers) must preserve argument literal
                    // count and element literal types instead of widening to T[]. The
                    // constraint also supplies contextual types to elements whose
                    // callback parameters would otherwise be implicitly 'any'.
                    var constraintMapping = default(Dictionary<object, TsType>);
                    var tupleElements = new List<TsType>(tupleLiteral.Elements.Count);
                    for (var elementIndex = 0; elementIndex < tupleLiteral.Elements.Count; elementIndex++)
                    {
                        var element = tupleLiteral.Elements[elementIndex];
                        var elementContext = GetTupleConstraintElementContext(constraintTuple, elementIndex);
                        if (elementContext is not null &&
                            typeParameters.Count > 0 &&
                            ContainsAnyTypeParameterIdentity(elementContext, typeParameters))
                        {
                            constraintMapping ??= CreateContextualFallbackMapping(mapping, typeParameters);
                            elementContext = TypeRelations.Materialize(
                                TypeRelations.Substitute(elementContext, constraintMapping));
                        }

                        if (elementContext is not null &&
                            (typeParameters.Count == 0 ||
                             !ContainsAnyTypeParameterIdentity(elementContext, typeParameters)))
                        {
                            var elementResult = CheckExpressionWithContextPropagated(element, elementContext);
                            if (!elementResult.HadError &&
                                !TypeRelations.IsAssignableTo(elementResult.Type, elementContext))
                            {
                                ReportRelationFailure(elementResult.Type, elementContext, element.Span, 2322);
                            }

                            tupleElements.Add(elementResult.Type);
                        }
                        else
                        {
                            tupleElements.Add(CheckExpression(element));
                        }
                    }

                    argumentTypes[i] = new TupleType(tupleElements);
                    if (parameter is not null && typeParameters.Count > 0)
                    {
                        InferArgument(GetInferenceParameterType(parameter), argumentTypes[i]);
                    }

                    continue;
                }

                if (UnwrapParentheses(arguments[i]) is ArrowFunctionSyntax or FunctionExpressionSyntax &&
                    FindContextualFunctionType(parameterType) is { } functionContext)
                {
                    // Generic callbacks such as Array<T>.map<U>((value: T) => U) can leave the
                    // return type parameter unspecified at this point; the parameter types
                    // (including unresolved call type parameters such as Eq<A>['equals']) are
                    // still valid contextual types for the callback parameters.
                    // Replace unresolved call type parameters in parameter positions with the
                    // same constraint/default fallback used for aggregate contexts (upstream
                    // getInferredType). Otherwise a raw inference variable can leak into the
                    // contextually produced callback type and be compared after it has been
                    // fixed to a different type (for example NoInfer<T> in mutate).
                    var contextualParameters = functionContext.Parameters
                        .Select(parameter => parameter with
                        {
                            Type = TypeRelations.Materialize(TypeRelations.Substitute(
                                parameter.Type,
                                CreateContextualFallbackMapping(mapping, typeParameters))),
                        })
                        .ToArray();
                    parameterType = new FunctionType(contextualParameters, PrimitiveType.Any);
                }
                else if (UnwrapParentheses(arguments[i]) is ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax)
                {
                    // Keep aggregate argument contexts even while call type parameters are
                    // open, without baking unfinished type parameters into the outer
                    // argument's inferred result. Nested callbacks retain their contexts.
                    var aggregateArgument = UnwrapParentheses(arguments[i]);
                    var aggregateContext = parameterType;
                    var useDirectAggregateContext = false;
                    if (aggregateArgument is ObjectLiteralExpressionSyntax aggregateObject &&
                        TypeRelations.Materialize(parameterType) is ObjectType aggregateParameterObject)
                    {
                        var contextualMapping = new Dictionary<object, TsType>(
                            mapping,
                            ReferenceEqualityComparer.Instance);
                        var inferredFromLiteral = false;
                        foreach (var aggregateProperty in aggregateObject.Properties)
                        {
                            if (aggregateProperty is not PropertyAssignmentSyntax assignment ||
                                UnwrapParentheses(assignment.Initializer) is not LiteralExpressionSyntax)
                            {
                                continue;
                            }

                            var propertyName = GetPropertyName(assignment.Name);
                            var parameterProperty = aggregateParameterObject.Properties
                                .FirstOrDefault(candidate => candidate.Name == propertyName);
                            if (parameterProperty is null)
                            {
                                continue;
                            }

                            var literalType = CheckExpression(assignment.Initializer);
                            var temporaryMapping = new Dictionary<object, TsType>(
                                mapping,
                                ReferenceEqualityComparer.Instance);
                            InferTypeArguments(parameterProperty.Type, literalType, temporaryMapping, typeParameters);
                            foreach (var pair in temporaryMapping)
                            {
                                if (!mapping.ContainsKey(pair.Key))
                                {
                                    mapping[pair.Key] = pair.Value;
                                    inferredFromLiteral = true;
                                }
                            }
                        }

                        if (inferredFromLiteral)
                        {
                            contextualMapping = new Dictionary<object, TsType>(
                                mapping,
                                ReferenceEqualityComparer.Instance);
                            foreach (var typeParameter in typeParameters)
                            {
                                if (!contextualMapping.ContainsKey(typeParameter.Identity) &&
                                    typeParameter.Constraint is not null)
                                {
                                    contextualMapping[typeParameter.Identity] = TypeRelations.Materialize(
                                        TypeRelations.Substitute(typeParameter.Constraint, contextualMapping));
                                }
                            }

                            aggregateContext = TypeRelations.Materialize(
                                TypeRelations.Substitute(parameterType, contextualMapping));
                        }

                        if (aggregateContext is ObjectType or ArrayType &&
                            ContainsAnyTypeParameterIdentity(aggregateContext, typeParameters))
                        {
                            // Upstream getInferredType substitutes unresolved inference
                            // variables with their default/constraint (or unknown) before
                            // computing an argument's contextual type. Keeping an open
                            // variable in the nested literal context makes ordinary
                            // literal values look unassignable during the first check.
                            aggregateContext = TypeRelations.Materialize(
                                TypeRelations.Substitute(
                                    aggregateContext,
                                    CreateContextualFallbackMapping(mapping, typeParameters)));
                        }
                    }

                    if (TryPreInferReverseMappedAggregateContext(
                            aggregateArgument,
                            parameterType,
                            mapping,
                            typeParameters,
                            out var reverseMappedContext))
                    {
                        aggregateContext = reverseMappedContext;
                        useDirectAggregateContext = true;
                    }
                    else if (aggregateContext is IntersectionType &&
                             NormalizeContextualType(aggregateContext) is { } normalizedAggregateContext &&
                             normalizedAggregateContext is TupleType or ArrayType or ObjectType &&
                             !ContainsAnyTypeParameterIdentity(normalizedAggregateContext, typeParameters))
                    {
                        aggregateContext = normalizedAggregateContext;
                        useDirectAggregateContext = true;
                    }

                    if (useDirectAggregateContext)
                    {
                        // The inferred reverse mapped context is concrete enough to let the
                        // ordinary contextual expression checker validate the aggregate and
                        // build a tuple for array literals in homomorphic mapped tuple context.
                        parameterType = aggregateContext;
                    }
                    else
                    {
                        RegisterContextualExpressionTypes(aggregateArgument, aggregateContext, registerExpression: false);
                        _contextualExpressionTypes.Remove(aggregateArgument);
                        if (isNew && aggregateArgument is ArrayLiteralExpressionSyntax)
                        {
                            var contextualArray = aggregateContext;
                            if (!TryGetContextualArrayType(contextualArray, out _))
                            {
                                var candidates = TypeRelations.Materialize(contextualArray) is UnionType contextualUnion
                                    ? contextualUnion.Types
                                    : [contextualArray];
                                var iterableElements = new List<TsType>();
                                foreach (var candidate in candidates)
                                {
                                    if (TryGetIterableElementType(candidate, out var iterableElement))
                                    {
                                        iterableElements.Add(iterableElement);
                                    }
                                }

                                contextualArray = iterableElements.Count switch
                                {
                                    0 => contextualArray,
                                    1 => new ArrayType(iterableElements[0]),
                                    _ => contextualArray,
                                };
                            }

                            if (TryGetContextualArrayType(contextualArray, out _))
                            {
                                var contextualMapping = new Dictionary<object, TsType>(
                                    mapping,
                                    ReferenceEqualityComparer.Instance);
                                foreach (var typeParameter in typeParameters)
                                {
                                    if (!contextualMapping.ContainsKey(typeParameter.Identity))
                                    {
                                        contextualMapping[typeParameter.Identity] = PrimitiveType.Unknown;
                                    }
                                }

                                var checkingContext = TypeRelations.Substitute(contextualArray, contextualMapping);
                                argumentTypes[i] = CheckExpressionWithContextResult(
                                    aggregateArgument,
                                    checkingContext,
                                    reportContextualMismatches: !replaceReturnIntersectionProvisional).Type;
                                if (parameter is not null && typeParameters.Count > 0)
                                {
                                    var inferenceTarget = parameter.IsRest && parameter.Type is ArrayType restArray
                                        ? restArray.ElementType
                                        : GetInferenceParameterType(parameter);
                                    InferArgument(inferenceTarget, argumentTypes[i], replaceReturnIntersectionProvisional);
                                }

                                continue;
                            }
                        }

                        parameterType = null;
                    }
                }
                else
                {
                    // Provenance: upstream inference.go marks contextual inference
                    // placeholders as non-inferrable (anyFunctionType / nonInferrableAnyType)
                    // so open outer inference variables do not become candidates for an
                    // inner generic call. Preserve concrete contextual function parameters
                    // for call expressions (for example Promise.then(map(([b, s]) => ...)))
                    // while replacing open outer return variables with a non-inferrable
                    // placeholder.
                    if (UnwrapParentheses(arguments[i]) is CallExpressionSyntax &&
                        TryCreateContextualCallReturnType(parameterType, mapping, inferenceIdentities, out var contextualCallType))
                    {
                        parameterType = contextualCallType;
                        usesInferenceContextPlaceholder = true;
                    }
                    else
                    {
                        parameterType = null;
                    }
                }

                if (parameterType is not null)
                {
                    if (usesInferenceContextPlaceholder)
                    {
                        t_inferenceContextPlaceholderDepth++;
                    }

                    try
                    {
                        argumentTypes[i] = CheckExpressionWithContextPropagated(
                            arguments[i],
                            parameterType,
                            reportContextualMismatches: !replaceReturnIntersectionProvisional).Type;
                    }
                    finally
                    {
                        if (usesInferenceContextPlaceholder)
                        {
                            t_inferenceContextPlaceholderDepth--;
                        }
                    }
                }
                else
                {
                    argumentTypes[i] = CheckExpression(arguments[i]);
                }
            }
            else
            {
                argumentTypes[i] = parameterType is not null
                    ? CheckExpressionWithContextPropagated(
                        arguments[i],
                        parameterType,
                        reportContextualMismatches: !replaceReturnIntersectionProvisional).Type
                    : CheckExpression(arguments[i]);
            }

            if (UnwrapParentheses(arguments[i]) is ArrayLiteralExpressionSyntax { Elements.Count: 0 } &&
                TypeRelations.Materialize(argumentTypes[i]) is ArrayType { IsReadonly: true })
            {
                // An empty array literal has the mutable never[] type; a provisional
                // readonly return context must not become an inference candidate for B.
                argumentTypes[i] = new ArrayType(PrimitiveType.Never);
            }

            if (parameter is not null && typeParameters.Count > 0)
            {
                var inferenceTarget = parameter.IsRest && parameter.Type is ArrayType restArray
                    ? restArray.ElementType
                    : GetInferenceParameterType(parameter);
                if (UnwrapParentheses(arguments[i]) is ArrayLiteralExpressionSyntax { Elements.Count: 0 } &&
                    inferenceTarget is TypeParameterType emptyArrayTarget &&
                    contextualReturnMapping.ContainsKey(emptyArrayTarget.Identity))
                {
                    // Keep the return-context binding provisional so a later callback
                    // can contribute the accumulator type inferred from its signature.
                    continue;
                }

                var argumentIsContextIndependent = IsContextIndependentArgument(arguments[i]);
                InferArgument(
                    inferenceTarget,
                    argumentTypes[i],
                    replaceReturnIntersectionProvisional,
                    argumentIsContextIndependent,
                    !argumentIsContextIndependent &&
                    UnwrapParentheses(arguments[i]) is ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax,
                    UnwrapParentheses(arguments[i]) is CallExpressionSyntax);
            }
        }

        return (argumentTypes, mapping);
    }

    // Provenance: pinned typescript-go internal/checker/checker.go isContextSensitive and
    // ast.HasContextSensitiveParameters. During the first inference pass, arguments that
    // depend on contextual typing (or generic functions whose signature must be instantiated
    // in the context of the parameter type) are skipped so later passes can supply their
    // contextual types from the fully inferred type argument mapping.
    private static bool IsContextSensitiveArgument(ExpressionSyntax rawExpression, int depth = 0)
    {
        if (depth > 32)
        {
            return false;
        }

        var expression = UnwrapParentheses(rawExpression);
        switch (expression)
        {
            case ArrowFunctionSyntax arrow:
                if (arrow.TypeParameters.Count != 0)
                {
                    return false;
                }

                if (arrow.Parameters.Any(static parameter => parameter.Type is null))
                {
                    return true;
                }

                return arrow.ReturnType is null &&
                    arrow.Body is ExpressionSyntax arrowBody &&
                    IsContextSensitiveArgument(arrowBody, depth + 1);
            case FunctionExpressionSyntax function:
                var functionDeclaration = function.Declaration;
                if (functionDeclaration.TypeParameters.Count != 0)
                {
                    return false;
                }

                if (functionDeclaration.Parameters.Any(static parameter => parameter.Type is null))
                {
                    return true;
                }

                return functionDeclaration.ReturnType is null &&
                    StatementContainsContextSensitiveReturn(functionDeclaration.Body, depth + 1);
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment when IsContextSensitiveArgument(assignment.Initializer, depth + 1):
                            return true;
                        case MethodDeclarationSyntax method:
                            if (method.TypeParameters.Count == 0 &&
                                (method.Parameters.Any(static parameter => parameter.Type is null) ||
                                 method.ReturnType is null && StatementContainsContextSensitiveReturn(method.Body, depth + 1)))
                            {
                                return true;
                            }

                            break;
                    }
                }

                return false;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                return arrayLiteral.Elements.Any(element => element switch
                {
                    SpreadElementSyntax spread => IsContextSensitiveArgument(spread.Expression, depth + 1),
                    OmittedExpressionSyntax => false,
                    _ => IsContextSensitiveArgument(element, depth + 1),
                });
            case ConditionalExpressionSyntax conditional:
                return IsContextSensitiveArgument(conditional.WhenTrue, depth + 1) ||
                    IsContextSensitiveArgument(conditional.WhenFalse, depth + 1);
            case BinaryExpressionSyntax binary when binary.OperatorToken is
                SyntaxKind.BarBarToken or SyntaxKind.QuestionQuestionToken:
                return IsContextSensitiveArgument(binary.Left, depth + 1) ||
                    IsContextSensitiveArgument(binary.Right, depth + 1);
            case SpreadElementSyntax spreadElement:
                return IsContextSensitiveArgument(spreadElement.Expression, depth + 1);
            default:
                return false;
        }
    }

    private static bool StatementContainsContextSensitiveReturn(StatementSyntax? statement, int depth)
    {
        if (statement is null || depth > 32)
        {
            return false;
        }

        switch (statement)
        {
            case ReturnStatementSyntax { Expression: { } expression }:
                return IsContextSensitiveArgument(expression, depth + 1);
            case BlockSyntax block:
                return block.Statements.Any(child => StatementContainsContextSensitiveReturn(child, depth + 1));
            case IfStatementSyntax ifStatement:
                return StatementContainsContextSensitiveReturn(ifStatement.ThenStatement, depth + 1) ||
                    StatementContainsContextSensitiveReturn(ifStatement.ElseStatement, depth + 1);
            case WhileStatementSyntax whileStatement:
                return StatementContainsContextSensitiveReturn(whileStatement.Statement, depth + 1);
            case ForStatementSyntax forStatement:
                return StatementContainsContextSensitiveReturn(forStatement.Statement, depth + 1);
            case ForInStatementSyntax forInStatement:
                return StatementContainsContextSensitiveReturn(forInStatement.Statement, depth + 1);
            case ForOfStatementSyntax forOfStatement:
                return StatementContainsContextSensitiveReturn(forOfStatement.Statement, depth + 1);
            case DoStatementSyntax doStatement:
                return StatementContainsContextSensitiveReturn(doStatement.Statement, depth + 1);
            case LabeledStatementSyntax labeledStatement:
                return StatementContainsContextSensitiveReturn(labeledStatement.Statement, depth + 1);
            case WithStatementSyntax withStatement:
                return StatementContainsContextSensitiveReturn(withStatement.Statement, depth + 1);
            case SwitchStatementSyntax switchStatement:
                return switchStatement.Clauses.Any(clause =>
                    clause.Statements.Any(child => StatementContainsContextSensitiveReturn(child, depth + 1)));
            default:
                return false;
        }
    }

    private static bool IsSingleGenericCallSignatureValue(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            FunctionType function => function.TypeParameters.Count > 0,
            ConstructorType constructor => constructor.TypeParameters.Count > 0,
            ObjectType { CallSignatures.Count: 1 } callable => callable.CallSignatures[0].TypeParameters.Count > 0,
            ObjectType { ConstructSignatures.Count: 1 } constructable => constructable.ConstructSignatures[0].TypeParameters.Count > 0,
            _ => false,
        };
    }

    private static bool HasNonGenericContextualSignature(TsType rawParameterType)
    {
        var parameterType = TypeRelations.Materialize(rawParameterType);
        if (parameterType is TypeParameterType { Constraint: { } constraint })
        {
            parameterType = TypeRelations.Materialize(constraint);
        }

        return parameterType switch
        {
            FunctionType function => function.TypeParameters.Count == 0,
            ConstructorType constructor => constructor.TypeParameters.Count == 0,
            ObjectType { CallSignatures.Count: 1 } callable => callable.CallSignatures[0].TypeParameters.Count == 0,
            ObjectType { ConstructSignatures.Count: 1 } constructable => constructable.ConstructSignatures[0].TypeParameters.Count == 0,
            _ => false,
        };
    }

    private static bool IsTypeParameterAtTopLevel(TsType? rawType, TypeParameterType target, int depth = 0)
    {
        if (rawType is null || depth > 4)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        if (type is TypeParameterType parameter && ReferenceEquals(parameter.Identity, target.Identity))
        {
            return true;
        }

        return type switch
        {
            UnionType union => union.Types.Any(member => IsTypeParameterAtTopLevel(member, target, depth + 1)),
            IntersectionType intersection => intersection.Types.Any(member => IsTypeParameterAtTopLevel(member, target, depth + 1)),
            ConditionalType conditional =>
                (conditional.ResolvedTrueType is { } trueType && IsTypeParameterAtTopLevel(trueType, target, depth + 1)) ||
                (conditional.ResolvedFalseType is { } falseType && IsTypeParameterAtTopLevel(falseType, target, depth + 1)),
            _ => false,
        };
    }

    private bool IsFirstPassArgumentAssignable(ParameterType parameter, TsType rawArgumentType, TsType rawTarget)
    {
        var argumentType = TypeRelations.Materialize(rawArgumentType);
        var target = TypeRelations.Materialize(rawTarget);
        return AcceptsOptionalUndefinedArgument(parameter, argumentType, target) ||
            IsAssignableToConsideringUnconstrainedTypeParameter(argumentType, target) ||
            AreKnownIdentical(argumentType, target) ||
            IsGenericFunctionAssignableToTarget(argumentType, target) ||
            IsDiscriminatedObjectAssignableToUnion(argumentType, target);
    }

    private bool TryPreInferFirstPassArguments(
        IReadOnlyList<ParameterType> parameters,
        IReadOnlyList<TypeParameterType> typeParameters,
        TsType returnType,
        IReadOnlyList<ExpressionSyntax> arguments,
        Dictionary<object, TsType> baseMapping,
        out Dictionary<object, TsType> firstPassMapping,
        out HashSet<int> excludedArguments,
        out bool firstPassApplicable)
    {
        firstPassMapping = new Dictionary<object, TsType>(baseMapping, ReferenceEqualityComparer.Instance);
        excludedArguments = [];
        firstPassApplicable = true;
        if (baseMapping.Count >= typeParameters.Count)
        {
            return false;
        }

        var candidateMapping = new Dictionary<object, TsType>(baseMapping, ReferenceEqualityComparer.Instance);
        var state = new InferenceState(
            candidateMapping,
            typeParameters,
            stepBudget: 8192,
            collectCandidates: true);
        var includedArgumentTypes = new Dictionary<int, TsType>();
        var foundExcludedArgument = false;
        for (var i = 0; i < arguments.Count; i++)
        {
            var parameter = i < parameters.Count ? parameters[i] : null;
            if (parameter is null || parameter.IsRest)
            {
                return false;
            }

            if (IsContextSensitiveArgument(arguments[i]))
            {
                excludedArguments.Add(i);
                foundExcludedArgument = true;
                continue;
            }

            TsType argumentType;
            _diagnosticSuppressionDepth++;
            try
            {
                argumentType = CheckExpression(arguments[i]);
            }
            finally
            {
                _diagnosticSuppressionDepth--;
            }

            if (IsSingleGenericCallSignatureValue(argumentType) &&
                HasNonGenericContextualSignature(parameter.Type))
            {
                // Provenance: upstream instantiateTypeWithSingleGenericCallSignature with
                // CheckModeSkipGenericFunctions returns the non-inferrable anyFunctionType.
                excludedArguments.Add(i);
                foundExcludedArgument = true;
                continue;
            }

            state.Visited.Clear();
            state.ActiveChecks.Clear();
            InferTypeArgumentsCore(GetInferenceParameterType(parameter), argumentType, state, 0);
            includedArgumentTypes[i] = argumentType;
        }

        if (!foundExcludedArgument)
        {
            return false;
        }

        state.FinalizeCollectedCandidates(returnType, firstPassMapping);

        var completedMapping = new Dictionary<object, TsType>(
            firstPassMapping,
            ReferenceEqualityComparer.Instance);
        CompleteGenericMapping(completedMapping, typeParameters);
        foreach (var pair in includedArgumentTypes)
        {
            var parameter = parameters[pair.Key];
            var target = TypeRelations.Materialize(
                TypeRelations.Substitute(parameter.Type, completedMapping));
            if (!IsFirstPassArgumentAssignable(parameter, pair.Value, target))
            {
                firstPassApplicable = false;
                break;
            }
        }

        return true;
    }

    private static void WidenFixedTypeParametersInContext(
        TsType rawContextType,
        Dictionary<object, TsType> mapping,
        IReadOnlyList<TypeParameterType> typeParameters)
    {
        if (mapping.Count == 0)
        {
            return;
        }

        foreach (var typeParameter in typeParameters)
        {
            if (!mapping.TryGetValue(typeParameter.Identity, out var value) ||
                !ContainsAnyTypeParameterIdentityCore(
                    rawContextType,
                    candidate => ReferenceEquals(candidate, typeParameter.Identity),
                    new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                    0))
            {
                continue;
            }

            var widened = WidenType(value);
            if (!ReferenceEquals(widened, value))
            {
                mapping[typeParameter.Identity] = widened;
            }
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // inferSignatureInstantiationForOverloadFailure. When overload resolution fails, type
    // arguments are re-inferred while skipping context-sensitive and generic-function
    // arguments; unmapped type parameters then fall back to unknown/default.
    private Dictionary<object, TsType>? InferFallbackTypeArguments(
        FunctionType function,
        IReadOnlyList<ExpressionSyntax> argumentExpressions,
        IReadOnlyList<TsType> argumentTypes)
    {
        if (function.TypeParameters.Count == 0 ||
            function.Parameters.LastOrDefault()?.IsRest == true ||
            argumentExpressions.Count != argumentTypes.Count ||
            argumentExpressions.Any(static argument => argument is SpreadElementSyntax))
        {
            return null;
        }

        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        var state = new InferenceState(
            mapping,
            function.TypeParameters,
            stepBudget: 8192,
            collectCandidates: true);
        var foundSkippedArgument = false;
        for (var i = 0; i < argumentExpressions.Count && i < function.Parameters.Count; i++)
        {
            var parameter = function.Parameters[i];
            if (IsContextSensitiveArgument(argumentExpressions[i]))
            {
                foundSkippedArgument = true;
                continue;
            }

            var argumentType = argumentTypes[i];
            if (IsSingleGenericCallSignatureValue(argumentType) &&
                HasNonGenericContextualSignature(parameter.Type))
            {
                foundSkippedArgument = true;
                continue;
            }

            state.Visited.Clear();
            state.ActiveChecks.Clear();
            InferTypeArgumentsCore(GetInferenceParameterType(parameter), argumentType, state, 0);
        }

        if (!foundSkippedArgument)
        {
            return null;
        }

        var result = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        state.FinalizeCollectedCandidates(function.ReturnType, result);
        CompleteGenericMapping(result, function.TypeParameters);
        return result;
    }

    private static bool ReturnIntersectionContainsTypeParameter(TsType returnType, TypeParameterType parameter)
    {
        if (TypeRelations.Materialize(returnType) is not IntersectionType intersection)
        {
            return false;
        }

        var foundDirectParameter = false;
        var foundConcreteObject = false;
        foreach (var member in intersection.Types)
        {
            switch (TypeRelations.Materialize(member))
            {
                case TypeParameterType memberParameter when ReferenceEquals(memberParameter.Identity, parameter.Identity):
                    foundDirectParameter = true;
                    break;
                case ObjectType { Name: not null }:
                    foundConcreteObject = true;
                    break;
                case PrimitiveType { DisplayName: "object" }:
                    foundConcreteObject = true;
                    break;
            }
        }

        return foundDirectParameter && foundConcreteObject;
    }

    private static void InferArgumentTypeArguments(
        TsType parameterType,
        TsType argumentType,
        Dictionary<object, TsType> mapping,
        Dictionary<object, TsType> contextualReturnMapping,
        IReadOnlyList<TypeParameterType> typeParameters,
        bool replaceReturnIntersectionProvisional = false,
        HashSet<object>? argumentInferredIdentities = null,
        bool argumentIsContextIndependent = false,
        bool replaceContextSensitiveDirectProvisional = false,
        bool argumentIsNestedCall = false)
    {
        if (contextualReturnMapping.Count == 0)
        {
            // Provenance: pinned typescript-go internal/checker/checker.go inferTypeArguments
            // accumulates candidates across all arguments and combines them later with
            // getCovariantInference. The eager mapping path used Mapping.ContainsKey to stop
            // after the first argument; when a direct type parameter was already inferred
            // from an earlier argument in this call, merge the next argument through the
            // same common-supertype/nullish path instead of discarding it.
            if (argumentInferredIdentities is not null &&
                parameterType is not NoInferType &&
                TypeRelations.Materialize(parameterType) is TypeParameterType directTarget &&
                argumentInferredIdentities.Contains(directTarget.Identity) &&
                mapping.TryGetValue(directTarget.Identity, out var previousCandidate))
            {
                mapping[directTarget.Identity] = CombineInferenceCandidates([previousCandidate, argumentType]);
                return;
            }

            InferTypeArguments(parameterType, argumentType, mapping, typeParameters);
            return;
        }

        var hasInferentialFunction = TryGetInferentialFunctionType(argumentType, out var argumentFunction);
        var refineProvisionalContext = false;
        if (TypeRelations.Materialize(parameterType) is FunctionType parameterFunction &&
            hasInferentialFunction &&
            argumentFunction.TypeParameters.Count == 0)
        {
            var contextualParameters = typeParameters
                .Where(parameter => contextualReturnMapping.ContainsKey(parameter.Identity))
                .ToArray();
            for (var i = 0; i < parameterFunction.Parameters.Count && i < argumentFunction.Parameters.Count; i++)
            {
                var parameter = parameterFunction.Parameters[i].Type;
                if (!ContainsAnyTypeParameterIdentity(parameter, contextualParameters))
                {
                    continue;
                }

                var expectedParameter = TypeRelations.Materialize(
                    TypeRelations.Substitute(parameter, mapping));
                if (!AreKnownIdentical(expectedParameter, argumentFunction.Parameters[i].Type))
                {
                    refineProvisionalContext = true;
                    break;
                }
            }
        }

        var materializedParameterType = TypeRelations.Materialize(parameterType);
        var parameterIsFunction = materializedParameterType is FunctionType;
        var parameterIsDirectTypeParameter = materializedParameterType is TypeParameterType;
        var directParameterIdentity = materializedParameterType is TypeParameterType directSignatureParameter
            ? directSignatureParameter.Identity
            : null;
        var hasDirectContextualReturnProvisional = false;
        TsType? directContextualReturnProvisional = null;
        if (directParameterIdentity is not null &&
            contextualReturnMapping.TryGetValue(directParameterIdentity, out var provisionalCandidate) &&
            mapping.TryGetValue(directParameterIdentity, out var boundCandidate) &&
            ReferenceEquals(boundCandidate, provisionalCandidate))
        {
            hasDirectContextualReturnProvisional = true;
            directContextualReturnProvisional = provisionalCandidate;
        }
        var argumentIsTypeParameter = TypeRelations.Materialize(argumentType) is TypeParameterType;
        var argumentIsAny = TypeRelations.Materialize(argumentType).IsAny;
        var hasFunctionTypedProvisional = !parameterIsFunction && mapping.Any(pair =>
            contextualReturnMapping.TryGetValue(pair.Key, out var provisional) &&
            ReferenceEquals(pair.Value, provisional) &&
            IsFunctionTypedInferenceCandidate(provisional));
        // A forwarded type parameter is an argument-inference candidate with higher
        // priority than contextual-return inference. Do not replace a provisional that
        // already contains an outer type parameter (for example `T | T[]` inferred from
        // the return context), because later arguments may still require that union.
        var hasTypeParameterProvisional = argumentIsTypeParameter && mapping.Any(pair =>
            contextualReturnMapping.TryGetValue(pair.Key, out var provisional) &&
            ReferenceEquals(pair.Value, provisional) &&
            !IsFunctionTypedInferenceCandidate(provisional) &&
            !ContainsAnyTypeParameterIdentityCore(
                provisional,
                static _ => true,
                new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                0));
        // An any-like contextual return binding carries no useful inference information; an
        // argument-derived candidate (or the constraint fallback when it is rejected) takes
        // precedence, mirroring InferencePriorityReturnType losing to argument inference.
        var hasAnyTypedProvisional = argumentIsAny || mapping.Any(pair =>
            contextualReturnMapping.TryGetValue(pair.Key, out var provisional) &&
            ReferenceEquals(pair.Value, provisional) &&
            ContainsAnyInInferenceCandidate(provisional));
        // A contextual return target such as `T | U | V` infers every naked
        // type variable to the full source union at InferencePriorityReturnType.
        // That open union is only a provisional context: argument inference at the
        // default priority supplies the concrete candidates and must replace it.
        // Literal or object provisional bindings are still kept because the
        // argument may have been shaped by that contextual type.
        var hasOpenTypeParameterUnionProvisional = mapping.Any(pair =>
            contextualReturnMapping.TryGetValue(pair.Key, out var provisional) &&
            ReferenceEquals(pair.Value, provisional) &&
            IsOpenTypeParameterUnion(provisional));
        // A context-independent argument has argument-inference priority (None), which
        // outranks the provisional binding supplied by inference from the contextual
        // return type (ReturnType). Re-run inference in a mapping without those
        // provisional bindings so they cannot make the inference state appear complete
        // and suppress the argument candidates.
        var hasClosedContextIndependentArgumentProvisional = argumentIsContextIndependent &&
            !argumentIsNestedCall &&
            mapping.Any(pair =>
                contextualReturnMapping.TryGetValue(pair.Key, out var provisional) &&
                ReferenceEquals(pair.Value, provisional) &&
                IsClosedContextualReturnProvisional(provisional));
        var hasDirectOpenContextIndependentArgumentProvisional =
            argumentIsContextIndependent &&
            hasDirectContextualReturnProvisional &&
            IsOpenContextualReturnProvisional(directContextualReturnProvisional!);
        var hasDirectContextSensitiveArgumentProvisional =
            replaceContextSensitiveDirectProvisional && hasDirectContextualReturnProvisional;
        var hasContextIndependentArgumentProvisional = hasClosedContextIndependentArgumentProvisional ||
            hasDirectOpenContextIndependentArgumentProvisional;
        var hasDirectParameterProvisional = replaceReturnIntersectionProvisional &&
            TypeRelations.Materialize(parameterType) is TypeParameterType directParameter &&
            contextualReturnMapping.TryGetValue(directParameter.Identity, out var directProvisional) &&
            mapping.TryGetValue(directParameter.Identity, out var directBound) &&
            ReferenceEquals(directBound, directProvisional);
        if (!refineProvisionalContext && !hasFunctionTypedProvisional && !hasTypeParameterProvisional && !hasAnyTypedProvisional && !hasOpenTypeParameterUnionProvisional && !hasContextIndependentArgumentProvisional && !hasDirectContextSensitiveArgumentProvisional && !hasDirectParameterProvisional)
        {
            InferTypeArguments(parameterType, argumentType, mapping, typeParameters);
            return;
        }

        var argumentMapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        foreach (var pair in mapping)
        {
            if (!contextualReturnMapping.TryGetValue(pair.Key, out var provisional) ||
                !ReferenceEquals(pair.Value, provisional))
            {
                argumentMapping[pair.Key] = pair.Value;
            }
        }

        var constraintRejected = new HashSet<object>(ReferenceEqualityComparer.Instance);
        InferTypeArguments(
            parameterType,
            argumentType,
            argumentMapping,
            typeParameters,
            constraintRejected: constraintRejected,
            deferWidening: hasClosedContextIndependentArgumentProvisional);
        foreach (var pair in argumentMapping)
        {
            if (!mapping.ContainsKey(pair.Key))
            {
                mapping[pair.Key] = pair.Value;
                continue;
            }

            if (contextualReturnMapping.TryGetValue(pair.Key, out var provisional) &&
                ReferenceEquals(mapping[pair.Key], provisional))
            {
                // Provenance: upstream inferTypeArguments (internal/checker/checker.go)
                // gives contextual return inference InferencePriorityReturnType, which is
                // lower priority than argument inference. When a union contextual return
                // (for example foldMapWithIndex's overload union) provisionally binds a
                // type parameter to a stale function type from one union arm, a concrete
                // non-function argument candidate must replace it. Context-sensitive
                // literal/object provisional bindings remain because the argument may have
                // been shaped by that contextual type; context-independent arguments use
                // their lower-priority candidate, validated against a closed constraint.
                var replaceFunctionProvisional =
                    !parameterIsFunction &&
                    IsFunctionTypedInferenceCandidate(provisional) &&
                    !IsFunctionTypedInferenceCandidate(pair.Value);
                var replaceTypeParameterProvisional =
                    argumentIsTypeParameter &&
                    !IsFunctionTypedInferenceCandidate(provisional) &&
                    !IsFunctionTypedInferenceCandidate(pair.Value) &&
                    !ContainsAnyTypeParameterIdentityCore(
                        provisional,
                        static _ => true,
                        new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                        0);
                var replaceAnyProvisional = argumentIsAny || ContainsAnyInInferenceCandidate(provisional);
                var replaceOpenTypeParameterUnionProvisional = IsOpenTypeParameterUnion(provisional);
                var replaceContextIndependentArgumentProvisional =
                    argumentIsContextIndependent &&
                    (!argumentIsNestedCall && IsClosedContextualReturnProvisional(provisional) ||
                     parameterIsDirectTypeParameter &&
                     IsOpenContextualReturnProvisional(provisional) &&
                     !IsAssignableToConsideringUnconstrainedTypeParameter(pair.Value, provisional));
                var replaceDirectContextSensitiveArgumentProvisional =
                    hasDirectContextSensitiveArgumentProvisional &&
                    ReferenceEquals(directParameterIdentity, pair.Key);
                var replaceDirectParameterProvisional = hasDirectParameterProvisional &&
                    TypeRelations.Materialize(parameterType) is TypeParameterType directParameterType &&
                    ReferenceEquals(directParameterType.Identity, pair.Key);
                if (refineProvisionalContext || replaceFunctionProvisional || replaceTypeParameterProvisional || replaceAnyProvisional || replaceOpenTypeParameterUnionProvisional || replaceContextIndependentArgumentProvisional || replaceDirectContextSensitiveArgumentProvisional || replaceDirectParameterProvisional)
                {
                    var replacement = pair.Value;
                    if ((replaceContextIndependentArgumentProvisional || replaceDirectContextSensitiveArgumentProvisional) &&
                        TryGetClosedConstraint(typeParameters, pair.Key, mapping, out var constraint) &&
                        !IsAssignableToConsideringUnconstrainedTypeParameter(replacement, constraint) &&
                        !AreKnownIdentical(replacement, constraint))
                    {
                        replacement = constraint;
                    }

                    mapping[pair.Key] = replacement;
                    contextualReturnMapping.Remove(pair.Key);
                }
            }
        }

        if (constraintRejected.Count > 0)
        {
            foreach (var identity in constraintRejected)
            {
                if (mapping.TryGetValue(identity, out var bound) &&
                    contextualReturnMapping.TryGetValue(identity, out var provisional) &&
                    ReferenceEquals(bound, provisional))
                {
                    mapping.Remove(identity);
                    contextualReturnMapping.Remove(identity);
                }
            }
        }
    }

    private static bool IsClosedContextualReturnProvisional(TsType provisional) =>
        !ContainsAnyTypeParameterIdentityCore(
            provisional,
            static _ => true,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            0);

    // A contextual-return provisional that contains an outer type parameter is not a
    // concrete inference result. Direct parameters may still be inferred from their
    // arguments, including object-shaped contextual returns such as `FormState<T>`.
    private static bool IsOpenContextualReturnProvisional(TsType rawType) =>
        ContainsAnyTypeParameterIdentityCore(
            rawType,
            static _ => true,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            0);

    // Used only when replacing a closed contextual-return provisional with an
    // argument-derived candidate: an invalid candidate falls back to the declared
    // constraint, as upstream getInferredType does, so argument checking still reports
    // the constraint violation instead of accepting the broader candidate.
    private static bool TryGetClosedConstraint(
        IReadOnlyList<TypeParameterType> typeParameters,
        object identity,
        IReadOnlyDictionary<object, TsType> mapping,
        out TsType constraint)
    {
        foreach (var typeParameter in typeParameters)
        {
            if (!ReferenceEquals(typeParameter.Identity, identity))
            {
                continue;
            }

            if (typeParameter.ActualConstraint is not { } declaredConstraint)
            {
                break;
            }

            constraint = TypeRelations.Materialize(TypeRelations.Substitute(declaredConstraint, mapping));
            if (!ContainsAnyTypeParameterIdentityCore(
                    constraint,
                    static _ => true,
                    new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                    0) &&
                !TypeOperations.ContainsUnresolved(constraint))
            {
                return true;
            }

            break;
        }

        constraint = null!;
        return false;
    }

    // An any-like contextual-return provisional (any, any[], tuples/unions containing any)
    // carries no useful inference information; argument inference takes precedence.
    private static bool ContainsAnyInInferenceCandidate(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        return type.IsAny ||
            type is ArrayType array && ContainsAnyInInferenceCandidate(array.ElementType, depth + 1) ||
            type is TupleType tuple && tuple.ElementTypes.Any(element => ContainsAnyInInferenceCandidate(element, depth + 1)) ||
            type is UnionType union && union.Types.Any(member => ContainsAnyInInferenceCandidate(member, depth + 1)) ||
            type is IntersectionType intersection && intersection.Types.Any(member => ContainsAnyInInferenceCandidate(member, depth + 1));
    }

    private static bool IsFunctionTypedInferenceCandidate(TsType type)
    {
        type = TypeRelations.Materialize(type);
        if (type is FunctionType)
        {
            return true;
        }

        return type is UnionType union && union.Types.Any(IsFunctionTypedInferenceCandidate);
    }

    private static bool IsOpenTypeParameterUnion(TsType rawType)
    {
        return TypeRelations.Materialize(rawType) is UnionType union &&
            union.Types.Count > 0 &&
            union.Types.All(static member => TypeRelations.Materialize(member) is TypeParameterType);
    }

    private static bool NeedsContextualParameterInference(
        ExpressionSyntax argument,
        TsType parameterType,
        IReadOnlyList<TypeParameterType> typeParameters)
    {
        var expression = UnwrapParentheses(argument);
        IReadOnlyList<ParameterSyntax> callbackParameters = expression switch
        {
            ArrowFunctionSyntax arrow => arrow.Parameters,
            FunctionExpressionSyntax function => function.Declaration.Parameters,
            _ => [],
        };
        if (callbackParameters.Count == 0 || callbackParameters[0].Type is not null ||
            FindContextualFunctionType(parameterType) is not { Parameters.Count: > 0 } contextualFunction)
        {
            return false;
        }

        return ContainsAnyTypeParameterIdentity(contextualFunction.Parameters[0].Type, typeParameters);
    }

    private static bool IsContextIndependentArgument(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        return expression switch
        {
            LiteralExpressionSyntax or IdentifierExpressionSyntax => true,
            AsExpressionSyntax or TypeAssertionExpressionSyntax => true,
            PropertyAccessExpressionSyntax propertyAccess => IsContextIndependentArgument(propertyAccess.Expression),
            ElementAccessExpressionSyntax elementAccess => IsContextIndependentArgument(elementAccess.Expression),
            NonNullExpressionSyntax nonNull => IsContextIndependentArgument(nonNull.Expression),
            CallExpressionSyntax call => IsContextIndependentArgument(call.Expression) &&
                call.Arguments.All(static argument =>
                    argument is not SpreadElementSyntax && IsContextIndependentArgument(argument)),
            ObjectLiteralExpressionSyntax objectLiteral => objectLiteral.Properties.All(static property =>
                property is PropertyAssignmentSyntax assignment &&
                IsContextIndependentArgument(assignment.Initializer)),
            ArrayLiteralExpressionSyntax { Elements.Count: > 0 } arrayLiteral => arrayLiteral.Elements.All(static element =>
                element is not SpreadElementSyntax and not OmittedExpressionSyntax &&
                IsContextIndependentArgument(element)),
            _ => false,
        };
    }

    private (IReadOnlyList<ParameterType> Parameters, IReadOnlyList<TypeParameterType> TypeParameters, TsType ReturnType)? SelectOverloadCandidateForContext(
        ObjectType overloadedCallee,
        IReadOnlyList<ExpressionSyntax> arguments,
        IReadOnlyList<TsType> explicitTypeArguments,
        bool isNew)
    {
        var candidates = new List<(IReadOnlyList<ParameterType> Parameters, IReadOnlyList<TypeParameterType> TypeParameters, TsType ReturnType)>();
        if (!isNew && overloadedCallee.CallSignatures.Count > 1)
        {
            foreach (var candidate in overloadedCallee.CallSignatures)
            {
                candidates.Add((candidate.Parameters, candidate.TypeParameters, candidate.ReturnType));
            }
        }
        else if (isNew && overloadedCallee.ConstructSignatures.Count > 1)
        {
            foreach (var candidate in overloadedCallee.ConstructSignatures)
            {
                candidates.Add((candidate.Parameters, candidate.TypeParameters, candidate.InstanceType));
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        // Check arguments that do not depend on contextual typing before choosing which
        // overload supplies callback parameter contexts. In particular, a non-generic
        // overload such as Array.reduce(callback, initialValue: T) is applicable to an
        // any[] receiver, while an initial value incompatible with T must leave the later
        // generic accumulator overload selectable. Diagnostics are suppressed here because
        // the selected overload is checked normally below and overload failure is reported
        // against the last candidate by InvokeOverloads.
        var knownArgumentTypes = new Dictionary<int, TsType>(arguments.Count);
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (argument is SpreadElementSyntax || IsContextSensitiveArgument(argument))
            {
                continue;
            }

            TsType argumentType;
            _diagnosticSuppressionDepth++;
            try
            {
                argumentType = CheckExpression(argument);
            }
            finally
            {
                _diagnosticSuppressionDepth--;
            }

            argumentType = TypeRelations.Materialize(argumentType);
            if (argumentType is ErrorType or DeferredType or InferTypePlaceholder ||
                IsSingleGenericCallSignatureValue(argumentType))
            {
                continue;
            }

            knownArgumentTypes[i] = argumentType;
        }

        bool HasValidArity(IReadOnlyList<ParameterType> parameters) =>
            HasValidArgumentCount(parameters, arguments.Count);

        static ParameterType? ParameterAt(IReadOnlyList<ParameterType> parameters, int index)
        {
            if (index < parameters.Count)
            {
                return parameters[index];
            }

            return parameters.LastOrDefault()?.IsRest == true ? parameters[^1] : null;
        }

        bool IsApplicable((IReadOnlyList<ParameterType> Parameters, IReadOnlyList<TypeParameterType> TypeParameters, TsType ReturnType) candidate)
        {
            if (explicitTypeArguments.Count > candidate.TypeParameters.Count)
            {
                return false;
            }

            var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < candidate.TypeParameters.Count && i < explicitTypeArguments.Count; i++)
            {
                mapping[candidate.TypeParameters[i].Identity] = explicitTypeArguments[i];
            }

            if (ExplicitTypeArgumentsViolateConstraints(candidate.TypeParameters, explicitTypeArguments, mapping))
            {
                return false;
            }

            if (candidate.TypeParameters.Count > 0)
            {
                var inferenceState = new InferenceState(
                    mapping,
                    candidate.TypeParameters,
                    stepBudget: 8192,
                    collectCandidates: true);
                foreach (var pair in knownArgumentTypes)
                {
                    var parameter = ParameterAt(candidate.Parameters, pair.Key);
                    if (parameter is null)
                    {
                        return false;
                    }

                    var parameterType = TypeRelations.Materialize(parameter.Type);
                    if (parameter.IsRest && parameterType is not ArrayType)
                    {
                        // Tuple-rest parameter shapes require the full argument span and are
                        // validated by the ordinary overload invocation path.
                        continue;
                    }

                    var inferenceTarget = parameter.IsRest
                        ? ((ArrayType)parameterType).ElementType
                        : GetInferenceParameterType(parameter);
                    inferenceState.Visited.Clear();
                    inferenceState.ActiveChecks.Clear();
                    InferTypeArgumentsCore(inferenceTarget, pair.Value, inferenceState, 0);
                }

                inferenceState.FinalizeCollectedCandidates(candidate.ReturnType, mapping);
                EnforceInferredTypeParameterConstraints(mapping, candidate.TypeParameters);
                CompleteGenericMapping(mapping, candidate.TypeParameters);
            }

            foreach (var pair in knownArgumentTypes)
            {
                var parameter = ParameterAt(candidate.Parameters, pair.Key);
                if (parameter is null)
                {
                    return false;
                }

                TsType target = parameter.Type;
                if (parameter.IsRest)
                {
                    if (TypeRelations.Materialize(target) is not ArrayType restArray)
                    {
                        continue;
                    }

                    target = restArray.ElementType;
                }

                if (candidate.TypeParameters.Count > 0)
                {
                    target = TypeRelations.Substitute(target, mapping);
                }

                target = TypeRelations.Materialize(target);
                if (!AcceptsOptionalUndefinedArgument(parameter, pair.Value, target) &&
                    !IsAssignableToConsideringUnconstrainedTypeParameter(pair.Value, target) &&
                    !AreKnownIdentical(pair.Value, target) &&
                    !IsGenericFunctionAssignableToTarget(pair.Value, target))
                {
                    return false;
                }
            }

            return true;
        }

        var hasApplicableCandidate = false;
        var applicableScore = int.MinValue;
        var fallbackScore = int.MinValue;
        (IReadOnlyList<ParameterType> Parameters, IReadOnlyList<TypeParameterType> TypeParameters, TsType ReturnType)? bestApplicable = null;
        (IReadOnlyList<ParameterType> Parameters, IReadOnlyList<TypeParameterType> TypeParameters, TsType ReturnType)? bestFallback = null;
        foreach (var candidate in candidates)
        {
            if (!HasValidArity(candidate.Parameters))
            {
                continue;
            }

            var score = ScoreOverloadCandidate(candidate.Parameters, arguments);
            if (bestFallback is null || score > fallbackScore)
            {
                bestFallback = candidate;
                fallbackScore = score;
            }

            if (IsApplicable(candidate) &&
                (!hasApplicableCandidate || score > applicableScore))
            {
                bestApplicable = candidate;
                applicableScore = score;
                hasApplicableCandidate = true;
            }
        }

        return hasApplicableCandidate ? bestApplicable : bestFallback;
    }

    private static int ScoreOverloadCandidate(
        IReadOnlyList<ParameterType> parameters,
        IReadOnlyList<ExpressionSyntax> arguments)
    {
        var score = 0;
        var hasRest = parameters.LastOrDefault()?.IsRest == true;
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = UnwrapParentheses(arguments[i]);
            var parameter = i < parameters.Count
                ? parameters[i]
                : hasRest ? parameters[^1] : null;
            if (parameter is null)
            {
                continue;
            }

            if (argument is ArrayLiteralExpressionSyntax)
            {
                var arrayParameterType = TypeRelations.Materialize(parameter.Type);
                if (parameter.IsRest && arrayParameterType is ArrayType arrayRest)
                {
                    arrayParameterType = TypeRelations.Materialize(arrayRest.ElementType);
                }

                if (IsArrayLiteralContextualParameter(arrayParameterType))
                {
                    score += 2;
                }

                continue;
            }

            if (argument is ObjectLiteralExpressionSyntax objectLiteral)
            {
                var objectParameterType = TypeRelations.Materialize(parameter.Type);
                if (parameter.IsRest && objectParameterType is ArrayType objectRestArray)
                {
                    objectParameterType = TypeRelations.Materialize(objectRestArray.ElementType);
                }

                score += ScoreObjectLiteralCompatibility(objectParameterType, objectLiteral);
                continue;
            }

            if (argument is not (ArrowFunctionSyntax or FunctionExpressionSyntax))
            {
                continue;
            }

            var parameterType = TypeRelations.Materialize(parameter.Type);
            if (parameter.IsRest && parameterType is ArrayType restArray)
            {
                parameterType = TypeRelations.Materialize(restArray.ElementType);
            }

            if (FindContextualFunctionType(parameterType) is not null ||
                parameterType is TypeParameterType { Constraint: not null } constrained &&
                FindContextualFunctionType(constrained.Constraint) is not null)
            {
                score += 4;
            }
        }

        return score;
    }

    private static bool IsArrayLiteralContextualParameter(TsType rawType)
    {
        var active = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        return Check(rawType, active, 0);

        static bool Check(TsType rawType, HashSet<TsType> active, int depth)
        {
            if (depth > 16)
            {
                return false;
            }

            var type = TypeRelations.Materialize(rawType);
            if (!active.Add(type))
            {
                return false;
            }

            try
            {
                return type switch
                {
                    ArrayType or TupleType => true,
                    ObjectType { IsArrayDerived: true, ArrayElementType: not null } => true,
                    TypeParameterType { Constraint: { } constraint } => Check(constraint, active, depth + 1),
                    UnionType union => union.Types.Any(member => Check(member, active, depth + 1)),
                    IntersectionType intersection => intersection.Types.Any(member => Check(member, active, depth + 1)),
                    _ => false,
                };
            }
            finally
            {
                active.Remove(type);
            }
        }
    }

    private static int ScoreObjectLiteralCompatibility(
        TsType rawTarget,
        ObjectLiteralExpressionSyntax literal)
    {
        var keys = new List<string>();
        foreach (var property in literal.Properties)
        {
            switch (property)
            {
                case PropertyAssignmentSyntax assignment:
                    keys.Add(GetPropertyName(assignment.Name));
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    keys.Add(shorthand.Name.Value);
                    break;
                default:
                    return 0;
            }
        }

        return keys.Count > 0 && IsObjectLiteralCompatibleWithType(rawTarget, keys)
            ? 12 + keys.Count
            : 0;
    }

    private static bool IsObjectLiteralCompatibleWithType(
        TsType rawTarget,
        IReadOnlyList<string> keys,
        int depth = 0)
    {
        if (depth > 12)
        {
            return false;
        }

        var target = TypeRelations.Materialize(rawTarget);
        switch (target)
        {
            case UnionType union:
                return union.Types.Any(member => IsObjectLiteralCompatibleWithType(member, keys, depth + 1));
            case IntersectionType intersection:
                return intersection.Types.All(member => IsObjectLiteralCompatibleWithType(member, keys, depth + 1));
            case TypeParameterType { Constraint: { } constraint }:
                return IsObjectLiteralCompatibleWithType(constraint, keys, depth + 1);
            case ObjectType targetObject:
                if (targetObject.CallSignatures.Count > 0 || targetObject.ConstructSignatures.Count > 0)
                {
                    return false;
                }

                var keySet = new HashSet<string>(keys, StringComparer.Ordinal);
                if (targetObject.Properties.Any(property => !property.IsOptional && !keySet.Contains(property.Name)))
                {
                    return false;
                }

                if ((targetObject.GetIndexValueType(PrimitiveType.String) ?? targetObject.IndexValueType) is not null)
                {
                    return true;
                }

                return keys.All(key => targetObject.Properties.Any(property => property.Name == key));
            default:
                return false;
        }
    }

    private static bool ContainsAnyTypeParameterIdentity(
        TsType type,
        IReadOnlyList<TypeParameterType> typeParameters)
    {
        if (typeParameters.Count == 0)
        {
            return false;
        }

        var identities = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var typeParameter in typeParameters)
        {
            identities.Add(typeParameter.Identity);
        }

        return ContainsAnyTypeParameterIdentityCore(
            type,
            identities.Contains,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            0);
    }

    private bool CurrentReturnTypeContainsForeignTypeParameter()
    {
        var allowedIdentities = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var value in CurrentTypeEnvironment.Values)
        {
            if (value is TypeParameterType typeParameter)
            {
                allowedIdentities.Add(typeParameter.Identity);
            }
        }

        return ContainsAnyTypeParameterIdentityCore(
            _currentReturnType,
            identity => !allowedIdentities.Contains(identity),
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            0);
    }

    private static bool ContainsAnyTypeParameterIdentityCore(
        TsType type,
        Func<object, bool> matchesIdentity,
        HashSet<TsType> active,
        int depth)
    {
        if (depth > 16)
        {
            return false;
        }

        if (type is InferTypePlaceholder placeholder)
        {
            return matchesIdentity(placeholder.Identity);
        }

        if (type is TypeParameterType parameter)
        {
            return matchesIdentity(parameter.Identity);
        }

        if (!active.Add(type))
        {
            return false;
        }

        try
        {
            if (type.InstantiationIdentity is { } instantiationIdentity &&
                instantiationIdentity.Arguments.Any(argument =>
                    ContainsAnyTypeParameterIdentityCore(argument, matchesIdentity, active, depth + 1)))
            {
                return true;
            }

            return type switch
            {
                NoInferType noInfer => ContainsAnyTypeParameterIdentityCore(noInfer.Inner, matchesIdentity, active, depth + 1),
                KeyOfType keyOf => ContainsAnyTypeParameterIdentityCore(keyOf.Target, matchesIdentity, active, depth + 1),
                IndexedAccessType indexed => ContainsAnyTypeParameterIdentityCore(indexed.ObjectType, matchesIdentity, active, depth + 1) ||
                    ContainsAnyTypeParameterIdentityCore(indexed.IndexType, matchesIdentity, active, depth + 1),
                IntersectionAwareIndexedAccess indexed => ContainsAnyTypeParameterIdentityCore(indexed.ObjectType, matchesIdentity, active, depth + 1) ||
                    ContainsAnyTypeParameterIdentityCore(indexed.IndexType, matchesIdentity, active, depth + 1),
                ConditionalType conditional => ContainsAnyTypeParameterIdentityCore(conditional.CheckType, matchesIdentity, active, depth + 1) ||
                    ContainsAnyTypeParameterIdentityCore(conditional.ExtendsType, matchesIdentity, active, depth + 1) ||
                    (conditional.ResolvedTrueType is { } resolvedTrue && ContainsAnyTypeParameterIdentityCore(resolvedTrue, matchesIdentity, active, depth + 1)) ||
                    (conditional.ResolvedFalseType is { } resolvedFalse && ContainsAnyTypeParameterIdentityCore(resolvedFalse, matchesIdentity, active, depth + 1)),
                InferenceConditionalType inferConditional => ContainsAnyTypeParameterIdentityInInferenceConditional(inferConditional, matchesIdentity, active, depth),
                MappedType mapped => ContainsAnyTypeParameterIdentityInMappedType(mapped, matchesIdentity, active, depth),
                DistributedConditionalType distributed => distributed.Branches.Any(branch => ContainsAnyTypeParameterIdentityCore(branch, matchesIdentity, active, depth + 1)),
                TypeAliasReference aliasReference => aliasReference.Arguments.Any(argument => ContainsAnyTypeParameterIdentityCore(argument, matchesIdentity, active, depth + 1)),
                NamedObjectReference namedReference => ContainsAnyTypeParameterIdentityCore(namedReference.Target, matchesIdentity, active, depth + 1),
                DeferredTypeReference deferredReference => ContainsAnyTypeParameterIdentityCore(deferredReference.Target, matchesIdentity, active, depth + 1),
                ArrayType array => ContainsAnyTypeParameterIdentityCore(array.ElementType, matchesIdentity, active, depth + 1),
                TupleType tuple => tuple.ElementTypes.Any(element => ContainsAnyTypeParameterIdentityCore(element, matchesIdentity, active, depth + 1)),
                UnionType union => union.Types.Any(member => ContainsAnyTypeParameterIdentityCore(member, matchesIdentity, active, depth + 1)),
                IntersectionType intersection => intersection.Types.Any(member => ContainsAnyTypeParameterIdentityCore(member, matchesIdentity, active, depth + 1)),
                FunctionType function => ContainsAnyTypeParameterIdentityInFunctionSignature(function, matchesIdentity, active, depth),
                ConstructorType constructor => ContainsAnyTypeParameterIdentityInConstructorSignature(constructor, matchesIdentity, active, depth),
                ObjectType obj => (obj.GenericArguments is { Count: > 0 } genericArguments &&
                        genericArguments.Any(value => ContainsAnyTypeParameterIdentityCore(value, matchesIdentity, active, depth + 1))) ||
                    (obj.TypeArguments is { Count: > 0 } typeArguments &&
                        typeArguments.Values.Any(value => ContainsAnyTypeParameterIdentityCore(value, matchesIdentity, active, depth + 1))) ||
                    obj.Name is null && depth < 6 &&
                    (obj.Properties.Any(property => ContainsAnyTypeParameterIdentityCore(property.Type, matchesIdentity, active, depth + 1)) ||
                     obj.IndexSignatures.Any(signature => ContainsAnyTypeParameterIdentityCore(signature.ValueType, matchesIdentity, active, depth + 1)) ||
                     obj.CallSignatures.Any(signature => ContainsAnyTypeParameterIdentityCore(signature.ReturnType, matchesIdentity, active, depth + 1) ||
                         signature.Parameters.Any(item => ContainsAnyTypeParameterIdentityCore(item.Type, matchesIdentity, active, depth + 1))) ||
                     obj.ConstructSignatures.Any(signature => ContainsAnyTypeParameterIdentityCore(signature.InstanceType, matchesIdentity, active, depth + 1) ||
                         signature.Parameters.Any(item => ContainsAnyTypeParameterIdentityCore(item.Type, matchesIdentity, active, depth + 1)))),
                _ => false,
            };
        }
        finally
        {
            active.Remove(type);
        }
    }

    private static bool ContainsAnyTypeParameterIdentityInFunctionSignature(
        FunctionType function,
        Func<object, bool> matchesIdentity,
        HashSet<TsType> active,
        int depth)
    {
        return ContainsAnyTypeParameterIdentityInSignature(
            function.TypeParameters,
            function.Parameters,
            function.ReturnType,
            function.TypePredicate?.AssertedType,
            matchesIdentity,
            active,
            depth);
    }

    private static bool ContainsAnyTypeParameterIdentityInConstructorSignature(
        ConstructorType constructor,
        Func<object, bool> matchesIdentity,
        HashSet<TsType> active,
        int depth)
    {
        return ContainsAnyTypeParameterIdentityInSignature(
            constructor.TypeParameters,
            constructor.Parameters,
            constructor.InstanceType,
            assertedType: null,
            matchesIdentity,
            active,
            depth);
    }

    private static bool ContainsAnyTypeParameterIdentityInMappedType(
        MappedType mapped,
        Func<object, bool> matchesIdentity,
        HashSet<TsType> active,
        int depth)
    {
        Func<object, bool> matchesLocal = identity =>
            !ReferenceEquals(identity, mapped.Parameter.Identity) && matchesIdentity(identity);
        return ContainsAnyTypeParameterIdentityCore(mapped.Constraint, matchesLocal, active, depth + 1) ||
            mapped.NameType is not null && ContainsAnyTypeParameterIdentityCore(mapped.NameType, matchesLocal, active, depth + 1) ||
            mapped.ValueType is not null && ContainsAnyTypeParameterIdentityCore(mapped.ValueType, matchesLocal, active, depth + 1) ||
            mapped.HomomorphicSource is not null && ContainsAnyTypeParameterIdentityCore(mapped.HomomorphicSource, matchesLocal, active, depth + 1) ||
            mapped.HomomorphicConstraint is not null && ContainsAnyTypeParameterIdentityCore(mapped.HomomorphicConstraint, matchesLocal, active, depth + 1);
    }

    private static bool ContainsAnyTypeParameterIdentityInInferenceConditional(
        InferenceConditionalType conditional,
        Func<object, bool> matchesIdentity,
        HashSet<TsType> active,
        int depth)
    {
        var placeholders = conditional.Environment.Values.OfType<InferTypePlaceholder>().ToArray();
        var localIdentities = new HashSet<object>(
            placeholders.Select(static placeholder => placeholder.Identity),
            ReferenceEqualityComparer.Instance);
        Func<object, bool> matchesLocal = identity =>
            !localIdentities.Contains(identity) && matchesIdentity(identity);
        return placeholders.Any(placeholder =>
                placeholder.Constraint is not null &&
                ContainsAnyTypeParameterIdentityCore(placeholder.Constraint, matchesLocal, active, depth + 1)) ||
            ContainsAnyTypeParameterIdentityCore(conditional.CheckType, matchesLocal, active, depth + 1) ||
            ContainsAnyTypeParameterIdentityCore(conditional.ExtendsType, matchesLocal, active, depth + 1) ||
            conditional.Environment.Values.Any(value => ContainsAnyTypeParameterIdentityCore(value, matchesLocal, active, depth + 1));
    }

    private static bool ContainsAnyTypeParameterIdentityInSignature(
        IReadOnlyList<TypeParameterType> localTypeParameters,
        IReadOnlyList<ParameterType> parameters,
        TsType resultType,
        TsType? assertedType,
        Func<object, bool> matchesIdentity,
        HashSet<TsType> active,
        int depth)
    {
        var localIdentities = localTypeParameters.Count == 0
            ? null
            : new HashSet<object>(localTypeParameters.Select(static parameter => parameter.Identity), ReferenceEqualityComparer.Instance);
        Func<object, bool> matchesLocal = localIdentities is null
            ? matchesIdentity
            : identity => !localIdentities.Contains(identity) && matchesIdentity(identity);
        return localTypeParameters.Any(parameter =>
                parameter.Constraint is not null &&
                ContainsAnyTypeParameterIdentityCore(parameter.Constraint, matchesLocal, active, depth + 1)) ||
            ContainsAnyTypeParameterIdentityCore(resultType, matchesLocal, active, depth + 1) ||
            parameters.Any(parameter => ContainsAnyTypeParameterIdentityCore(parameter.Type, matchesLocal, active, depth + 1)) ||
            assertedType is not null && ContainsAnyTypeParameterIdentityCore(assertedType, matchesLocal, active, depth + 1);
    }

    private static (IReadOnlyList<ParameterType> Parameters, IReadOnlyList<TypeParameterType> TypeParameters, TsType ReturnType)? FindContextualSignature(TsType rawCallee, bool isNew)
    {
        var callee = TypeRelations.Materialize(rawCallee);
        switch (callee)
        {
            case FunctionType function when !isNew:
                return (function.Parameters, function.TypeParameters, function.ReturnType);
            case ConstructorType constructor when isNew:
                return (constructor.Parameters, constructor.TypeParameters, constructor.InstanceType);
            case ObjectType callableObject when !isNew && callableObject.CallSignatures.Count == 1:
                var call = callableObject.CallSignatures[0];
                return (GetContextualObjectParameters(callableObject, call.Parameters), call.TypeParameters, call.ReturnType);
            case ObjectType constructableObject when isNew && constructableObject.ConstructSignatures.Count == 1:
                var construct = constructableObject.ConstructSignatures[0];
                return (construct.Parameters, construct.TypeParameters, construct.InstanceType);
            case UnionType union:
                var candidates = new List<(IReadOnlyList<ParameterType> Parameters, IReadOnlyList<TypeParameterType> TypeParameters, TsType ReturnType)>();
                foreach (var member in union.Types)
                {
                    var candidate = FindContextualSignature(member, isNew);
                    if (candidate is null)
                    {
                        continue;
                    }

                    candidates.Add(candidate.Value);
                }

                if (candidates.Count == 0)
                {
                    return null;
                }

                if (candidates.Count == 1)
                {
                    return candidates[0];
                }

                // Conditional return types often form unions of overload-like callbacks of
                // different arity, such as `(b, f) => ... | (fa) => ...`. A target whose arity
                // uniquely identifies the widest candidate can still provide a clean context.
                var widest = candidates.Max(static candidate => candidate.Parameters.Count);
                var widestCandidates = candidates.Where(candidate => candidate.Parameters.Count == widest).ToArray();
                if (widestCandidates.Length == 1 &&
                    candidates.Any(candidate => candidate.Parameters.Count < widest))
                {
                    return widestCandidates[0];
                }

                var first = candidates[0];
                if (candidates.All(candidate => ParametersEquivalent(first.Parameters, candidate.Parameters)))
                {
                    return first;
                }

                if (TryMergeUnionContextualSignatures(candidates, out var merged))
                {
                    return merged;
                }

                return null;
            default:
                return null;
        }
    }

    private static bool TryMergeUnionContextualSignatures(
        IReadOnlyList<(IReadOnlyList<ParameterType> Parameters, IReadOnlyList<TypeParameterType> TypeParameters, TsType ReturnType)> candidates,
        out (IReadOnlyList<ParameterType> Parameters, IReadOnlyList<TypeParameterType> TypeParameters, TsType ReturnType) merged)
    {
        merged = default;
        if (candidates.Count < 2)
        {
            return false;
        }

        var first = candidates[0];
        var parameters = new List<ParameterType>(first.Parameters.Count);
        for (var i = 0; i < first.Parameters.Count; i++)
        {
            var parameter = first.Parameters[i];
            var mergedType = parameter.Type;
            for (var candidateIndex = 1; candidateIndex < candidates.Count; candidateIndex++)
            {
                var candidate = candidates[candidateIndex];
                if (candidate.Parameters.Count != first.Parameters.Count)
                {
                    return false;
                }

                var other = candidate.Parameters[i];
                if (other.IsOptional != parameter.IsOptional ||
                    other.IsRest != parameter.IsRest ||
                    !TryMergeUnionContextualType(mergedType, other.Type, out mergedType, depth: 0))
                {
                    return false;
                }
            }

            parameters.Add(parameter with { Type = mergedType });
        }

        merged = (parameters, first.TypeParameters, first.ReturnType);
        return true;
    }

    private static bool TryMergeUnionContextualType(
        TsType rawLeft,
        TsType rawRight,
        out TsType merged,
        int depth)
    {
        if (depth > 16)
        {
            merged = PrimitiveType.Any;
            return false;
        }

        var left = TypeRelations.Materialize(rawLeft);
        var right = TypeRelations.Materialize(rawRight);
        if (left is UnionType { Types.Count: 1 } leftSingleton)
        {
            left = TypeRelations.Materialize(leftSingleton.Types[0]);
        }

        if (right is UnionType { Types.Count: 1 } rightSingleton)
        {
            right = TypeRelations.Materialize(rightSingleton.Types[0]);
        }

        if (AreKnownIdentical(left, right))
        {
            merged = left;
            return true;
        }

        if (left is PrimitiveType { IsAny: true } && right is PrimitiveType { DisplayName: "unknown" })
        {
            merged = right;
            return true;
        }

        if (right is PrimitiveType { IsAny: true } && left is PrimitiveType { DisplayName: "unknown" })
        {
            merged = left;
            return true;
        }

        if (left is ArrayType leftArray &&
            right is ArrayType rightArray &&
            leftArray.IsReadonly == rightArray.IsReadonly &&
            TryMergeUnionContextualType(leftArray.ElementType, rightArray.ElementType, out var mergedElement, depth + 1))
        {
            merged = new ArrayType(mergedElement, leftArray.IsReadonly);
            return true;
        }

        if (left is UnionType leftUnion && right is UnionType rightUnion)
        {
            var leftHasNull = leftUnion.Types.Any(static member => member is PrimitiveType { DisplayName: "null" });
            var rightHasNull = rightUnion.Types.Any(static member => member is PrimitiveType { DisplayName: "null" });
            var leftHasUndefined = leftUnion.Types.Any(static member => member is PrimitiveType { DisplayName: "undefined" });
            var rightHasUndefined = rightUnion.Types.Any(static member => member is PrimitiveType { DisplayName: "undefined" });
            if (leftHasNull != rightHasNull || leftHasUndefined != rightHasUndefined)
            {
                merged = PrimitiveType.Any;
                return false;
            }

            var leftMembers = leftUnion.Types
                .Where(static member => member is not PrimitiveType { DisplayName: "null" or "undefined" })
                .ToArray();
            var rightMembers = rightUnion.Types
                .Where(static member => member is not PrimitiveType { DisplayName: "null" or "undefined" })
                .ToArray();
            if (leftMembers.Length != rightMembers.Length)
            {
                merged = PrimitiveType.Any;
                return false;
            }

            var mergedMembers = new List<TsType>(leftMembers.Length + 2);
            for (var i = 0; i < leftMembers.Length; i++)
            {
                if (!TryMergeUnionContextualType(leftMembers[i], rightMembers[i], out var member, depth + 1))
                {
                    merged = PrimitiveType.Any;
                    return false;
                }

                mergedMembers.Add(member);
            }

            if (leftHasNull)
            {
                mergedMembers.Add(PrimitiveType.Null);
            }

            if (leftHasUndefined)
            {
                mergedMembers.Add(PrimitiveType.Undefined);
            }

            merged = CreateCollapsedUnion(mergedMembers);
            return true;
        }

        if (left is FunctionType leftFunction &&
            right is FunctionType rightFunction &&
            leftFunction.TypeParameters.Count == 0 &&
            rightFunction.TypeParameters.Count == 0 &&
            leftFunction.Parameters.Count == rightFunction.Parameters.Count)
        {
            var mergedParameters = new List<ParameterType>(leftFunction.Parameters.Count);
            for (var i = 0; i < leftFunction.Parameters.Count; i++)
            {
                var leftParameter = leftFunction.Parameters[i];
                var rightParameter = rightFunction.Parameters[i];
                if (leftParameter.IsOptional != rightParameter.IsOptional ||
                    leftParameter.IsRest != rightParameter.IsRest)
                {
                    merged = PrimitiveType.Any;
                    return false;
                }

                if (!TryMergeUnionContextualType(leftParameter.Type, rightParameter.Type, out var mergedParameterType, depth + 1))
                {
                    // A callback passed to a union of call signatures must accept values from
                    // every constituent, so differing callback parameter types widen to a union
                    // (for example Array<string>.some | ReadonlyArray<number>.some yields
                    // value: string | number). The any/unknown pair keeps its special case above.
                    var materializedLeft = TypeRelations.Materialize(leftParameter.Type);
                    var materializedRight = TypeRelations.Materialize(rightParameter.Type);
                    mergedParameterType = CreateCollapsedUnion([materializedLeft, materializedRight]);
                }

                mergedParameters.Add(leftParameter with { Type = mergedParameterType });
            }

            merged = new FunctionType(
                mergedParameters,
                leftFunction.ReturnType,
                leftFunction.Name,
                typeParameters: leftFunction.TypeParameters,
                typePredicate: leftFunction.TypePredicate);
            return true;
        }

        merged = PrimitiveType.Any;
        return false;
    }

    private static bool ParametersEquivalent(
        IReadOnlyList<ParameterType> left,
        IReadOnlyList<ParameterType> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (left[i].IsOptional != right[i].IsOptional ||
                left[i].IsRest != right[i].IsRest ||
                !AreKnownIdentical(left[i].Type, right[i].Type))
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<ParameterType> GetContextualObjectParameters(
        ObjectType callableObject,
        IReadOnlyList<ParameterType> parameters)
    {
        if (parameters.Count != 1 || callableObject.TypeArguments is not { Count: 1 } typeArguments)
        {
            return parameters;
        }

        var parameterType = TypeRelations.Materialize(parameters[0].Type);
        if (parameterType is not UnionType union ||
            union.Types.Count == 0 ||
            !union.Types.All(static member => TypeRelations.Materialize(member) is MappedType or ConditionalType))
        {
            return parameters;
        }

        var fallback = TypeRelations.MaterializeFresh(typeArguments.Values.First());
        fallback = TypeRelations.Materialize(fallback);
        IReadOnlyList<TsType> fallbackMembers = fallback is UnionType fallbackUnion ? fallbackUnion.Types : [fallback];
        if (fallbackMembers.Count == 0 ||
            fallbackMembers.Any(static member =>
            {
                var materialized = TypeRelations.Materialize(member);
                return materialized is (PrimitiveType { IsAny: true } or ErrorType) || materialized is not ObjectType;
            }))
        {
            return parameters;
        }

        var openRecord = new ObjectType(null, indexValueType: PrimitiveType.Unknown);
        var openMembers = fallbackMembers
            .Select(member => (TsType)new IntersectionType([TypeRelations.Materialize(member), openRecord]))
            .ToArray();
        var openFallback = openMembers.Length == 1 ? openMembers[0] : new UnionType(openMembers);
        return [parameters[0] with { Type = openFallback }];
    }

    private static TextSpan GetCallErrorSpan(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression is PropertyAccessExpressionSyntax access ? access.Name.Span : expression.Span;
    }

    private static string FormatConstructOnlyTypeName(ConstructorType constructor)
    {
        if (constructor.Name is not null)
        {
            return $"typeof {constructor.Name}";
        }

        var typeParameters = constructor.TypeParameters.Count == 0
            ? string.Empty
            : $"<{string.Join(", ", constructor.TypeParameters.Select(static parameter =>
                parameter.Constraint is null ? parameter.Name : $"{parameter.Name} extends {parameter.Constraint.DisplayName}"))}>";
        var parameters = string.Join(", ", constructor.Parameters.Select(static parameter =>
            $"{parameter.Name}{(parameter.IsOptional ? "?" : string.Empty)}: {parameter.Type.DisplayName}"));
        return $"new {typeParameters}({parameters}) => {constructor.InstanceType.DisplayName}";
    }

    private void CheckBindingPatternExpressions(NameSyntax name)
    {
        switch (name)
        {
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    if (element.PropertyName is ComputedPropertyNameSyntax computed)
                    {
                        _ = EvaluateBindingComputedPropertyName(computed);
                    }

                    if (element.Initializer is { } initializer)
                    {
                        CheckExpression(initializer);
                    }

                    if (element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                    {
                        CheckBindingPatternExpressions(element.Name);
                    }
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (element.Initializer is { } initializer)
                    {
                        CheckExpression(initializer);
                    }

                    if (element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                    {
                        CheckBindingPatternExpressions(element.Name);
                    }
                }

                break;
        }
    }

    private bool IsImportedCallee(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            return symbol is ImportedValueSymbol;
        }

        if (expression is PropertyAccessExpressionSyntax access &&
            access.Expression is IdentifierExpressionSyntax namespaceIdentifier &&
            TryLookupValueIncludingGlobals(namespaceIdentifier.Value, out var namespaceSymbol))
        {
            return namespaceSymbol is NamespaceValueSymbol { Target: not null };
        }

        return false;
    }

    private TsType CheckInvocation(
        TsType callee,
        TextSpan callSpan,
        TextSpan calleeSpan,
        IReadOnlyList<ExpressionSyntax> argumentExpressions,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        int mismatchCode,
        bool isNew,
        TsType? contextualReturnType = null)
    {
        callee = ResolveOverloadCallTarget(callee);
        var originalCallee = callee;
        var isTypeParameterCallee = callee is TypeParameterType;
        if (callee is TypeParameterType typeParameterCallee)
        {
            callee = GetApparentTypeOfTypeParameter(typeParameterCallee);
        }

        if (isTypeParameterCallee &&
            !isNew &&
            callee is PrimitiveType { IsAny: false, DisplayName: "unknown" } unknownCallee)
        {
            Report(
                calleeSpan,
                2349,
                $"This expression is not callable.\n  Type '{unknownCallee.DisplayName}' has no call signatures.");
            return ErrorType.Instance;
        }

        switch (callee)
        {
            case ErrorType:
                return ErrorType.Instance;
            case PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" }:
                return PrimitiveType.Any;
            case FunctionType function when !isNew:
                return InvokeFunction(function, callSpan, calleeSpan, argumentExpressions, argumentTypes, explicitTypeArguments, inferredTypeArguments, mismatchCode);
            case ConstructorType constructor:
                if (isNew)
                {
                    return InvokeConstructor(constructor, callSpan, calleeSpan, argumentExpressions, argumentTypes, explicitTypeArguments, inferredTypeArguments, mismatchCode);
                }

                Report(calleeSpan, 2348, DiagnosticMessages.Format(2348, FormatConstructOnlyTypeName(constructor)));
                return ErrorType.Instance;
            case ObjectType objectType:
                if (!isNew && objectType.CallSignatures.Count > 0)
                {
                    return InvokeOverloads(
                        objectType.CallSignatures,
                        callSpan,
                        calleeSpan,
                        argumentExpressions,
                        argumentTypes,
                        explicitTypeArguments,
                        inferredTypeArguments,
                        mismatchCode,
                        contextualReturnType);
                }

                if (isNew && objectType.ConstructSignatures.Count > 0)
                {
                    return InvokeConstructOverloads(objectType.ConstructSignatures, callSpan, calleeSpan, argumentExpressions, argumentTypes, explicitTypeArguments, inferredTypeArguments, mismatchCode);
                }

                if (!isNew && objectType.ConstructSignatures.Count > 0)
                {
                    var displayName = objectType.Name ?? FormatConstructOnlyTypeName(objectType.ConstructSignatures[0]);
                    Report(calleeSpan, 2348, DiagnosticMessages.Format(2348, displayName));
                    return ErrorType.Instance;
                }

                if (isTypeParameterCallee && !isNew)
                {
                    if (IsUntypedFunctionCall(originalCallee, objectType))
                    {
                        return PrimitiveType.Any;
                    }

                    Report(
                        calleeSpan,
                        2349,
                        $"This expression is not callable.\n  Type '{objectType.DisplayName}' has no call signatures.");
                    return ErrorType.Instance;
                }

                return PrimitiveType.Any;
            case UnionType union:
                if (union.Types.Any(static member => ContainsAnyType(member)))
                {
                    return PrimitiveType.Any;
                }

                var callables = union.Types
                    .Where(type => type is FunctionType || type is ObjectType { CallSignatures.Count: > 0 })
                    .ToArray();
                if (callables.Length == 0)
                {
                    if (isTypeParameterCallee && !isNew)
                    {
                        Report(
                            calleeSpan,
                            2349,
                            $"This expression is not callable.\n  No constituent of type '{union.DisplayName}' is callable.");
                        return ErrorType.Instance;
                    }

                    return PrimitiveType.Any;
                }

                if (callables.Length == 1)
                {
                    return CheckInvocation(callables[0], callSpan, calleeSpan, argumentExpressions, argumentTypes, explicitTypeArguments, inferredTypeArguments, mismatchCode, isNew, contextualReturnType);
                }

                return new UnionType(callables.Select(type => CheckInvocation(type, callSpan, calleeSpan, argumentExpressions, argumentTypes, explicitTypeArguments, inferredTypeArguments, mismatchCode, isNew, contextualReturnType)));
            default:
                if (isTypeParameterCallee && !isNew && !HasCallSignatures(callee))
                {
                    if (IsUntypedFunctionCall(originalCallee, callee))
                    {
                        return PrimitiveType.Any;
                    }

                    Report(
                        calleeSpan,
                        2349,
                        $"This expression is not callable.\n  Type '{callee.DisplayName}' has no call signatures.");
                    return ErrorType.Instance;
                }

                return PrimitiveType.Any;
        }
    }

    private bool IsUntypedFunctionCall(TsType funcType, TsType apparentFuncType)
    {
        // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go
        // isUntypedFunctionCall. A type parameter constrained to (or assignable to) the global
        // Function interface, with no apparent call or construct signatures, is callable through
        // the untyped Function call rule and yields any.
        var type = TypeRelations.Materialize(apparentFuncType);
        if (type is UnionType || type.IsNever || HasCallOrConstructSignatures(type))
        {
            return false;
        }

        if (_libraries is null || !_libraries.TryGetType("Function", out var functionSymbol))
        {
            return false;
        }

        return TypeRelations.IsAssignableTo(
            TypeRelations.Materialize(funcType),
            TypeRelations.Materialize(functionSymbol.Type));
    }

    private static bool HasCallOrConstructSignatures(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return true;
        }

        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            FunctionType or ConstructorType => true,
            ObjectType obj => obj.CallSignatures.Count > 0 || obj.ConstructSignatures.Count > 0,
            IntersectionType intersection => intersection.Types.Any(member =>
                HasCallOrConstructSignatures(member, depth + 1)),
            _ => false,
        };
    }

    private static bool HasCallSignatures(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return true;
        }

        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            FunctionType => true,
            ObjectType obj => obj.CallSignatures.Count > 0,
            IntersectionType intersection => intersection.Types.Any(member =>
                HasCallSignatures(member, depth + 1)),
            _ => false,
        };
    }

    private TsType InvokeFunction(
        FunctionType function,
        TextSpan callSpan,
        TextSpan calleeSpan,
        IReadOnlyList<ExpressionSyntax> argumentExpressions,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        int mismatchCode)
    {
        if (TryInvokeTupleRestFunction(function, argumentTypes, explicitTypeArguments, inferredTypeArguments, out var tupleRestReturnType))
        {
            return tupleRestReturnType;
        }

        var parameters = function.Parameters;
        var returnType = function.ReturnType;
        if (function.TypeParameters.Count > 0)
        {
            var mapping = BindGenericParameters(function.TypeParameters, explicitTypeArguments, parameters, argumentTypes, inferredTypeArguments);
            parameters = parameters.Select(parameter => parameter with
            {
                Type = NormalizeRestTupleFunctionType(TypeRelations.Materialize(TypeRelations.Substitute(parameter.Type, mapping))),
            }).ToArray();
            var returnMapping = mapping;
            if (FunctionReturnMetadataStore.Table.TryGetValue(function, out var returnMetadata))
            {
                var adjusted = new Dictionary<object, TsType>(mapping, ReferenceEqualityComparer.Instance);
                var changed = false;
                foreach (var identity in returnMetadata.ParameterIdentities)
                {
                    if (!adjusted.TryGetValue(identity, out var mapped))
                    {
                        continue;
                    }

                    var nonNullish = RemoveNullish(mapped);
                    if (!ReferenceEquals(nonNullish, mapped))
                    {
                        adjusted[identity] = nonNullish;
                        changed = true;
                    }
                }

                if (changed)
                {
                    returnMapping = adjusted;
                }
            }

            returnType = SubstituteFunctionResultType(returnType, returnMapping);
        }

        var argumentsMatched = CheckArguments(parameters, argumentTypes, argumentExpressions, callSpan, calleeSpan, mismatchCode);
        if (!argumentsMatched &&
            function.TypeParameters.Count > 0 &&
            explicitTypeArguments.Count == 0 &&
            InferFallbackTypeArguments(function, argumentExpressions, argumentTypes) is { } fallbackMapping)
        {
            // Provenance: pinned typescript-go getCandidateForOverloadFailure ->
            // inferSignatureInstantiationForOverloadFailure. A failed generic call reports
            // diagnostics against the inferred candidate, while its expression type comes
            // from a re-inference that skips context-sensitive and generic-function arguments.
            returnType = SubstituteFunctionResultType(function.ReturnType, fallbackMapping);
        }

        return returnType;
    }

    private static bool TryInvokeTupleRestFunction(
        FunctionType function,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        out TsType returnType)
    {
        returnType = PrimitiveType.Any;
        if (function.Parameters.Count != 1 || !function.Parameters[0].IsRest)
        {
            return false;
        }

        var restType = TypeRelations.Materialize(function.Parameters[0].Type);
        TupleType[] candidates;
        if (restType is TupleType tuple)
        {
            candidates = [tuple];
        }
        else if (restType is UnionType union)
        {
            var tuples = new List<TupleType>();
            foreach (var member in union.Types)
            {
                if (TypeRelations.Materialize(member) is TupleType memberTuple)
                {
                    tuples.Add(memberTuple);
                }
            }

            candidates = tuples.ToArray();
        }
        else
        {
            return false;
        }

        if (candidates.Length == 0)
        {
            return false;
        }

        foreach (var candidate in candidates)
        {
            if (argumentTypes.Count != candidate.ElementTypes.Count)
            {
                continue;
            }

            var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
            if (inferredTypeArguments is not null)
            {
                foreach (var typeParameter in function.TypeParameters)
                {
                    if (inferredTypeArguments.TryGetValue(typeParameter.Identity, out var inferred))
                    {
                        mapping[typeParameter.Identity] = inferred;
                    }
                }
            }

            for (var i = 0; i < function.TypeParameters.Count && i < explicitTypeArguments.Count; i++)
            {
                mapping[function.TypeParameters[i].Identity] = explicitTypeArguments[i];
            }

            for (var i = 0; i < argumentTypes.Count; i++)
            {
                InferTypeArguments(candidate.ElementTypes[i], argumentTypes[i], mapping, function.TypeParameters);
            }

            foreach (var typeParameter in function.TypeParameters)
            {
                if (!mapping.ContainsKey(typeParameter.Identity))
                {
                    mapping[typeParameter.Identity] = GetMissingTypeArgument(typeParameter, mapping);
                }
            }

            var matches = true;
            for (var i = 0; i < argumentTypes.Count; i++)
            {
                var target = TypeRelations.Materialize(TypeRelations.Substitute(candidate.ElementTypes[i], mapping));
                if (!IsAssignableToConsideringUnconstrainedTypeParameter(argumentTypes[i], target))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                returnType = SubstituteFunctionResultType(function.ReturnType, mapping);
                return true;
            }
        }

        return false;
    }

    private TsType InvokeConstructor(
        ConstructorType constructor,
        TextSpan callSpan,
        TextSpan calleeSpan,
        IReadOnlyList<ExpressionSyntax> argumentExpressions,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        int mismatchCode,
        TsType? contextualType = null)
    {
        var parameters = constructor.Parameters;
        var instanceType = constructor.InstanceType;
        if (constructor.TypeParameters.Count > 0)
        {
            var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
            foreach (var pair in BindGenericParameters(
                constructor.TypeParameters,
                explicitTypeArguments,
                parameters,
                argumentTypes,
                inferredTypeArguments,
                completeUnmapped: false))
            {
                mapping[pair.Key] = pair.Value;
            }

            if (contextualType is not null)
            {
                // Provenance: upstream inferTypeArguments (internal/checker/checker.go)
                // infers contextual instance types with InferencePriorityReturnType.
                InferTypeArguments(
                    instanceType,
                    contextualType,
                    mapping,
                    constructor.TypeParameters,
                    preserveGenericFunctionParameters: true,
                    priority: InferencePriority.ReturnType);
            }

            CompleteGenericMapping(mapping, constructor.TypeParameters);
            parameters = parameters.Select(parameter => parameter with
            {
                Type = TypeRelations.Materialize(TypeRelations.Substitute(parameter.Type, mapping)),
            }).ToArray();
            instanceType = TypeRelations.Materialize(TypeRelations.Substitute(instanceType, mapping));
        }

        CheckArguments(parameters, argumentTypes, argumentExpressions, callSpan, callSpan, mismatchCode, elaborateArrayLiterals: false);
        return instanceType;
    }

    private TsType InvokeOverloads(
        IReadOnlyList<FunctionType> signatures,
        TextSpan callSpan,
        TextSpan calleeSpan,
        IReadOnlyList<ExpressionSyntax> argumentExpressions,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        int mismatchCode,
        TsType? contextualReturnType = null)
    {
        foreach (var signature in signatures)
        {
            if (TryMatchSignature(
                    signature.TypeParameters,
                    signature.Parameters,
                    argumentTypes,
                    explicitTypeArguments,
                    inferredTypeArguments,
                    out var mapping,
                    out var substitutedParameters,
                    signature.ReturnType,
                    contextualReturnType) &&
                ArgumentsAssignable(substitutedParameters, argumentTypes))
            {
                return SubstituteFunctionResultType(signature.ReturnType, mapping);
            }
        }

        if (signatures.Count > 1)
        {
            var last = signatures[^1];
            var failureCandidate = last;
            var compatibleCount = 0;
            if (!HasValidArgumentCount(last.Parameters, argumentTypes.Count))
            {
                (FunctionType Signature, int Score)? bestCompatible = null;
                foreach (var candidate in signatures)
                {
                    if (!HasValidArgumentCount(candidate.Parameters, argumentTypes.Count))
                    {
                        continue;
                    }

                    var score = ScoreOverloadCandidate(candidate.Parameters, argumentExpressions);
                    if (bestCompatible is null || score >= bestCompatible.Value.Score)
                    {
                        bestCompatible = (candidate, score);
                    }
                }

                if (bestCompatible is { } compatible)
                {
                    failureCandidate = compatible.Signature;
                    compatibleCount = signatures.Count(candidate => HasValidArgumentCount(candidate.Parameters, argumentTypes.Count));
                }
            }

            if (!ReferenceEquals(failureCandidate, last) && compatibleCount == 1)
            {
                return InvokeFunction(failureCandidate, callSpan, calleeSpan, argumentExpressions, argumentTypes, explicitTypeArguments, inferredTypeArguments, mismatchCode);
            }

            if (TryMatchSignature(failureCandidate.TypeParameters, failureCandidate.Parameters, argumentTypes, explicitTypeArguments, inferredTypeArguments, out var mapping, out var substitutedParameters))
            {
                var returnType = SubstituteFunctionResultType(failureCandidate.ReturnType, mapping);
                ReportLastOverloadFailure(substitutedParameters, argumentTypes, argumentExpressions);
                return returnType;
            }
        }

        return InvokeFunction(signatures[^1], callSpan, calleeSpan, argumentExpressions, argumentTypes, explicitTypeArguments, inferredTypeArguments, mismatchCode);
    }

    private void ReportLastOverloadFailure(
        IReadOnlyList<ParameterType> parameters,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<ExpressionSyntax> argumentExpressions)
    {
        var hasRest = parameters.LastOrDefault()?.IsRest == true;
        var restParameterIndex = hasRest ? parameters.Count - 1 : -1;
        for (var i = 0; i < argumentTypes.Count; i++)
        {
            var parameter = i < parameters.Count ? parameters[i] : hasRest ? parameters[^1] : null;
            if (parameter is null)
            {
                return;
            }

            TsType target = parameter.Type;
            if (parameter.IsRest)
            {
                if (IsTupleRestParameter(parameter.Type))
                {
                    var tupleTarget = TryGetRestTupleElementType(parameter.Type, i - restParameterIndex);
                    if (tupleTarget is null)
                    {
                        return;
                    }

                    target = tupleTarget;
                }
                else if (TypeRelations.Materialize(parameter.Type) is ArrayType array)
                {
                    target = array.ElementType;
                }
            }

            target = TypeRelations.Materialize(target);
            var acceptsOptionalUndefined = AcceptsOptionalUndefinedArgument(parameter, argumentTypes[i], target);
            if (acceptsOptionalUndefined ||
                IsAssignableToConsideringUnconstrainedTypeParameter(argumentTypes[i], target) ||
                AreKnownIdentical(argumentTypes[i], target) ||
                IsGenericFunctionAssignableToTarget(argumentTypes[i], target))
            {
                continue;
            }

            if (TypeRelations.TryCheckAssignable(argumentTypes[i], target, out var failure))
            {
                continue;
            }

            var displayedSource = argumentTypes[i] is LiteralType && !ShouldPreserveLiteral(target)
                ? WidenType(argumentTypes[i])
                : GetFreshLiteralRelationDisplayType(argumentTypes[i], target, argumentExpressions[i]);
            var relationFailure = failure;
            if (!ReferenceEquals(displayedSource, argumentTypes[i]) &&
                !TypeRelations.TryCheckAssignable(displayedSource, target, out var displayFailure))
            {
                relationFailure = displayFailure;
            }

            var inner = DiagnosticMessages.Format(2345, displayedSource.DisplayName, target.DisplayName);
            if (relationFailure.Chain.Count > 0)
            {
                inner += "\n" + string.Join("\n", relationFailure.Chain);
            }

            var indented = string.Join("\n", inner.Split('\n').Select(static line => "    " + line));
            var message = DiagnosticMessages.Format(2769) +
                "\n  " + DiagnosticMessages.Format(2770) +
                "\n" + indented;
            Report(argumentExpressions[i].Span, 2769, message);
            return;
        }
    }

    private void ReportSingleOverloadFailure(
        IReadOnlyList<ParameterType> parameters,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<ExpressionSyntax> argumentExpressions,
        int mismatchCode)
    {
        var hasRest = parameters.LastOrDefault()?.IsRest == true;
        var restParameterIndex = hasRest ? parameters.Count - 1 : -1;
        for (var i = 0; i < argumentTypes.Count; i++)
        {
            var parameter = i < parameters.Count ? parameters[i] : hasRest ? parameters[^1] : null;
            if (parameter is null)
            {
                return;
            }

            TsType target = parameter.Type;
            if (parameter.IsRest)
            {
                if (IsTupleRestParameter(parameter.Type))
                {
                    var tupleTarget = TryGetRestTupleElementType(parameter.Type, i - restParameterIndex);
                    if (tupleTarget is null)
                    {
                        return;
                    }

                    target = tupleTarget;
                }
                else if (TypeRelations.Materialize(parameter.Type) is ArrayType array)
                {
                    target = array.ElementType;
                }
            }

            target = TypeRelations.Materialize(target);
            if (AcceptsOptionalUndefinedArgument(parameter, argumentTypes[i], target) ||
                IsAssignableToConsideringUnconstrainedTypeParameter(argumentTypes[i], target) ||
                AreKnownIdentical(argumentTypes[i], target) ||
                IsGenericFunctionAssignableToTarget(argumentTypes[i], target) ||
                TypeRelations.TryCheckAssignable(argumentTypes[i], target, out _))
            {
                continue;
            }

            ReportArgumentFailure(
                argumentTypes[i],
                target,
                argumentExpressions[i].Span,
                mismatchCode,
                argumentExpressions[i]);
            return;
        }
    }

    private readonly record struct ConstructOverloadResolution(
        ConstructorType Signature,
        IReadOnlyDictionary<object, TsType>? Mapping,
        IReadOnlyList<ParameterType>? MatchedParameters,
        TsType InstanceType);

    private static TsType SubstituteConstructInstance(
        ConstructorType signature,
        IReadOnlyDictionary<object, TsType>? mapping)
    {
        return mapping is null
            ? NormalizeRestTupleFunctionType(TypeRelations.Materialize(signature.InstanceType))
            : NormalizeRestTupleFunctionType(TypeRelations.Materialize(TypeRelations.Substitute(signature.InstanceType, mapping)));
    }

    private static IReadOnlyList<ParameterType> SubstituteConstructParameters(
        IReadOnlyList<ParameterType> parameters,
        IReadOnlyDictionary<object, TsType>? mapping)
    {
        if (mapping is null)
        {
            return parameters;
        }

        return parameters.Select(parameter => parameter with
        {
            Type = parameter.IsRest
                ? TypeRelations.Materialize(TypeRelations.Substitute(parameter.Type, mapping))
                : NormalizeRestTupleFunctionType(TypeRelations.Materialize(TypeRelations.Substitute(parameter.Type, mapping))),
        }).ToArray();
    }

    private static IReadOnlyList<ConstructorType> OrderConstructSignaturesForOverloadResolution(
        IReadOnlyList<ConstructorType> signatures)
    {
        if (signatures.Count <= 1)
        {
            return signatures;
        }

        List<ConstructorType>? specialized = null;
        List<ConstructorType>? regular = null;
        foreach (var signature in signatures)
        {
            var hasLiteralParameter = false;
            foreach (var parameter in signature.Parameters)
            {
                if (TypeRelations.Materialize(parameter.Type) is LiteralType)
                {
                    hasLiteralParameter = true;
                    break;
                }
            }

            if (hasLiteralParameter)
            {
                (specialized ??= []).Add(signature);
            }
            else
            {
                (regular ??= []).Add(signature);
            }
        }

        if (specialized is null || specialized.Count == 0)
        {
            return signatures;
        }

        return [.. specialized, .. (regular ?? [])];
    }

    private IReadOnlyDictionary<object, TsType>? InferConstructTypeArgumentsForFailure(
        ConstructorType signature,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        TsType? contextualType)
    {
        if (signature.TypeParameters.Count == 0)
        {
            return null;
        }

        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        foreach (var pair in BindGenericParameters(
            signature.TypeParameters,
            explicitTypeArguments,
            signature.Parameters,
            argumentTypes,
            inferredTypeArguments,
            completeUnmapped: false))
        {
            mapping[pair.Key] = pair.Value;
        }

        if (contextualType is not null)
        {
            // Provenance: upstream inferTypeArguments (internal/checker/checker.go)
            // infers contextual instance types with InferencePriorityReturnType.
            InferTypeArguments(
                signature.InstanceType,
                contextualType,
                mapping,
                signature.TypeParameters,
                preserveGenericFunctionParameters: true,
                priority: InferencePriority.ReturnType);
        }

        CompleteGenericMapping(mapping, signature.TypeParameters);
        return mapping;
    }

    private void ReportConstructOverloadArityFailure(
        IReadOnlyList<ConstructorType> signatures,
        IReadOnlyList<ExpressionSyntax> argumentExpressions,
        TextSpan callSpan,
        int argumentCount)
    {
        var minCount = int.MaxValue;
        var maxCount = int.MinValue;
        var maxBelow = int.MinValue;
        var minAbove = int.MaxValue;
        var hasRestParameter = false;
        foreach (var signature in signatures)
        {
            var arity = GetParameterArityRange(signature.Parameters);
            minCount = Math.Min(minCount, arity.Minimum);
            maxCount = Math.Max(maxCount, arity.Maximum);
            hasRestParameter |= arity.HasRest;
            if (arity.Minimum < argumentCount && arity.Minimum > maxBelow)
            {
                maxBelow = arity.Minimum;
            }

            if (argumentCount < arity.Maximum && arity.Maximum < minAbove)
            {
                minAbove = arity.Maximum;
            }
        }

        if (minCount < argumentCount && argumentCount < maxCount)
        {
            Report(
                callSpan,
                2575,
                DiagnosticMessages.Format(2575, argumentCount, maxBelow, minAbove));
            return;
        }

        if (argumentCount < minCount && hasRestParameter)
        {
            Report(callSpan, 2555, DiagnosticMessages.Format(2555, minCount, argumentCount));
            return;
        }

        var parameterRange = hasRestParameter
            ? minCount.ToString()
            : minCount < maxCount
                ? $"{minCount}-{maxCount}"
                : minCount.ToString();
        var span = !hasRestParameter && argumentCount > maxCount && maxCount < argumentExpressions.Count
            ? argumentExpressions[maxCount].Span
            : callSpan;
        Report(span, 2554, DiagnosticMessages.Format(2554, parameterRange, argumentCount));
    }

    private static int GetLongestConstructCandidateIndex(
        IReadOnlyList<ConstructorType> signatures,
        int argumentCount)
    {
        var maxParameterCount = -1;
        var maxIndex = -1;
        for (var i = 0; i < signatures.Count; i++)
        {
            var arity = GetParameterArityRange(signatures[i].Parameters);
            if (arity.HasRest || arity.Maximum >= argumentCount)
            {
                return i;
            }

            if (arity.Maximum > maxParameterCount)
            {
                maxParameterCount = arity.Maximum;
                maxIndex = i;
            }
        }

        return maxIndex >= 0 ? maxIndex : signatures.Count - 1;
    }

    private ConstructOverloadResolution ResolveConstructOverload(
        IReadOnlyList<ConstructorType> signatures,
        TextSpan callSpan,
        TextSpan calleeSpan,
        IReadOnlyList<ExpressionSyntax> argumentExpressions,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        int mismatchCode,
        TsType? contextualType)
    {
        signatures = OrderConstructSignaturesForOverloadResolution(signatures);
        ConstructorType? lastArgumentFailure = null;
        IReadOnlyDictionary<object, TsType>? lastArgumentMapping = null;
        IReadOnlyList<ParameterType>? lastArgumentParameters = null;
        var argumentFailureCount = 0;

        foreach (var signature in signatures)
        {
            if (!HasValidArgumentCount(signature.Parameters, argumentTypes.Count))
            {
                continue;
            }

            if (!TryMatchSignature(
                    signature.TypeParameters,
                    signature.Parameters,
                    argumentTypes,
                    explicitTypeArguments,
                    inferredTypeArguments,
                    out var mapping,
                    out var substitutedParameters,
                    signature.InstanceType,
                    contextualType))
            {
                continue;
            }

            if (ArgumentsAssignable(substitutedParameters, argumentTypes))
            {
                return new ConstructOverloadResolution(
                    signature,
                    mapping,
                    substitutedParameters,
                    SubstituteConstructInstance(signature, mapping));
            }

            argumentFailureCount++;
            lastArgumentFailure = signature;
            lastArgumentMapping = mapping;
            lastArgumentParameters = substitutedParameters;
        }

        if (lastArgumentFailure is not null && lastArgumentParameters is not null)
        {
            if (argumentFailureCount == 1)
            {
                ReportSingleOverloadFailure(
                    lastArgumentParameters,
                    argumentTypes,
                    argumentExpressions,
                    mismatchCode);
            }
            else
            {
                ReportLastOverloadFailure(
                    lastArgumentParameters,
                    argumentTypes,
                    argumentExpressions);
            }

            return new ConstructOverloadResolution(
                lastArgumentFailure,
                lastArgumentMapping,
                MatchedParameters: null,
                SubstituteConstructInstance(lastArgumentFailure, lastArgumentMapping));
        }

        var validArityCandidate = signatures.LastOrDefault(signature =>
            HasValidArgumentCount(signature.Parameters, argumentTypes.Count));
        if (validArityCandidate is not null)
        {
            var mapping = InferConstructTypeArgumentsForFailure(
                validArityCandidate,
                argumentTypes,
                explicitTypeArguments,
                inferredTypeArguments,
                contextualType);
            CheckArguments(
                SubstituteConstructParameters(validArityCandidate.Parameters, mapping),
                argumentTypes,
                argumentExpressions,
                callSpan,
                calleeSpan,
                mismatchCode,
                elaborateArrayLiterals: false);
            return new ConstructOverloadResolution(
                validArityCandidate,
                mapping,
                MatchedParameters: null,
                SubstituteConstructInstance(validArityCandidate, mapping));
        }

        ReportConstructOverloadArityFailure(signatures, argumentExpressions, callSpan, argumentTypes.Count);
        var failureSignature = signatures[GetLongestConstructCandidateIndex(signatures, argumentTypes.Count)];
        var failureMapping = InferConstructTypeArgumentsForFailure(
            failureSignature,
            argumentTypes,
            explicitTypeArguments,
            inferredTypeArguments,
            contextualType);
        return new ConstructOverloadResolution(
            failureSignature,
            failureMapping,
            MatchedParameters: null,
            SubstituteConstructInstance(failureSignature, failureMapping));
    }

    private TsType InvokeConstructOverloads(
        IReadOnlyList<ConstructorType> signatures,
        TextSpan callSpan,
        TextSpan calleeSpan,
        IReadOnlyList<ExpressionSyntax> argumentExpressions,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        int mismatchCode,
        TsType? contextualType = null)
    {
        return ResolveConstructOverload(
            signatures,
            callSpan,
            calleeSpan,
            argumentExpressions,
            argumentTypes,
            explicitTypeArguments,
            inferredTypeArguments,
            mismatchCode,
            contextualType).InstanceType;
    }

    private bool TryMatchSignature(
        IReadOnlyList<TypeParameterType> typeParameters,
        IReadOnlyList<ParameterType> parameters,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments,
        out IReadOnlyDictionary<object, TsType>? mapping,
        out IReadOnlyList<ParameterType> substitutedParameters,
        TsType? resultType = null,
        TsType? contextualType = null)
    {
        if (explicitTypeArguments.Count > typeParameters.Count)
        {
            mapping = null;
            substitutedParameters = parameters;
            return false;
        }

        if (!HasValidArgumentCount(parameters, argumentTypes.Count))
        {
            mapping = null;
            substitutedParameters = parameters;
            return false;
        }

        Dictionary<object, TsType>? boundMapping = null;
        if (typeParameters.Count > 0)
        {
            boundMapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
            foreach (var pair in BindGenericParameters(
                typeParameters,
                explicitTypeArguments,
                parameters,
                argumentTypes,
                inferredTypeArguments,
                completeUnmapped: false))
            {
                boundMapping[pair.Key] = pair.Value;
            }

            if (ExplicitTypeArgumentsViolateConstraints(typeParameters, explicitTypeArguments, boundMapping))
            {
                mapping = null;
                substitutedParameters = parameters;
                return false;
            }

            if (resultType is not null && contextualType is not null)
            {
                // Provenance: upstream inferTypeArguments (internal/checker/checker.go)
                // infers contextual result types with InferencePriorityReturnType.
                var preContextualMapping = new Dictionary<object, TsType>(
                    boundMapping,
                    ReferenceEqualityComparer.Instance);
                InferTypeArguments(
                    resultType,
                    contextualType,
                    boundMapping,
                    typeParameters,
                    preserveGenericFunctionParameters: true,
                    priority: InferencePriority.ReturnType);
                DiscardInvalidContextualReturnTypeArguments(
                    boundMapping,
                    preContextualMapping,
                    typeParameters);
            }

            EnforceInferredTypeParameterConstraints(boundMapping, typeParameters);
            CompleteGenericMapping(boundMapping, typeParameters);
        }

        mapping = boundMapping;
        var mappedParameters = mapping;
        substitutedParameters = mappedParameters is null
            ? parameters
            : parameters.Select(parameter => parameter with
            {
                Type = parameter.IsRest
                    ? TypeRelations.Materialize(TypeRelations.Substitute(parameter.Type, mappedParameters))
                    : NormalizeRestTupleFunctionType(TypeRelations.Materialize(TypeRelations.Substitute(parameter.Type, mappedParameters))),
            }).ToArray();
        return true;
    }

    // Provenance: upstream getInferredType (internal/checker/inference.go) validates an
    // inferred type argument against the type parameter's declared constraint and falls
    // back to the constraint (or default) when the candidate is definitely incompatible.
    // Inference during overload matching may keep an open type-parameter candidate for
    // contextual typing; normalize those candidates with the same constraint fallback so
    // overload applicability checks the instantiated signature instead of accepting a
    // constrained type parameter bound to an incompatible type variable.
    private bool ExplicitTypeArgumentsViolateConstraints(
        IReadOnlyList<TypeParameterType> typeParameters,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyDictionary<object, TsType> mapping)
    {
        var count = Math.Min(typeParameters.Count, explicitTypeArguments.Count);
        for (var i = 0; i < count; i++)
        {
            var typeParameter = typeParameters[i];
            if (typeParameter.ActualConstraint is not { } declaredConstraint ||
                !TypeArgumentViolatesConstraint(
                    explicitTypeArguments[i],
                    declaredConstraint,
                    mapping,
                    requireSimpleContextualConstraint: false))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private void DiscardInvalidContextualReturnTypeArguments(
        Dictionary<object, TsType> provisionalMapping,
        IReadOnlyDictionary<object, TsType> fixedMapping,
        IReadOnlyList<TypeParameterType> typeParameters)
    {
        List<object>? invalid = null;
        foreach (var typeParameter in typeParameters)
        {
            if (fixedMapping.ContainsKey(typeParameter.Identity) ||
                !provisionalMapping.TryGetValue(typeParameter.Identity, out var inferred) ||
                typeParameter.ActualConstraint is not { } declaredConstraint ||
                !TypeArgumentViolatesConstraint(
                    inferred,
                    declaredConstraint,
                    provisionalMapping,
                    requireSimpleContextualConstraint: true))
            {
                continue;
            }

            (invalid ??= []).Add(typeParameter.Identity);
        }

        if (invalid is not null)
        {
            foreach (var identity in invalid)
            {
                provisionalMapping.Remove(identity);
            }
        }
    }

    private bool TypeArgumentViolatesConstraint(
        TsType argument,
        TsType declaredConstraint,
        IReadOnlyDictionary<object, TsType> mapping,
        bool requireSimpleContextualConstraint)
    {
        if (argument is ErrorType)
        {
            return false;
        }

        var constraint = TypeRelations.Materialize(
            TypeRelations.Substitute(declaredConstraint, mapping));
        if (constraint is ErrorType or DeferredType ||
            requireSimpleContextualConstraint && !IsSimpleContextualConstraint(constraint) ||
            ContainsAnyTypeParameterIdentityCore(
                constraint,
                static _ => true,
                new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                0))
        {
            return false;
        }

        return !IsAssignableToConsideringUnconstrainedTypeParameter(argument, constraint) &&
            !AreKnownIdentical(argument, constraint);
    }

    private static bool IsSimpleContextualConstraint(TsType type, int depth = 0)
    {
        if (depth > 8)
        {
            return false;
        }

        type = TypeRelations.Materialize(type);
        return type switch
        {
            PrimitiveType or LiteralType or EnumType => true,
            ObjectType obj when
                (obj.TypeArguments is null or { Count: 0 }) &&
                (obj.GenericArguments is null or { Count: 0 }) => true,
            UnionType union => union.Types.All(member => IsSimpleContextualConstraint(member, depth + 1)),
            IntersectionType intersection => intersection.Types.All(member => IsSimpleContextualConstraint(member, depth + 1)),
            _ => false,
        };
    }

    private void EnforceInferredTypeParameterConstraints(
        Dictionary<object, TsType> mapping,
        IReadOnlyList<TypeParameterType> typeParameters,
        bool recordLikeOnly = false)
    {
        foreach (var typeParameter in typeParameters)
        {
            if (!mapping.TryGetValue(typeParameter.Identity, out var inferred) ||
                typeParameter.ActualConstraint is not { } declaredConstraint)
            {
                continue;
            }

            var constraint = TypeRelations.Materialize(TypeRelations.Substitute(declaredConstraint, mapping));
            var inferredType = TypeRelations.Materialize(inferred);
            var recordLikeConstraint =
                inferredType is TypeParameterType { ActualConstraint: null } &&
                AcceptsNonStrictUnconstrainedTypeParameter(constraint);
            var definiteObjectConstraintMismatch =
                constraint is PrimitiveType { DisplayName: "object" } &&
                ContainsDefinitelyNonObjectType(inferredType);
            var validateConstraint = recordLikeConstraint ||
                definiteObjectConstraintMismatch ||
                IsLiteralLikeConstraint(constraint) &&
                (!recordLikeOnly || !ContainsAnyTypeParameterIdentityCore(
                    inferredType,
                    static _ => true,
                    new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                    0));
            if (ContainsAnyTypeParameterIdentityCore(
                    constraint,
                    static _ => true,
                    new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                    0) ||
                !validateConstraint ||
                IsAssignableToConsideringUnconstrainedTypeParameter(inferred, constraint) ||
                AreKnownIdentical(inferred, constraint))
            {
                continue;
            }

            mapping[typeParameter.Identity] = constraint;
        }
    }

    private static TsType NormalizeRestTupleFunctionType(TsType type)
    {
        type = TypeRelations.Materialize(type);
        if (type is not FunctionType function || function.Parameters.Count == 0)
        {
            return type;
        }

        var last = function.Parameters[^1];
        if (!last.IsRest || TypeRelations.Materialize(last.Type) is not TupleType tuple)
        {
            return type;
        }

        var parameters = new List<ParameterType>(function.Parameters.Count - 1 + tuple.ElementTypes.Count);
        for (var i = 0; i < function.Parameters.Count - 1; i++)
        {
            parameters.Add(function.Parameters[i]);
        }

        for (var i = 0; i < tuple.ElementTypes.Count; i++)
        {
            var element = tuple.ElementTypes[i];
            if (i == tuple.ElementTypes.Count - 1 && element is ArrayType)
            {
                parameters.Add(new ParameterType($"{last.Name}{i}", element, false, true));
                continue;
            }

            parameters.Add(new ParameterType(
                $"{last.Name}{i}",
                element,
                tuple.IsOptionalElement(i),
                false));
        }

        return new FunctionType(
            parameters,
            function.ReturnType,
            function.Name,
            typeParameters: function.TypeParameters,
            typePredicate: function.TypePredicate);
    }

    private bool ArgumentsAssignable(IReadOnlyList<ParameterType> parameters, IReadOnlyList<TsType> argumentTypes)
    {
        var hasRest = parameters.LastOrDefault()?.IsRest == true;
        var restParameterIndex = hasRest ? parameters.Count - 1 : -1;
        for (var i = 0; i < argumentTypes.Count; i++)
        {
            var parameter = i < parameters.Count ? parameters[i] : hasRest ? parameters[^1] : null;
            if (parameter is null)
            {
                return false;
            }

            TsType target = parameter.Type;
            if (parameter.IsRest)
            {
                if (IsTupleRestParameter(parameter.Type))
                {
                    var tupleTarget = TryGetRestTupleElementType(parameter.Type, i - restParameterIndex);
                    if (tupleTarget is null)
                    {
                        return false;
                    }

                    target = tupleTarget;
                }
                else if (TypeRelations.Materialize(parameter.Type) is ArrayType array)
                {
                    target = array.ElementType;
                }
            }

            target = TypeRelations.Materialize(target);
            var acceptsOptionalUndefined = AcceptsOptionalUndefinedArgument(parameter, argumentTypes[i], target);
            if (!acceptsOptionalUndefined &&
                !IsAssignableToConsideringUnconstrainedTypeParameter(argumentTypes[i], target) &&
                !AreKnownIdentical(argumentTypes[i], target) &&
                !IsGenericFunctionAssignableToTarget(argumentTypes[i], target))
            {
                return false;
            }
        }

        return true;
    }

    private bool AcceptsOptionalUndefinedArgument(ParameterType parameter, TsType rawArgumentType, TsType target)
    {
        if (!parameter.IsOptional || !StrictNullChecks)
        {
            return false;
        }

        var argumentType = TypeRelations.Materialize(rawArgumentType);
        if (argumentType is PrimitiveType { DisplayName: "undefined" })
        {
            return true;
        }

        if (argumentType is not UnionType union ||
            !union.Types.Any(static type => type is PrimitiveType { DisplayName: "undefined" }))
        {
            return false;
        }

        var remaining = union.Types
            .Where(static type => type is not PrimitiveType { DisplayName: "undefined" })
            .ToArray();
        if (remaining.Length == 0)
        {
            return true;
        }

        var presentType = remaining.Length == 1 ? remaining[0] : new UnionType(remaining);
        return TypeRelations.IsAssignableTo(presentType, target) ||
            AreKnownIdentical(presentType, target) ||
            IsGenericFunctionAssignableToTarget(presentType, target);
    }

    private static bool AreKnownIdentical(TsType left, TsType right)
    {
        if (TypeRelations.Materialize(left) is DeferredType ||
            TypeRelations.Materialize(right) is DeferredType)
        {
            return false;
        }

        return TypeRelations.AreIdentical(left, right);
    }

    private static bool HaveSameGenericInstantiation(TsType left, TsType right)
    {
        var materializedLeft = TypeRelations.Materialize(left);
        var materializedRight = TypeRelations.Materialize(right);
        return materializedLeft.InstantiationIdentity is { } leftIdentity &&
            materializedRight.InstantiationIdentity is { } rightIdentity &&
            TypeRelations.InstantiationIdentitiesEqual(leftIdentity, rightIdentity);
    }

    // Independently materialized instances of the same generic alias can share an instantiation
    // identity while still exposing different deferred/structural shells to the relation walker.
    // Treat that identity as a sound assignability fast path before the structural relation.
    private static bool IsSameInstantiationOrAssignable(TsType source, TsType target)
    {
        if (HaveSameGenericInstantiation(source, target) ||
            TypeRelations.IsAssignableTo(source, target))
        {
            return true;
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // getNextBaseConstraint substitutes array/tuple constraints for variadic tuple
        // type-parameter elements before relating the tuple to an array or tuple target.
        // Keep the original type parameter in the resolved type (it is still needed for
        // inference), and apply the constraint only to this relation attempt.
        return TryNormalizeGenericVariadicTupleRestTypes(source, target, out var normalizedSource, out var normalizedTarget) &&
            TypeRelations.IsAssignableTo(normalizedSource, normalizedTarget);
    }

    private static bool IsGenericFunctionAssignableToTarget(TsType rawArgument, TsType rawTarget)
    {
        var argument = TypeRelations.Materialize(rawArgument);
        var target = TypeRelations.Materialize(rawTarget);
        if (argument is not FunctionType argumentFunction ||
            argumentFunction.TypeParameters.Count == 0 ||
            target is not FunctionType targetFunction)
        {
            return false;
        }

        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        var inferenceState = new InferenceState(mapping, argumentFunction.TypeParameters, 1024);
        var parameterCount = Math.Min(argumentFunction.Parameters.Count, targetFunction.Parameters.Count);
        for (var i = 0; i < parameterCount; i++)
        {
            var targetParameterType = TypeRelations.Materialize(targetFunction.Parameters[i].Type);
            if (targetParameterType is PrimitiveType { DisplayName: "unknown" })
            {
                continue;
            }

            InferTypeArgumentsCore(
                argumentFunction.Parameters[i].Type,
                targetParameterType,
                inferenceState,
                1);
        }

        if (!inferenceState.IsComplete)
        {
            // Provenance: upstream instantiateSignatureInContextOf
            // (internal/checker/checker.go, invoked from signature relation) infers return
            // types with InferencePriorityReturnType after parameter inference.
            using (inferenceState.WithPriority(InferencePriority.ReturnType))
            {
                InferTypeArgumentsCore(
                    argumentFunction.ReturnType,
                    targetFunction.ReturnType,
                    inferenceState,
                    1);
            }
        }

        foreach (var typeParameter in argumentFunction.TypeParameters)
        {
            if (!mapping.ContainsKey(typeParameter.Identity))
            {
                mapping[typeParameter.Identity] = GetMissingTypeArgument(typeParameter, mapping);
            }
        }

        var instantiated = InstantiateFunctionErasingTypeParameters(argumentFunction, mapping);
        return TypeRelations.IsAssignableTo(instantiated, targetFunction);
    }

    private IReadOnlyDictionary<object, TsType> BindGenericParameters(
        IReadOnlyList<TypeParameterType> typeParameters,
        IReadOnlyList<TsType> explicitTypeArguments,
        IReadOnlyList<ParameterType> parameters,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyDictionary<object, TsType>? inferredTypeArguments = null,
        bool completeUnmapped = true)
    {
        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        if (inferredTypeArguments is not null)
        {
            foreach (var typeParameter in typeParameters)
            {
                if (inferredTypeArguments.TryGetValue(typeParameter.Identity, out var inferred))
                {
                    mapping[typeParameter.Identity] = inferred;
                }
            }
        }

        for (var i = 0; i < typeParameters.Count && i < explicitTypeArguments.Count; i++)
        {
            mapping[typeParameters[i].Identity] = explicitTypeArguments[i];
        }

        // When contextual argument checking already inferred a partial mapping, do not
        // feed that mapping back into the parameter pass. Fixing one inferred parameter
        // while inferring another can make a nested generic function instantiate its
        // parameters from the fixed result (for example A = [1] turning `(x: T) => T`
        // into `(x: [1]) => [1]` and incorrectly binding T). Infer missing parameters in
        // a fresh mapping and merge only identities that were not already inferred.
        var inferenceMapping = inferredTypeArguments is null
            ? mapping
            : new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        if (inferredTypeArguments is not null)
        {
            for (var i = 0; i < typeParameters.Count && i < explicitTypeArguments.Count; i++)
            {
                inferenceMapping[typeParameters[i].Identity] = explicitTypeArguments[i];
            }
        }

        for (var i = 0; i < parameters.Count && i < argumentTypes.Count; i++)
        {
            var parameter = parameters[i];
            if (parameter.IsRest)
            {
                if (parameter.Type is ArrayType array)
                {
                    for (var j = i; j < argumentTypes.Count; j++)
                    {
                        InferTypeArguments(array.ElementType, argumentTypes[j], inferenceMapping, typeParameters);
                    }
                }
                else if (IsTupleRestParameter(parameter.Type))
                {
                    InferTypeArguments(parameter.Type, new TupleType(argumentTypes.Skip(i).ToArray()), inferenceMapping, typeParameters);
                }
                else
                {
                    InferTypeArguments(parameter.Type, argumentTypes[i], inferenceMapping, typeParameters);
                }

                break;
            }

            InferTypeArguments(GetInferenceParameterType(parameter), argumentTypes[i], inferenceMapping, typeParameters);
        }

        if (inferredTypeArguments is not null)
        {
            foreach (var pair in inferenceMapping)
            {
                if (!mapping.ContainsKey(pair.Key))
                {
                    mapping[pair.Key] = pair.Value;
                }
            }
        }

        if (completeUnmapped)
        {
            EnforceInferredTypeParameterConstraints(mapping, typeParameters, recordLikeOnly: true);
            CompleteGenericMapping(mapping, typeParameters);
        }

        return mapping;
    }

    private static TsType GetMissingTypeArgument(
        TypeParameterType typeParameter,
        IReadOnlyDictionary<object, TsType> mapping)
    {
        // Provenance: upstream checkInferenceTypeArgumentContraCovariant
        // (internal/checker/inference.go) prefers the declared default type for an
        // unmapped type parameter and only then falls back to its constraint/unknown.
        // In particular Promise.then<TResult1 = T, TResult2 = never> must complete
        // TResult2 to never, not unknown, or Promise<void>.then(cb) becomes
        // Promise<unknown>.
        var fallback = typeParameter.DefaultType ?? typeParameter.Constraint;
        return fallback is null
            ? PrimitiveType.Unknown
            : TypeRelations.Materialize(TypeRelations.Substitute(fallback, mapping));
    }

    private static Dictionary<object, TsType> CreateContextualFallbackMapping(
        IReadOnlyDictionary<object, TsType> mapping,
        IReadOnlyList<TypeParameterType> typeParameters)
    {
        var result = new Dictionary<object, TsType>(mapping, ReferenceEqualityComparer.Instance);
        foreach (var typeParameter in typeParameters)
        {
            if (result.ContainsKey(typeParameter.Identity))
            {
                continue;
            }

            var fallback = GetMissingTypeArgument(typeParameter, result);
            if (ContainsAnyTypeParameterIdentity(fallback, typeParameters))
            {
                fallback = PrimitiveType.Unknown;
            }

            result[typeParameter.Identity] = fallback;
        }

        return result;
    }

    // Provenance: pinned typescript-go internal/checker/checker.go getTypeOfParameter
    // applies addOptionalityEx to optional parameters before inference. Keep that projection
    // at inference call sites so ParameterType.Type can still preserve the declared type for
    // control-flow narrowing and call diagnostics.
    private static TsType GetInferenceParameterType(ParameterType parameter)
    {
        if (!parameter.IsOptional || parameter.IsRest || !TypeRelations.StrictNullChecks)
        {
            return parameter.Type;
        }

        var type = parameter.Type;
        if (type.IsAny || type is PrimitiveType { DisplayName: "unknown" or "undefined" } ||
            ContainsUndefinedInUnion(type))
        {
            return type;
        }

        return new UnionType(new[] { type, PrimitiveType.Undefined }.AsEnumerable());
    }

    private static bool ContainsUndefinedInUnion(TsType type, int depth = 0) =>
        depth <= 16 &&
        type switch
        {
            PrimitiveType { DisplayName: "undefined" } => true,
            UnionType union => union.Types.Any(member => ContainsUndefinedInUnion(member, depth + 1)),
            _ => false,
        };

    private TsType? GetTupleConstraintElementContext(TupleType tuple, int elementIndex)
    {
        if (elementIndex < 0)
        {
            return null;
        }

        var tupleIndex = elementIndex < tuple.ElementTypes.Count
            ? elementIndex
            : tuple.ElementTypes.Count > 0 && tuple.IsRestElement(tuple.ElementTypes.Count - 1)
                ? tuple.ElementTypes.Count - 1
                : -1;
        if (tupleIndex < 0)
        {
            return null;
        }

        if (!tuple.IsRestElement(tupleIndex))
        {
            return GetContextualTupleElementType(tuple, tupleIndex);
        }

        var restElement = TypeRelations.Materialize(
            tuple.DeclaredElementTypes?[tupleIndex] ?? tuple.ElementTypes[tupleIndex]);
        return TryGetIterableElementType(restElement, out var projectedRestElement)
            ? projectedRestElement
            : restElement;
    }

    private static bool ContainsUnresolvedInferenceTypeParameter(
        TsType type,
        HashSet<object> identities) =>
        identities.Count > 0 &&
        ContainsAnyTypeParameterIdentityCore(
            type,
            identities.Contains,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            0);

    private static bool TryCreateContextualCallReturnType(
        TsType parameterType,
        IReadOnlyDictionary<object, TsType> mapping,
        HashSet<object> inferenceIdentities,
        out TsType contextualType)
    {
        contextualType = parameterType;
        if (FindContextualFunctionType(parameterType) is not { } contextualFunction)
        {
            return false;
        }

        var unresolvedIdentities = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var identity in inferenceIdentities)
        {
            if (!mapping.ContainsKey(identity))
            {
                unresolvedIdentities.Add(identity);
            }
        }

        if (unresolvedIdentities.Count == 0 ||
            contextualFunction.Parameters.Any(parameter =>
                ContainsUnresolvedInferenceTypeParameter(parameter.Type, unresolvedIdentities)) ||
            !ContainsAnyTypeParameterIdentityCore(
                contextualFunction.ReturnType,
                unresolvedIdentities.Contains,
                new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                0))
        {
            return false;
        }

        var placeholderMapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        foreach (var identity in unresolvedIdentities)
        {
            placeholderMapping[identity] = InferenceContextPlaceholder;
        }

        var sanitizedReturnType = TypeRelations.Substitute(contextualFunction.ReturnType, placeholderMapping);
        contextualType = new FunctionType(
            contextualFunction.Parameters,
            sanitizedReturnType,
            contextualFunction.Name,
            typeParameterNames: contextualFunction.TypeParameterNames,
            typeParameters: contextualFunction.TypeParameters,
            typePredicate: contextualFunction.TypePredicate,
            aliasDisplayName: contextualFunction.AliasDisplayName);
        return true;
    }

    private static bool IsLiteralLikeConstraint(TsType type)
    {
        // Constraint validation is limited to concrete literal/primitive constraints,
        // mutable array constraints, and unions mixing those with non-generic named objects
        // where a definite mismatch should reject or fall back.
        // Readonly arrays and tuple constraints remain open because tuple/rest inference can
        // leave candidates pending for contextual return inference (for example ZodTuple).
        type = TypeRelations.Materialize(type);
        return type switch
        {
            LiteralType => true,
            PrimitiveType { IsAny: false, DisplayName: not "unknown" and not "object" } => true,
            ArrayType { IsReadonly: false } => true,
            ObjectType { Name: { } name } when BaseGenericName(name) == "Array" => true,
            UnionType union => union.Types.All(static member =>
                member is LiteralType ||
                member is PrimitiveType { IsAny: false, DisplayName: not "unknown" and not "object" } ||
                member is ArrayType { IsReadonly: false } ||
                member is ObjectType { Name: { } memberName } &&
                    (BaseGenericName(memberName) == "Array" ||
                     member is ObjectType { TypeArguments: null or { Count: 0 } })),
            IntersectionType intersection => intersection.Types.Any(static member =>
                member is LiteralType ||
                member is PrimitiveType { IsAny: false, DisplayName: not "unknown" and not "object" }),
            _ => false,
        };
    }

    private static bool ContainsDefinitelyNonObjectType(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            UnionType union => union.Types.Any(member => ContainsDefinitelyNonObjectType(member, depth + 1)),
            LiteralType => true,
            PrimitiveType { DisplayName: "string" or "number" or "boolean" or "symbol" or "bigint" } => true,
            PrimitiveType { DisplayName: "null" or "undefined" or "void" } => TypeRelations.StrictNullChecks,
            _ => false,
        };
    }

    // Provenance: upstream getApparentType (internal/checker/checker.go) maps an
    // unconstrained type parameter to unknown, whose apparent type in non-strict
    // null-check mode is the empty object type. In relater.go indexSignaturesRelatedTo,
    // that non-inferable apparent object is accepted by a string index signature whose
    // value type is any, while required properties and other index signatures still
    // reject it. Keep this fallback at checker relation boundaries instead of treating
    // an open caller type parameter as universally assignable.
    private static bool IsAssignableToConsideringUnconstrainedTypeParameter(
        TsType source,
        TsType target,
        int depth = 0)
    {
        if (!SatisfiesIndexSignatureRequirement(source, target))
        {
            return false;
        }

        if (IsSameInstantiationOrAssignable(source, target))
        {
            return true;
        }

        if (TypeRelations.StrictNullChecks || depth > 16)
        {
            return false;
        }

        var materializedSource = TypeRelations.Materialize(source);
        if (materializedSource is not TypeParameterType { ActualConstraint: null })
        {
            return false;
        }

        var apparentSource = new ObjectType(null);
        var materializedTarget = TypeRelations.Materialize(target);
        if (materializedTarget is UnionType targetUnion)
        {
            return targetUnion.Types.Any(member =>
                IsAssignableToConsideringUnconstrainedTypeParameter(source, member, depth + 1));
        }

        if (materializedTarget is IntersectionType targetIntersection)
        {
            return targetIntersection.Types.All(member =>
                IsAssignableToConsideringUnconstrainedTypeParameter(source, member, depth + 1));
        }

        if (materializedTarget is ObjectType targetObject && targetObject.IndexSignatures.Count > 0)
        {
            var hasStringIndex = targetObject.IndexSignatures.Any(static signature =>
                TypeRelations.Materialize(signature.KeyType) is PrimitiveType { DisplayName: "string" });
            if (!hasStringIndex || targetObject.IndexSignatures.Any(static signature =>
                    !TypeRelations.Materialize(signature.ValueType).IsAny))
            {
                return false;
            }
        }

        return TypeRelations.IsAssignableTo(apparentSource, materializedTarget);
    }

    // Provenance: pinned typescript-go internal/checker/relater.go indexSignaturesRelatedTo /
    // typeRelatedToIndexInfo. A string index signature whose value type is any accepts every
    // non-primitive source; otherwise a source without an applicable index signature must be an
    // inferable-index object (object/type literal, mapped or fresh literal). Interfaces, classes
    // and callables do not have implicit index signatures.
    private static bool SatisfiesIndexSignatureRequirement(TsType rawSource, TsType rawTarget, int depth = 0)
    {
        if (depth > 16)
        {
            return true;
        }

        var source = TypeRelations.Materialize(rawSource);
        var target = TypeRelations.Materialize(rawTarget);
        if (target is UnionType targetUnion)
        {
            return targetUnion.Types.Any(member => SatisfiesIndexSignatureRequirement(source, member, depth + 1));
        }

        if (target is IntersectionType targetIntersection)
        {
            return targetIntersection.Types.All(member => SatisfiesIndexSignatureRequirement(source, member, depth + 1));
        }

        if (target is not ObjectType targetObject || targetObject.IndexSignatures.Count == 0)
        {
            return true;
        }

        if (source is UnionType sourceUnion)
        {
            return sourceUnion.Types.All(member => SatisfiesIndexSignatureRequirement(member, target, depth + 1));
        }

        var targetHasStringIndex = targetObject.IndexSignatures.Any(static signature =>
            TypeRelations.Materialize(signature.KeyType) is PrimitiveType { DisplayName: "string" });
        foreach (var targetSignature in targetObject.IndexSignatures)
        {
            if (targetHasStringIndex &&
                TypeRelations.Materialize(targetSignature.ValueType).IsAny &&
                source is not PrimitiveType)
            {
                continue;
            }

            if (source is ObjectType sourceObject)
            {
                if (HasApplicableSourceIndexSignature(sourceObject, targetSignature.KeyType) ||
                    IsInferableIndexSourceObject(sourceObject))
                {
                    continue;
                }

                return false;
            }

            if (source is FunctionType or ConstructorType)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasApplicableSourceIndexSignature(ObjectType source, TsType rawTargetKeyType)
    {
        if (source.IndexSignatures.Count == 0)
        {
            return false;
        }

        var targetKeyType = TypeRelations.Materialize(rawTargetKeyType);
        if (targetKeyType is UnionType targetUnion)
        {
            return targetUnion.Types.All(member => HasApplicableSourceIndexSignature(source, member));
        }

        foreach (var sourceSignature in source.IndexSignatures)
        {
            var sourceKeyType = TypeRelations.Materialize(sourceSignature.KeyType);
            if (sourceKeyType.DisplayName == targetKeyType.DisplayName ||
                targetKeyType is PrimitiveType { DisplayName: "string" } &&
                sourceKeyType is PrimitiveType { DisplayName: "number" })
            {
                return true;
            }
        }

        return false;
    }

    private static bool AcceptsNonStrictUnconstrainedTypeParameter(TsType rawConstraint)
    {
        var constraint = TypeRelations.Materialize(rawConstraint);
        if (constraint is UnionType union)
        {
            return union.Types.Any(AcceptsNonStrictUnconstrainedTypeParameter);
        }

        if (constraint is IntersectionType intersection)
        {
            return intersection.Types.All(AcceptsNonStrictUnconstrainedTypeParameter);
        }

        if (constraint is not ObjectType target ||
            target.CallSignatures.Count > 0 ||
            target.ConstructSignatures.Count > 0 ||
            target.Properties.Any(static property => !property.IsOptional))
        {
            return false;
        }

        if (target.IndexSignatures.Count == 0)
        {
            return true;
        }

        var hasStringIndex = target.IndexSignatures.Any(static signature =>
            TypeRelations.Materialize(signature.KeyType) is PrimitiveType { DisplayName: "string" });
        return hasStringIndex && target.IndexSignatures.All(static signature =>
            TypeRelations.Materialize(signature.ValueType).IsAny);
    }

    private TsType WithResolvedDeclaredDefaults(TsType rawType, TsType? receiverType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type is FunctionType function
            ? WithResolvedDeclaredDefaults(function, receiverType)
            : rawType;
    }

    // Provenance: upstream gated default instantiation belongs to
    // getInferredType -> getDefaultFromTypeParameter (internal/checker/inference.go and
    // checker.go). Bundled libraries intentionally resolve their declarations without
    // materializing type-parameter defaults (TypeResolver.PreferLibraryTypes), so a call
    // such as Promise.then<TResult1 = T, TResult2 = never> would otherwise complete
    // TResult2 to unknown instead of never. Recover those declared defaults at the call /
    // property boundary where the receiver's type arguments are available.
    private FunctionType WithResolvedDeclaredDefaults(FunctionType function, TsType? receiverType)
    {
        if (_libraries is null ||
            _sourceFile.Source.FilePath.StartsWith("<bundled>/", StringComparison.Ordinal) ||
            !HasUnresolvedDeclaredDefaults(function.TypeParameters))
        {
            return function;
        }

        if (receiverType is null && _resolvedGenericDefaultFunctions.TryGetValue(function, out var cached))
        {
            return cached;
        }

        var environment = BuildDeclaredDefaultEnvironment(function.TypeParameters, receiverType);
        var resolvedParameters = ResolveDeclaredDefaultTypeParameters(function.TypeParameters, environment);
        if (ReferenceEquals(resolvedParameters, function.TypeParameters))
        {
            return function;
        }

        var resolvedFunction = new FunctionType(
            function.Parameters,
            function.ReturnType,
            function.Name,
            typeParameterNames: function.TypeParameterNames,
            typeParameters: resolvedParameters,
            typePredicate: function.TypePredicate,
            aliasDisplayName: function.AliasDisplayName);
        if (receiverType is null)
        {
            _resolvedGenericDefaultFunctions[function] = resolvedFunction;
        }

        return resolvedFunction;
    }

    private static bool HasUnresolvedDeclaredDefaults(IReadOnlyList<TypeParameterType> typeParameters)
    {
        foreach (var parameter in typeParameters)
        {
            if (parameter.DefaultType is null &&
                parameter.Identity is TypeParameterSyntax { Default: not null })
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, TsType> BuildDeclaredDefaultEnvironment(
        IReadOnlyList<TypeParameterType> typeParameters,
        TsType? receiverType)
    {
        var environment = new Dictionary<string, TsType>(StringComparer.Ordinal);
        foreach (var parameter in typeParameters)
        {
            environment[parameter.Name] = parameter;
        }

        var receiver = receiverType is null ? null : TypeRelations.Materialize(receiverType);
        if (receiver is TypeParameterType { Constraint: not null } constrainedReceiver)
        {
            receiver = TypeRelations.Materialize(constrainedReceiver.Constraint);
        }

        if (receiver is ObjectType receiverObject)
        {
            if (receiverObject.TypeArguments is { Count: > 0 } typeArguments)
            {
                foreach (var pair in typeArguments)
                {
                    environment[pair.Key] = pair.Value;
                }
            }

            if (receiverObject.GenericSymbol is InterfaceSymbol genericSymbol &&
                receiverObject.GenericArguments is { Count: > 0 } genericArguments)
            {
                var parameters = genericSymbol.Declaration.TypeParameters;
                for (var i = 0; i < parameters.Count && i < genericArguments.Count; i++)
                {
                    environment[parameters[i].Name.Value] = genericArguments[i];
                }
            }
        }
        else if (receiver is ArrayType arrayReceiver)
        {
            environment["T"] = arrayReceiver.ElementType;
        }

        return environment;
    }

    private IReadOnlyList<TypeParameterType> ResolveDeclaredDefaultTypeParameters(
        IReadOnlyList<TypeParameterType> typeParameters,
        Dictionary<string, TsType> environment)
    {
        if (!HasUnresolvedDeclaredDefaults(typeParameters))
        {
            return typeParameters;
        }

        TypeParameterType[]? resolved = null;
        for (var i = 0; i < typeParameters.Count; i++)
        {
            var parameter = typeParameters[i];
            if (parameter.DefaultType is not null ||
                parameter.Identity is not TypeParameterSyntax { Default: not null })
            {
                continue;
            }

            var defaultType = ResolveDeclaredDefaultSyntax(parameter, environment);
            if (defaultType is null)
            {
                continue;
            }

            resolved ??= typeParameters.ToArray();
            var enriched = parameter.WithDefaultMetadata(parameter.Constraint, defaultType);
            resolved[i] = enriched;
            environment[enriched.Name] = enriched;
        }

        return resolved ?? typeParameters;
    }

    private TsType? ResolveDeclaredDefaultSyntax(
        TypeParameterType parameter,
        IReadOnlyDictionary<string, TsType> environment)
    {
        if (parameter.Identity is not TypeParameterSyntax { Default: { } defaultSyntax })
        {
            return null;
        }

        if (defaultSyntax is TypeReferenceSyntax { TypeArguments.Count: 0 } reference &&
            environment.TryGetValue(reference.TypeName.Value, out var direct))
        {
            return direct;
        }

        var resolver = _silentDefaultTypeResolver;
        if (resolver is null)
        {
            resolver = new TypeResolver(
                _sourceFile.Source,
                new DiagnosticBag(),
                _types,
                _values,
                resolveValueType: null,
                libraries: _libraries,
                umdNamespaceTargets: _module?.UmdNamespaceTargets);
            resolver.LocalValueLookup = LookupLocalValue;
            resolver.LocalTypeLookup = LookupLocalType;
            resolver.HeritageExpressionEvaluator = EvaluateHeritageExpression;
            resolver.UnionOrIntersectionPropertyResolver = _unionOrIntersectionPropertyResolver;
            _silentDefaultTypeResolver = resolver;
        }

        var resolved = resolver.ResolveType(defaultSyntax, environment);
        return resolved is ErrorType ? null : TypeRelations.Materialize(resolved);
    }

    private static void CompleteGenericMapping(
        Dictionary<object, TsType> mapping,
        IReadOnlyList<TypeParameterType> typeParameters)
    {
        foreach (var typeParameter in typeParameters)
        {
            if (mapping.ContainsKey(typeParameter.Identity))
            {
                continue;
            }

            mapping[typeParameter.Identity] = GetMissingTypeArgument(typeParameter, mapping);
        }
    }

    private static TsType SelectMatchingGenericReturnContext(TsType rawReturnType, TsType rawContext)
    {
        if (TypeRelations.Materialize(rawContext) is not UnionType contextUnion ||
            TypeRelations.Materialize(rawReturnType) is not ObjectType { Name: { } parameterName })
        {
            return rawContext;
        }

        var parameterBaseName = BaseGenericName(parameterName);
        var matching = contextUnion.Types
            .Where(member => TypeRelations.Materialize(member) is ObjectType { Name: { } memberName } &&
                BaseGenericName(memberName) == parameterBaseName)
            .ToArray();
        return matching.Length == 1 ? matching[0] : rawContext;
    }

    private static void InferTypeArguments(
        TsType parameterType,
        TsType argumentType,
        Dictionary<object, TsType> mapping,
        IReadOnlyList<TypeParameterType> typeParameters,
        bool preserveGenericFunctionParameters = false,
        InferencePriority priority = InferencePriority.None,
        HashSet<object>? constraintRejected = null,
        bool deferWidening = false)
    {
        if (typeParameters.Count == 0)
        {
            return;
        }

        var state = new InferenceState(
            mapping,
            typeParameters,
            1024,
            preserveGenericFunctionParameters,
            deferWidening: deferWidening,
            priority: priority)
        {
            ConstraintRejected = constraintRejected,
        };
        if (state.IsComplete)
        {
            return;
        }

        InferTypeArgumentsCore(parameterType, argumentType, state, 0);
    }

    private sealed class InferenceState
    {
        private int _remainingTargets;

        private readonly IReadOnlyList<TypeParameterType> _targetParameterList;

        private readonly Dictionary<object, TypeParameterType> _targetParameters = new(ReferenceEqualityComparer.Instance);

        private readonly Dictionary<object, InferenceCandidateSet>? _candidateSets;

        // Eager inference normally stops when every target is bound. A target bound to a
        // literal can still acquire more candidates from repeated occurrences in the same
        // argument shape, so track locally bound priorities and keep traversal open for it.
        private readonly Dictionary<object, InferencePriority> _locallyBoundPriorities =
            new(ReferenceEqualityComparer.Instance);

        private bool _collectFurtherLiteralCandidates;

        private IReadOnlyDictionary<object, TsType> _reachabilityMapping;

        private readonly bool _recordBoundPriorities;

        private Dictionary<object, InferencePriority>? _boundPriorities;

        public InferenceState(
            Dictionary<object, TsType> mapping,
            IReadOnlyList<TypeParameterType> typeParameters,
            int stepBudget,
            bool preserveGenericFunctionParameters = false,
            bool deferWidening = false,
            InferencePriority priority = InferencePriority.None,
            bool collectCandidates = false,
            bool recordBoundPriorities = false)
        {
            Mapping = mapping;
            _reachabilityMapping = mapping;
            _targetParameterList = typeParameters;
            PreserveGenericFunctionParameters = preserveGenericFunctionParameters;
            DeferWidening = deferWidening;
            Priority = priority;
            _recordBoundPriorities = recordBoundPriorities;
            if (collectCandidates)
            {
                _candidateSets = new Dictionary<object, InferenceCandidateSet>(ReferenceEqualityComparer.Instance);
            }
            TargetIdentities = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (var parameter in typeParameters)
            {
                _targetParameters[parameter.Identity] = parameter;
                if (!TargetIdentities.Add(parameter.Identity))
                {
                    continue;
                }

                if (!mapping.ContainsKey(parameter.Identity))
                {
                    _remainingTargets++;
                }
            }

            RemainingSteps = stepBudget;
        }

        public Dictionary<object, TsType> Mapping { get; }

        public IReadOnlyDictionary<object, TsType> ReachabilityMapping => _reachabilityMapping;

        /// <summary>
        /// Identities for which an argument-derived candidate was discarded because it failed
        /// the type parameter's declared constraint. The contextual-return provisional for
        /// such a parameter must not survive as the inferred type (getInferredType falls back
        /// to the constraint instead).
        /// </summary>
        public HashSet<object>? ConstraintRejected { get; set; }

        public bool PreserveGenericFunctionParameters { get; }

        public bool DeferWidening { get; }

        public bool CollectsCandidates => _candidateSets is not null;

        /// <summary>
        /// Lowest (highest precedence) priority observed when inference reached a target type
        /// parameter on this state, mirroring upstream <c>InferenceState.inferencePriority</c>.
        /// Used by <see cref="InferToMultipleTypes"/> to decide whether a source constituent
        /// matched a non-naked target with equal quality to a naked type variable inference.
        /// </summary>
        public InferencePriority MinRecordedPriority { get; private set; } = InferencePriority.MaxValue;

        public bool TryGetBoundPriority(object identity, out InferencePriority priority)
        {
            if (_boundPriorities is not null && _boundPriorities.TryGetValue(identity, out priority))
            {
                return true;
            }

            priority = Priority;
            return false;
        }

        /// <summary>
        /// Priority of the current inference traversal, mirroring upstream
        /// <c>InferenceState.priority</c> in internal/checker/inference.go.  Lower numeric
        /// values have higher precedence; <see cref="InferencePriority.ReturnType"/> is used
        /// for contextual return-type inference and implies union combination when candidates
        /// are finalized.
        /// </summary>
        public InferencePriority Priority { get; private set; }

        /// <summary>
        /// Temporarily switches the traversal priority and restores it on dispose, mirroring
        /// the explicit priority phases of upstream <c>inferTypes</c>/<c>inferWithPriority</c>.
        /// </summary>
        public PriorityScope WithPriority(InferencePriority priority) => new(this, priority);

        public readonly struct PriorityScope : IDisposable
        {
            private readonly InferenceState _state;
            private readonly InferencePriority _previousPriority;

            internal PriorityScope(InferenceState state, InferencePriority priority)
            {
                _state = state;
                _previousPriority = state.Priority;
                state.Priority = priority;
            }

            public void Dispose()
            {
                if (_state is not null)
                {
                    _state.Priority = _previousPriority;
                }
            }
        }

        public HashSet<object> TargetIdentities { get; }

        public HashSet<TsType> ActiveChecks { get; } = new(ReferenceEqualityComparer.Instance);

        public HashSet<(TsType Parameter, TsType Argument)> Visited { get; } = new(TypePairReferenceComparer.Instance);

        public int RemainingSteps { get; set; }

        public bool IsComplete => _remainingTargets == 0 && !_collectFurtherLiteralCandidates;

        public InferenceState CreateBranch(int remainingSteps, bool recordBoundPriorities = false)
        {
            var branch = new InferenceState(
                new Dictionary<object, TsType>(Mapping, ReferenceEqualityComparer.Instance),
                _targetParameterList,
                Math.Max(1, remainingSteps),
                PreserveGenericFunctionParameters,
                deferWidening: true,
                priority: Priority,
                recordBoundPriorities: recordBoundPriorities);
            foreach (var pair in _locallyBoundPriorities)
            {
                if (Mapping.TryGetValue(pair.Key, out var candidate) &&
                    MayNeedFurtherLiteralCandidates(candidate))
                {
                    branch._locallyBoundPriorities[pair.Key] = pair.Value;
                    if (branch._recordBoundPriorities)
                    {
                        branch._boundPriorities ??=
                            new Dictionary<object, InferencePriority>(ReferenceEqualityComparer.Instance);
                        branch._boundPriorities[pair.Key] = pair.Value;
                    }
                }
            }

            branch.RefreshLiteralCandidateCollection();
            return branch;
        }

        public void TryBind(
            object identity,
            TsType argumentType,
            bool deferWidening = false,
            InferencePriority? priority = null)
        {
            if (t_inferenceContextPlaceholderDepth > 0 &&
                ContainsAnyTypeParameterIdentityCore(
                    argumentType,
                    static candidate => ReferenceEquals(candidate, Checker.InferenceContextPlaceholder.Identity),
                    new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                    0))
            {
                return;
            }

            if (!TargetIdentities.Contains(identity))
            {
                return;
            }

            var effectivePriority = priority ?? Priority;
            if (effectivePriority < MinRecordedPriority)
            {
                MinRecordedPriority = effectivePriority;
            }

            var alreadyBound = Mapping.TryGetValue(identity, out var existingCandidate);
            if (alreadyBound && !_locallyBoundPriorities.ContainsKey(identity))
            {
                return;
            }

            if (_targetParameters.TryGetValue(identity, out var constrainedParameter) &&
                constrainedParameter.ActualConstraint is { } declaredConstraint &&
                !ContainsAnyTypeParameterIdentityCore(
                    declaredConstraint,
                    static _ => true,
                    new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                    0) &&
                !ContainsAnyTypeParameterIdentityCore(
                    argumentType,
                    static _ => true,
                    new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                    0))
            {
                // Provenance: upstream getInferredType (internal/checker/inference.go) drops
                // an inferred candidate that is not assignable to the type parameter's
                // declared constraint and falls back to the constraint (or default). Use
                // ActualConstraint rather than Constraint because WithInferenceDefault
                // temporarily places the declared default in Constraint. Constraints that
                // mention type parameters are still left open because those comparisons
                // can be TernaryMaybe upstream. Candidates involving another type parameter
                // remain open for contextual inference, and overload matching applies the
                // constraint fallback in EnforceInferredTypeParameterConstraints.
                var constraint = TypeRelations.Materialize(
                    TypeRelations.Substitute(declaredConstraint, Mapping));
                if (!TypeRelations.MayContainUnmappedTypeParameter(
                        constraint,
                        TargetIdentities,
                        Mapping,
                        ActiveChecks) &&
                    !ContainsAnyTypeParameterIdentityCore(
                        constraint,
                        static _ => true,
                        new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                        0) &&
                    IsLiteralLikeConstraint(constraint) &&
                    !TypeRelations.IsAssignableTo(argumentType, constraint) &&
                    !AreKnownIdentical(argumentType, constraint))
                {
                    ConstraintRejected?.Add(identity);
                    return;
                }
            }

            if (_candidateSets is null && !DeferWidening && !deferWidening &&
                (argumentType is LiteralType || argumentType is ObjectType { Name: null }) &&
                _targetParameters.TryGetValue(identity, out var targetParameter) &&
                targetParameter.Constraint is null)
            {
                argumentType = WidenType(argumentType);
            }

            if (_candidateSets is not null)
            {
                if (!_candidateSets.TryGetValue(identity, out var candidateSet))
                {
                    _candidateSets[identity] = candidateSet = new InferenceCandidateSet();
                }

                candidateSet.Add(argumentType, effectivePriority);
                return;
            }

            if (alreadyBound)
            {
                var previousPriority = _locallyBoundPriorities[identity];
                if (effectivePriority < previousPriority)
                {
                    Mapping[identity] = argumentType;
                    _locallyBoundPriorities[identity] = effectivePriority;
                }
                else if (effectivePriority == previousPriority)
                {
                    // Upstream inference accumulates every same-priority candidate for a
                    // target type variable before finalizing. Eagerly-bound targets still
                    // need to merge repeated occurrences (for example the outer and nested
                    // `id` properties in a recursive readonly tuple).
                    Mapping[identity] = CombineInferenceCandidates([existingCandidate!, argumentType]);
                }

                RefreshLiteralCandidateCollection();
                return;
            }

            Mapping[identity] = argumentType;
            _locallyBoundPriorities[identity] = effectivePriority;
            RefreshLiteralCandidateCollection();
            if (_recordBoundPriorities)
            {
                _boundPriorities ??= new Dictionary<object, InferencePriority>(ReferenceEqualityComparer.Instance);
                _boundPriorities[identity] = effectivePriority;
            }
            _remainingTargets--;
        }

        private void RefreshLiteralCandidateCollection()
        {
            _collectFurtherLiteralCandidates = _locallyBoundPriorities.Keys.Any(identity =>
                Mapping.TryGetValue(identity, out var candidate) &&
                MayNeedFurtherLiteralCandidates(candidate));
            if (!_collectFurtherLiteralCandidates)
            {
                _reachabilityMapping = Mapping;
                return;
            }

            var reachabilityMapping = new Dictionary<object, TsType>(Mapping, ReferenceEqualityComparer.Instance);
            foreach (var identity in _locallyBoundPriorities.Keys)
            {
                if (Mapping.TryGetValue(identity, out var candidate) &&
                    MayNeedFurtherLiteralCandidates(candidate))
                {
                    reachabilityMapping.Remove(identity);
                }
            }

            _reachabilityMapping = reachabilityMapping;
        }

        private static bool MayNeedFurtherLiteralCandidates(TsType rawType)
        {
            var type = TypeRelations.Materialize(rawType);
            return type is LiteralType ||
                type is UnionType union &&
                union.Types.All(static member => TypeRelations.Materialize(member) is LiteralType);
        }

        // Provenance: pinned typescript-go internal/checker/inference.go inferFromTypes /
        // getCovariantInference. Candidate targets accumulate every same-priority candidate
        // instead of binding on the first one, and literal candidates widen only when the
        // type parameter is fixed or is not at top level in the signature's return type.
        public void FinalizeCollectedCandidates(
            TsType? returnType,
            Dictionary<object, TsType> destination,
            bool fixedWiden = false)
        {
            if (_candidateSets is null)
            {
                return;
            }

            foreach (var pair in _candidateSets)
            {
                if (destination.ContainsKey(pair.Key) ||
                    !_targetParameters.TryGetValue(pair.Key, out var targetParameter))
                {
                    continue;
                }

                var candidates = new List<TsType>();
                foreach (var candidate in pair.Value.Candidates)
                {
                    if (!candidates.Any(existing =>
                            ReferenceEquals(existing, candidate) || AreKnownIdentical(existing, candidate)))
                    {
                        candidates.Add(candidate);
                    }
                }

                if (candidates.Count == 0)
                {
                    continue;
                }

                var primitiveConstraint = targetParameter.ActualConstraint is { } constraint &&
                    IsLiteralLikeConstraint(TypeRelations.Materialize(constraint));
                var widenLiterals = fixedWiden ||
                    pair.Value.IsFixed ||
                    !primitiveConstraint && !IsTypeParameterAtTopLevel(returnType, targetParameter);
                var normalized = new List<TsType>(candidates.Count);
                foreach (var candidate in candidates)
                {
                    var value = widenLiterals ? WidenType(candidate) : candidate;
                    if (!normalized.Any(existing =>
                            ReferenceEquals(existing, value) || AreKnownIdentical(existing, value)))
                    {
                        normalized.Add(value);
                    }
                }

                destination[pair.Key] = InferencePriorityMasks.ImpliesCombination(pair.Value.Priority)
                    ? CombineInferenceCandidatesAsUnion(normalized)
                    : CombineInferenceCandidates(normalized);
            }
        }
    }

    private static bool TryInferTypeAliasArguments(
        TsType parameterType,
        TsType argumentType,
        InferenceState state,
        int depth)
    {
        if (parameterType is not TypeAliasReference parameterAlias ||
            argumentType is not TypeAliasReference argumentAlias ||
            !ReferenceEquals(parameterAlias.Alias, argumentAlias.Alias) ||
            parameterAlias.Arguments.Count != argumentAlias.Arguments.Count)
        {
            return false;
        }

        for (var i = 0; i < parameterAlias.Arguments.Count; i++)
        {
            if (state.IsComplete || state.RemainingSteps <= 0)
            {
                break;
            }

            InferTypeArgumentsCore(parameterAlias.Arguments[i], argumentAlias.Arguments[i], state, depth + 1);
        }

        return true;
    }

    private static void InferTypeArgumentsCore(
        TsType parameterType,
        TsType argumentType,
        InferenceState state,
        int depth)
    {
        if (state.IsComplete || depth > 64 || state.RemainingSteps <= 0)
        {
            return;
        }

        if (argumentType is JsxDeferredCallbackType)
        {
            // A deferred JSX callback contributes no type-argument candidates in the
            // initial pass (upstream CheckMode.SkipContextSensitive returns anyFunctionType).
            // Outside inference the marker materializes as `any`, preserving property shape.
            return;
        }

        // Provenance: pinned typescript-go internal/checker/inference.go inferFromTypes skips
        // NoInfer targets before descending into their substitution base type.
        if (parameterType is NoInferType || parameterType is KeyOfType { Target: NoInferType })
        {
            return;
        }

        state.RemainingSteps--;
        if (parameterType is TypeParameterType directParameter)
        {
            state.TryBind(directParameter.Identity, argumentType);
            return;
        }

        if (parameterType is ConditionalType identityConditional &&
            identityConditional.CheckParameter is { } identityParameter &&
            state.TargetIdentities.Contains(identityParameter.Identity) &&
            identityConditional.ExtendsType is PrimitiveType { DisplayName: "any" or "unknown" } &&
            identityConditional.FalseType is TypeParameterType identityFalseType &&
            ReferenceEquals(identityFalseType.Identity, identityParameter.Identity))
        {
            // Identity-style distributive aliases such as React's `PropsWithoutRef<P>` expose
            // the original type parameter in their false branch; infer that parameter from the
            // supplied function parameter/property shape so defaults like P = {} do not win.
            state.TryBind(identityParameter.Identity, argumentType);
            return;
        }

        if (!TypeRelations.MayContainUnmappedTypeParameter(
                parameterType,
                state.TargetIdentities,
                state.ReachabilityMapping,
                state.ActiveChecks))
        {
            return;
        }

        if (TryInferTypeAliasArguments(parameterType, argumentType, state, depth))
        {
            return;
        }

        parameterType = TypeRelations.Materialize(parameterType);
        if (parameterType is TypeParameterType materializedParameter)
        {
            state.TryBind(materializedParameter.Identity, argumentType);
            return;
        }

        if (!TypeRelations.MayContainUnmappedTypeParameter(
                parameterType,
                state.TargetIdentities,
                state.ReachabilityMapping,
                state.ActiveChecks))
        {
            return;
        }

        if (TryInferTypeAliasArguments(parameterType, argumentType, state, depth))
        {
            return;
        }

        argumentType = TypeRelations.Materialize(argumentType);
        // Provenance: internal/checker/inference.go inferFromTypes simplifies the target with
        // getSimplifiedType before matching, so generic mapped indexed accesses such as
        // `{ [K in U]: T }[U]` infer from their substituted template `T`.
        if (TrySimplifyIndexedAccessForInference(parameterType, 0) is { } simplifiedParameter &&
            !ReferenceEquals(simplifiedParameter, parameterType))
        {
            InferTypeArgumentsCore(simplifiedParameter, argumentType, state, depth + 1);
            return;
        }

        if (argumentType is IntersectionType intersectionArgument && parameterType is not IntersectionType)
        {
            InferFromIntersectionArgument(parameterType, intersectionArgument, state, depth);
            return;
        }

        if (!state.Visited.Add((parameterType, argumentType)))
        {
            return;
        }

        if (parameterType is not TypeParameterType)
        {
            if (parameterType is IntersectionType && argumentType is TypeParameterType)
            {
                foreach (var member in ((IntersectionType)parameterType).Types)
                {
                    InferTypeArgumentsCore(member, argumentType, state, depth + 1);
                    if (state.IsComplete || state.RemainingSteps <= 0)
                    {
                        break;
                    }
                }

                return;
            }

            if (argumentType is TypeParameterType argumentParameter && argumentParameter.DeclaredConstraint is { } declaredConstraint)
            {
                InferTypeArgumentsCore(parameterType, TypeRelations.Materialize(declaredConstraint), state, depth + 1);
                return;
            }

            if (argumentType is UnionType argumentUnion && parameterType is not UnionType)
            {
                InferFromUnionArgument(parameterType, argumentUnion, state, depth);
                return;
            }
        }

        if (parameterType.InstantiationIdentity is { } parameterIdentity &&
            argumentType.InstantiationIdentity is { } argumentIdentity &&
            ReferenceEquals(parameterIdentity.Symbol, argumentIdentity.Symbol) &&
            !parameterIdentity.Equals(argumentIdentity))
        {
            var parameterCount = Math.Max(parameterIdentity.Parameters.Count, parameterIdentity.Arguments.Count);
            var argumentCount = Math.Max(argumentIdentity.Parameters.Count, argumentIdentity.Arguments.Count);
            var identityArgumentCount = Math.Max(parameterCount, argumentCount);
            var completeIdentityArguments = true;
            for (var i = 0; i < identityArgumentCount; i++)
            {
                if (!parameterIdentity.TryGetEffectiveArgument(i, out _) ||
                    !argumentIdentity.TryGetEffectiveArgument(i, out _))
                {
                    completeIdentityArguments = false;
                    break;
                }
            }

            if (completeIdentityArguments)
            {
                for (var i = 0; i < identityArgumentCount; i++)
                {
                    if (parameterIdentity.TryGetEffectiveArgument(i, out var parameterArgument) &&
                        argumentIdentity.TryGetEffectiveArgument(i, out var argumentArgument))
                    {
                        InferTypeArgumentsCore(parameterArgument, argumentArgument, state, depth + 1);
                    }
                }

                return;
            }
        }

        switch (parameterType)
        {
            case TypeParameterType typeParameter:
                state.TryBind(typeParameter.Identity, argumentType);
                return;
            case ArrayType parameterArray when argumentType is ArrayType argumentArray:
                InferTypeArgumentsCore(parameterArray.ElementType, argumentArray.ElementType, state, depth + 1);
                return;
            case ArrayType parameterArray when argumentType is TupleType argumentTuple:
                if (argumentTuple.ElementTypes.Count > 0)
                {
                    InferTypeArgumentsCore(parameterArray.ElementType, new UnionType(argumentTuple.ElementTypes), state, depth + 1);
                }

                return;
            case TupleType parameterTuple when argumentType is TupleType argumentTuple && parameterTuple.ElementTypes.Count == argumentTuple.ElementTypes.Count:
                for (var i = 0; i < parameterTuple.ElementTypes.Count; i++)
                {
                    if (state.IsComplete || state.RemainingSteps <= 0)
                    {
                        break;
                    }

                    InferTypeArgumentsCore(parameterTuple.ElementTypes[i], argumentTuple.ElementTypes[i], state, depth + 1);
                }

                return;
            case UnionType parameterUnion:
                // Provenance: upstream inferFromTypes / inferToMultipleTypes
                // (internal/checker/inference.go). Union constituents are first matched
                // by identity and close generic match, then the remaining constituents
                // are inferred across all source/target pairs with candidate merging.
                InferToUnionTargetType(parameterUnion, argumentType, state, depth);
                return;
            case IntersectionType parameterIntersection when argumentType is IntersectionType argumentIntersection:
                var remainingIntersectionArguments = argumentIntersection.Types.ToList();
                foreach (var parameterMember in parameterIntersection.Types)
                {
                    if (state.IsComplete || state.RemainingSteps <= 0)
                    {
                        break;
                    }

                    if (!TypeRelations.MayContainUnmappedTypeParameter(
                            parameterMember,
                            state.TargetIdentities,
                            state.ReachabilityMapping,
                            state.ActiveChecks))
                    {
                        continue;
                    }

                    var matchIndex = remainingIntersectionArguments.FindIndex(argumentMember =>
                        UnionMemberIdentity(parameterMember) == UnionMemberIdentity(argumentMember));
                    if (matchIndex < 0 && remainingIntersectionArguments.Count > 0)
                    {
                        matchIndex = 0;
                    }

                    if (matchIndex >= 0)
                    {
                        var argumentMember = remainingIntersectionArguments[matchIndex];
                        remainingIntersectionArguments.RemoveAt(matchIndex);
                        InferTypeArgumentsCore(parameterMember, argumentMember, state, depth + 1);
                    }
                }

                return;
            case IntersectionType parameterIntersection:
                {
                    // Provenance: upstream inferToMultipleTypes
                    // (internal/checker/inference.go) infers structural intersection
                    // members, but only infers a single naked type variable. An
                    // intersection of multiple naked variables (for example
                    // DataLast & DataFirst in dual's return type) makes no inference
                    // from a non-intersection source.
                    var directIntersectionParameters = parameterIntersection.Types
                        .OfType<TypeParameterType>()
                        .ToArray();
                    foreach (var parameterMember in parameterIntersection.Types)
                    {
                        if (state.IsComplete || state.RemainingSteps <= 0)
                        {
                            return;
                        }

                        if (parameterMember is TypeParameterType)
                        {
                            continue;
                        }

                        InferTypeArgumentsCore(parameterMember, argumentType, state, depth + 1);
                    }

                    if (directIntersectionParameters.Length == 1 &&
                        !state.IsComplete &&
                        state.RemainingSteps > 0)
                    {
                        InferTypeArgumentsCore(
                            directIntersectionParameters[0],
                            argumentType,
                            state,
                            depth + 1);
                    }

                    return;
                }
            case ObjectType parameterObject when
                parameterObject.Name is { } iterableName &&
                BaseGenericName(iterableName) == "Iterable" &&
                TryGetIterableElementType(argumentType, out var inferableIterableElement):
                var iterableBindingParameters = parameterObject.GenericArguments is { Count: > 0 } genericIterableArguments
                    ? genericIterableArguments
                    : parameterObject.TypeArguments?.Values.ToArray();
                if (iterableBindingParameters is not { Count: > 0 })
                {
                    return;
                }

                InferTypeArgumentsCore(iterableBindingParameters[0], inferableIterableElement, state, depth + 1);
                return;
            case ObjectType parameterObject when
                parameterObject.CallSignatures.Count > 0 &&
                TryGetInferentialFunctionType(argumentType, out var inferableArgumentFunction):
                InferFunctionTypeArguments(
                    parameterObject.CallSignatures[0],
                    inferableArgumentFunction,
                    state,
                    depth);
                return;
            case ObjectType parameterObject when argumentType is ArrayType or TupleType:
                InferFromArrayOrTupleSource(parameterObject, argumentType, state, depth);
                return;
            case ObjectType parameterObject when argumentType is ObjectType argumentObject:
                if (parameterObject.GenericSymbol is not null &&
                    ReferenceEquals(parameterObject.GenericSymbol, argumentObject.GenericSymbol) &&
                    parameterObject.GenericArguments is { Count: > 0 } parameterGenericArguments &&
                    argumentObject.GenericArguments is { Count: > 0 } argumentGenericArguments &&
                    parameterGenericArguments.Count == argumentGenericArguments.Count)
                {
                    for (var i = 0; i < parameterGenericArguments.Count; i++)
                    {
                        if (state.IsComplete || state.RemainingSteps <= 0)
                        {
                            break;
                        }

                        InferTypeArgumentsCore(parameterGenericArguments[i], argumentGenericArguments[i], state, depth + 1);
                    }

                    return;
                }

                if (parameterObject.TypeArguments is { Count: > 0 } parameterArguments &&
                    argumentObject.TypeArguments is { Count: > 0 } argumentArguments &&
                    parameterArguments.Count == argumentArguments.Count &&
                    parameterObject.Name is not null && argumentObject.Name is not null &&
                    BaseGenericName(parameterObject.Name) == BaseGenericName(argumentObject.Name))
                {
                    var left = parameterArguments.Values.ToArray();
                    var right = argumentArguments.Values.ToArray();
                    for (var i = 0; i < left.Length; i++)
                    {
                        if (state.IsComplete || state.RemainingSteps <= 0)
                        {
                            break;
                        }

                        InferTypeArgumentsCore(left[i], right[i], state, depth + 1);
                    }

                    return;
                }

                for (var i = 0; i < parameterObject.ConstructSignatures.Count && i < argumentObject.ConstructSignatures.Count; i++)
                {
                    if (state.IsComplete || state.RemainingSteps <= 0)
                    {
                        return;
                    }

                    var parameterConstructor = parameterObject.ConstructSignatures[i];
                    var argumentConstructor = argumentObject.ConstructSignatures[i];
                    InferTypeArgumentsCore(parameterConstructor.InstanceType, argumentConstructor.InstanceType, state, depth + 1);
                    for (var j = 0; j < parameterConstructor.Parameters.Count && j < argumentConstructor.Parameters.Count; j++)
                    {
                        if (state.IsComplete || state.RemainingSteps <= 0)
                        {
                            break;
                        }

                        InferTypeArgumentsCore(parameterConstructor.Parameters[j].Type, argumentConstructor.Parameters[j].Type, state, depth + 1);
                    }
                }

                for (var i = 0; i < parameterObject.CallSignatures.Count && i < argumentObject.CallSignatures.Count; i++)
                {
                    if (state.IsComplete || state.RemainingSteps <= 0)
                    {
                        return;
                    }

                    var parameterCall = parameterObject.CallSignatures[i];
                    var argumentCall = argumentObject.CallSignatures[i];
                    InferTypeArgumentsCore(parameterCall.ReturnType, argumentCall.ReturnType, state, depth + 1);
                    for (var j = 0; j < parameterCall.Parameters.Count && j < argumentCall.Parameters.Count; j++)
                    {
                        if (state.IsComplete || state.RemainingSteps <= 0)
                        {
                            break;
                        }

                        InferTypeArgumentsCore(parameterCall.Parameters[j].Type, argumentCall.Parameters[j].Type, state, depth + 1);
                    }
                }

                foreach (var deferFunctionProperties in new[] { false, true })
                {
                    foreach (var parameterProperty in parameterObject.Properties)
                    {
                        if (state.IsComplete || state.RemainingSteps <= 0)
                        {
                            break;
                        }

                        var isFunctionProperty =
                            TypeRelations.Materialize(parameterProperty.Type) is FunctionType;
                        if (isFunctionProperty != deferFunctionProperties)
                        {
                            continue;
                        }

                        if (!TypeRelations.MayContainUnmappedTypeParameter(
                                parameterProperty.Type,
                                state.TargetIdentities,
                                state.ReachabilityMapping,
                                state.ActiveChecks))
                        {
                            continue;
                        }

                        var argumentProperty = argumentObject.Properties.FirstOrDefault(property => property.Name == parameterProperty.Name);
                        if (argumentProperty is not null)
                        {
                            InferTypeArgumentsCore(parameterProperty.Type, argumentProperty.Type, state, depth + 1);
                        }
                    }
                }

                foreach (var parameterIndex in parameterObject.IndexSignatures)
                {
                    if (state.IsComplete || state.RemainingSteps <= 0)
                    {
                        break;
                    }

                    if (!TypeRelations.MayContainUnmappedTypeParameter(
                            parameterIndex.ValueType,
                            state.TargetIdentities,
                            state.ReachabilityMapping,
                            state.ActiveChecks))
                    {
                        continue;
                    }

                    // Provenance: pinned typescript-go internal/checker/inference.go
                    // inferFromIndexTypes. An object literal/type literal (or a mapped object
                    // materialized from one) has an inferred index signature whose value type is
                    // the union of its applicable property types, with optional undefined
                    // removed before inference.
                    if (IsInferableIndexSourceObject(argumentObject))
                    {
                        var inferredValueTypes = new List<TsType>();
                        foreach (var argumentProperty in argumentObject.Properties)
                        {
                            if (!IndexSignatureAppliesToPropertyName(parameterIndex.KeyType, argumentProperty.Name))
                            {
                                continue;
                            }

                            var argumentPropertyType = argumentProperty.Type;
                            if (argumentProperty.IsOptional && !TypeRelations.ExactOptionalPropertyTypes)
                            {
                                argumentPropertyType = RemoveUndefinedType(argumentPropertyType);
                            }

                            inferredValueTypes.Add(argumentPropertyType);
                        }

                        foreach (var argumentIndex in argumentObject.IndexSignatures)
                        {
                            if (IndexKeyAppliesToIndexKey(argumentIndex.KeyType, parameterIndex.KeyType))
                            {
                                inferredValueTypes.Add(argumentIndex.ValueType);
                            }
                        }

                        if (inferredValueTypes.Count > 0)
                        {
                            var inferredValueType = inferredValueTypes.Count == 1
                                ? inferredValueTypes[0]
                                : CreateCollapsedUnion(inferredValueTypes);
                            InferTypeArgumentsCore(parameterIndex.ValueType, inferredValueType, state, depth + 1);
                        }
                    }

                    var argumentValueType = argumentObject.IndexSignatures
                        .FirstOrDefault(signature => signature.KeyType.DisplayName == parameterIndex.KeyType.DisplayName)
                        ?.ValueType ?? argumentObject.GetIndexValueType(parameterIndex.KeyType) ?? argumentObject.IndexValueType;
                    if (argumentValueType is not null)
                    {
                        InferTypeArgumentsCore(parameterIndex.ValueType, argumentValueType, state, depth + 1);
                    }
                }

                if (parameterObject.IndexValueType is { } parameterIndexValue &&
                    !state.IsComplete &&
                    state.RemainingSteps > 0 &&
                    TypeRelations.MayContainUnmappedTypeParameter(
                        parameterIndexValue,
                        state.TargetIdentities,
                        state.ReachabilityMapping,
                        state.ActiveChecks))
                {
                    var argumentValueType = argumentObject.GetIndexValueType(PrimitiveType.String) ??
                        argumentObject.IndexValueType;
                    if (argumentValueType is not null)
                    {
                        InferTypeArgumentsCore(parameterIndexValue, argumentValueType, state, depth + 1);
                    }
                }

                return;
            case ConstructorType parameterConstructor when argumentType is ConstructorType argumentConstructor:
                InferTypeArgumentsCore(parameterConstructor.InstanceType, argumentConstructor.InstanceType, state, depth + 1);
                for (var i = 0; i < parameterConstructor.Parameters.Count && i < argumentConstructor.Parameters.Count; i++)
                {
                    if (state.IsComplete || state.RemainingSteps <= 0)
                    {
                        break;
                    }

                    InferTypeArgumentsCore(parameterConstructor.Parameters[i].Type, argumentConstructor.Parameters[i].Type, state, depth + 1);
                }

                return;
            case FunctionType parameterFunction:
                if (!TryGetInferentialFunctionType(argumentType, out var argumentFunction))
                {
                    return;
                }

                InferFunctionTypeArguments(parameterFunction, argumentFunction, state, depth);
                return;
            case MappedType parameterMapped:
                TryInferFromMappedType(parameterMapped, argumentType, state, depth);
                return;
        }
    }

    // Provenance: internal/checker/checker.go getSimplifiedIndexedAccessTypeWorker. Only the
    // inference-relevant subset is mirrored here: index union distribution, object union and
    // intersection distribution for non-instantiable indexes, and substitution of a generic
    // mapped type template. Returns null when the access does not simplify.
    private static TsType? TrySimplifyIndexedAccessForInference(TsType rawType, int depth)
    {
        if (depth > 16)
        {
            return null;
        }

        var type = TypeRelations.Materialize(rawType);
        TsType accessObject;
        TsType accessIndex;
        switch (type)
        {
            case IndexedAccessType indexed:
                accessObject = indexed.ObjectType;
                accessIndex = indexed.IndexType;
                break;
            case IntersectionAwareIndexedAccess intersectionIndexed:
                accessObject = intersectionIndexed.ObjectType;
                accessIndex = intersectionIndexed.IndexType;
                break;
            default:
                return null;
        }

        var objectType = TrySimplifyIndexedAccessForInference(accessObject, depth + 1) ?? accessObject;
        var indexType = TrySimplifyIndexedAccessForInference(accessIndex, depth + 1) ?? accessIndex;

        // T[A | B] -> T[A] | T[B] (reading positions).
        if (TypeRelations.Materialize(indexType) is UnionType indexUnion)
        {
            var members = new List<TsType>(indexUnion.Types.Count);
            foreach (var member in indexUnion.Types)
            {
                members.Add(TrySimplifyIndexedAccessForInference(new IndexedAccessType(objectType, member), depth + 1)
                    ?? new IndexedAccessType(objectType, member));
            }

            return members.Count == 1 ? members[0] : new UnionType(members);
        }

        var materializedIndex = TypeRelations.Materialize(indexType);
        if (materializedIndex is not DeferredType && !TypeOperations.ContainsUnresolved(materializedIndex))
        {
            var materializedObject = TypeRelations.Materialize(objectType);
            if (materializedObject is UnionType objectUnion)
            {
                var members = new List<TsType>(objectUnion.Types.Count);
                foreach (var member in objectUnion.Types)
                {
                    members.Add(TrySimplifyIndexedAccessForInference(new IndexedAccessType(member, indexType), depth + 1)
                        ?? new IndexedAccessType(member, indexType));
                }

                return members.Count == 1 ? members[0] : new UnionType(members);
            }

            if (materializedObject is IntersectionType objectIntersection)
            {
                var members = new List<TsType>(objectIntersection.Types.Count);
                foreach (var member in objectIntersection.Types)
                {
                    members.Add(TrySimplifyIndexedAccessForInference(new IndexedAccessType(member, indexType), depth + 1)
                        ?? new IndexedAccessType(member, indexType));
                }

                return new IntersectionType(members);
            }
        }

        // { [P in K]: E }[X] -> E[P := X] when K is still a generic index type. Keep the
        // mapped type itself: materializing a mapped type with a generic constraint would
        // replace it with an unresolved proxy object type.
        var mappedObject = objectType is MappedType directMapped ? directMapped : TypeRelations.Materialize(objectType);
        if (mappedObject is MappedType mapped &&
            mapped.NameType is null &&
            IsGenericMappedConstraint(mapped.Constraint))
        {
            var template = mapped.ValueType ?? PrimitiveType.Any;
            var instantiated = TypeRelations.Materialize(
                TypeRelations.Substitute(template, TypeMapper.Simple(mapped.Parameter, accessIndex)));
            if (TypeRelations.GetCombinedMappedTypeOptionality(mapped) > 0 &&
                (instantiated is not UnionType instantiatedUnion ||
                 !instantiatedUnion.Types.Any(static member => member is PrimitiveType { DisplayName: "undefined" })))
            {
                instantiated = new UnionType([instantiated, PrimitiveType.Undefined]);
            }

            return TrySimplifyIndexedAccessForInference(instantiated, depth + 1) ?? instantiated;
        }

        return null;
    }

    private static bool IsGenericMappedConstraint(TsType rawConstraint)
    {
        var constraint = TypeRelations.Materialize(rawConstraint);
        return constraint switch
        {
            TypeParameterType or InferTypePlaceholder or KeyOfType => true,
            UnionType union => union.Types.Any(IsGenericMappedConstraint),
            IntersectionType intersection => intersection.Types.Any(IsGenericMappedConstraint),
            TemplateLiteralType template => template.Types.Any(IsGenericMappedConstraint),
            _ => false,
        };
    }

    // Provenance: pinned typescript-go internal/checker/inference.go inferFromTypes
    // (target union pre-matching), inferToMultipleTypes, and getCovariantInference.
    // A union target first removes constituents that identically or closely match
    // source constituents, then infers across every remaining source/target pair.
    // Candidates for the same type parameter are accumulated with their traversal
    // priority and combined only after the union traversal finishes, so a narrower
    // candidate cannot hide a wider one by binding the eager mapping first.
    private static void InferToUnionTargetType(
        UnionType parameterUnion,
        TsType argumentType,
        InferenceState state,
        int depth)
    {
        var originalSource = argumentType;
        var originalSourceUnion = argumentType as UnionType;
        // Union targets can retain an aliased union as a nested display member (or be an
        // alias union themselves). Flatten both sides for that case so the wrapper does not
        // hide bare type variables; keep existing source grouping for other target unions.
        var hasAliasedTargetUnion = parameterUnion.AliasDisplayName is not null ||
            parameterUnion.Types.Any(static member => member is UnionType);
        var sources = originalSourceUnion is not null
            ? hasAliasedTargetUnion
                ? GetInferenceUnionTypes(originalSourceUnion)
                : originalSourceUnion.Types.ToList()
            : [argumentType];
        var targets = GetInferenceUnionTypes(parameterUnion);
        var candidates = new InferenceCandidateAccumulator();

        (sources, targets) = InferFromMatchingTypes(
            sources,
            targets,
            state,
            depth,
            candidates,
            IsTypeOrBaseIdenticalForInference,
            sort: false);
        (sources, targets) = InferFromMatchingTypes(
            sources,
            targets,
            state,
            depth,
            candidates,
            IsTypeCloselyMatchedForInference,
            sort: true);

        if (targets.Count == 0)
        {
            candidates.BindTo(state);
            return;
        }

        if (sources.Count == 0)
        {
            using (state.WithPriority(state.Priority | InferencePriority.NakedTypeVariable))
            {
                InferPairIntoAccumulator(
                    targets.Count == 1 ? targets[0] : new UnionType(targets),
                    originalSource,
                    state,
                    candidates,
                    depth);
            }

            candidates.BindTo(state);
            return;
        }

        var reducedSource = sources.Count == 1
            ? sources[0]
            : originalSourceUnion is not null &&
              !hasAliasedTargetUnion &&
              sources.Count == originalSourceUnion.Types.Count
                ? originalSourceUnion
                : new UnionType(sources);
        if (targets.Count == 1)
        {
            InferPairIntoAccumulator(targets[0], reducedSource, state, candidates, depth);
            candidates.BindTo(state);
            return;
        }

        InferToMultipleTypes(reducedSource, targets, state, candidates, depth);
        candidates.BindTo(state);
    }

    private static (List<TsType> Sources, List<TsType> Targets) InferFromMatchingTypes(
        List<TsType> sources,
        List<TsType> targets,
        InferenceState state,
        int depth,
        InferenceCandidateAccumulator candidates,
        Func<TsType, TsType, bool> matches,
        bool sort)
    {
        var matchedSources = new List<TsType>();
        var matchedTargets = new List<TsType>();
        foreach (var target in targets)
        {
            foreach (var source in sources)
            {
                if (state.RemainingSteps <= 0)
                {
                    break;
                }

                if (!matches(source, target))
                {
                    continue;
                }

                if (!sort)
                {
                    if (!IsInferenceInertTarget(target))
                    {
                        InferPairIntoAccumulator(target, source, state, candidates, depth);
                    }
                }

                AddReferenceUnique(matchedSources, source);
                AddReferenceUnique(matchedTargets, target);
            }
        }

        if (sort)
        {
            var orderedTargets = matchedTargets
                .Select((target, index) => (
                    Target: target,
                    Index: index,
                    Depth: GetInferenceTypeDepth(target, 3)))
                .OrderByDescending(static item => item.Depth)
                .ThenBy(static item => TypeRelations.InferenceTypeKey(item.Target), StringComparer.Ordinal)
                .ThenBy(static item => item.Target.DisplayName, StringComparer.Ordinal)
                .ThenBy(static item => item.Index)
                .Select(static item => item.Target)
                .ToArray();
            foreach (var target in orderedTargets)
            {
                if (state.RemainingSteps <= 0)
                {
                    break;
                }

                foreach (var source in matchedSources)
                {
                    if (matches(source, target))
                    {
                        if (!IsInferenceInertTarget(target))
                        {
                            InferPairIntoAccumulator(target, source, state, candidates, depth);
                        }
                    }
                }
            }
        }

        var remainingSources = matchedSources.Count == 0
            ? sources
            : sources.Where(source => !ContainsReference(matchedSources, source)).ToList();
        var remainingTargets = matchedTargets.Count == 0
            ? targets
            : targets.Where(target => !ContainsReference(matchedTargets, target)).ToList();
        return (remainingSources, remainingTargets);
    }

    private static void InferToMultipleTypes(
        TsType source,
        IReadOnlyList<TsType> targets,
        InferenceState state,
        InferenceCandidateAccumulator candidates,
        int depth)
    {
        var sources = source is UnionType sourceUnion
            ? sourceUnion.Types.ToList()
            : [source];
        var nakedTypeVariables = new List<TypeParameterType>();
        var matched = new bool[sources.Count];
        foreach (var target in targets)
        {
            if (state.RemainingSteps <= 0)
            {
                break;
            }

            if (TryGetTargetTypeParameter(state, target, out var nakedTarget))
            {
                nakedTypeVariables.Add(nakedTarget);
                continue;
            }

            if (IsInferenceInertTarget(target))
            {
                continue;
            }

            for (var sourceIndex = 0; sourceIndex < sources.Count; sourceIndex++)
            {
                if (state.RemainingSteps <= 0)
                {
                    break;
                }

                var recordedPriority = InferPairIntoAccumulator(
                    target,
                    sources[sourceIndex],
                    state,
                    candidates,
                    depth);
                if (recordedPriority == state.Priority)
                {
                    matched[sourceIndex] = true;
                }
            }
        }

        if (nakedTypeVariables.Count == 0)
        {
            if (GetSingleTypeVariableFromIntersectionTargets(state, targets) is { } intersectionTypeVariable &&
                state.RemainingSteps > 0)
            {
                using (state.WithPriority(state.Priority | InferencePriority.NakedTypeVariable))
                {
                    InferPairIntoAccumulator(intersectionTypeVariable, source, state, candidates, depth);
                }
            }

            return;
        }

        if (nakedTypeVariables.Count == 1)
        {
            var unmatched = new List<TsType>();
            for (var sourceIndex = 0; sourceIndex < sources.Count; sourceIndex++)
            {
                if (!matched[sourceIndex])
                {
                    unmatched.Add(sources[sourceIndex]);
                }
            }

            if (unmatched.Count > 0)
            {
                var unmatchedSource = unmatched.Count == 1 ? unmatched[0] : new UnionType(unmatched);
                InferPairIntoAccumulator(
                    nakedTypeVariables[0],
                    unmatchedSource,
                    state,
                    candidates,
                    depth);
                return;
            }
        }

        foreach (var nakedTypeVariable in nakedTypeVariables)
        {
            if (state.RemainingSteps <= 0)
            {
                break;
            }

            using (state.WithPriority(state.Priority | InferencePriority.NakedTypeVariable))
            {
                InferPairIntoAccumulator(nakedTypeVariable, source, state, candidates, depth);
            }
        }
    }

    private static InferencePriority InferPairIntoAccumulator(
        TsType targetType,
        TsType sourceType,
        InferenceState state,
        InferenceCandidateAccumulator candidates,
        int depth)
    {
        if (state.RemainingSteps <= 0)
        {
            return InferencePriority.MaxValue;
        }

        var branch = state.CreateBranch(state.RemainingSteps, recordBoundPriorities: true);
        var branchBudget = branch.RemainingSteps;
        InferTypeArgumentsCore(targetType, sourceType, branch, depth + 1);
        state.RemainingSteps = Math.Max(
            0,
            state.RemainingSteps - Math.Max(1, branchBudget - branch.RemainingSteps));
        candidates.Merge(branch, state.Mapping);
        return branch.MinRecordedPriority;
    }

    private static bool TryGetTargetTypeParameter(
        InferenceState state,
        TsType type,
        out TypeParameterType parameter)
    {
        if (type is TypeParameterType direct && state.TargetIdentities.Contains(direct.Identity))
        {
            parameter = direct;
            return true;
        }

        parameter = null!;
        return false;
    }

    private static bool IsInferenceInertTarget(TsType type) =>
        type is PrimitiveType or LiteralType or EnumType or OpaqueType or ErrorType;

    private static TypeParameterType? GetSingleTypeVariableFromIntersectionTargets(
        InferenceState state,
        IReadOnlyList<TsType> targets)
    {
        TypeParameterType? typeVariable = null;
        foreach (var target in targets)
        {
            if (TypeRelations.Materialize(target) is not IntersectionType intersection)
            {
                return null;
            }

            var variable = intersection.Types
                .OfType<TypeParameterType>()
                .FirstOrDefault(parameter => state.TargetIdentities.Contains(parameter.Identity));
            if (variable is null ||
                typeVariable is not null && !ReferenceEquals(variable.Identity, typeVariable.Identity))
            {
                return null;
            }

            typeVariable = variable;
        }

        return typeVariable;
    }

    private static bool IsTypeOrBaseIdenticalForInference(TsType rawSource, TsType rawTarget)
    {
        var source = TypeRelations.Materialize(rawSource);
        var target = TypeRelations.Materialize(rawTarget);
        if (AreKnownIdentical(source, target))
        {
            return true;
        }

        return target switch
        {
            PrimitiveType { DisplayName: "string" } => source is LiteralType { BaseType.DisplayName: "string" },
            PrimitiveType { DisplayName: "number" } => source is LiteralType { BaseType.DisplayName: "number" },
            _ => false,
        };
    }

    private static bool IsTypeCloselyMatchedForInference(TsType rawSource, TsType rawTarget)
    {
        if (rawSource is TypeAliasReference sourceAliasReference &&
            rawTarget is TypeAliasReference targetAliasReference &&
            ReferenceEquals(sourceAliasReference.Alias, targetAliasReference.Alias) &&
            (sourceAliasReference.Arguments.Count > 0 || targetAliasReference.Arguments.Count > 0))
        {
            return true;
        }

        var source = TypeRelations.Materialize(rawSource);
        var target = TypeRelations.Materialize(rawTarget);
        if (source.InstantiationIdentity is { } sourceIdentity &&
            target.InstantiationIdentity is { } targetIdentity &&
            ReferenceEquals(sourceIdentity.Symbol, targetIdentity.Symbol) &&
            (sourceIdentity.Arguments.Count > 0 || targetIdentity.Arguments.Count > 0))
        {
            return true;
        }

        if (source is ObjectType sourceObject &&
            target is ObjectType targetObject &&
            sourceObject.GenericSymbol is not null &&
            ReferenceEquals(sourceObject.GenericSymbol, targetObject.GenericSymbol))
        {
            return true;
        }

        return source is ArrayType sourceArray &&
            target is ArrayType targetArray &&
            sourceArray.IsReadonly == targetArray.IsReadonly;
    }

    private static int GetInferenceTypeDepth(TsType rawType, int maxDepth)
    {
        if (maxDepth <= 0)
        {
            return 0;
        }

        if (rawType is TypeAliasReference rawAlias && rawAlias.Arguments.Count > 0)
        {
            return 1 + rawAlias.Arguments.Max(argument => GetInferenceTypeDepth(argument, maxDepth - 1));
        }

        var type = TypeRelations.Materialize(rawType);
        if (type.InstantiationIdentity is { Arguments.Count: > 0 } identity)
        {
            return 1 + identity.Arguments.Max(argument => GetInferenceTypeDepth(argument, maxDepth - 1));
        }

        switch (type)
        {
            case ObjectType { GenericArguments.Count: > 0 } obj:
                return 1 + obj.GenericArguments.Max(argument => GetInferenceTypeDepth(argument, maxDepth - 1));
            case ArrayType array:
                return 1 + GetInferenceTypeDepth(array.ElementType, maxDepth - 1);
            case TupleType tuple when tuple.ElementTypes.Count > 0:
                return 1 + tuple.ElementTypes.Max(element => GetInferenceTypeDepth(element, maxDepth - 1));
            case UnionType union when union.Types.Count > 0:
                return union.Types.Max(member => GetInferenceTypeDepth(member, maxDepth));
            case IntersectionType intersection when intersection.Types.Count > 0:
                return intersection.Types.Max(member => GetInferenceTypeDepth(member, maxDepth));
            default:
                return 0;
        }
    }

    private static void AddReferenceUnique(List<TsType> list, TsType type)
    {
        if (!ContainsReference(list, type))
        {
            list.Add(type);
        }
    }

    private static bool ContainsReference(List<TsType> list, TsType type)
    {
        foreach (var existing in list)
        {
            if (ReferenceEquals(existing, type))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class InferenceCandidateAccumulator
    {
        private readonly Dictionary<object, InferenceCandidateSet> _sets = new(ReferenceEqualityComparer.Instance);

        public void Merge(InferenceState branch, Dictionary<object, TsType> parentMapping)
        {
            foreach (var pair in branch.Mapping)
            {
                if (parentMapping.TryGetValue(pair.Key, out var parentCandidate) &&
                    ReferenceEquals(pair.Value, parentCandidate))
                {
                    continue;
                }

                if (!_sets.TryGetValue(pair.Key, out var set))
                {
                    _sets[pair.Key] = set = new InferenceCandidateSet();
                }

                branch.TryGetBoundPriority(pair.Key, out var priority);
                if (priority == set.Priority &&
                    set.Candidates.Any(existing => ReferenceEquals(existing, pair.Value) || AreKnownIdentical(existing, pair.Value)))
                {
                    continue;
                }

                set.Add(pair.Value, priority);
            }
        }

        public void BindTo(InferenceState state)
        {
            foreach (var pair in _sets)
            {
                if (state.RemainingSteps <= 0)
                {
                    break;
                }

                var combined = pair.Value.GetCovariantInference(
                    CombineInferenceCandidatesAsUnion,
                    CombineInferenceCandidates,
                    static candidate => candidate);
                if (combined is not null)
                {
                    state.TryBind(pair.Key, combined, priority: pair.Value.Priority);
                }
            }
        }
    }

    // Provenance: upstream inferFromTypes (internal/checker/inference.go) iterates every
    // constituent of a union source and records each inferred candidate in InferenceInfo
    // using the active traversal priority; getInferredType -> getCovariantInference then
    // combines the candidates with getUnionTypeEx(..., UnionReductionSubtype) when the
    // candidate priority implies combination (PriorityImpliesCombination), and otherwise
    // with getCommonSupertype (including the same-base literal union rule).  Our eager
    // mapping binds on the first candidate, so each constituent is evaluated against a
    // branch of the current mapping and accumulated into InferenceCandidateSet instances
    // before the combined candidates are bound below.
    private static void InferFromUnionArgument(
        TsType parameterType,
        UnionType argumentUnion,
        InferenceState state,
        int depth)
    {
        var baseMapping = state.Mapping;
        var candidateSets = new Dictionary<object, InferenceCandidateSet>(ReferenceEqualityComparer.Instance);
        foreach (var member in argumentUnion.Types)
        {
            if (state.RemainingSteps <= 0)
            {
                break;
            }

            var branch = state.CreateBranch(state.RemainingSteps);
            var branchBudget = branch.RemainingSteps;
            InferTypeArgumentsCore(parameterType, member, branch, depth + 1);
            state.RemainingSteps = Math.Max(0, state.RemainingSteps - Math.Max(1, branchBudget - branch.RemainingSteps));
            foreach (var pair in branch.Mapping)
            {
                if (baseMapping.TryGetValue(pair.Key, out var baseCandidate) &&
                    ReferenceEquals(pair.Value, baseCandidate))
                {
                    continue;
                }

                if (!candidateSets.TryGetValue(pair.Key, out var set))
                {
                    candidateSets[pair.Key] = set = new InferenceCandidateSet();
                }

                var priority = branch.Priority;
                if (priority == set.Priority &&
                    set.Candidates.Any(existing => ReferenceEquals(existing, pair.Value) || AreKnownIdentical(existing, pair.Value)))
                {
                    continue;
                }

                // Mirrors the priority reset/add branch of upstream inferFromTypes:
                // a higher-precedence priority replaces the accumulated candidates and
                // equal-priority candidates accumulate (deduplicated above).
                set.Add(pair.Value, priority);
            }
        }

        foreach (var pair in candidateSets)
        {
            if (state.RemainingSteps <= 0)
            {
                break;
            }

            var combined = pair.Value.GetCovariantInference(
                CombineInferenceCandidatesAsUnion,
                CombineInferenceCandidates,
                // Widening stays centralized in InferenceState.TryBind with the branch
                // deferWidening flag, so literal unions collected from branches remain exact.
                static candidate => candidate);
            if (combined is not null)
            {
                state.TryBind(pair.Key, combined);
            }
        }
    }

    // Provenance: pinned typescript-go internal/checker/inference.go inferFromTypes exposes
    // every constituent of a target union. Union aliases are retained as nested display
    // members here, so flatten target constituents for inference-only traversal; otherwise
    // a nested alias wrapper can hide its bare type variable and other target members.
    private static List<TsType> GetInferenceUnionTypes(UnionType union)
    {
        var types = new List<TsType>();
        foreach (var member in union.Types)
        {
            AddInferenceUnionMember(member, types, 0);
        }

        return types;

        static void AddInferenceUnionMember(TsType type, List<TsType> result, int depth)
        {
            if (type is UnionType nested && depth < 32)
            {
                foreach (var member in nested.Types)
                {
                    AddInferenceUnionMember(member, result, depth + 1);
                }

                return;
            }

            if (!result.Any(existing => ReferenceEquals(existing, type)))
            {
                result.Add(type);
            }
        }
    }

    // Provenance: upstream getCovariantInference (internal/checker/inference.go) uses
    // getUnionTypeEx(baseCandidates, UnionReductionSubtype, ...) when the candidate priority
    // intersects PriorityImpliesCombination (ReturnType | MappedTypeConstraint | LiteralKeyof).
    private static TsType CombineInferenceCandidatesAsUnion(IReadOnlyList<TsType> candidates)
    {
        if (candidates.Count == 0)
        {
            return PrimitiveType.Unknown;
        }

        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        if (candidates.Any(static candidate => candidate is PrimitiveType { IsAny: true }))
        {
            return PrimitiveType.Any;
        }

        var distinct = new List<TsType>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (!distinct.Any(existing => ReferenceEquals(existing, candidate) || AreKnownIdentical(existing, candidate)))
            {
                distinct.Add(candidate);
            }
        }

        var reduced = new List<TsType>(distinct.Count);
        foreach (var candidate in distinct)
        {
            var subsumed = false;
            for (var i = 0; i < reduced.Count; i++)
            {
                var existing = reduced[i];
                if (!TypeRelations.IsAssignableTo(existing, candidate))
                {
                    continue;
                }

                if (!TypeRelations.IsAssignableTo(candidate, existing))
                {
                    reduced[i] = candidate;
                }

                subsumed = true;
                break;
            }

            if (!subsumed &&
                !reduced.Any(existing => TypeRelations.IsAssignableTo(candidate, existing)))
            {
                reduced.Add(candidate);
            }
        }

        return reduced.Count switch
        {
            0 => PrimitiveType.Unknown,
            1 => reduced[0],
            _ => new UnionType(reduced),
        };
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/inference.go getCommonSupertype / getSingleCommonSupertype /
    // literalTypesWithSameBaseType. Non-combining inference strips nullish constituents
    // from each candidate before selecting a common supertype (or a same-base literal
    // union), then restores the combined nullable flags.
    private static TsType CombineInferenceCandidates(IReadOnlyList<TsType> candidates)
    {
        if (candidates.Count == 0)
        {
            return PrimitiveType.Unknown;
        }

        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        if (candidates.Any(static candidate => candidate is PrimitiveType { IsAny: true }))
        {
            return PrimitiveType.Any;
        }

        var unique = new List<TsType>(candidates.Count);
        foreach (var rawCandidate in candidates)
        {
            var candidate = TypeRelations.Materialize(rawCandidate);
            if (candidate.IsAny)
            {
                return PrimitiveType.Any;
            }

            if (!unique.Any(existing =>
                    ReferenceEquals(existing, candidate) || AreKnownIdentical(existing, candidate)))
            {
                unique.Add(candidate);
            }
        }

        if (unique.Count == 1)
        {
            return unique[0];
        }

        var hasNull = false;
        var hasUndefined = false;
        foreach (var candidate in unique)
        {
            CollectInferenceNullableFlags(candidate, ref hasNull, ref hasUndefined);
        }

        var primary = new TsType[unique.Count];
        for (var i = 0; i < unique.Count; i++)
        {
            primary[i] = TypeRelations.StrictNullChecks
                ? RemoveInferenceNullish(unique[i])
                : unique[i];
        }

        TsType supertype;
        if (primary.All(static type => type.IsNever))
        {
            supertype = PrimitiveType.Never;
        }
        else if (InferenceLiteralTypesWithSameBaseType(primary))
        {
            supertype = new UnionType(primary);
        }
        else
        {
            var candidate = FindLeftmostInferenceType(primary, IsStrictSubtypeForInference);
            if (primary.All(type =>
                    ReferenceEquals(type, candidate) ||
                    AreKnownIdentical(type, candidate) ||
                    IsStrictSubtypeForInference(type, candidate)))
            {
                supertype = candidate;
            }
            else
            {
                supertype = FindLeftmostInferenceType(primary, TypeRelations.IsAssignableTo);
            }
        }

        if (!hasNull && !hasUndefined)
        {
            return supertype;
        }

        var members = new List<TsType>(3) { supertype };
        if (hasNull)
        {
            members.Add(PrimitiveType.Null);
        }

        if (hasUndefined)
        {
            members.Add(PrimitiveType.Undefined);
        }

        return new UnionType(members);
    }

    private static void CollectInferenceNullableFlags(TsType rawType, ref bool hasNull, ref bool hasUndefined)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case UnionType union:
                foreach (var member in union.Types)
                {
                    CollectInferenceNullableFlags(member, ref hasNull, ref hasUndefined);
                }

                break;
            case PrimitiveType { DisplayName: "null" }:
                hasNull = true;
                break;
            case PrimitiveType { DisplayName: "undefined" }:
                hasUndefined = true;
                break;
        }
    }

    private static TsType RemoveInferenceNullish(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is UnionType union)
        {
            var kept = new List<TsType>(union.Types.Count);
            foreach (var member in union.Types)
            {
                var narrowed = RemoveInferenceNullish(member);
                if (!narrowed.IsNever)
                {
                    kept.Add(narrowed);
                }
            }

            return kept.Count switch
            {
                0 => PrimitiveType.Never,
                1 => kept[0],
                _ => new UnionType(kept),
            };
        }

        return type is PrimitiveType { DisplayName: "null" or "undefined" }
            ? PrimitiveType.Never
            : type;
    }

    private static bool InferenceLiteralTypesWithSameBaseType(IReadOnlyList<TsType> types)
    {
        PrimitiveType? commonBaseType = null;
        foreach (var rawType in types)
        {
            var type = TypeRelations.Materialize(rawType);
            if (type.IsNever)
            {
                continue;
            }

            if (type is not LiteralType literal)
            {
                return false;
            }

            if (commonBaseType is null)
            {
                commonBaseType = literal.BaseType;
                continue;
            }

            if (!ReferenceEquals(literal.BaseType, commonBaseType) &&
                !TypeRelations.AreIdentical(literal.BaseType, commonBaseType))
            {
                return false;
            }
        }

        return true;
    }

    private static TsType FindLeftmostInferenceType(IReadOnlyList<TsType> types, Func<TsType, TsType, bool> related)
    {
        TsType? candidate = null;
        foreach (var type in types)
        {
            if (candidate is null || related(candidate, type))
            {
                candidate = type;
            }
        }

        return candidate ?? PrimitiveType.Never;
    }

    private static bool IsStrictSubtypeForInference(TsType source, TsType target) =>
        !ReferenceEquals(source, target) &&
        !AreKnownIdentical(source, target) &&
        TypeRelations.IsAssignableTo(source, target);

    private static void InferFromIntersectionArgument(
        TsType parameterType,
        IntersectionType argumentType,
        InferenceState state,
        int depth)
    {
        if (TypeRelations.Materialize(parameterType) is ObjectType { Name: { } parameterName })
        {
            var parameterBaseName = BaseGenericName(parameterName);
            var matchingMembers = argumentType.Types
                .Where(member => TypeRelations.Materialize(member) is ObjectType { Name: { } memberName } &&
                    BaseGenericName(memberName) == parameterBaseName)
                .ToArray();
            if (matchingMembers.Length > 0)
            {
                foreach (var member in matchingMembers)
                {
                    InferTypeArgumentsCore(parameterType, member, state, depth + 1);
                    if (state.IsComplete || state.RemainingSteps <= 0)
                    {
                        return;
                    }
                }

                return;
            }
        }

        foreach (var member in argumentType.Types)
        {
            InferTypeArgumentsCore(parameterType, member, state, depth + 1);
            if (state.IsComplete || state.RemainingSteps <= 0)
            {
                break;
            }
        }
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/inference.go inferToMappedType / inferTypeForHomomorphicMappedType /
    // createReverseMappedType / inferReverseMappedType. A homomorphic mapped type over an
    // open type parameter is inferred in reverse from the source shape: arrays and tuples
    // map element-wise, and object literals retain one inferred entry per source key.
    private static bool TryInferFromMappedType(
        MappedType mapped,
        TsType argumentType,
        InferenceState state,
        int depth)
    {
        if (mapped.NameType is not null || mapped.ValueType is null || depth > 16)
        {
            return false;
        }

        return TryInferToMappedTypeConstraint(mapped, mapped.Constraint, argumentType, state, depth);
    }

    private static bool TryInferToMappedTypeConstraint(
        MappedType mapped,
        TsType rawConstraint,
        TsType argumentType,
        InferenceState state,
        int depth)
    {
        if (rawConstraint is NoInferType)
        {
            return false;
        }

        var constraint = TypeRelations.Materialize(rawConstraint);
        switch (constraint)
        {
            case UnionType union:
            {
                var result = false;
                foreach (var member in union.Types)
                {
                    result = TryInferToMappedTypeConstraint(mapped, member, argumentType, state, depth) || result;
                }

                return result;
            }
            case IntersectionType intersection:
            {
                var result = false;
                foreach (var member in intersection.Types)
                {
                    result = TryInferToMappedTypeConstraint(mapped, member, argumentType, state, depth) || result;
                }

                return result;
            }
            case KeyOfType keyOf:
            {
                var target = TypeRelations.Materialize(keyOf.Target);
                if (target is TypeParameterType targetParameter &&
                    state.TargetIdentities.Contains(targetParameter.Identity) &&
                    !state.Mapping.ContainsKey(targetParameter.Identity))
                {
                    var source = TypeRelations.Materialize(argumentType);
                    var inferredType = CreateReverseMappedType(source, mapped, keyOf, depth + 1);
                    if (inferredType is not null)
                    {
                        var priority = ContainsContextSensitivePlaceholder(source)
                            ? InferencePriority.PartialHomomorphicMappedType
                            : InferencePriority.HomomorphicMappedType;
                        using (state.WithPriority(priority))
                        {
                            // Fresh literals in an object/array literal argument are widened while
                            // building the context-free aggregate type. Preserve literal types
                            // already present on declared source types (for example the contextual
                            // return type of Object.freeze({ status: "aborted" })).
                            state.TryBind(targetParameter.Identity, inferredType, deferWidening: true);
                        }
                    }
                }

                return true;
            }
            default:
                return false;
        }
    }

    private static TsType? CreateReverseMappedType(
        TsType source,
        MappedType mapped,
        KeyOfType constraint,
        int depth)
    {
        if (depth > 16 || !IsReverseMappableSource(source))
        {
            return null;
        }

        switch (source)
        {
            case ArrayType array:
            {
                var elementType = InferReverseMappedType(array.ElementType, mapped, constraint, depth + 1);
                return elementType is null ? null : new ArrayType(elementType, array.IsReadonly);
            }
            case TupleType tuple:
            {
                var elementTypes = new List<TsType>(tuple.ElementTypes.Count);
                foreach (var element in tuple.ElementTypes)
                {
                    var inferredElement = InferReverseMappedType(element, mapped, constraint, depth + 1);
                    if (inferredElement is null)
                    {
                        return null;
                    }

                    elementTypes.Add(inferredElement);
                }

                return new TupleType(elementTypes, tuple.IsReadonly, tuple.OptionalElements, tuple.DeclaredElementTypes, tuple.RestElements);
            }
            case ObjectType obj:
            {
                var properties = new List<TsProperty>(obj.Properties.Count);
                foreach (var property in obj.Properties)
                {
                    var inferredProperty = InferReverseMappedType(property.Type, mapped, constraint, depth + 1);
                    properties.Add(property with { Type = inferredProperty ?? PrimitiveType.Unknown });
                }

                return new ObjectType(null, () => properties);
            }
            default:
                return null;
        }
    }

    private static TsType? InferReverseMappedType(
        TsType source,
        MappedType mapped,
        KeyOfType constraint,
        int depth)
    {
        var sourceType = TypeRelations.Materialize(source);
        if (depth > 16)
        {
            return PrimitiveType.Unknown;
        }

        var placeholder = new TypeParameterType(mapped.Parameter.Name, identity: new object());
        var template = mapped.ValueType is null
            ? PrimitiveType.Any
            : RewriteReverseMappedTemplate(
                mapped.ValueType,
                constraint.Target,
                mapped.Parameter,
                placeholder,
                new HashSet<TsType>(ReferenceEqualityComparer.Instance),
                0);
        var miniMapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        var miniState = new InferenceState(miniMapping, [placeholder], 1024, deferWidening: true);
        InferTypeArgumentsCore(template, sourceType, miniState, 0);
        return miniMapping.TryGetValue(placeholder.Identity, out var inferred)
            ? inferred
            : PrimitiveType.Unknown;
    }

    private static bool IsReverseMappableSource(TsType rawSource)
    {
        var source = TypeRelations.Materialize(rawSource);
        return source switch
        {
            ArrayType array => IsPartiallyInferableType(array.ElementType),
            TupleType tuple => tuple.ElementTypes.Any(IsPartiallyInferableType),
            ObjectType obj => (obj.Properties.Count != 0 || obj.IndexSignatures.Count != 0 || obj.IndexValueType is not null) &&
                IsPartiallyInferableType(obj),
            UnionType union => union.Types.Any(IsReverseMappableSource),
            _ => false,
        };
    }

    private static bool IsPartiallyInferableType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ContextSensitivePlaceholderType => false,
            ObjectType { Name: null } obj => obj.Properties.Any(static property => IsPartiallyInferableType(property.Type)),
            TupleType tuple => tuple.ElementTypes.Any(IsPartiallyInferableType),
            ArrayType array => IsPartiallyInferableType(array.ElementType),
            _ => true,
        };
    }

    private static bool ContainsContextSensitivePlaceholder(TsType rawType, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ContextSensitivePlaceholderType => true,
            ObjectType { Name: null } obj => obj.Properties.Any(property => ContainsContextSensitivePlaceholder(property.Type, depth + 1)),
            TupleType tuple => tuple.ElementTypes.Any(element => ContainsContextSensitivePlaceholder(element, depth + 1)),
            ArrayType array => ContainsContextSensitivePlaceholder(array.ElementType, depth + 1),
            FunctionType function => function.Parameters.Any(parameter => ContainsContextSensitivePlaceholder(parameter.Type, depth + 1)) ||
                ContainsContextSensitivePlaceholder(function.ReturnType, depth + 1),
            UnionType union => union.Types.Any(member => ContainsContextSensitivePlaceholder(member, depth + 1)),
            IntersectionType intersection => intersection.Types.Any(member => ContainsContextSensitivePlaceholder(member, depth + 1)),
            _ => false,
        };
    }

    private static TsType RewriteReverseMappedTemplate(
        TsType type,
        TsType constraintTarget,
        TypeParameterType mappedParameter,
        TypeParameterType placeholder,
        HashSet<TsType> active,
        int depth)
    {
        if (depth > 24)
        {
            return type;
        }

        if (type is IntersectionAwareIndexedAccess intersectionIndexed &&
            MatchesReverseMappedTarget(intersectionIndexed.ObjectType, constraintTarget) &&
            MatchesReverseMappedParameter(intersectionIndexed.IndexType, mappedParameter))
        {
            return placeholder;
        }

        if (type is IndexedAccessType indexed &&
            MatchesReverseMappedTarget(indexed.ObjectType, constraintTarget) &&
            MatchesReverseMappedParameter(indexed.IndexType, mappedParameter))
        {
            return placeholder;
        }

        if (!active.Add(type))
        {
            return type;
        }

        try
        {
            switch (type)
            {
                case ArrayType array:
                    return new ArrayType(RewriteReverseMappedTemplate(array.ElementType, constraintTarget, mappedParameter, placeholder, active, depth + 1), array.IsReadonly);
                case TupleType tuple:
                    return new TupleType(
                        tuple.ElementTypes.Select(element => RewriteReverseMappedTemplate(element, constraintTarget, mappedParameter, placeholder, active, depth + 1)).ToArray(),
                        tuple.IsReadonly,
                        tuple.OptionalElements,
                        tuple.DeclaredElementTypes?.Select(element => RewriteReverseMappedTemplate(element, constraintTarget, mappedParameter, placeholder, active, depth + 1)).ToArray(),
                        tuple.RestElements);
                case UnionType union:
                    return new UnionType(union.Types.Select(member => RewriteReverseMappedTemplate(member, constraintTarget, mappedParameter, placeholder, active, depth + 1)).ToArray());
                case IntersectionType intersection:
                    return IntersectionType.CreateNormalized(intersection.Types.Select(member => RewriteReverseMappedTemplate(member, constraintTarget, mappedParameter, placeholder, active, depth + 1)).ToArray());
                case FunctionType function:
                    return new FunctionType(
                        function.Parameters.Select(parameter => parameter with
                        {
                            Type = RewriteReverseMappedTemplate(parameter.Type, constraintTarget, mappedParameter, placeholder, active, depth + 1),
                        }).ToArray(),
                        RewriteReverseMappedTemplate(function.ReturnType, constraintTarget, mappedParameter, placeholder, active, depth + 1),
                        function.Name,
                        typeParameterNames: function.TypeParameterNames,
                        typeParameters: function.TypeParameters,
                        typePredicate: function.TypePredicate is null
                            ? null
                            : function.TypePredicate with
                            {
                                AssertedType = RewriteReverseMappedTemplate(function.TypePredicate.AssertedType, constraintTarget, mappedParameter, placeholder, active, depth + 1),
                            },
                        aliasDisplayName: function.AliasDisplayName);
                case ConstructorType constructor:
                    return new ConstructorType(
                        constructor.Parameters.Select(parameter => parameter with
                        {
                            Type = RewriteReverseMappedTemplate(parameter.Type, constraintTarget, mappedParameter, placeholder, active, depth + 1),
                        }).ToArray(),
                        RewriteReverseMappedTemplate(constructor.InstanceType, constraintTarget, mappedParameter, placeholder, active, depth + 1),
                        constructor.Name,
                        constructor.TypeParameters);
                case ObjectType obj:
                    var properties = obj.Properties.Select(property => property with
                    {
                        Type = RewriteReverseMappedTemplate(property.Type, constraintTarget, mappedParameter, placeholder, active, depth + 1),
                    }).ToArray();
                    var indexSignatures = obj.IndexSignatures.Select(signature => new IndexSignatureType(
                        signature.KeyType,
                        RewriteReverseMappedTemplate(signature.ValueType, constraintTarget, mappedParameter, placeholder, active, depth + 1),
                        signature.IsReadonly)).ToArray();
                    var callSignatures = obj.CallSignatures.Select(signature =>
                        (FunctionType)RewriteReverseMappedTemplate(signature, constraintTarget, mappedParameter, placeholder, active, depth + 1)).ToArray();
                    var constructSignatures = obj.ConstructSignatures.Select(signature =>
                        (ConstructorType)RewriteReverseMappedTemplate(signature, constraintTarget, mappedParameter, placeholder, active, depth + 1)).ToArray();
                    return new ObjectType(
                        obj.Name,
                        () => properties,
                        typeArguments: obj.TypeArguments,
                        indexValueType: obj.IndexValueType is null
                            ? null
                            : RewriteReverseMappedTemplate(obj.IndexValueType, constraintTarget, mappedParameter, placeholder, active, depth + 1),
                        constructSignatures: constructSignatures,
                        callSignatures: callSignatures,
                        arrayElementType: obj.ArrayElementType is null
                            ? null
                            : RewriteReverseMappedTemplate(obj.ArrayElementType, constraintTarget, mappedParameter, placeholder, active, depth + 1),
                        isArrayDerived: obj.IsArrayDerived,
                        aliasDisplayName: obj.AliasDisplayName,
                        indexSignatures: indexSignatures);
                default:
                    return type;
            }
        }
        finally
        {
            active.Remove(type);
        }
    }

    private static bool MatchesReverseMappedTarget(TsType candidate, TsType target)
    {
        if (ReferenceEquals(candidate, target))
        {
            return true;
        }

        var materializedCandidate = TypeRelations.Materialize(candidate);
        var materializedTarget = TypeRelations.Materialize(target);
        if (ReferenceEquals(materializedCandidate, materializedTarget))
        {
            return true;
        }

        return materializedCandidate is TypeParameterType candidateParameter &&
            materializedTarget is TypeParameterType targetParameter &&
            ReferenceEquals(candidateParameter.Identity, targetParameter.Identity);
    }

    private static bool MatchesReverseMappedParameter(TsType candidate, TypeParameterType mappedParameter)
    {
        if (ReferenceEquals(candidate, mappedParameter))
        {
            return true;
        }

        return TypeRelations.Materialize(candidate) is TypeParameterType candidateParameter &&
            ReferenceEquals(candidateParameter.Identity, mappedParameter.Identity);
    }

    private sealed class ContextSensitivePlaceholderType : TsType
    {
        public static readonly ContextSensitivePlaceholderType Instance = new();

        private ContextSensitivePlaceholderType()
        {
        }

        public override string DisplayName => "any";
    }

    private bool TryPreInferReverseMappedAggregateContext(
        ExpressionSyntax aggregateArgument,
        TsType parameterType,
        Dictionary<object, TsType> mapping,
        IReadOnlyList<TypeParameterType> typeParameters,
        out TsType context)
    {
        context = parameterType;
        var calleeIdentities = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var typeParameter in typeParameters)
        {
            calleeIdentities.Add(typeParameter.Identity);
        }

        var mappedTargets = new List<TypeParameterType>();
        CollectGenericHomomorphicMappedTypeParameters(parameterType, calleeIdentities, mappedTargets, 0);
        if (mappedTargets.Count == 0)
        {
            return false;
        }

        var tupleContext = aggregateArgument is ArrayLiteralExpressionSyntax && IsTupleContextualType(parameterType, 0);
        var contextFreeType = BuildContextFreeInferenceType(aggregateArgument, tupleContext, 0);
        if (contextFreeType is null)
        {
            return false;
        }

        var temporaryMapping = new Dictionary<object, TsType>(mapping, ReferenceEqualityComparer.Instance);
        InferTypeArguments(parameterType, contextFreeType, temporaryMapping, typeParameters);
        if (mappedTargets.Any(target => !temporaryMapping.ContainsKey(target.Identity)))
        {
            return false;
        }

        var contextualMapping = new Dictionary<object, TsType>(temporaryMapping, ReferenceEqualityComparer.Instance);
        foreach (var typeParameter in typeParameters)
        {
            if (!contextualMapping.ContainsKey(typeParameter.Identity) && typeParameter.Constraint is not null)
            {
                contextualMapping[typeParameter.Identity] = TypeRelations.Materialize(
                    TypeRelations.Substitute(typeParameter.Constraint, contextualMapping));
            }
        }

        var normalized = NormalizeContextualType(TypeRelations.Substitute(parameterType, contextualMapping));
        if (normalized is not (TupleType or ArrayType or ObjectType) ||
            ContainsAnyTypeParameterIdentity(normalized, typeParameters))
        {
            return false;
        }

        foreach (var pair in temporaryMapping)
        {
            if (!mapping.ContainsKey(pair.Key))
            {
                mapping[pair.Key] = pair.Value;
            }
        }

        context = normalized;
        return true;
    }

    private static void CollectGenericHomomorphicMappedTypeParameters(
        TsType rawType,
        HashSet<object> calleeIdentities,
        List<TypeParameterType> targets,
        int depth)
    {
        if (depth > 8)
        {
            return;
        }

        if (rawType is NoInferType)
        {
            return;
        }

        switch (rawType)
        {
            case IntersectionType intersection:
                foreach (var member in intersection.Types)
                {
                    CollectGenericHomomorphicMappedTypeParameters(member, calleeIdentities, targets, depth + 1);
                }

                return;
            case UnionType union:
                foreach (var member in union.Types)
                {
                    CollectGenericHomomorphicMappedTypeParameters(member, calleeIdentities, targets, depth + 1);
                }

                return;
        }

        var type = TypeRelations.Materialize(rawType);
        if (type is MappedType { NameType: null, Constraint: KeyOfType keyOf } &&
            TypeRelations.Materialize(keyOf.Target) is TypeParameterType targetParameter &&
            calleeIdentities.Contains(targetParameter.Identity) &&
            !targets.Any(existing => ReferenceEquals(existing.Identity, targetParameter.Identity)))
        {
            targets.Add(targetParameter);
        }
    }

    private static bool IsTupleContextualType(TsType rawType, int depth)
    {
        if (depth > 8)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            TupleType => true,
            IntersectionType intersection => intersection.Types.Any(member => IsTupleContextualType(member, depth + 1)),
            UnionType union => union.Types.Any(member => IsTupleContextualType(member, depth + 1)),
            MappedType { NameType: null, Constraint: KeyOfType keyOf } =>
                TypeRelations.Materialize(keyOf.Target) is TypeParameterType,
            _ => false,
        };
    }

    private TsType? BuildContextFreeInferenceType(ExpressionSyntax expression, bool tupleContext, int depth)
    {
        if (depth > 16)
        {
            return null;
        }

        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case ArrowFunctionSyntax or FunctionExpressionSyntax:
                // Context-sensitive callbacks are non-inferrable during this pre-pass, as in
                // upstream CheckMode.SkipContextSensitive (checker.ts returns anyFunctionType).
                return ContextSensitivePlaceholderType.Instance;
            case ObjectLiteralExpressionSyntax objectLiteral:
            {
                var properties = new List<TsProperty>();
                foreach (var element in objectLiteral.Properties)
                {
                    switch (element)
                    {
                        case PropertyAssignmentSyntax assignment:
                        {
                            var valueType = BuildContextFreeInferenceType(assignment.Initializer, tupleContext: false, depth + 1);
                            if (valueType is null)
                            {
                                return null;
                            }

                            properties.Add(new TsProperty(GetPropertyName(assignment.Name), valueType, false, false));
                            break;
                        }
                        case ShorthandPropertyAssignmentSyntax shorthand:
                        {
                            var valueType = CheckExpressionForContextFreeInference(shorthand.Name);
                            properties.Add(new TsProperty(shorthand.Name.Value, valueType, false, false));
                            break;
                        }
                        case MethodDeclarationSyntax method:
                            properties.Add(new TsProperty(GetPropertyName(method.Name), ContextSensitivePlaceholderType.Instance, false, false));
                            break;
                        case SpreadAssignmentSyntax spread:
                        {
                            var spreadType = TypeRelations.Materialize(CheckExpressionForContextFreeInference(spread.Expression));
                            if (spreadType is not ObjectType spreadObject)
                            {
                                return null;
                            }

                            properties.AddRange(spreadObject.Properties);
                            break;
                        }
                        default:
                            return null;
                    }
                }

                return new ObjectType(null, () => properties);
            }
            case ArrayLiteralExpressionSyntax arrayLiteral:
            {
                if (arrayLiteral.Elements.Any(static element => element is SpreadElementSyntax or OmittedExpressionSyntax))
                {
                    return null;
                }

                var elementTypes = new List<TsType>(arrayLiteral.Elements.Count);
                foreach (var element in arrayLiteral.Elements)
                {
                    var elementType = BuildContextFreeInferenceType(element, tupleContext: false, depth + 1);
                    if (elementType is null)
                    {
                        return null;
                    }

                    elementTypes.Add(elementType);
                }

                if (tupleContext)
                {
                    return new TupleType(elementTypes);
                }

                TsType arrayElementType = elementTypes.Count switch
                {
                    0 => PrimitiveType.Any,
                    1 => elementTypes[0],
                    _ => CreateCollapsedUnion(elementTypes),
                };
                return new ArrayType(arrayElementType);
            }
            default:
                return CheckExpressionForContextFreeInference(expression);
        }
    }

    private TsType CheckExpressionForContextFreeInference(ExpressionSyntax expression)
    {
        _diagnosticSuppressionDepth++;
        try
        {
            var type = CheckExpression(expression);
            return type is LiteralType literal ? literal.BaseType : type;
        }
        finally
        {
            _diagnosticSuppressionDepth--;
        }
    }

    private TsType NormalizeContextualType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is not IntersectionType && type is not MappedType)
        {
            return type;
        }

        return NormalizeContextualTypeCore(type, 0);
    }

    private TsType NormalizeContextualTypeCore(TsType rawType, int depth)
    {
        var type = TypeRelations.Materialize(rawType);
        if (depth > 12)
        {
            return type;
        }

        switch (type)
        {
            case IntersectionType intersection:
                return NormalizeContextualIntersectionMembers(intersection.Types, depth + 1);
            case MappedType mapped:
                var materialized = TypeRelations.Materialize(mapped);
                return ReferenceEquals(materialized, mapped)
                    ? mapped
                    : NormalizeContextualTypeCore(materialized, depth + 1);
            default:
                return type;
        }
    }

    private TsType NormalizeContextualIntersectionMembers(IReadOnlyList<TsType> rawMembers, int depth)
    {
        if (depth > 16)
        {
            return new IntersectionType(rawMembers);
        }

        var members = new List<TsType>();
        foreach (var rawMember in rawMembers)
        {
            var member = TypeRelations.Materialize(rawMember);
            if (member is MappedType mapped)
            {
                var materializedMapped = TypeRelations.Materialize(mapped);
                if (!ReferenceEquals(materializedMapped, mapped))
                {
                    member = materializedMapped;
                }
            }

            if (member is IntersectionType { AliasDisplayName: null } nested)
            {
                members.AddRange(nested.Types);
                continue;
            }

            // Upstream appendContextualPropertyTypeConstituent treats any as contributing
            // no contextual constraints, which is equivalent to the intersection identity unknown.
            if (member.IsAny || member is PrimitiveType { DisplayName: "unknown" })
            {
                continue;
            }

            members.Add(member);
        }

        if (members.Count == 0)
        {
            return PrimitiveType.Unknown;
        }

        if (members.Count == 1)
        {
            return NormalizeContextualTypeCore(members[0], depth + 1);
        }

        var normalized = IntersectionType.CreateNormalized(members);
        if (normalized is UnionType union)
        {
            return new UnionType(union.Types.Select(member => NormalizeContextualTypeCore(member, depth + 1)));
        }

        if (normalized is MappedType normalizedMapped)
        {
            return NormalizeContextualTypeCore(normalizedMapped, depth + 1);
        }

        if (normalized is not IntersectionType intersection)
        {
            return normalized;
        }

        var constituents = intersection.Types;
        if (constituents.All(static constituent => constituent is TupleType))
        {
            return MergeContextualTupleTypes(constituents.Cast<TupleType>().ToArray(), depth + 1);
        }

        if (constituents.All(static constituent => constituent is ArrayType))
        {
            return MergeContextualArrayTypes(constituents.Cast<ArrayType>().ToArray(), depth + 1);
        }

        if (constituents.All(static constituent => constituent is TupleType or ArrayType))
        {
            return MergeContextualArrayAndTupleTypes(constituents, depth + 1);
        }

        if (constituents.All(static constituent => constituent is ObjectType))
        {
            return MergeContextualObjectTypes(constituents.Cast<ObjectType>().ToArray(), depth + 1);
        }

        if (constituents.All(static constituent => constituent is FunctionType))
        {
            return MergeContextualFunctionTypes(constituents.Cast<FunctionType>().ToArray(), depth + 1);
        }

        return intersection;
    }

    private TsType MergeContextualTupleTypes(IReadOnlyList<TupleType> tuples, int depth)
    {
        var maxLength = tuples.Max(static tuple => tuple.ElementTypes.Count);
        var elements = new List<TsType>(maxLength);
        var optionalElements = new List<bool>(maxLength);
        var hasOptional = false;
        for (var i = 0; i < maxLength; i++)
        {
            var parts = new List<TsType>();
            var allOptional = true;
            foreach (var tuple in tuples)
            {
                if (i >= tuple.ElementTypes.Count)
                {
                    continue;
                }

                parts.Add(GetContextualTupleElementType(tuple, i));
                if (!tuple.IsOptionalElement(i))
                {
                    allOptional = false;
                }
            }

            elements.Add(parts.Count == 0
                ? PrimitiveType.Undefined
                : NormalizeContextualIntersectionMembers(parts, depth + 1));
            optionalElements.Add(allOptional);
            hasOptional |= allOptional;
        }

        return new TupleType(
            elements,
            tuples.All(static tuple => tuple.IsReadonly),
            hasOptional ? optionalElements : null);
    }

    private TsType MergeContextualArrayTypes(IReadOnlyList<ArrayType> arrays, int depth)
    {
        var parts = arrays.Select(static array => array.ElementType).ToArray();
        return new ArrayType(
            NormalizeContextualIntersectionMembers(parts, depth + 1),
            arrays.All(static array => array.IsReadonly));
    }

    private TsType MergeContextualArrayAndTupleTypes(IReadOnlyList<TsType> constituents, int depth)
    {
        var arrays = constituents.OfType<ArrayType>().ToArray();
        var tuples = constituents.OfType<TupleType>().ToArray();
        var tupleLength = tuples.Length == 0 ? 0 : tuples.Max(static tuple => tuple.ElementTypes.Count);
        if (tupleLength == 0)
        {
            return MergeContextualArrayTypes(arrays, depth + 1);
        }

        var elements = new List<TsType>(tupleLength);
        var optionalElements = new List<bool>(tupleLength);
        var hasOptional = false;
        for (var i = 0; i < tupleLength; i++)
        {
            var parts = new List<TsType>();
            foreach (var array in arrays)
            {
                parts.Add(array.ElementType);
            }

            var allOptional = true;
            foreach (var tuple in tuples)
            {
                if (i >= tuple.ElementTypes.Count)
                {
                    continue;
                }

                parts.Add(GetContextualTupleElementType(tuple, i));
                if (!tuple.IsOptionalElement(i))
                {
                    allOptional = false;
                }
            }

            elements.Add(parts.Count == 0
                ? PrimitiveType.Undefined
                : NormalizeContextualIntersectionMembers(parts, depth + 1));
            optionalElements.Add(allOptional);
            hasOptional |= allOptional;
        }

        var isReadonly = constituents.All(static constituent => constituent switch
        {
            ArrayType array => array.IsReadonly,
            TupleType tuple => tuple.IsReadonly,
            _ => false,
        });
        return new TupleType(elements, isReadonly, hasOptional ? optionalElements : null);
    }

    private TsType MergeContextualObjectTypes(IReadOnlyList<ObjectType> objects, int depth)
    {
        var propertyNames = new List<string>();
        foreach (var obj in objects)
        {
            foreach (var property in obj.Properties)
            {
                if (!propertyNames.Contains(property.Name, StringComparer.Ordinal))
                {
                    propertyNames.Add(property.Name);
                }
            }
        }

        var properties = new List<TsProperty>(propertyNames.Count);
        foreach (var name in propertyNames)
        {
            var parts = new List<TsType>();
            var foundExplicitProperty = false;
            var isOptional = true;
            var isReadonly = true;
            foreach (var obj in objects)
            {
                var property = obj.Properties.FirstOrDefault(candidate => candidate.Name == name);
                if (property is null)
                {
                    continue;
                }

                foundExplicitProperty = true;
                parts.Add(GetContextualPropertyType(property));
                if (!property.IsOptional)
                {
                    isOptional = false;
                }

                if (!property.IsReadonly)
                {
                    isReadonly = false;
                }
            }

            if (!foundExplicitProperty)
            {
                foreach (var obj in objects)
                {
                    var indexType = GetContextualIndexType(obj, name);
                    if (indexType is not null)
                    {
                        parts.Add(indexType);
                    }
                }
            }

            if (parts.Count == 0)
            {
                continue;
            }

            var mergedType = parts.Count == 1
                ? NormalizeContextualTypeCore(parts[0], depth + 1)
                : NormalizeContextualIntersectionMembers(parts, depth + 1);
            properties.Add(new TsProperty(name, mergedType, isOptional, isReadonly));
        }

        var indexTypes = new List<TsType>();
        foreach (var obj in objects)
        {
            var indexType = GetContextualIndexType(obj, "property");
            if (indexType is not null)
            {
                indexTypes.Add(indexType);
            }
        }

        return new ObjectType(
            null,
            () => properties,
            indexValueType: indexTypes.Count == 0
                ? null
                : NormalizeContextualIntersectionMembers(indexTypes, depth + 1));
    }

    private static TsType? GetContextualIndexType(ObjectType obj, string propertyName)
    {
        var direct = obj.GetIndexValueType(PrimitiveType.String);
        if (direct is not null)
        {
            return direct;
        }

        foreach (var signature in obj.IndexSignatures)
        {
            if (IndexSignatureAppliesToPropertyName(signature.KeyType, propertyName))
            {
                return signature.ValueType;
            }
        }

        return obj.IndexValueType;
    }

    private static bool IndexSignatureAppliesToPropertyName(TsType rawKeyType, string propertyName)
    {
        var keyType = TypeRelations.Materialize(rawKeyType);
        return keyType switch
        {
            PrimitiveType { IsAny: true } => true,
            PrimitiveType { DisplayName: "string" } => true,
            PrimitiveType { DisplayName: "number" } => propertyName.Length > 0 && char.IsDigit(propertyName[0]),
            UnionType union => union.Types.Any(member => IndexSignatureAppliesToPropertyName(member, propertyName)),
            _ => false,
        };
    }

    private static bool IsInferableIndexSourceObject(ObjectType obj) =>
        obj.Name is null &&
        obj.CallSignatures.Count == 0 &&
        obj.ConstructSignatures.Count == 0 &&
        (obj.Properties.Count > 0 || obj.IndexSignatures.Count > 0 || obj.IsFreshLiteral);

    private static bool IndexKeyAppliesToIndexKey(TsType rawSourceKey, TsType rawTargetKey)
    {
        var sourceKey = TypeRelations.Materialize(rawSourceKey);
        var targetKey = TypeRelations.Materialize(rawTargetKey);
        if (sourceKey is PrimitiveType { IsAny: true } || targetKey is PrimitiveType { IsAny: true })
        {
            return true;
        }

        if (sourceKey is UnionType sourceUnion)
        {
            return sourceUnion.Types.All(member => IndexKeyAppliesToIndexKey(member, targetKey));
        }

        if (targetKey is UnionType targetUnion)
        {
            return targetUnion.Types.Any(member => IndexKeyAppliesToIndexKey(sourceKey, member));
        }

        if (sourceKey is PrimitiveType { DisplayName: "number" } &&
            targetKey is PrimitiveType { DisplayName: "string" })
        {
            return true;
        }

        return TypeRelations.IsAssignableTo(sourceKey, targetKey);
    }

    private TsType MergeContextualFunctionTypes(IReadOnlyList<FunctionType> functions, int depth)
    {
        if (functions.Any(static function => function.TypeParameters.Count != 0) ||
            functions.Select(static function => function.Parameters.Count).Distinct().Count() != 1)
        {
            return new IntersectionType(functions);
        }

        var parameterCount = functions[0].Parameters.Count;
        var parameters = new List<ParameterType>(parameterCount);
        for (var i = 0; i < parameterCount; i++)
        {
            var parameterTypes = new List<TsType>();
            foreach (var function in functions)
            {
                var parameterType = function.Parameters[i].Type;
                if (!parameterTypes.Any(existing => ReferenceEquals(existing, parameterType) || AreKnownIdentical(existing, parameterType)))
                {
                    parameterTypes.Add(parameterType);
                }
            }

            var mergedParameterType = parameterTypes.Count == 1
                ? parameterTypes[0]
                : new UnionType(parameterTypes);
            var first = functions[0].Parameters[i];
            parameters.Add(new ParameterType(
                first.Name,
                mergedParameterType,
                functions.All(function => function.Parameters[i].IsOptional),
                functions.All(function => function.Parameters[i].IsRest)));
        }

        var returnTypes = functions.Select(static function => function.ReturnType).ToArray();
        return new FunctionType(
            parameters,
            NormalizeContextualIntersectionMembers(returnTypes, depth + 1),
            functions[0].Name,
            typeParameters: functions[0].TypeParameters,
            typePredicate: functions[0].TypePredicate,
            aliasDisplayName: functions[0].AliasDisplayName);
    }

    private static bool TryGetInferentialFunctionType(TsType type, out FunctionType function)
    {
        type = TypeRelations.Materialize(type);
        if (type is FunctionType directFunction)
        {
            function = directFunction;
            return true;
        }

        if (type is ObjectType { CallSignatures.Count: > 0 } callable)
        {
            function = callable.CallSignatures[0];
            return true;
        }

        function = null!;
        return false;
    }

    private static void InferFunctionTypeArguments(
        FunctionType parameterFunction,
        FunctionType argumentFunction,
        InferenceState state,
        int depth)
    {
        if (state.PreserveGenericFunctionParameters &&
            depth > 0 &&
            (parameterFunction.TypeParameters.Count > 0 || argumentFunction.TypeParameters.Count > 0))
        {
            // Provenance: upstream inferFromSignatures
            // (internal/checker/inference.go) infers from getBaseSignature(source) to
            // getErasedSignature(target). Preserving generic parameters is only valid for
            // the top-level contextual signature; below it, method-scoped type parameters
            // must not bind outer inference variables (for example nested Promise.then
            // methods sharing the same declaration identity).
            parameterFunction = EraseInferenceSignatureTypeParameters(parameterFunction, eraseToAny: true);
            argumentFunction = EraseInferenceSignatureTypeParameters(argumentFunction, eraseToAny: false);
        }

        var instantiatedArgument = argumentFunction;
        var usedUnconstrainedFallbackTypeParameter = false;
        if (!state.PreserveGenericFunctionParameters && argumentFunction.TypeParameters.Count > 0)
        {
            var contextualFunction = parameterFunction;
            if (state.Mapping.Count > 0)
            {
                var contextualParameters = parameterFunction.Parameters
                    .Select(parameter => parameter with
                    {
                        Type = TypeSubstitutionHelpers.SubstituteIfAffected(parameter.Type, state.Mapping),
                    })
                    .ToArray();
                var contextualReturn = TypeSubstitutionHelpers.SubstituteIfAffected(parameterFunction.ReturnType, state.Mapping);
                var contextualPredicate = parameterFunction.TypePredicate is null
                    ? null
                    : parameterFunction.TypePredicate with
                    {
                        AssertedType = TypeSubstitutionHelpers.SubstituteIfAffected(parameterFunction.TypePredicate.AssertedType, state.Mapping),
                    };
                contextualFunction = new FunctionType(
                    contextualParameters,
                    contextualReturn,
                    typePredicate: contextualPredicate);
            }

            instantiatedArgument = InstantiateFunctionArgumentInContext(
                argumentFunction,
                contextualFunction,
                state,
                out usedUnconstrainedFallbackTypeParameter);
        }

        void InferParameterTypes()
        {
            var parameterHasRest = parameterFunction.Parameters.LastOrDefault()?.IsRest == true;
            var parameterRestIndex = parameterHasRest ? parameterFunction.Parameters.Count - 1 : parameterFunction.Parameters.Count;
            for (var i = 0; i < parameterRestIndex && i < instantiatedArgument.Parameters.Count; i++)
            {
                if (state.IsComplete || state.RemainingSteps <= 0)
                {
                    return;
                }

                InferTypeArgumentsCore(parameterFunction.Parameters[i].Type, instantiatedArgument.Parameters[i].Type, state, depth + 1);
            }

            if (!parameterHasRest || state.IsComplete || state.RemainingSteps <= 0)
            {
                return;
            }

            var restParameter = parameterFunction.Parameters[parameterRestIndex];
            var remainingArguments = instantiatedArgument.Parameters.Skip(parameterRestIndex).ToArray();
            if (remainingArguments.Length == 1 && remainingArguments[0].IsRest)
            {
                InferTypeArgumentsCore(restParameter.Type, remainingArguments[0].Type, state, depth + 1);
                return;
            }

            if (remainingArguments.Length == 1 &&
                !remainingArguments[0].IsRest &&
                restParameter.Type is TypeParameterType)
            {
                InferTypeArgumentsCore(restParameter.Type, remainingArguments[0].Type, state, depth + 1);
                return;
            }

            if (restParameter.Type is ArrayType restArray)
            {
                foreach (var remainingArgument in remainingArguments)
                {
                    if (state.IsComplete || state.RemainingSteps <= 0)
                    {
                        break;
                    }

                    InferTypeArgumentsCore(restArray.ElementType, remainingArgument.Type, state, depth + 1);
                }

                return;
            }

            var tupleElements = new List<TsType>(remainingArguments.Length);
            for (var i = 0; i < remainingArguments.Length; i++)
            {
                var remainingArgument = remainingArguments[i];
                if (remainingArgument.IsRest && remainingArgument.Type is TupleType argumentRestTuple)
                {
                    tupleElements.AddRange(argumentRestTuple.ElementTypes);
                }
                else if (remainingArgument.IsRest && remainingArgument.Type is ArrayType argumentRestArray)
                {
                    tupleElements.Add(new ArrayType(argumentRestArray.ElementType, argumentRestArray.IsReadonly));
                }
                else
                {
                    tupleElements.Add(remainingArgument.Type);
                }
            }

            InferTypeArgumentsCore(restParameter.Type, new TupleType(tupleElements), state, depth + 1);
        }

        // Provenance: pinned typescript-go internal/checker/inference.go inferFromSignature
        // applies parameter inference before return-type inference. Keeping that order prevents
        // large recursive return types (for example ReactNode) from consuming the inference
        // step budget before the callable's own parameter type parameters are inferred.
        InferParameterTypes();

        if (!usedUnconstrainedFallbackTypeParameter)
        {
            InferTypeArgumentsCore(parameterFunction.ReturnType, instantiatedArgument.ReturnType, state, depth + 1);
        }

        if (parameterFunction.TypePredicate is { } parameterPredicate &&
            instantiatedArgument.TypePredicate is { } argumentPredicate)
        {
            InferTypeArgumentsCore(
                parameterPredicate.AssertedType,
                argumentPredicate.AssertedType,
                state,
                depth + 1);
        }
    }

    private static FunctionType EraseInferenceSignatureTypeParameters(
        FunctionType function,
        bool eraseToAny)
    {
        if (function.TypeParameters.Count == 0)
        {
            return function;
        }

        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        if (eraseToAny)
        {
            foreach (var typeParameter in function.TypeParameters)
            {
                mapping[typeParameter.Identity] = PrimitiveType.Any;
            }
        }
        else
        {
            foreach (var typeParameter in function.TypeParameters)
            {
                mapping[typeParameter.Identity] = typeParameter.ActualConstraint is { } constraint
                    ? TypeRelations.Materialize(TypeRelations.Substitute(constraint, mapping))
                    : PrimitiveType.Unknown;
            }

            foreach (var typeParameter in function.TypeParameters)
            {
                if (typeParameter.ActualConstraint is { } constraint)
                {
                    mapping[typeParameter.Identity] = TypeRelations.Materialize(
                        TypeRelations.Substitute(constraint, mapping));
                }
            }
        }

        var parameters = function.Parameters
            .Select(parameter => parameter with
            {
                Type = MaterializeNestedDeferredTypes(TypeRelations.Substitute(parameter.Type, mapping)),
            })
            .ToArray();
        var returnType = MaterializeNestedDeferredTypes(TypeRelations.Substitute(function.ReturnType, mapping));
        var typePredicate = function.TypePredicate is null
            ? null
            : function.TypePredicate with
            {
                AssertedType = MaterializeNestedDeferredTypes(TypeRelations.Substitute(function.TypePredicate.AssertedType, mapping)),
            };
        return new FunctionType(
            parameters,
            returnType,
            function.Name,
            typeParameterNames: [],
            typeParameters: [],
            typePredicate: typePredicate,
            aliasDisplayName: function.AliasDisplayName);
    }

    private static FunctionType InstantiateFunctionArgumentInContext(
        FunctionType argumentFunction,
        FunctionType contextualFunction,
        InferenceState calleeState,
        out bool usedUnconstrainedFallbackTypeParameter)
    {
        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        var argumentState = new InferenceState(mapping, argumentFunction.TypeParameters, 1024);
        if (!ContainsUnmappedInferenceTypeParameter(contextualFunction.ReturnType, calleeState))
        {
            // Provenance: upstream instantiateSignatureInContextOf
            // (internal/checker/checker.go) infers contextual return types with
            // InferencePriorityReturnType when there is no outer inference context.
            using (argumentState.WithPriority(InferencePriority.ReturnType))
            {
                InferTypeArgumentsCore(argumentFunction.ReturnType, contextualFunction.ReturnType, argumentState, 1);
            }
        }

        var parameterCount = Math.Min(argumentFunction.Parameters.Count, contextualFunction.Parameters.Count);
        for (var i = 0; i < parameterCount && !argumentState.IsComplete; i++)
        {
            var contextualParameterType = contextualFunction.Parameters[i].Type;
            if (ContainsUnmappedInferenceTypeParameter(contextualParameterType, calleeState))
            {
                continue;
            }

            InferTypeArgumentsCore(argumentFunction.Parameters[i].Type, contextualParameterType, argumentState, 1);
        }

        usedUnconstrainedFallbackTypeParameter = false;
        foreach (var typeParameter in argumentFunction.TypeParameters)
        {
            if (mapping.ContainsKey(typeParameter.Identity))
            {
                continue;
            }

            // A declared default (for example right<E = never, A = never>) produces a
            // meaningful instantiated return type that the enclosing call can still infer
            // from. Only an unconstrained unknown fallback taints the return type enough to
            // suppress the return inference in InferFunctionTypeArguments.
            usedUnconstrainedFallbackTypeParameter |=
                typeParameter.DefaultType is null && typeParameter.Constraint is null;
            mapping[typeParameter.Identity] = GetMissingTypeArgument(typeParameter, mapping);
        }

        return InstantiateFunctionErasingTypeParameters(argumentFunction, mapping);
    }

    private static void AttachNonNullReturnMetadata(
        FunctionType function,
        TypeSyntax? returnType,
        IReadOnlyList<TypeParameterType> typeParameters)
    {
        if (returnType is null || typeParameters.Count == 0)
        {
            return;
        }

        var text = returnType.Text;
        var identities = new List<object>();
        foreach (var parameter in typeParameters)
        {
            var pattern = $@"(?<![A-Za-z0-9_$])NonNullable\s*<\s*{System.Text.RegularExpressions.Regex.Escape(parameter.Name)}\s*>";
            if (System.Text.RegularExpressions.Regex.IsMatch(text, pattern))
            {
                identities.Add(parameter.Identity);
            }
        }

        if (identities.Count > 0)
        {
            FunctionReturnMetadataStore.Table.Remove(function);
            FunctionReturnMetadataStore.Table.Add(function, new NonNullReturnFunctionMetadata(identities));
        }
    }

    private static void AttachNestedNonNullReturnMetadata(TsType resolvedType, TypeSyntax? returnType)
    {
        if (returnType is not FunctionTypeSyntax functionSyntax ||
            TypeRelations.Materialize(resolvedType) is not FunctionType functionType)
        {
            return;
        }

        AttachNonNullReturnMetadata(functionType, functionSyntax.ReturnType, functionType.TypeParameters);
        AttachNestedNonNullReturnMetadata(functionType.ReturnType, functionSyntax.ReturnType);
    }

    private static void CopyFunctionMetadata(TsType source, TsType result)
    {
        if (source is not FunctionType sourceFunction ||
            result is not FunctionType resultFunction)
        {
            return;
        }

        if (FunctionReturnMetadataStore.Table.TryGetValue(sourceFunction, out var metadata))
        {
            FunctionReturnMetadataStore.Table.Remove(resultFunction);
            FunctionReturnMetadataStore.Table.Add(resultFunction, new NonNullReturnFunctionMetadata(metadata.ParameterIdentities));
        }

        CopyFunctionMetadata(sourceFunction.ReturnType, resultFunction.ReturnType);
    }

    private static FunctionType InstantiateFunctionErasingTypeParameters(
        FunctionType function,
        IReadOnlyDictionary<object, TsType> mapping)
    {
        IReadOnlyDictionary<object, TsType> returnMapping = mapping;
        if (FunctionReturnMetadataStore.Table.TryGetValue(function, out var metadata))
        {
            var adjusted = new Dictionary<object, TsType>(mapping, ReferenceEqualityComparer.Instance);
            var changed = false;
            foreach (var identity in metadata.ParameterIdentities)
            {
                if (!adjusted.TryGetValue(identity, out var mapped))
                {
                    continue;
                }

                var nonNullish = RemoveNullish(mapped);
                if (!ReferenceEquals(nonNullish, mapped))
                {
                    adjusted[identity] = nonNullish;
                    changed = true;
                }
            }

            if (changed)
            {
                returnMapping = adjusted;
            }
        }

        var parameters = function.Parameters
            .Select(parameter => parameter with { Type = TypeRelations.Substitute(parameter.Type, mapping) })
            .ToArray();
        var returnType = TypeRelations.Substitute(function.ReturnType, returnMapping);
        CopyFunctionMetadata(function.ReturnType, returnType);
        return new FunctionType(
            parameters,
            returnType,
            function.Name,
            typeParameters: [],
            typePredicate: function.TypePredicate is null
                ? null
                : function.TypePredicate with
                {
                    AssertedType = TypeRelations.Substitute(function.TypePredicate.AssertedType, mapping),
                });
    }

    private static TsType SubstituteFunctionResultType(
        TsType returnType,
        IReadOnlyDictionary<object, TsType>? mapping)
    {
        var substituted = mapping is null
            ? returnType
            : TypeRelations.Substitute(returnType, mapping);
        var normalized = NormalizeRestTupleFunctionType(MaterializeNestedDeferredTypes(substituted));
        CopyFunctionMetadata(returnType, normalized);
        return normalized;
    }

    // Provenance: upstream inference instantiates signatures with fresh type arguments
    // and materializes conditional/indexed results before relating them. Substitution in
    // this implementation can leave nested DeferredType wrappers inside function
    // parameters and return types, so resolve them with a bounded structural walk.
    internal static TsType MaterializeNestedDeferredTypes(
        TsType type,
        HashSet<TsType>? active = null,
        int depth = 0)
    {
        var materialized = TypeRelations.Materialize(type);
        if (depth > 12)
        {
            return materialized;
        }

        active ??= new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        if (!active.Add(materialized))
        {
            return materialized;
        }

        try
        {
            switch (materialized)
            {
                case ArrayType array:
                {
                    var element = MaterializeNestedDeferredTypes(array.ElementType, active, depth + 1);
                    return ReferenceEquals(element, array.ElementType)
                        ? array
                        : new ArrayType(element, array.IsReadonly);
                }
                case TupleType tuple:
                {
                    var changed = false;
                    var elements = new TsType[tuple.ElementTypes.Count];
                    for (var i = 0; i < elements.Length; i++)
                    {
                        elements[i] = MaterializeNestedDeferredTypes(tuple.ElementTypes[i], active, depth + 1);
                        changed |= !ReferenceEquals(elements[i], tuple.ElementTypes[i]);
                    }

                    TsType[]? declared = null;
                    if (tuple.DeclaredElementTypes is { } declaredElements)
                    {
                        declared = new TsType[declaredElements.Count];
                        for (var i = 0; i < declared.Length; i++)
                        {
                            declared[i] = MaterializeNestedDeferredTypes(declaredElements[i], active, depth + 1);
                            changed |= !ReferenceEquals(declared[i], declaredElements[i]);
                        }
                    }

                    return changed
                        ? new TupleType(elements, tuple.IsReadonly, tuple.OptionalElements, declared, tuple.RestElements)
                        : tuple;
                }
                case UnionType union:
                {
                    var changed = false;
                    var members = new TsType[union.Types.Count];
                    for (var i = 0; i < members.Length; i++)
                    {
                        members[i] = MaterializeNestedDeferredTypes(union.Types[i], active, depth + 1);
                        changed |= !ReferenceEquals(members[i], union.Types[i]);
                    }

                    if (!changed)
                    {
                        return union;
                    }

                    var rebuiltUnion = new UnionType(members);
                    rebuiltUnion.AliasDisplayName = union.AliasDisplayName;
                    return rebuiltUnion;
                }
                case IntersectionType intersection:
                {
                    var changed = false;
                    var members = new TsType[intersection.Types.Count];
                    for (var i = 0; i < members.Length; i++)
                    {
                        members[i] = MaterializeNestedDeferredTypes(intersection.Types[i], active, depth + 1);
                        changed |= !ReferenceEquals(members[i], intersection.Types[i]);
                    }

                    if (!changed)
                    {
                        return intersection;
                    }

                    var rebuiltIntersection = new IntersectionType(members);
                    rebuiltIntersection.AliasDisplayName = intersection.AliasDisplayName;
                    return rebuiltIntersection;
                }
                case FunctionType function:
                {
                    var changed = false;
                    var parameters = new ParameterType[function.Parameters.Count];
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        var parameter = function.Parameters[i];
                        var parameterType = MaterializeNestedDeferredTypes(parameter.Type, active, depth + 1);
                        changed |= !ReferenceEquals(parameterType, parameter.Type);
                        parameters[i] = ReferenceEquals(parameterType, parameter.Type)
                            ? parameter
                            : parameter with { Type = parameterType };
                    }

                    var returnType = MaterializeNestedDeferredTypes(function.ReturnType, active, depth + 1);
                    changed |= !ReferenceEquals(returnType, function.ReturnType);
                    TypePredicateInfo? predicate = null;
                    if (function.TypePredicate is { } typePredicate)
                    {
                        var assertedType = MaterializeNestedDeferredTypes(typePredicate.AssertedType, active, depth + 1);
                        changed |= !ReferenceEquals(assertedType, typePredicate.AssertedType);
                        predicate = ReferenceEquals(assertedType, typePredicate.AssertedType)
                            ? typePredicate
                            : typePredicate with { AssertedType = assertedType };
                    }

                    return changed
                        ? new FunctionType(
                            parameters,
                            returnType,
                            function.Name,
                            typeParameterNames: function.TypeParameterNames,
                            typeParameters: function.TypeParameters,
                            typePredicate: predicate,
                            aliasDisplayName: function.AliasDisplayName)
                        : function;
                }
                case ConstructorType constructor:
                {
                    var changed = false;
                    var parameters = new ParameterType[constructor.Parameters.Count];
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        var parameter = constructor.Parameters[i];
                        var parameterType = MaterializeNestedDeferredTypes(parameter.Type, active, depth + 1);
                        changed |= !ReferenceEquals(parameterType, parameter.Type);
                        parameters[i] = ReferenceEquals(parameterType, parameter.Type)
                            ? parameter
                            : parameter with { Type = parameterType };
                    }

                    var instanceType = MaterializeNestedDeferredTypes(constructor.InstanceType, active, depth + 1);
                    changed |= !ReferenceEquals(instanceType, constructor.InstanceType);
                    return changed
                        ? new ConstructorType(
                            parameters,
                            instanceType,
                            constructor.Name,
                            typeParameters: constructor.TypeParameters)
                        : constructor;
                }
                case ObjectType obj when
                    obj.GenericSymbol is { } genericSymbol &&
                    obj.GenericArguments is { Count: > 0 } genericArguments:
                {
                    var changed = false;
                    var arguments = new TsType[genericArguments.Count];
                    for (var i = 0; i < arguments.Length; i++)
                    {
                        arguments[i] = MaterializeNestedDeferredTypes(genericArguments[i], active, depth + 1);
                        changed |= !ReferenceEquals(arguments[i], genericArguments[i]);
                    }

                    if (!changed)
                    {
                        return obj;
                    }

                    var rebuilt = genericSymbol switch
                    {
                        InterfaceSymbol interfaceSymbol => interfaceSymbol.Instantiate(arguments),
                        TypeAliasSymbol aliasSymbol => aliasSymbol.Instantiate(arguments),
                        ClassSymbol classSymbol => classSymbol.Instantiate(arguments),
                        _ => null,
                    };
                    return rebuilt ?? obj;
                }
                default:
                    return materialized;
            }
        }
        finally
        {
            active.Remove(materialized);
        }
    }

    private static bool ContainsUnmappedInferenceTypeParameter(TsType type, InferenceState state) =>
        ContainsAnyTypeParameterIdentityCore(
            type,
            identity => state.TargetIdentities.Contains(identity) && !state.Mapping.ContainsKey(identity),
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            0);

    private static string UnionMemberIdentity(TsType type) => TypeRelations.InferenceTypeKey(type);

    private sealed class TypePairReferenceComparer : IEqualityComparer<(TsType Parameter, TsType Argument)>
    {
        public static readonly TypePairReferenceComparer Instance = new();

        public bool Equals((TsType Parameter, TsType Argument) x, (TsType Parameter, TsType Argument) y) =>
            ReferenceEquals(x.Parameter, y.Parameter) && ReferenceEquals(x.Argument, y.Argument);

        public int GetHashCode((TsType Parameter, TsType Argument) obj) =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(obj.Parameter), RuntimeHelpers.GetHashCode(obj.Argument));
    }

    private static string BaseGenericName(string name)
    {
        var angle = name.IndexOf('<');
        return angle >= 0 ? name[..angle] : name;
    }

    // Provenance: pinned typescript-go internal/checker/inference.go
    // inferFromObjectTypes -> inferFromProperties / inferFromIndexTypes. Arrays and
    // tuples are reference objects there, so a generic structural target such as
    // ArrayLike<T> infers T through its numeric index signature (and length).
    private static void InferFromArrayOrTupleSource(
        ObjectType parameterObject,
        TsType argumentType,
        InferenceState state,
        int depth)
    {
        if (state.IsComplete || state.RemainingSteps <= 0)
        {
            return;
        }

        var source = TypeRelations.Materialize(argumentType);
        TsType indexValueType;
        switch (source)
        {
            case ArrayType array:
                indexValueType = array.ElementType;
                break;
            case TupleType tuple:
                indexValueType = tuple.ElementTypes.Count == 0
                    ? PrimitiveType.Never
                    : tuple.ElementTypes.Count == 1
                        ? tuple.ElementTypes[0]
                        : new UnionType(tuple.ElementTypes);
                break;
            default:
                return;
        }

        foreach (var property in parameterObject.Properties)
        {
            if (state.IsComplete || state.RemainingSteps <= 0)
            {
                return;
            }

            if (property.Name == "length")
            {
                InferTypeArgumentsCore(property.Type, PrimitiveType.Number, state, depth + 1);
            }
        }

        foreach (var indexSignature in parameterObject.IndexSignatures)
        {
            if (state.IsComplete || state.RemainingSteps <= 0)
            {
                return;
            }

            var keyName = TypeRelations.Materialize(indexSignature.KeyType) switch
            {
                PrimitiveType primitive => primitive.DisplayName,
                _ => null,
            };
            if (keyName is "number" or "string")
            {
                InferTypeArgumentsCore(indexSignature.ValueType, indexValueType, state, depth + 1);
            }
        }
    }

    private const int MaxIterableElementTypeDepth = 16;

    private static bool TryGetIterableElementType(TsType rawType, out TsType elementType) =>
        TryGetIterableElementTypeCore(rawType, out elementType, depth: 0);

    private static bool TryGetIterableElementTypeCore(TsType rawType, out TsType elementType, int depth)
    {
        if (depth > MaxIterableElementTypeDepth)
        {
            elementType = PrimitiveType.Any;
            return false;
        }

        var type = TypeRelations.Materialize(rawType);
        if (type.IsAny)
        {
            elementType = PrimitiveType.Any;
            return true;
        }

        if (type is UnionType union)
        {
            var elements = new List<TsType>();
            foreach (var member in union.Types)
            {
                if (!TryGetIterableElementTypeCore(member, out var memberElement, depth + 1))
                {
                    elementType = PrimitiveType.Any;
                    return false;
                }

                elements.Add(memberElement);
            }

            elementType = elements.Count == 0
                ? PrimitiveType.Never
                : elements.Count == 1 ? elements[0] : new UnionType(elements);
            return true;
        }

        if (type is IntersectionType intersection)
        {
            var elements = new List<TsType>();
            foreach (var member in intersection.Types)
            {
                if (TryGetIterableElementTypeCore(member, out var memberElement, depth + 1))
                {
                    elements.Add(memberElement);
                }
            }

            if (elements.Count == 0)
            {
                elementType = PrimitiveType.Any;
                return false;
            }

            elementType = elements.Count == 1 ? elements[0] : new IntersectionType(elements);
            return true;
        }

        if (type is TypeParameterType { Constraint: not null } parameter)
        {
            return TryGetIterableElementTypeCore(parameter.Constraint, out elementType, depth + 1);
        }

        switch (type)
        {
            case ArrayType array:
                elementType = array.ElementType;
                return true;
            case TupleType tuple when tuple.ElementTypes.Count > 0:
                var tupleElements = new List<TsType>(tuple.ElementTypes.Count);
                for (var i = 0; i < tuple.ElementTypes.Count; i++)
                {
                    var tupleElement = tuple.ElementTypes[i];
                    if (tuple.RestElements is not null &&
                        tuple.IsRestElement(i) &&
                        TryGetIterableElementTypeCore(tupleElement, out var restElement, depth + 1))
                    {
                        tupleElements.Add(restElement);
                    }
                    else
                    {
                        tupleElements.Add(tupleElement);
                    }
                }

                elementType = tupleElements.Count == 1 ? tupleElements[0] : new UnionType(tupleElements);
                return true;
            case ObjectType objectType:
                return TryGetObjectIterableElementType(objectType, out elementType, depth);
        }

        elementType = PrimitiveType.Any;
        return false;
    }

    private static bool TryGetObjectIterableElementType(
        ObjectType objectType,
        out TsType elementType,
        int depth)
    {
        if (objectType.ArrayElementType is { } arrayElement)
        {
            elementType = arrayElement;
            return true;
        }

        var arguments = objectType.GenericArguments is { Count: > 0 } genericArguments
            ? genericArguments
            : objectType.TypeArguments?.Values.ToArray();
        if (arguments is { Count: > 0 })
        {
            var name = BaseGenericName(objectType.Name ?? objectType.AliasDisplayName ?? string.Empty);
            if ((name is "Map" or "ReadonlyMap" or "WeakMap") && arguments.Count >= 2)
            {
                elementType = new TupleType([arguments[0], arguments[1]]);
                return true;
            }

            if (name is "Array" or "ReadonlyArray")
            {
                elementType = arguments[0];
                return true;
            }

            if (name is "Set" or "ReadonlySet" or "WeakSet" or "Iterable" or "Iterator" or "Generator" ||
                name.Contains("Iterator", StringComparison.Ordinal))
            {
                elementType = arguments[0];
                return true;
            }
        }

        // Prefer the actual iterator protocol, matching typescript-go's
        // getIterationTypesOfIterableSlow. Fall back to array-like numeric indexing only when
        // there is no usable [Symbol.iterator]() signature.
        var iteratorProperty = objectType.Properties.FirstOrDefault(static property =>
            property.Name == "[Symbol.iterator]" && !property.IsOptional);
        if (iteratorProperty is not null &&
            TryGetSymbolIteratorElementType(iteratorProperty.Type, out elementType, depth + 1))
        {
            return true;
        }

        foreach (var signature in objectType.IndexSignatures)
        {
            if (TypeRelations.Materialize(signature.KeyType) is PrimitiveType { DisplayName: "number" })
            {
                elementType = signature.ValueType;
                return true;
            }
        }

        elementType = PrimitiveType.Any;
        return false;
    }

    private static bool TryGetSymbolIteratorElementType(TsType rawIteratorType, out TsType elementType, int depth)
    {
        var iteratorType = TypeRelations.Materialize(rawIteratorType);
        if (iteratorType.IsAny)
        {
            elementType = PrimitiveType.Any;
            return true;
        }

        IReadOnlyList<FunctionType> signatures = iteratorType switch
        {
            FunctionType function => [function],
            ObjectType { CallSignatures.Count: > 0 } callable => callable.CallSignatures,
            _ => [],
        };

        var elements = new List<TsType>();
        foreach (var signature in signatures)
        {
            if (GetMinimumArgumentCount(signature.Parameters) != 0)
            {
                continue;
            }

            if (!TryGetIterableElementTypeCore(signature.ReturnType, out var returnElement, depth + 1))
            {
                elementType = PrimitiveType.Any;
                return false;
            }

            elements.Add(returnElement);
        }

        if (elements.Count > 0)
        {
            elementType = elements.Count == 1 ? elements[0] : new IntersectionType(elements);
            return true;
        }

        elementType = PrimitiveType.Any;
        return false;
    }

    private static bool IsDefinitelyNonIterableForOfType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ErrorType or PrimitiveType { IsAny: true } => false,
            PrimitiveType { DisplayName: "string" or "unknown" or "any" } => false,
            PrimitiveType => true,
            LiteralType literal => literal.BaseType.DisplayName != "string",
            UnionType union when union.Types.Count > 0 => union.Types.All(IsDefinitelyNonIterableForOfType),
            _ => false,
        };
    }

    private static bool IsIterableMappedTarget(TsType rawTarget)
    {
        var target = TypeRelations.Materialize(rawTarget);
        if (target is TypeParameterType parameter)
        {
            return parameter.Constraint is not null && TryGetIterableElementType(parameter.Constraint, out _) ||
                parameter.DeclaredConstraint is not null && TryGetIterableElementType(parameter.DeclaredConstraint, out _);
        }

        return TryGetIterableElementType(target, out _);
    }

    private static bool IsTupleRestParameter(TsType type)
    {
        type = TypeRelations.Materialize(type);
        return type is TupleType ||
            type is TypeParameterType { Constraint: { } constraint } &&
            TypeRelations.Materialize(constraint) is TupleType;
    }

    private static TsType? TryGetRestTupleElementType(TsType parameterType, int index) =>
        TryGetRestTupleElementType(parameterType, null, index);

    private static TsType? TryGetRestTupleElementType(
        TsType parameterType,
        IReadOnlyDictionary<object, TsType>? mapping,
        int index)
    {
        parameterType = TypeRelations.Materialize(parameterType);
        if (parameterType is TypeParameterType { Constraint: { } constraint })
        {
            parameterType = TypeRelations.Materialize(constraint);
        }

        if (parameterType is not TupleType tuple)
        {
            return null;
        }

        TsType? elementType = null;
        if (index < tuple.ElementTypes.Count)
        {
            elementType = tuple.ElementTypes[index];
            if (tuple.IsRestElement(index) && TypeRelations.Materialize(elementType) is ArrayType restArray)
            {
                elementType = restArray.ElementType;
            }
        }
        else if (tuple.ElementTypes.Count > 0 &&
                 tuple.IsRestElement(tuple.ElementTypes.Count - 1) &&
                 TypeRelations.Materialize(tuple.ElementTypes[^1]) is ArrayType trailingRest)
        {
            elementType = trailingRest.ElementType;
        }

        if (elementType is null)
        {
            return null;
        }

        if (mapping is { Count: > 0 })
        {
            elementType = TypeRelations.Materialize(TypeRelations.Substitute(elementType, mapping));
        }

        return elementType;
    }

    // Provenance: pinned typescript-go internal/checker/relater.go getMinArgumentCountEx.
    // Trailing required parameters whose type includes void may be omitted at call sites.
    private static int GetMinimumArgumentCount(IReadOnlyList<ParameterType> parameters)
    {
        var minimum = parameters.Count(static parameter => !parameter.IsOptional && !parameter.IsRest);
        for (var i = minimum - 1; i >= 0; i--)
        {
            if (!ParameterTypeIncludesVoid(parameters[i].Type))
            {
                break;
            }

            minimum = i;
        }

        return minimum;
    }

    private readonly record struct ParameterArityRange(int Minimum, int Maximum, bool HasRest);

    private static ParameterArityRange GetParameterArityRange(IReadOnlyList<ParameterType> parameters)
    {
        if (parameters.Count == 0)
        {
            return new ParameterArityRange(0, 0, HasRest: false);
        }

        var last = parameters[^1];
        if (!last.IsRest)
        {
            return new ParameterArityRange(GetMinimumArgumentCount(parameters), parameters.Count, HasRest: false);
        }

        var restType = TypeRelations.Materialize(last.Type);
        if (restType is TypeParameterType { Constraint: { } constraint })
        {
            restType = TypeRelations.Materialize(constraint);
        }

        if (restType is not TupleType tuple)
        {
            return new ParameterArityRange(GetMinimumArgumentCount(parameters), int.MaxValue, HasRest: true);
        }

        var prefixCount = parameters.Count - 1;
        var prefix = parameters.Take(prefixCount).ToArray();
        var minimum = GetMinimumArgumentCount(prefix);
        var tupleRequiredCount = 0;
        var unbounded = false;
        for (var i = 0; i < tuple.ElementTypes.Count; i++)
        {
            var isRestElement = tuple.IsRestElement(i);
            var isUnboundedRest = isRestElement && TypeRelations.Materialize(tuple.ElementTypes[i]) is ArrayType;
            if (isUnboundedRest)
            {
                unbounded = true;
            }

            if (isRestElement)
            {
                continue;
            }

            if (!tuple.IsOptionalElement(i))
            {
                tupleRequiredCount = i + 1;
            }
        }

        minimum = Math.Max(minimum, prefixCount + tupleRequiredCount);
        var maximum = unbounded ? int.MaxValue : prefixCount + tuple.ElementTypes.Count;
        return new ParameterArityRange(minimum, maximum, unbounded);
    }

    private static bool HasValidArgumentCount(IReadOnlyList<ParameterType> parameters, int argumentCount)
    {
        var arity = GetParameterArityRange(parameters);
        return argumentCount >= arity.Minimum && argumentCount <= arity.Maximum;
    }

    private static bool ParameterTypeIncludesVoid(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is PrimitiveType { DisplayName: "void" })
        {
            return true;
        }

        return type is UnionType union &&
            union.Types.Any(static member => TypeRelations.Materialize(member) is PrimitiveType { DisplayName: "void" });
    }

    private bool CheckArguments(
        IReadOnlyList<ParameterType> parameters,
        IReadOnlyList<TsType> argumentTypes,
        IReadOnlyList<ExpressionSyntax> argumentExpressions,
        TextSpan callSpan,
        TextSpan calleeSpan,
        int mismatchCode,
        bool elaborateArrayLiterals = true)
    {
        var hadError = false;
        var arity = GetParameterArityRange(parameters);
        var required = arity.Minimum;
        var maximum = arity.Maximum;
        var hasRest = arity.HasRest;
        var hasRestParameter = parameters.LastOrDefault()?.IsRest == true;
        var restParameterIndex = hasRestParameter ? parameters.Count - 1 : -1;
        if (argumentTypes.Count < required || argumentTypes.Count > maximum)
        {
            hadError = true;
            if (argumentTypes.Count < required && hasRest)
            {
                Report(calleeSpan, 2555, DiagnosticMessages.Format(2555, required, argumentTypes.Count));
            }
            else
            {
                var parameterRange = required < maximum
                    ? $"{required}-{maximum}"
                    : (hasRest ? required : maximum).ToString();
                var span = !hasRest && argumentTypes.Count > maximum && maximum < argumentExpressions.Count
                    ? argumentExpressions[maximum].Span
                    : calleeSpan;
                Report(span, 2554, DiagnosticMessages.Format(2554, parameterRange, argumentTypes.Count));
            }
        }

        for (var i = 0; i < argumentTypes.Count; i++)
        {
            ParameterType? parameter = i < parameters.Count ? parameters[i] : hasRestParameter ? parameters[^1] : null;
            if (parameter is null)
            {
                break;
            }

            TsType? target = parameter.Type;
            if (parameter.IsRest)
            {
                if (IsTupleRestParameter(parameter.Type))
                {
                    target = TryGetRestTupleElementType(parameter.Type, i - restParameterIndex);
                    if (target is null)
                    {
                        continue;
                    }
                }
                else if (parameter.Type is ArrayType array)
                {
                    target = array.ElementType;
                }
            }

            target = TypeRelations.Materialize(target);
            var contextualError = false;
            if (argumentExpressions[i] is ObjectLiteralExpressionSyntax literal &&
                target is ObjectType targetObject &&
                TypeRelations.Materialize(argumentTypes[i]) is ObjectType sourceObject)
            {
                contextualError = ValidateObjectLiteralArgument(literal, sourceObject, targetObject);
                hadError |= contextualError;
            }

            var acceptsOptionalUndefined = AcceptsOptionalUndefinedArgument(parameter, argumentTypes[i], target);
            if (!contextualError &&
                !acceptsOptionalUndefined &&
                !IsAssignableToConsideringUnconstrainedTypeParameter(argumentTypes[i], target) &&
                !IsDiscriminatedObjectAssignableToUnion(argumentTypes[i], target) &&
                !AreKnownIdentical(argumentTypes[i], target) &&
                !IsGenericFunctionAssignableToTarget(argumentTypes[i], target))
            {
                hadError = true;
                // Provenance: internal/checker/relater.go elaborateArrayLiteral. Fresh array
                // literal arguments are reported at their mismatching elements instead of as
                // a top-level TS2345 when the target is an array or tuple type.
                if (!elaborateArrayLiterals ||
                    (!TryElaborateArrayLiteralArgument(argumentExpressions[i], target) &&
                     !TryElaborateContextualArrowReturn(argumentExpressions[i], argumentTypes[i], target)))
                {
                    ReportArgumentFailure(
                        argumentTypes[i],
                        target,
                        argumentExpressions[i].Span,
                        mismatchCode,
                        argumentExpressions[i]);
                }
            }
        }

        return !hadError;
    }

    private bool TryElaborateContextualArrowReturn(
        ExpressionSyntax rawExpression,
        TsType rawSource,
        TsType rawTarget)
    {
        var expression = UnwrapParentheses(rawExpression);
        if (expression is not ArrowFunctionSyntax { Body: ExpressionSyntax body } ||
            TypeRelations.Materialize(rawSource) is not FunctionType sourceFunction ||
            TypeRelations.Materialize(rawTarget) is not FunctionType targetFunction ||
            sourceFunction.TypeParameters.Count != 0 ||
            targetFunction.TypeParameters.Count != 0 ||
            sourceFunction.Parameters.Count != targetFunction.Parameters.Count)
        {
            return false;
        }

        for (var i = 0; i < sourceFunction.Parameters.Count; i++)
        {
            var sourceParameter = sourceFunction.Parameters[i];
            var targetParameter = targetFunction.Parameters[i];
            if (sourceParameter.IsRest != targetParameter.IsRest ||
                sourceParameter.IsOptional != targetParameter.IsOptional ||
                !TypeRelations.IsAssignableTo(targetParameter.Type, sourceParameter.Type))
            {
                return false;
            }
        }

        var returnTarget = TypeRelations.Materialize(targetFunction.ReturnType);
        if (IsAssignableToConsideringUnconstrainedTypeParameter(sourceFunction.ReturnType, returnTarget) ||
            AreKnownIdentical(sourceFunction.ReturnType, returnTarget))
        {
            return false;
        }

        // Provenance: pinned typescript-go checkApplicableSignature / checkExpression
        // reports an unannotated contextual arrow's return mismatch at the returned
        // expression instead of as a whole-function mismatch at the argument head.
        var displayedReturn = GetFreshLiteralRelationDisplayType(
            sourceFunction.ReturnType,
            returnTarget,
            body);
        ReportRelationFailure(displayedReturn, returnTarget, body.Span, 2322);
        return true;
    }

    private static bool IsDiscriminatedObjectAssignableToUnion(TsType rawSource, TsType rawTarget)
    {
        if (TypeRelations.Materialize(rawTarget) is not UnionType targetUnion ||
            TypeRelations.Materialize(rawSource) is not ObjectType sourceObject)
        {
            return false;
        }

        foreach (var property in sourceObject.Properties)
        {
            if (property.IsOptional ||
                TypeRelations.Materialize(property.Type) is not UnionType propertyUnion ||
                propertyUnion.Types.Count < 2 ||
                propertyUnion.Types.Any(static type => TypeRelations.Materialize(type) is not LiteralType))
            {
                continue;
            }

            foreach (var literal in propertyUnion.Types)
            {
                var candidateProperties = sourceObject.Properties
                    .Select(candidate => candidate.Name == property.Name ? candidate with { Type = literal } : candidate)
                    .ToArray();
                var candidate = new ObjectType(null, () => candidateProperties);
                if (!TypeRelations.IsAssignableTo(candidate, targetUnion))
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private bool TryElaborateArrayLiteralArgument(ExpressionSyntax expression, TsType rawTarget)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is not ArrayLiteralExpressionSyntax literal || literal.Elements.Count == 0)
        {
            return false;
        }

        var target = TypeRelations.Materialize(rawTarget);
        if (target is not (ArrayType or TupleType))
        {
            return false;
        }

        var reported = false;
        for (var i = 0; i < literal.Elements.Count; i++)
        {
            var elementExpression = literal.Elements[i];
            if (elementExpression is SpreadElementSyntax)
            {
                continue;
            }

            TsType? elementTarget = target switch
            {
                ArrayType array => array.ElementType,
                TupleType tuple when i < tuple.ElementTypes.Count && tuple.ElementTypes[i] is ArrayType restElement && i == tuple.ElementTypes.Count - 1 => restElement.ElementType,
                TupleType tuple when i < tuple.ElementTypes.Count => GetContextualTupleElementType(tuple, i),
                TupleType tuple when tuple.ElementTypes.Count > 0 && tuple.ElementTypes[^1] is ArrayType tupleRest => tupleRest.ElementType,
                _ => null,
            };
            if (elementTarget is null)
            {
                continue;
            }

            TsType elementType;
            _diagnosticSuppressionDepth++;
            try
            {
                elementType = CheckExpression(elementExpression);
            }
            finally
            {
                _diagnosticSuppressionDepth--;
            }

            var mutableElementType = elementType is LiteralType && !ShouldPreserveLiteral(elementTarget)
                ? WidenType(elementType)
                : elementType;
            if (TypeRelations.IsAssignableTo(elementType, elementTarget) ||
                TypeRelations.IsAssignableTo(mutableElementType, elementTarget))
            {
                continue;
            }

            if (mutableElementType is ArrayType &&
                TryElaborateArrayLiteralArgument(elementExpression, elementTarget))
            {
                reported = true;
                continue;
            }

            if (elementExpression is ObjectLiteralExpressionSyntax elementLiteral &&
                TypeRelations.Materialize(elementType) is ObjectType sourceElementObject &&
                elementTarget is ObjectType targetElementObject &&
                ValidateObjectLiteralArgument(elementLiteral, sourceElementObject, targetElementObject))
            {
                reported = true;
                continue;
            }

            ReportRelationFailure(mutableElementType, elementTarget, elementExpression.Span, 2322);
            reported = true;
        }

        return reported;
    }

    private void ReportArgumentFailure(
        TsType source,
        TsType target,
        TextSpan span,
        int mismatchCode,
        ExpressionSyntax? sourceExpression = null)
    {
        if (TypeRelations.TryCheckAssignable(source, target, out var failure))
        {
            return;
        }

        var displayedSource = source is LiteralType && !ShouldPreserveLiteral(target)
            ? WidenType(source)
            : GetFreshLiteralRelationDisplayType(source, target, sourceExpression);
        var relationFailure = failure;
        if (!ReferenceEquals(displayedSource, source) &&
            !TypeRelations.TryCheckAssignable(displayedSource, target, out var displayFailure))
        {
            relationFailure = displayFailure;
        }

        if (mismatchCode == 2345)
        {
            // Provenance: internal/checker/relater.go reportRelationError suppresses the
            // outer argument head message when the immediate chain is a missing-property
            // diagnostic for the same source and target pair. Surface the inner diagnostic
            // directly (for example TS2741) as the pinned checker does.
            if (relationFailure.PreferredCode is 2739 or 2740 or 2741)
            {
                Report(span, relationFailure.PreferredCode.Value, relationFailure.Format());
                return;
            }

            var message = DiagnosticMessages.Format(2345, displayedSource.DisplayName, target.DisplayName);
            if (relationFailure.Chain.Count > 0)
            {
                message += "\n" + string.Join("\n", relationFailure.Chain);
            }

            Report(span, 2345, message);
        }
        else
        {
            Report(span, mismatchCode, relationFailure.Format());
        }
    }

    private TsType GetFreshLiteralRelationDisplayType(
        TsType rawSource,
        TsType? rawTarget,
        ExpressionSyntax? sourceExpression)
    {
        var source = TypeRelations.Materialize(rawSource);
        var canBeFreshCompound =
            source is ObjectType { Name: null, AliasDisplayName: null } or ArrayType ||
            source is UnionType union &&
            union.Types.Any(static member => TypeRelations.Materialize(member) is ObjectType { Name: null, AliasDisplayName: null } or ArrayType);
        if (!canBeFreshCompound || !IsFreshLiteralSourceExpression(sourceExpression))
        {
            return source;
        }

        return WidenFreshLiteralRelationDisplayType(
            source,
            rawTarget is null ? null : TypeRelations.Materialize(rawTarget),
            0,
            sourceExpression);
    }

    // Provenance: internal/checker/relater.go hasExcessProperties. A fresh object literal
    // keeps its freshness through assignment expressions, so outer assignments, initializers
    // and return statements perform the same excess-property check as the inner literal.
    private bool ReportFreshObjectLiteralExcessProperties(
        TsType rawSource,
        TsType rawTarget,
        ExpressionSyntax? sourceExpression = null)
    {
        var source = TypeRelations.Materialize(rawSource);
        var target = TypeRelations.Materialize(rawTarget);
        if (target is ErrorType || target.IsAny ||
            !TryGetContextualObjectType(target, out var targetObject, GetFreshObjectLiteralExpression(sourceExpression)))
        {
            return false;
        }

        var freshObjects = new List<ObjectType>();
        CollectFreshObjectLiteralTypes(source, freshObjects, 0);
        foreach (var obj in freshObjects)
        {
            foreach (var property in obj.Properties)
            {
                if (!property.IsObjectLiteralDirectProperty || property.NameSpan is not { } nameSpan)
                {
                    continue;
                }

                if (targetObject.Properties.Any(candidate => candidate.Name == property.Name) ||
                    targetObject.GetIndexValueType(PrimitiveType.String) is not null ||
                    IsNumericPropertyName(property.Name) && targetObject.GetIndexValueType(PrimitiveType.Number) is not null)
                {
                    continue;
                }

                if (!_diagnostics.Diagnostics.Any(diagnostic => diagnostic.Code == 2353 && diagnostic.Span == nameSpan))
                {
                    Report(nameSpan, 2353, DiagnosticMessages.Format(2353, property.Name, targetObject.DisplayName));
                }

                return true;
            }
        }

        return false;
    }

    private static void CollectFreshObjectLiteralTypes(
        TsType rawType,
        List<ObjectType> objects,
        int depth)
    {
        if (depth > 16)
        {
            return;
        }

        switch (TypeRelations.Materialize(rawType))
        {
            case ObjectType { IsFreshLiteral: true } obj:
                objects.Add(obj);
                break;
            case UnionType union:
                foreach (var member in union.Types)
                {
                    CollectFreshObjectLiteralTypes(member, objects, depth + 1);
                }

                break;
            case IntersectionType intersection:
                foreach (var member in intersection.Types)
                {
                    CollectFreshObjectLiteralTypes(member, objects, depth + 1);
                }

                break;
        }
    }

    private static ObjectLiteralExpressionSyntax? GetFreshObjectLiteralExpression(ExpressionSyntax? expression)
    {
        while (true)
        {
            expression = expression is null ? null : UnwrapParentheses(expression);
            if (expression is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment)
            {
                expression = assignment.Right;
                continue;
            }

            return expression as ObjectLiteralExpressionSyntax;
        }
    }

    private static bool IsNumericPropertyName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        var start = name[0] == '-' ? 1 : 0;
        if (start == name.Length)
        {
            return false;
        }

        for (var i = start; i < name.Length; i++)
        {
            if (!char.IsDigit(name[i]))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsFreshLiteralSourceExpression(
        ExpressionSyntax? expression,
        HashSet<ValueSymbol>? active = null,
        int depth = 0)
    {
        if (expression is null || depth > 32)
        {
            return false;
        }

        expression = UnwrapParentheses(expression);
        switch (expression)
        {
            case ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax:
                return true;
            case ConditionalExpressionSyntax conditional:
                return IsFreshLiteralSourceExpression(conditional.WhenTrue, active, depth + 1) &&
                    IsFreshLiteralSourceExpression(conditional.WhenFalse, active, depth + 1);
            case IdentifierExpressionSyntax identifier
                when TryLookupValueIncludingGlobals(identifier.Value, out var symbol):
                if (!symbol.IsConst ||
                    symbol.VariableDeclaration is not { Type: null, Initializer: { } initializer } declaration ||
                    !ReferenceEquals(declaration.Source, identifier.Source) ||
                    declaration.Span.Start >= identifier.Span.Start)
                {
                    return false;
                }

                active ??= new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
                if (!active.Add(symbol))
                {
                    return false;
                }

                try
                {
                    return IsFreshLiteralSourceExpression(initializer, active, depth + 1);
                }
                finally
                {
                    active.Remove(symbol);
                }
        }

        return false;
    }

    private TsType WidenFreshLiteralRelationDisplayType(
        TsType rawSource,
        TsType? rawTarget,
        int depth,
        ExpressionSyntax? sourceExpression = null)
    {
        if (depth > 32)
        {
            return TypeRelations.Materialize(rawSource);
        }

        var source = TypeRelations.Materialize(rawSource);
        var target = rawTarget is null ? null : TypeRelations.Materialize(rawTarget);
        switch (source)
        {
            case LiteralType:
                return target is not null && ShouldPreserveLiteral(target)
                    ? source
                    : WidenType(source);
            case UnionType union:
                var members = union.Types
                    .Select(member => WidenFreshLiteralRelationDisplayType(member, target, depth + 1, sourceExpression))
                    .ToArray();
                if (members.Length == union.Types.Count)
                {
                    var unchanged = true;
                    for (var i = 0; i < members.Length; i++)
                    {
                        unchanged &= ReferenceEquals(members[i], union.Types[i]);
                    }

                    if (unchanged)
                    {
                        return source;
                    }
                }

                var rebuilt = CreateCollapsedUnion(members);
                if (rebuilt is UnionType rebuiltUnion)
                {
                    rebuiltUnion.AliasDisplayName = union.AliasDisplayName;
                }

                return rebuilt;
            case ArrayType array:
                var elementTarget = GetRelationDisplayArrayElementType(target);
                var elementType = WidenFreshLiteralRelationDisplayType(array.ElementType, elementTarget, depth + 1);
                return ReferenceEquals(elementType, array.ElementType)
                    ? source
                    : new ArrayType(elementType, array.IsReadonly);
            case ObjectType { Name: null, AliasDisplayName: null } obj:
                var objectLiteral = TryGetFreshObjectLiteralExpression(sourceExpression, out var resolvedLiteral, null, 0)
                    ? resolvedLiteral
                    : null;
                var targetIndexType = GetRelationDisplayIndexType(target, PrimitiveType.String);
                var properties = obj.Properties
                    .Select(property =>
                    {
                        var propertyTarget = GetRelationDisplayPropertyType(target, property.Name) ?? targetIndexType;
                        var shouldWiden = true;
                        ExpressionSyntax? propertyExpression = null;
                        if (objectLiteral is not null)
                        {
                            (shouldWiden, propertyExpression) = GetFreshMutableObjectProperty(
                                objectLiteral,
                                property.Name,
                                null,
                                depth + 1);
                        }

                        var propertyType = shouldWiden
                            ? WidenFreshLiteralRelationDisplayType(
                                property.Type,
                                propertyTarget,
                                depth + 1,
                                propertyExpression)
                            : property.Type;
                        return ReferenceEquals(propertyType, property.Type)
                            ? property
                            : property with { Type = propertyType };
                    })
                    .ToArray();
                var indexValueType = obj.IndexValueType is null
                    ? null
                    : WidenFreshLiteralRelationDisplayType(obj.IndexValueType, targetIndexType, depth + 1);
                var indexSignatures = obj.IndexSignatures
                    .Select(signature =>
                    {
                        var signatureTarget = GetRelationDisplayIndexType(target, signature.KeyType) ?? targetIndexType;
                        var valueType = WidenFreshLiteralRelationDisplayType(signature.ValueType, signatureTarget, depth + 1);
                        return ReferenceEquals(valueType, signature.ValueType)
                            ? signature
                            : new IndexSignatureType(signature.KeyType, valueType, signature.IsReadonly);
                    })
                    .ToArray();
                return new ObjectType(
                    null,
                    () => properties,
                    indexValueType: indexValueType,
                    constructSignatures: obj.ConstructSignatures,
                    callSignatures: obj.CallSignatures,
                    indexSignatures: indexSignatures);
            default:
                return source;
        }
    }

    private bool TryGetFreshObjectLiteralExpression(
        ExpressionSyntax? expression,
        out ObjectLiteralExpressionSyntax objectLiteral,
        HashSet<ValueSymbol>? active,
        int depth)
    {
        objectLiteral = null!;
        if (expression is null || depth > 32)
        {
            return false;
        }

        expression = UnwrapParentheses(expression);
        if (expression is ObjectLiteralExpressionSyntax literal)
        {
            objectLiteral = literal;
            return true;
        }

        if (expression is not IdentifierExpressionSyntax identifier ||
            !TryLookupValueIncludingGlobals(identifier.Value, out var symbol) ||
            !symbol.IsConst ||
            symbol.VariableDeclaration is not { Type: null, Initializer: { } initializer } declaration ||
            !ReferenceEquals(declaration.Source, identifier.Source) ||
            declaration.Span.Start >= identifier.Span.Start)
        {
            return false;
        }

        active ??= new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
        if (!active.Add(symbol))
        {
            return false;
        }

        try
        {
            return TryGetFreshObjectLiteralExpression(initializer, out objectLiteral, active, depth + 1);
        }
        finally
        {
            active.Remove(symbol);
        }
    }

    private (bool ShouldWiden, ExpressionSyntax? ValueExpression) GetFreshMutableObjectProperty(
        ObjectLiteralExpressionSyntax literal,
        string propertyName,
        HashSet<ValueSymbol>? active,
        int depth)
    {
        foreach (var element in literal.Properties)
        {
            switch (element)
            {
                case PropertyAssignmentSyntax property
                    when string.Equals(GetPropertyName(property.Name), propertyName, StringComparison.Ordinal):
                    return (IsFreshMutableValueExpression(property.Initializer, active, depth + 1), property.Initializer);
                case ShorthandPropertyAssignmentSyntax shorthand
                    when string.Equals(shorthand.Name.Value, propertyName, StringComparison.Ordinal):
                    if (shorthand.Initializer is { } shorthandInitializer)
                    {
                        return (IsFreshMutableValueExpression(shorthandInitializer, active, depth + 1), shorthandInitializer);
                    }

                    var shorthandExpression = new IdentifierExpressionSyntax(shorthand.Name.Source, shorthand.Name.Span);
                    return (
                        IsFreshMutableIdentifierValue(
                            shorthandExpression.Value,
                            shorthandExpression.Source,
                            shorthandExpression.Span,
                            active,
                            depth + 1),
                        shorthandExpression);
            }
        }

        foreach (var element in literal.Properties)
        {
            if (element is SpreadAssignmentSyntax spread &&
                IsFreshMutableValueExpression(spread.Expression, active, depth + 1))
            {
                return (true, spread.Expression);
            }
        }

        return (false, null);
    }

    private bool IsFreshMutableValueExpression(
        ExpressionSyntax expression,
        HashSet<ValueSymbol>? active,
        int depth)
    {
        if (depth > 32)
        {
            return false;
        }

        expression = UnwrapParentheses(expression);
        switch (expression)
        {
            case PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.AwaitKeyword }:
                return false;
            case LiteralExpressionSyntax or
                TemplateExpressionSyntax or
                PrefixUnaryExpressionSyntax or
                BinaryExpressionSyntax or
                ObjectLiteralExpressionSyntax or
                ArrayLiteralExpressionSyntax:
                return true;
            case ConditionalExpressionSyntax conditional:
                return IsFreshMutableValueExpression(conditional.WhenTrue, active, depth + 1) &&
                    IsFreshMutableValueExpression(conditional.WhenFalse, active, depth + 1);
            case IdentifierExpressionSyntax identifier:
                return IsFreshMutableIdentifierValue(
                    identifier.Value,
                    identifier.Source,
                    identifier.Span,
                    active,
                    depth + 1);
            case PropertyAccessExpressionSyntax propertyAccess:
                return TryGetFreshObjectLiteralExpression(
                        propertyAccess.Expression,
                        out var accessLiteral,
                        active,
                        depth + 1) &&
                    GetFreshMutableObjectProperty(accessLiteral, propertyAccess.Name.Value, active, depth + 1).ShouldWiden;
            case ElementAccessExpressionSyntax elementAccess when
                UnwrapParentheses(elementAccess.ArgumentExpression) is LiteralExpressionSyntax
                {
                    Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
                } argument:
                return TryGetFreshObjectLiteralExpression(
                        elementAccess.Expression,
                        out var elementLiteral,
                        active,
                        depth + 1) &&
                    GetFreshMutableObjectProperty(elementLiteral, argument.CookedValue, active, depth + 1).ShouldWiden;
            default:
                return false;
        }
    }

    private bool IsFreshMutableIdentifierValue(
        string name,
        SourceText source,
        TextSpan span,
        HashSet<ValueSymbol>? active,
        int depth)
    {
        if (!TryLookupValueIncludingGlobals(name, out var symbol) ||
            !symbol.IsConst ||
            symbol.VariableDeclaration is not { Type: null, Initializer: { } initializer } declaration ||
            !ReferenceEquals(declaration.Source, source) ||
            declaration.Span.Start >= span.Start)
        {
            return false;
        }

        active ??= new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
        if (!active.Add(symbol))
        {
            return false;
        }

        try
        {
            return IsFreshMutableValueExpression(initializer, active, depth + 1);
        }
        finally
        {
            active.Remove(symbol);
        }
    }

    private static TsType? GetRelationDisplayPropertyType(TsType? rawTarget, string propertyName)
    {
        if (rawTarget is null)
        {
            return null;
        }

        var collected = new List<TsType>();
        CollectRelationDisplayPropertyTypes(
            rawTarget,
            propertyName,
            collected,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            0);
        return collected.Count switch
        {
            0 => null,
            1 => collected[0],
            _ => new UnionType(collected),
        };
    }

    private static void CollectRelationDisplayPropertyTypes(
        TsType rawTarget,
        string propertyName,
        List<TsType> collected,
        HashSet<TsType> active,
        int depth)
    {
        if (depth > 16)
        {
            return;
        }

        var target = TypeRelations.Materialize(rawTarget);
        if (!active.Add(target))
        {
            return;
        }

        try
        {
            switch (target)
            {
                case ObjectType obj:
                    var property = obj.Properties.FirstOrDefault(candidate => candidate.Name == propertyName);
                    if (property is not null)
                    {
                        collected.Add(property.Type);
                    }
                    else if ((obj.GetIndexValueType(PrimitiveType.String) ?? obj.IndexValueType) is { } indexed)
                    {
                        collected.Add(indexed);
                    }

                    break;
                case UnionType union:
                    foreach (var member in union.Types)
                    {
                        CollectRelationDisplayPropertyTypes(member, propertyName, collected, active, depth + 1);
                    }

                    break;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        CollectRelationDisplayPropertyTypes(member, propertyName, collected, active, depth + 1);
                    }

                    break;
                case TypeParameterType { Constraint: { } constraint }:
                    CollectRelationDisplayPropertyTypes(constraint, propertyName, collected, active, depth + 1);
                    break;
            }
        }
        finally
        {
            active.Remove(target);
        }
    }

    private static TsType? GetRelationDisplayArrayElementType(TsType? rawTarget)
    {
        if (rawTarget is null)
        {
            return null;
        }

        var collected = new List<TsType>();
        CollectRelationDisplayArrayElementTypes(
            rawTarget,
            collected,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            0);
        return collected.Count switch
        {
            0 => null,
            1 => collected[0],
            _ => new UnionType(collected),
        };
    }

    private static void CollectRelationDisplayArrayElementTypes(
        TsType rawTarget,
        List<TsType> collected,
        HashSet<TsType> active,
        int depth)
    {
        if (depth > 16)
        {
            return;
        }

        var target = TypeRelations.Materialize(rawTarget);
        if (!active.Add(target))
        {
            return;
        }

        try
        {
            switch (target)
            {
                case ArrayType array:
                    collected.Add(array.ElementType);
                    break;
                case TupleType tuple:
                    collected.AddRange(tuple.ElementTypes);
                    break;
                case ObjectType { IsArrayDerived: true, ArrayElementType: { } arrayElement }:
                    collected.Add(arrayElement);
                    break;
                case UnionType union:
                    foreach (var member in union.Types)
                    {
                        CollectRelationDisplayArrayElementTypes(member, collected, active, depth + 1);
                    }

                    break;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        CollectRelationDisplayArrayElementTypes(member, collected, active, depth + 1);
                    }

                    break;
                case TypeParameterType { Constraint: { } constraint }:
                    CollectRelationDisplayArrayElementTypes(constraint, collected, active, depth + 1);
                    break;
            }
        }
        finally
        {
            active.Remove(target);
        }
    }

    private static TsType? GetRelationDisplayIndexType(TsType? rawTarget, TsType keyType)
    {
        if (rawTarget is null)
        {
            return null;
        }

        var collected = new List<TsType>();
        CollectRelationDisplayIndexTypes(
            rawTarget,
            keyType,
            collected,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            0);
        return collected.Count switch
        {
            0 => null,
            1 => collected[0],
            _ => new UnionType(collected),
        };
    }

    private static void CollectRelationDisplayIndexTypes(
        TsType rawTarget,
        TsType keyType,
        List<TsType> collected,
        HashSet<TsType> active,
        int depth)
    {
        if (depth > 16)
        {
            return;
        }

        var target = TypeRelations.Materialize(rawTarget);
        if (!active.Add(target))
        {
            return;
        }

        try
        {
            switch (target)
            {
                case ObjectType obj:
                    if ((obj.GetIndexValueType(keyType) ?? obj.IndexValueType) is { } indexed)
                    {
                        collected.Add(indexed);
                    }

                    break;
                case UnionType union:
                    foreach (var member in union.Types)
                    {
                        CollectRelationDisplayIndexTypes(member, keyType, collected, active, depth + 1);
                    }

                    break;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        CollectRelationDisplayIndexTypes(member, keyType, collected, active, depth + 1);
                    }

                    break;
                case TypeParameterType { Constraint: { } constraint }:
                    CollectRelationDisplayIndexTypes(constraint, keyType, collected, active, depth + 1);
                    break;
            }
        }
        finally
        {
            active.Remove(target);
        }
    }

    private bool ValidateObjectLiteralArgument(ObjectLiteralExpressionSyntax literal, ObjectType source, ObjectType target)
    {
        var hadError = false;
        var sourceIndex = 0;
        foreach (var element in literal.Properties)
        {
            string? name = null;
            NameSyntax? propertyName = null;
            ExpressionSyntax? initializer = null;
            TextSpan nameSpan;
            switch (element)
            {
                case PropertyAssignmentSyntax property:
                    name = GetPropertyName(property.Name);
                    propertyName = property.Name;
                    initializer = property.Initializer;
                    nameSpan = property.Name.Span;
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    name = shorthand.Name.Value;
                    propertyName = shorthand.Name;
                    nameSpan = shorthand.Name.Span;
                    break;
                default:
                    continue;
            }

            var sourceProperty = source.Properties.FirstOrDefault(property => property.Name == name);
            if (sourceProperty is null && sourceIndex < source.Properties.Count)
            {
                sourceProperty = source.Properties[sourceIndex];
            }

            sourceIndex++;
            if (sourceProperty is null)
            {
                continue;
            }

            var targetProperty = target.Properties.FirstOrDefault(property => property.Name == name);
            var targetType = targetProperty is not null
                ? GetAssignablePropertyType(targetProperty)
                : propertyName is null ? null : GetContextualIndexValueType(target, propertyName);
            if (targetProperty is not null)
            {
                if (targetType is not null && !TypeRelations.IsAssignableTo(sourceProperty.Type, targetType))
                {
                    if (initializer is ObjectLiteralExpressionSyntax nestedLiteral &&
                        TypeRelations.Materialize(sourceProperty.Type) is ObjectType nestedSource &&
                        TypeRelations.Materialize(targetType) is ObjectType nestedTarget &&
                        ValidateObjectLiteralArgument(nestedLiteral, nestedSource, nestedTarget))
                    {
                        hadError = true;
                    }
                    else
                    {
                        var displayedSourceProperty = GetFreshLiteralRelationDisplayType(
                            sourceProperty.Type,
                            targetType,
                            initializer);
                        ReportRelationFailure(displayedSourceProperty, targetType!, nameSpan, 2322);
                        hadError = true;
                    }
                }
            }
            else if (targetType is not null)
            {
                if (!TypeRelations.IsAssignableTo(sourceProperty.Type, targetType))
                {
                    var displayedSourceProperty = GetFreshLiteralRelationDisplayType(
                        sourceProperty.Type,
                        targetType,
                        initializer);
                    ReportRelationFailure(displayedSourceProperty, targetType, nameSpan, 2322);
                    hadError = true;
                }
            }
            else
            {
                if (propertyName is null || !SuppressComputedExcessPropertyReport(propertyName))
                {
                    Report(nameSpan, 2353, DiagnosticMessages.Format(2353, name, target.DisplayName));
                    hadError = true;
                }
            }
        }

        return hadError;
    }

    private TsType CheckPropertyAccess(PropertyAccessExpressionSyntax access)
    {
        var nodeCount = 1;
        var probe = access;
        while (probe.Expression is PropertyAccessExpressionSyntax nested)
        {
            nodeCount++;
            probe = nested;
        }

        if (nodeCount > 256)
        {
            var nodes = new List<PropertyAccessExpressionSyntax>(nodeCount);
            var current = access;
            while (true)
            {
                nodes.Add(current);
                if (current.Expression is PropertyAccessExpressionSyntax nested)
                {
                    current = nested;
                    continue;
                }

                break;
            }

            var chainedType = CheckExpression(nodes[^1].Expression);
            for (var i = nodes.Count - 1; i >= 0; i--)
            {
                chainedType = CheckPropertyAccessWithBase(nodes[i], chainedType);
            }

            return chainedType;
        }

        var expressionType = access.Name.Value == "length" &&
            TryGetIdentifierSymbol(access.Expression, out var evolvingSymbol) &&
            IsCurrentEvolvingArraySymbol(evolvingSymbol)
            ? CheckExpressionWithEvolvingArrayOperationTarget(access.Expression, evolvingSymbol)
            : CheckExpression(access.Expression);
        return CheckPropertyAccessWithBase(access, expressionType);
    }

    private TsType CheckPropertyAccessWithBase(PropertyAccessExpressionSyntax access, TsType expressionType)
    {
        CheckStaticBlockPropertyAccess(access);
        CheckPrivateIdentifierAccess(access, expressionType);
        RecordPrivatePropertyRead(expressionType, access.Name.Value);
        if (!TryLookupValue("globalThis", out _) &&
            UnwrapParentheses(access.Expression) is IdentifierExpressionSyntax { Value: "globalThis" } &&
            TryLookupValueIncludingGlobals(access.Name.Value, out var globalMember))
        {
            return ResolveValueUse(globalMember, access.Name.Value, access.Name.Span, applyFlow: false);
        }

        var hasFlowPath = TryGetFlowPath(access, out var flowPath) && flowPath.Root is not null && flowPath.Property is not null;
        if (hasFlowPath && _flow.Paths.TryGetValue(flowPath, out var narrowedPathType))
        {
            return NarrowUnionByDescendantFlowPaths(narrowedPathType, flowPath);
        }

        if (expressionType is ModuleNamespaceType namespaceType)
        {
            var namespacePropertyType = CheckNamespacePropertyAccess(namespaceType, access);
            return hasFlowPath
                ? NarrowUnionByDescendantFlowPaths(namespacePropertyType, flowPath)
                : namespacePropertyType;
        }

        if (_functionExpandoProperties.Count != 0 &&
            TryGetFunctionExpandoTarget(access, out var expandoSymbol, out var expandoName) &&
            TryGetFunctionExpandoProperty(expandoSymbol, expandoName, out var expandoType))
        {
            return expandoType;
        }

        var propertyType = ResolvePropertyAccess(
            expressionType,
            access.Name.Value,
            access.Name.Span,
            access.Expression.Span,
            GetExpressionDisplayName(access.Expression),
            access.Expression);
        if (TryGetExpandedClassMethodOverloads(expressionType, access.Name.Value, out var classOverloads))
        {
            propertyType = classOverloads;
        }
        else if (TryGetExpandedPropertyOverloads(expressionType, access.Name.Value) is { } expandedOverloads)
        {
            _expandedPropertyOverloads[access] = expandedOverloads;
        }

        return hasFlowPath
            ? NarrowUnionByDescendantFlowPaths(propertyType, flowPath)
            : propertyType;
    }

    private TsType NarrowUnionByDescendantFlowPaths(TsType rawType, FlowPath path)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is not UnionType union || path.Root is null || path.Property is null)
        {
            return rawType;
        }

        var prefix = path.Property + FlowPathSeparator;
        var constraints = _flow.Paths
            .Where(pair =>
                ReferenceEquals(pair.Key.Root, path.Root) &&
                pair.Key.Property is not null &&
                pair.Key.Property.StartsWith(prefix, StringComparison.Ordinal))
            .ToArray();
        if (constraints.Length == 0)
        {
            return rawType;
        }

        var kept = new List<TsType>();
        foreach (var member in union.Types)
        {
            var matches = true;
            foreach (var constraint in constraints)
            {
                var suffix = constraint.Key.Property![prefix.Length..];
                var memberType = GetPropertyPathTypeForNarrowing(member, suffix, out var exists);
                if (!exists)
                {
                    memberType = PrimitiveType.Undefined;
                }

                if (constraint.Value is PrimitiveType { IsNever: true } ||
                    !TypeRelations.IsAssignableTo(memberType, constraint.Value) &&
                    !TypeRelations.IsAssignableTo(constraint.Value, memberType))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                kept.Add(member);
            }
        }

        return kept.Count == 0
            ? rawType
            : kept.Count == 1
                ? kept[0]
                : new UnionType(kept);
    }

    private TsType ResolvePropertyAccess(
        TsType rawType,
        string propertyName,
        TextSpan nameSpan,
        TextSpan expressionSpan,
        string targetDisplayName,
        ExpressionSyntax expressionSyntax,
        bool includeIndexSignatureUndefined = true)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type.IsAny || ContainsAnyType(type) ||
            type is ErrorType or PrimitiveType { DisplayName: "unknown" } ||
            type is DeferredType and not MappedType)
        {
            return PrimitiveType.Any;
        }

        if (type is PrimitiveType { DisplayName: "null" or "undefined" } nullish)
        {
            if (StrictNullChecks)
            {
                var isUndefined = nullish.DisplayName == "undefined";
                ReportPossiblyNullishAccess(
                    expressionSyntax,
                    expressionSpan,
                    hasUndefined: isUndefined,
                    hasNull: !isUndefined,
                    targetDisplayName);
            }

            return ErrorType.Instance;
        }

        if (type is UnionType union)
        {
            return ResolvePropertyAccessOnUnion(
                union,
                propertyName,
                nameSpan,
                expressionSpan,
                targetDisplayName,
                expressionSyntax,
                includeIndexSignatureUndefined);
        }

        if (type is TypeParameterType { Constraint: not null } parameterType)
        {
            var constraint = TypeRelations.Materialize(parameterType.Constraint);
            if (constraint is UnionType constraintUnion)
            {
                return ResolvePropertyAccessOnUnion(
                    constraintUnion,
                    propertyName,
                    nameSpan,
                    expressionSpan,
                    targetDisplayName,
                    expressionSyntax,
                    includeIndexSignatureUndefined);
            }
        }

        if (TryGetPropertyType(type, propertyName, out var propertyType, out var fromIndexSignature))
        {
            propertyType = WithResolvedDeclaredDefaults(TypeRelations.SubstituteThis(propertyType, type), type);
            return fromIndexSignature && includeIndexSignatureUndefined
                ? IncludeIndexSignatureUndefined(propertyType)
                : propertyType;
        }

        ReportMissingProperty(nameSpan, propertyName, type);
        return ErrorType.Instance;
    }

    private TsType ResolvePropertyAccessOnUnion(
        UnionType union,
        string propertyName,
        TextSpan nameSpan,
        TextSpan expressionSpan,
        string targetDisplayName,
        ExpressionSyntax expressionSyntax,
        bool includeIndexSignatureUndefined)
    {
        if (union.Types.Any(static member => ContainsAnyType(member)))
        {
            return PrimitiveType.Any;
        }

        var nullishMembers = union.Types.Where(static member => member is PrimitiveType { DisplayName: "null" or "undefined" }).ToArray();
        var nonNullishMembers = union.Types.Where(static member => member is not PrimitiveType { DisplayName: "null" or "undefined" }).ToArray();
        if (nonNullishMembers.Length == 0)
        {
            if (StrictNullChecks)
            {
                ReportPossiblyNullishAccess(
                    expressionSyntax,
                    expressionSpan,
                    nullishMembers.Any(static member => member is PrimitiveType { DisplayName: "undefined" }),
                    nullishMembers.Any(static member => member is PrimitiveType { DisplayName: "null" }),
                    targetDisplayName);
            }

            return ErrorType.Instance;
        }

        var nullishReported = false;
        if (NoUncheckedIndexedAccess && StrictNullChecks && nullishMembers.Length > 0)
        {
            ReportPossiblyNullishAccess(
                expressionSyntax,
                expressionSpan,
                nullishMembers.Any(static member => member is PrimitiveType { DisplayName: "undefined" }),
                nullishMembers.Any(static member => member is PrimitiveType { DisplayName: "null" }),
                targetDisplayName);
            nullishReported = true;
        }

        var effectiveUnion = nonNullishMembers.Length == union.Types.Count
            ? union
            : new UnionType(nonNullishMembers);
        var resolvedProperty = _unionOrIntersectionPropertyResolver
            .GetPropertyOfUnionOrIntersectionType(effectiveUnion, propertyName);
        if (resolvedProperty is not null)
        {
            if (!nullishReported && StrictNullChecks && nullishMembers.Length > 0)
            {
                var code = nullishMembers.Any(static member => member is PrimitiveType { DisplayName: "undefined" }) ? 18048 : 18047;
                Report(expressionSpan, code, DiagnosticMessages.Format(code, targetDisplayName));
                return ErrorType.Instance;
            }

            return GetResolvedPropertyReadType(resolvedProperty);
        }

        // A private/protected member declared on distinct constituents is intentionally
        // withheld by createUnionOrIntersectionProperty. Do not let the bootstrap per-member
        // fallback re-expose it; match the pinned checker's single TS2339 diagnostic when the
        // union has no common non-public declaration.
        if (nonNullishMembers.Any(member => HasNonPublicPropertyDeclaration(member, propertyName)))
        {
            var nonPublicOwner = nullishReported ? effectiveUnion : union;
            Report(nameSpan, 2339, DiagnosticMessages.Format(2339, propertyName, nonPublicOwner.DisplayName));
            return ErrorType.Instance;
        }

        var propertyTypes = new List<TsType>();
        var missingMembers = new List<TsType>();
        var anyIndexFallback = false;
        foreach (var member in nonNullishMembers)
        {
            if (!TryGetPropertyType(member, propertyName, out var memberPropertyType, out var memberFromIndexSignature))
            {
                missingMembers.Add(member);
                continue;
            }

            anyIndexFallback |= memberFromIndexSignature;
            propertyTypes.Add(WithResolvedDeclaredDefaults(TypeRelations.SubstituteThis(memberPropertyType, member), member));
        }

        if (missingMembers.Count == 0 && !nullishReported && StrictNullChecks && nullishMembers.Length > 0)
        {
            var code = nullishMembers.Any(static member => member is PrimitiveType { DisplayName: "undefined" }) ? 18048 : 18047;
            Report(expressionSpan, code, DiagnosticMessages.Format(code, targetDisplayName));
            return ErrorType.Instance;
        }

        if (missingMembers.Count > 0)
        {
            var missingOwner = nullishReported ? effectiveUnion : union;
            var message = DiagnosticMessages.Format(2339, propertyName, missingOwner.DisplayName);
            message += "\n  " + DiagnosticMessages.Format(2339, propertyName, missingMembers[0].DisplayName);

            Report(nameSpan, 2339, message);
            return ErrorType.Instance;
        }

        var resolvedType = propertyTypes.Count == 1 ? propertyTypes[0] : new UnionType(propertyTypes);
        return anyIndexFallback && includeIndexSignatureUndefined
            ? IncludeIndexSignatureUndefined(resolvedType)
            : resolvedType;
    }

    private UnionOrIntersectionPropertyResolver CreateUnionOrIntersectionPropertyResolver() =>
        new(
            lookupConstituentProperty: LookupConstituentPropertyForUnionOrIntersection,
            lookupApplicableIndex: LookupApplicableIndexForUnionOrIntersection,
            isMethod: static property => property.CheckFlags.IsSyntheticMethod() ||
                (property.DeclarationName is null && property.NameSpan is null &&
                 TypeRelations.Materialize(property.Type) is FunctionType),
            getApparentType: GetApparentTypeForUnionOrIntersection);

    private TsType GetApparentTypeForUnionOrIntersection(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type is TypeParameterType { Constraint: { } constraint }
            ? TypeRelations.Materialize(constraint)
            : type;
    }

    private TsProperty? LookupConstituentPropertyForUnionOrIntersection(
        TsType rawType,
        string propertyName,
        bool skipObjectFunctionPropertyAugment)
    {
        _ = skipObjectFunctionPropertyAugment;
        var type = TypeRelations.Materialize(rawType);
        if (type is TypeParameterType { Constraint: { } constraint })
        {
            type = TypeRelations.Materialize(constraint);
        }

        if (type is UnionType or IntersectionType)
        {
            return null;
        }

        if (type is ObjectType objectType)
        {
            var property = objectType.GetProperty(propertyName);
            if (property is not null)
            {
                var boundType = WithResolvedDeclaredDefaults(
                    TypeRelations.SubstituteThis(property.Type, type),
                    type);
                return ReferenceEquals(boundType, property.Type)
                    ? property
                    : property with { Type = boundType };
            }

            if (propertyName == "prototype" && objectType.ConstructSignatures.Count > 0)
            {
                return new TsProperty(propertyName, objectType.ConstructSignatures[0].InstanceType, false, false);
            }

            if ((objectType.CallSignatures.Count > 0 || objectType.ConstructSignatures.Count > 0) &&
                TryGetFunctionLikePropertyType(propertyName, out var functionLikeType))
            {
                return new TsProperty(propertyName, functionLikeType, false, false);
            }

            if (TryGetObjectPrototypePropertyType(propertyName, out var objectPrototypeType))
            {
                return new TsProperty(propertyName, objectPrototypeType, false, false);
            }

            return null;
        }

        if (type is ModuleNamespaceType moduleNamespace)
        {
            return TryGetNamespaceMemberType(moduleNamespace, propertyName, out var namespaceMemberType)
                ? new TsProperty(propertyName, namespaceMemberType, false, false)
                : null;
        }

        if (type is MappedType mappedType &&
            TypeOperations.TryResolveMappedProperty(mappedType, propertyName, out var mappedProperty))
        {
            return mappedProperty;
        }

        if (type is ArrayType or TupleType or PrimitiveType or LiteralType or FunctionType or ConstructorType or EnumType)
        {
            if (!TryGetPropertyType(type, propertyName, out var propertyType))
            {
                return null;
            }

            var isReadonly = type is ArrayType { IsReadonly: true } or TupleType { IsReadonly: true };
            return new TsProperty(propertyName, propertyType, false, isReadonly);
        }

        return null;
    }

    private IndexSignatureType? LookupApplicableIndexForUnionOrIntersection(
        TsType apparentType,
        string propertyName)
    {
        var type = GetApparentTypeForUnionOrIntersection(apparentType);
        switch (type)
        {
            case ObjectType objectType:
                if (IsNumericLiteralPropertyName(propertyName))
                {
                    var numberIndex = objectType.IndexSignatures.FirstOrDefault(signature =>
                        TypeRelations.Materialize(signature.KeyType).DisplayName == "number");
                    if (numberIndex is not null)
                    {
                        return numberIndex;
                    }
                }

                var stringIndex = objectType.IndexSignatures.FirstOrDefault(signature =>
                    TypeRelations.Materialize(signature.KeyType).DisplayName == "string");
                if (stringIndex is not null)
                {
                    return stringIndex;
                }

                return objectType.GetIndexValueType(PrimitiveType.String) is { } indexValueType
                    ? new IndexSignatureType(PrimitiveType.String, indexValueType)
                    : null;
            case ArrayType arrayType when IsNumericLiteralPropertyName(propertyName):
                return new IndexSignatureType(PrimitiveType.Number, arrayType.ElementType, arrayType.IsReadonly);
            case TupleType tupleType when IsNumericLiteralPropertyName(propertyName):
                TsType restElementType = PrimitiveType.Undefined;
                if (tupleType.ElementTypes.Count > 0)
                {
                    var lastIndex = tupleType.ElementTypes.Count - 1;
                    var lastElement = tupleType.ElementTypes[lastIndex];
                    if (tupleType.IsRestElement(lastIndex) &&
                        TryGetIterableElementType(lastElement, out var projectedRestElement))
                    {
                        restElementType = projectedRestElement;
                    }
                    else if (lastElement is ArrayType rest)
                    {
                        restElementType = rest.ElementType;
                    }
                }

                return new IndexSignatureType(PrimitiveType.Number, restElementType, tupleType.IsReadonly);
            default:
                return null;
        }
    }

    private static bool IsNumericLiteralPropertyName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        if (name is "Infinity" or "-Infinity" or "NaN")
        {
            return true;
        }

        return double.TryParse(
            name,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var number) &&
            !double.IsNaN(number) &&
            !double.IsInfinity(number) &&
            (number != 0d || name == "0");
    }

    // Provenance: pinned typescript-go internal/checker/checker.go getUnionType([propType,
    // missingType]) under CompilerOptions.NoUncheckedIndexedAccess for index-signature reads.
    private TsType IncludeIndexSignatureUndefined(TsType rawType)
    {
        if (!NoUncheckedIndexedAccess)
        {
            return rawType;
        }

        var type = TypeRelations.Materialize(rawType);
        if (type.IsAny ||
            type is ErrorType or PrimitiveType { DisplayName: "unknown" or "never" or "undefined" })
        {
            return rawType;
        }

        if (type is UnionType union &&
            union.Types.Any(static member => TypeRelations.Materialize(member) is PrimitiveType { DisplayName: "undefined" }))
        {
            return rawType;
        }

        return new UnionType([rawType, PrimitiveType.Undefined]);
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // reportObjectPossiblyNullOrUndefinedError: entity-name expressions report the full
    // dotted name with TS18047/18048/18049, while other expressions report the object form
    // TS2531/2532/2533. Existing non-option diagnostics keep their original formatting.
    private void ReportPossiblyNullishAccess(
        ExpressionSyntax? expression,
        TextSpan fallbackSpan,
        bool hasUndefined,
        bool hasNull,
        string legacyDisplayName)
    {
        if (!NoUncheckedIndexedAccess)
        {
            var legacyCode = hasUndefined ? 18048 : 18047;
            Report(fallbackSpan, legacyCode, DiagnosticMessages.Format(legacyCode, legacyDisplayName));
            return;
        }

        if (expression is not null &&
            TryGetEntityNameDisplay(expression, out var entityName) &&
            entityName.Length < 100)
        {
            var code = hasUndefined
                ? hasNull ? 18049 : 18048
                : 18047;
            Report(fallbackSpan, code, DiagnosticMessages.Format(code, entityName));
            return;
        }

        var objectCode = hasUndefined
            ? hasNull ? 2533 : 2532
            : 2531;
        Report(fallbackSpan, objectCode, DiagnosticMessages.Format(objectCode));
    }

    private static bool TryGetEntityNameDisplay(ExpressionSyntax expression, out string display)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                display = identifier.Value;
                return true;
            case PropertyAccessExpressionSyntax access:
                if (TryGetEntityNameDisplay(access.Expression, out var prefix))
                {
                    display = prefix + "." + access.Name.Value;
                    return true;
                }

                break;
        }

        display = string.Empty;
        return false;
    }

    private static TsType GetResolvedPropertyReadType(UnionOrIntersectionPropertyResult resolvedProperty)
    {
        var propertyType = resolvedProperty.ResolveType();
        return resolvedProperty.Property.IsOptional
            ? new UnionType([propertyType, PrimitiveType.Undefined])
            : propertyType;
    }

    private bool HasNonPublicPropertyDeclaration(TsType type, string propertyName)
    {
        if (GetApparentTypeForUnionOrIntersection(type) is not ObjectType objectType)
        {
            return false;
        }

        var property = objectType.GetProperty(propertyName);
        return property is not null &&
            property.CheckFlags.HasAny(CheckFlags.ContainsPrivate | CheckFlags.ContainsProtected);
    }

    private bool TryGetPropertyType(TsType rawType, string propertyName, out TsType propertyType) =>
        TryGetPropertyType(rawType, propertyName, out propertyType, out _);

    private bool TryGetPropertyType(
        TsType rawType,
        string propertyName,
        out TsType propertyType,
        out bool fromIndexSignature)
    {
        fromIndexSignature = false;
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case PrimitiveType { IsAny: true }:
                propertyType = PrimitiveType.Any;
                return true;
            case ObjectType objectType:
                var property = objectType.GetProperty(propertyName);
                if (property is not null)
                {
                    propertyType = property.IsOptional ? new UnionType([property.Type, PrimitiveType.Undefined]) : property.Type;
                    return true;
                }

                if (propertyName == "prototype" && objectType.ConstructSignatures.Count > 0)
                {
                    propertyType = objectType.ConstructSignatures[0].InstanceType;
                    return true;
                }

                if ((objectType.CallSignatures.Count > 0 || objectType.ConstructSignatures.Count > 0) &&
                    TryGetFunctionLikePropertyType(propertyName, out propertyType))
                {
                    return true;
                }

                if (TryGetObjectPrototypePropertyType(propertyName, out propertyType))
                {
                    return true;
                }

                if (objectType.GetIndexValueType(PrimitiveType.String) is { } indexValueType)
                {
                    propertyType = indexValueType;
                    fromIndexSignature = true;
                    return true;
                }

                propertyType = PrimitiveType.Any;
                return false;
            case ModuleNamespaceType moduleNamespace:
                if (TryGetNamespaceMemberType(moduleNamespace, propertyName, out propertyType))
                {
                    return true;
                }

                propertyType = PrimitiveType.Any;
                return false;
            case ArrayType arrayType:
                if (TryGetArrayLikePropertyType(arrayType.ElementType, arrayType.IsReadonly, propertyName, out propertyType))
                {
                    return true;
                }

                if (TryGetObjectPrototypePropertyType(propertyName, out propertyType))
                {
                    return true;
                }

                if (_libraries is null)
                {
                    propertyType = propertyName == "length" ? PrimitiveType.Number : PrimitiveType.Any;
                    return true;
                }

                propertyType = PrimitiveType.Any;
                return false;
            case TupleType tupleType:
                if (propertyName == "length")
                {
                    propertyType = PrimitiveType.Number;
                    return true;
                }

                var tupleElements = new List<TsType>(tupleType.ElementTypes.Count);
                for (var i = 0; i < tupleType.ElementTypes.Count; i++)
                {
                    var tupleElement = tupleType.ElementTypes[i];
                    if (tupleType.IsRestElement(i) &&
                        TryGetIterableElementType(tupleElement, out var projectedRestElement))
                    {
                        tupleElements.Add(projectedRestElement);
                    }
                    else if (i == tupleType.ElementTypes.Count - 1 && tupleElement is ArrayType restTupleElement)
                    {
                        tupleElements.Add(restTupleElement.ElementType);
                    }
                    else
                    {
                        tupleElements.Add(tupleElement);
                    }
                }

                var tupleElementType = tupleElements.Count == 0
                    ? PrimitiveType.Never
                    : tupleElements.Count == 1
                        ? tupleElements[0]
                        : new UnionType(tupleElements);
                if (TryGetArrayLikePropertyType(tupleElementType, tupleType.IsReadonly, propertyName, out propertyType))
                {
                    return true;
                }

                if (TryGetObjectPrototypePropertyType(propertyName, out propertyType))
                {
                    return true;
                }

                propertyType = PrimitiveType.Any;
                return true;
            case PrimitiveType { DisplayName: "string" }:
                return TryGetStringPropertyType(propertyName, out propertyType);
            case PrimitiveType { DisplayName: "number" }:
                return TryGetPrimitiveWrapperPropertyType("Number", PrimitiveType.Number, propertyName, out propertyType);
            case PrimitiveType { DisplayName: "boolean" }:
                return TryGetPrimitiveWrapperPropertyType("Boolean", PrimitiveType.Boolean, propertyName, out propertyType);
            case PrimitiveType { DisplayName: "bigint" }:
                return TryGetPrimitiveWrapperPropertyType("BigInt", PrimitiveType.BigInt, propertyName, out propertyType);
            case PrimitiveType { DisplayName: "symbol" }:
                return TryGetPrimitiveWrapperPropertyType("Symbol", PrimitiveType.Symbol, propertyName, out propertyType);
            case PrimitiveType { DisplayName: "object" }:
                return TryGetPrimitiveWrapperPropertyType("Object", PrimitiveType.Object, propertyName, out propertyType);
            case FunctionType:
            case ConstructorType:
                if (TryGetFunctionLikePropertyType(propertyName, out propertyType))
                {
                    return true;
                }

                if (TryGetObjectPrototypePropertyType(propertyName, out propertyType))
                {
                    return true;
                }

                propertyType = PrimitiveType.Any;
                return false;
            case EnumType:
                propertyType = PrimitiveType.Any;
                return true;
            case LiteralType literal:
                return TryGetPropertyType(literal.BaseType, propertyName, out propertyType, out fromIndexSignature);
            case TypeParameterType parameter when parameter.Constraint is not null:
                return TryGetPropertyType(parameter.Constraint, propertyName, out propertyType, out fromIndexSignature);
            case IntersectionType intersection:
                var resolvedIntersectionProperty = _unionOrIntersectionPropertyResolver
                    .GetPropertyOfUnionOrIntersectionType(intersection, propertyName);
                if (resolvedIntersectionProperty is not null)
                {
                    propertyType = GetResolvedPropertyReadType(resolvedIntersectionProperty);
                    return true;
                }

                foreach (var member in intersection.Types)
                {
                    if (TryGetPropertyType(member, propertyName, out propertyType, out fromIndexSignature))
                    {
                        return true;
                    }
                }

                fromIndexSignature = false;
                propertyType = PrimitiveType.Any;
                return false;
            case UnionType union:
                if (union.Types.Any(static member => ContainsAnyType(member)))
                {
                    propertyType = PrimitiveType.Any;
                    return true;
                }

                var nonNullishMembers = union.Types
                    .Where(static member => member is not PrimitiveType { DisplayName: "null" or "undefined" })
                    .ToArray();
                if (nonNullishMembers.Length > 0)
                {
                    var effectiveUnion = nonNullishMembers.Length == union.Types.Count
                        ? union
                        : new UnionType(nonNullishMembers);
                    var resolvedUnionProperty = _unionOrIntersectionPropertyResolver
                        .GetPropertyOfUnionOrIntersectionType(effectiveUnion, propertyName);
                    if (resolvedUnionProperty is not null)
                    {
                        propertyType = GetResolvedPropertyReadType(resolvedUnionProperty);
                        return true;
                    }
                }

                var types = new List<TsType>();
                var anyFromIndexSignature = false;
                foreach (var member in union.Types)
                {
                    if (member is PrimitiveType { DisplayName: "null" or "undefined" })
                    {
                        continue;
                    }

                    if (!TryGetPropertyType(member, propertyName, out var memberType, out var memberFromIndexSignature))
                    {
                        fromIndexSignature = false;
                        propertyType = PrimitiveType.Any;
                        return false;
                    }

                    anyFromIndexSignature |= memberFromIndexSignature;
                    types.Add(memberType);
                }

                fromIndexSignature = anyFromIndexSignature;
                propertyType = types.Count == 1 ? types[0] : new UnionType(types);
                return types.Count > 0;
            case MappedType mappedType when
                mappedType.ValueType is not null &&
                mappedType.Constraint is KeyOfType mappedKeyOf &&
                IsIterableMappedTarget(mappedKeyOf.Target):
                var mappedIndex = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance)
                {
                    [mappedType.Parameter.Identity] = PrimitiveType.Number,
                };
                var mappedElementType = TypeRelations.Materialize(
                    TypeRelations.Substitute(mappedType.ValueType, mappedIndex));
                if (TryGetArrayLikePropertyType(mappedElementType, mappedType.IsReadonly, propertyName, out propertyType))
                {
                    return true;
                }

                propertyType = PrimitiveType.Any;
                return true;
            case DeferredType:
                propertyType = PrimitiveType.Any;
                return true;
            default:
                propertyType = PrimitiveType.Any;
                return false;
        }
    }

    private bool TryGetExpandedClassMethodOverloads(TsType rawOwner, string propertyName, out TsType expanded)
    {
        expanded = PrimitiveType.Any;
        var owner = TypeRelations.Materialize(rawOwner);
        if (owner is TypeParameterType { Constraint: not null } parameter)
        {
            return TryGetExpandedClassMethodOverloads(parameter.Constraint, propertyName, out expanded);
        }

        if (owner is not ObjectType objectType)
        {
            return false;
        }

        if (string.IsNullOrEmpty(objectType.Name) && string.IsNullOrEmpty(objectType.AliasDisplayName))
        {
            return false;
        }

        var cacheKey = (objectType, propertyName);
        if (_classMethodOverloadCache.TryGetValue(cacheKey, out var cached))
        {
            if (cached is null)
            {
                return false;
            }

            expanded = cached;
            return true;
        }

        if (!TryBuildExpandedClassMethodOverloads(objectType, propertyName, out var built))
        {
            _classMethodOverloadCache[cacheKey] = null;
            return false;
        }

        _classMethodOverloadCache[cacheKey] = built;
        expanded = built;
        return true;
    }

    private bool TryBuildExpandedClassMethodOverloads(
        ObjectType objectType,
        string propertyName,
        out TsType expanded)
    {
        // TypeResolver.ResolveClassMembersCore keeps the last declaration when a class
        // repeats a method name. When overload declarations exist, recover their callable
        // signatures here so property access sees the overload set rather than the
        // implementation signature or a single ambient declaration.
        expanded = PrimitiveType.Any;
        var property = objectType.Properties.FirstOrDefault(candidate => candidate.Name == propertyName);
        if (property is null ||
            TypeRelations.Materialize(property.Type) is not (FunctionType or ObjectType { CallSignatures.Count: > 0 }))
        {
            return false;
        }

        if (!TryResolveClassSymbolForOwner(objectType, out var classSymbol, out var isStatic))
        {
            return false;
        }

        var matchingMethods = classSymbol.Declaration.Members
            .OfType<MethodDeclarationSyntax>()
            .Where(method =>
                ((method.Modifiers & SyntaxModifiers.Static) != 0) == isStatic &&
                GetPropertyName(method.Name) == propertyName)
            .ToArray();
        if (matchingMethods.Length <= 1)
        {
            return false;
        }

        var resolver = GetClassDeclarationResolver(classSymbol);
        var classEnvironment = objectType.TypeArguments ?? EmptyTypeEnvironment;
        var overloads = new List<FunctionType>();
        foreach (var method in matchingMethods)
        {
            if (method.Body is not null)
            {
                continue;
            }

            var methodEnvironment = resolver.CreateTypeArgumentMap(method.TypeParameters, classEnvironment);
            var methodValueBindings = TypeResolver.CreateTypeQueryBindings();
            var runtimeParameters = TypeResolver.GetRuntimeParameters(method.Parameters);
            var parameters = new ParameterType[runtimeParameters.Count];
            for (var i = 0; i < runtimeParameters.Count; i++)
            {
                parameters[i] = resolver.ResolveParameterWithTypeQueryBindings(
                    runtimeParameters[i],
                    methodEnvironment,
                    methodValueBindings,
                    reportUnusedRenames: method.Body is null);
            }
            TypePredicateInfo? predicate = null;
            TsType returnType;
            if (method.ReturnType is TypePredicateSyntax typePredicate)
            {
                predicate = TypePredicateInfo.FromSyntax(
                    typePredicate,
                    typePredicate.Type is null
                        ? null
                        : resolver.ResolveTypeWithTypeQueryBindings(typePredicate.Type, methodEnvironment, methodValueBindings));
                returnType = typePredicate.IsAsserts ? PrimitiveType.Void : PrimitiveType.Boolean;
            }
            else
            {
                returnType = method.ReturnType is null
                    ? PrimitiveType.Any
                    : resolver.ResolveTypeWithTypeQueryBindings(method.ReturnType, methodEnvironment, methodValueBindings);
            }

            overloads.Add(new FunctionType(
                parameters,
                returnType,
                typeParameters: TypeResolver.GetTypeParameters(methodEnvironment, method.TypeParameters),
                typePredicate: predicate));
        }

        if (overloads.Count == 0)
        {
            return false;
        }

        TsType result = new ObjectType(propertyName, callSignatures: overloads)
        {
            IsSyntheticOverloadHolder = true,
        };
        if (property.IsOptional)
        {
            result = new UnionType([result, PrimitiveType.Undefined]);
        }

        expanded = result;
        return true;
    }

    private bool TryResolveClassSymbolForOwner(
        ObjectType owner,
        out ClassSymbol classSymbol,
        out bool isStatic)
    {
        classSymbol = null!;
        isStatic = false;
        if (owner.GenericSymbol is ClassSymbol genericClass)
        {
            classSymbol = genericClass;
            return true;
        }

        var name = owner.Name ?? owner.AliasDisplayName;
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (name.StartsWith("typeof ", StringComparison.Ordinal))
        {
            isStatic = true;
            name = name["typeof ".Length..];
        }

        var baseName = BaseGenericName(name);
        if (string.IsNullOrEmpty(baseName))
        {
            return false;
        }

        if (TryResolveClassSymbolByName(baseName, owner, isStatic, out classSymbol))
        {
            return true;
        }

        var separator = baseName.LastIndexOf('.');
        return separator >= 0 &&
            separator + 1 < baseName.Length &&
            TryResolveClassSymbolByName(baseName[(separator + 1)..], owner, isStatic, out classSymbol);
    }

    private bool TryResolveClassSymbolByName(
        string name,
        ObjectType owner,
        bool isStatic,
        out ClassSymbol classSymbol)
    {
        var candidates = new List<ClassSymbol>();
        void AddCandidate(TypeSymbol? symbol)
        {
            switch (symbol)
            {
                case ClassSymbol candidate when string.Equals(candidate.Name, name, StringComparison.Ordinal):
                    if (!candidates.Contains(candidate))
                    {
                        candidates.Add(candidate);
                    }

                    break;
                case ImportedTypeSymbol imported:
                    var target = imported.LookupTarget();
                    if (target.Status == ExportLookupStatus.Found &&
                        target.Binding?.TypeSymbol is ClassSymbol importedClass &&
                        string.Equals(importedClass.Name, name, StringComparison.Ordinal) &&
                        !candidates.Contains(importedClass))
                    {
                        candidates.Add(importedClass);
                    }

                    break;
            }
        }

        void AddImportedValue(ImportedValueSymbol imported)
        {
            if (_linkContext is null)
            {
                return;
            }

            var resolution = _linkContext.ResolveImportedValue(imported);
            if (resolution.Status == ValueResolutionStatus.Found &&
                resolution.Symbol?.DeclarationTypeSymbol is ClassSymbol importedClass &&
                string.Equals(importedClass.Name, name, StringComparison.Ordinal) &&
                !candidates.Contains(importedClass))
            {
                candidates.Add(importedClass);
            }
        }

        var hasLocalType = _types.TryGetValue(name, out var localType);
        if (hasLocalType)
        {
            AddCandidate(localType);
        }

        if (_values.TryGetValue(name, out var localValue))
        {
            AddCandidate(localValue.DeclarationTypeSymbol);
            if (localValue is ImportedValueSymbol importedValue)
            {
                AddImportedValue(importedValue);
            }
        }

        if (candidates.Count == 0 && _libraries?.TryGetType(name, out var libraryType) == true)
        {
            AddCandidate(libraryType);
        }

        if (candidates.Count == 0 && _linkContext is not null)
        {
            foreach (var value in _values.Values)
            {
                if (value is ImportedValueSymbol importedValue)
                {
                    AddImportedValue(importedValue);
                }
            }

            foreach (var type in _types.Values)
            {
                if (type is ImportedTypeSymbol importedType)
                {
                    AddCandidate(importedType);
                }
            }
        }

        classSymbol = candidates.FirstOrDefault(candidate => ClassSymbolMatchesOwner(candidate, owner, isStatic))!;
        if (classSymbol is not null)
        {
            return true;
        }

        if (candidates.Count == 1)
        {
            classSymbol = candidates[0];
            return true;
        }

        if (hasLocalType || candidates.Count > 0 || _linkContext is null)
        {
            return false;
        }

        ClassSymbol? unique = null;
        foreach (var module in _linkContext.Modules)
        {
            if (!module.Types.TryGetValue(name, out var moduleType) ||
                moduleType is not ClassSymbol candidate ||
                !string.Equals(candidate.Name, name, StringComparison.Ordinal))
            {
                continue;
            }

            if (unique is not null && !ReferenceEquals(unique, candidate))
            {
                return false;
            }

            unique = candidate;
        }

        if (unique is not null && ClassSymbolMatchesOwner(unique, owner, isStatic))
        {
            classSymbol = unique;
            return true;
        }

        return false;
    }

    private static bool ClassSymbolMatchesOwner(ClassSymbol candidate, ObjectType owner, bool isStatic)
    {
        var candidateType = TypeRelations.Materialize(candidate.Type);
        if (ReferenceEquals(candidateType, owner))
        {
            return true;
        }

        if (isStatic && owner.ConstructSignatures.Any(signature =>
                ReferenceEquals(TypeRelations.Materialize(signature.InstanceType), candidateType)))
        {
            return true;
        }

        var ownerName = owner.Name ?? owner.AliasDisplayName;
        if (isStatic && ownerName is not null && ownerName.StartsWith("typeof ", StringComparison.Ordinal))
        {
            ownerName = ownerName["typeof ".Length..];
        }

        return ownerName is not null &&
            (string.Equals(ownerName, candidate.Name, StringComparison.Ordinal) ||
             ownerName.StartsWith(candidate.Name + "<", StringComparison.Ordinal));
    }

    private TypeResolver GetClassDeclarationResolver(ClassSymbol classSymbol)
    {
        var filePath = classSymbol.Declaration.Source.FilePath;
        if (filePath.StartsWith("<bundled>/", StringComparison.Ordinal))
        {
            return _resolver;
        }

        if (_linkContext is not null)
        {
            foreach (var module in _linkContext.Modules)
            {
                if (module.Types.Values.Any(type => ReferenceEquals(type, classSymbol)) && module.Checker is not null)
                {
                    return module.Checker.Resolver;
                }
            }

            foreach (var module in _linkContext.AmbientModules)
            {
                if (module.Types.Values.Any(type => ReferenceEquals(type, classSymbol)) && module.Checker is not null)
                {
                    return module.Checker.Resolver;
                }
            }

            var pathModule = _linkContext.GetModule(filePath);
            if (pathModule?.Checker is not null)
            {
                return pathModule.Checker.Resolver;
            }
        }

        return _resolver;
    }

    private TsType ExpandInterfaceMethodOverloads(ObjectType owner, string propertyName, TsType propertyType)
    {
        var existing = TypeRelations.Materialize(propertyType);
        if (existing is not (FunctionType or ObjectType { CallSignatures.Count: > 0 }))
        {
            return propertyType;
        }

        var declaringSymbol = FindInterfaceDeclaringSymbol(owner);
        if (declaringSymbol is not InterfaceSymbol interfaceSymbol)
        {
            return propertyType;
        }

        var overloads = new List<FunctionType>();
        var ownerEnvironment = owner.TypeArguments ?? EmptyTypeEnvironment;
        foreach (var (declaration, resolver) in interfaceSymbol.AllDeclarations)
        {
            var methodResolver = declaration.Source.FilePath.StartsWith("<bundled>/", StringComparison.Ordinal)
                ? _resolver
                : resolver;
            IReadOnlyDictionary<string, TsType> declarationEnvironment = ownerEnvironment;
            foreach (var method in declaration.Members.OfType<MethodSignatureSyntax>())
            {
                if (method.AccessorKind != AccessorKind.None ||
                    GetPropertyName(method.Name) != propertyName)
                {
                    continue;
                }

                var methodEnvironment = methodResolver.CreateTypeArgumentMap(method.TypeParameters, declarationEnvironment);
                var methodValueBindings = TypeResolver.CreateTypeQueryBindings();
                var parameters = new ParameterType[method.Parameters.Count];
                for (var i = 0; i < method.Parameters.Count; i++)
                {
                    parameters[i] = methodResolver.ResolveParameterWithTypeQueryBindings(
                        method.Parameters[i],
                        methodEnvironment,
                        methodValueBindings,
                        reportUnusedRenames: true);
                }

                TypePredicateInfo? predicate = null;
                TsType returnType;
                if (method.ReturnType is TypePredicateSyntax typePredicate)
                {
                    predicate = TypePredicateInfo.FromSyntax(
                        typePredicate,
                        typePredicate.Type is null
                            ? null
                            : methodResolver.ResolveTypeWithTypeQueryBindings(typePredicate.Type, methodEnvironment, methodValueBindings));
                    returnType = typePredicate.IsAsserts ? PrimitiveType.Void : PrimitiveType.Boolean;
                }
                else
                {
                    returnType = method.ReturnType is null
                        ? PrimitiveType.Any
                        : methodResolver.ResolveTypeWithTypeQueryBindings(method.ReturnType, methodEnvironment, methodValueBindings);
                }

                overloads.Add(new FunctionType(
                    parameters,
                    returnType,
                    typeParameters: TypeResolver.GetTypeParameters(methodEnvironment, method.TypeParameters),
                    typePredicate: predicate));
            }
        }

        var existingCount = existing is FunctionType ? 1 : ((ObjectType)existing).CallSignatures.Count;
        if (overloads.Count <= existingCount)
        {
            return propertyType;
        }

        return new ObjectType(propertyName, callSignatures: overloads)
        {
            IsSyntheticOverloadHolder = true,
        };
    }

    private TsType? TryGetExpandedPropertyOverloads(TsType rawOwner, string propertyName, int depth = 0)
    {
        if (depth > 8)
        {
            return null;
        }

        var owner = TypeRelations.Materialize(rawOwner);
        if (owner is TypeParameterType { Constraint: not null } parameter)
        {
            return TryGetExpandedPropertyOverloads(parameter.Constraint, propertyName, depth + 1);
        }

        if (owner is ArrayType arrayType)
        {
            var arrayName = arrayType.IsReadonly ? "ReadonlyArray" : "Array";
            if (_libraries is null || !_libraries.TryGetType(arrayName, out var arraySymbol) || arraySymbol is not InterfaceSymbol arrayInterface)
            {
                return null;
            }

            var arrayOwner = arrayInterface.Declaration.TypeParameters.Count == 0
                ? arrayInterface.Type
                : arrayInterface.Instantiate([arrayType.ElementType]);
            if (arrayOwner is not ObjectType arrayObject)
            {
                return null;
            }

            var arrayProperty = arrayObject.Properties.FirstOrDefault(candidate => candidate.Name == propertyName);
            if (arrayProperty is null)
            {
                return null;
            }

            var arrayExpanded = ExpandInterfaceMethodOverloads(arrayObject, propertyName, arrayProperty.Type);
            return ReferenceEquals(arrayExpanded, arrayProperty.Type) ? null : arrayExpanded;
        }

        if (owner is IntersectionType intersection)
        {
            foreach (var member in intersection.Types)
            {
                var expandedMember = TryGetExpandedPropertyOverloads(member, propertyName, depth + 1);
                if (expandedMember is not null)
                {
                    return expandedMember;
                }
            }

            return null;
        }

        if (owner is not ObjectType objectType)
        {
            return null;
        }

        var property = objectType.Properties.FirstOrDefault(candidate => candidate.Name == propertyName);
        if (property is null)
        {
            return null;
        }

        var expanded = ExpandInterfaceMethodOverloads(objectType, propertyName, property.Type);
        if (!ReferenceEquals(expanded, property.Type))
        {
            return expanded;
        }

        if (FindInterfaceDeclaringSymbol(objectType) is not InterfaceSymbol interfaceSymbol)
        {
            return null;
        }

        var ownerEnvironment = objectType.TypeArguments ?? EmptyTypeEnvironment;
        foreach (var (declaration, resolver) in interfaceSymbol.AllDeclarations)
        {
            var baseResolver = declaration.Source.FilePath.StartsWith("<bundled>/", StringComparison.Ordinal)
                ? _resolver
                : resolver;
            IReadOnlyDictionary<string, TsType> declarationEnvironment = ownerEnvironment;
            foreach (var extended in declaration.Extends)
            {
                var baseType = TypeRelations.Materialize(baseResolver.ResolveType(extended, declarationEnvironment));
                var inherited = TryGetExpandedPropertyOverloads(baseType, propertyName, depth + 1);
                if (inherited is not null)
                {
                    return inherited;
                }
            }
        }

        return null;
    }

    private TypeSymbol? FindInterfaceDeclaringSymbol(ObjectType owner)
    {
        if (owner.GenericSymbol is InterfaceSymbol genericInterface)
        {
            return genericInterface;
        }

        var name = owner.Name ?? owner.AliasDisplayName;
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        var baseName = BaseGenericName(name);
        if (_libraries?.TryGetType(baseName, out var librarySymbol) == true)
        {
            return librarySymbol;
        }

        return _types.TryGetValue(baseName, out var localSymbol) ? localSymbol : null;
    }

    private bool TryGetObjectPrototypePropertyType(string propertyName, out TsType propertyType)
    {
        if (_types.TryGetValue("Object", out var localObject) &&
            localObject is InterfaceSymbol localObjectInterface &&
            TryGetInstantiatedInterfaceProperty(localObjectInterface, PrimitiveType.Object, propertyName, out propertyType))
        {
            return true;
        }

        if (_libraries is not null &&
            _libraries.TryGetType("Object", out var libraryObject) &&
            libraryObject is InterfaceSymbol libraryObjectInterface &&
            TryGetInstantiatedInterfaceProperty(libraryObjectInterface, PrimitiveType.Object, propertyName, out propertyType))
        {
            return true;
        }

        propertyType = PrimitiveType.Any;
        return false;
    }

    private bool TryGetFunctionLikePropertyType(string propertyName, out TsType propertyType)
    {
        if (propertyName == "length")
        {
            propertyType = PrimitiveType.Number;
            return true;
        }

        return TryGetPrimitiveWrapperPropertyType("Function", PrimitiveType.Object, propertyName, out propertyType);
    }

    private bool TryGetArrayLikePropertyType(TsType elementType, bool isReadonly, string propertyName, out TsType propertyType)
    {
        if (_types.TryGetValue("Array", out var localArray) &&
            localArray is InterfaceSymbol localArrayInterface &&
            TryGetInstantiatedInterfaceProperty(localArrayInterface, elementType, propertyName, out propertyType))
        {
            return true;
        }

        if (isReadonly &&
            _types.TryGetValue("ReadonlyArray", out var localReadonly) &&
            localReadonly is InterfaceSymbol localReadonlyInterface &&
            TryGetInstantiatedInterfaceProperty(localReadonlyInterface, elementType, propertyName, out propertyType))
        {
            return true;
        }

        if (_libraries is not null)
        {
            var libraryArrayName = isReadonly ? "ReadonlyArray" : "Array";
            if (_libraries.TryGetType(libraryArrayName, out var libraryArray) &&
                libraryArray is InterfaceSymbol libraryArrayInterface &&
                TryGetInstantiatedInterfaceProperty(libraryArrayInterface, elementType, propertyName, out propertyType))
            {
                return true;
            }

            if (isReadonly &&
                _libraries.TryGetType("Array", out var mutableLibraryArray) &&
                mutableLibraryArray is InterfaceSymbol mutableLibraryArrayInterface &&
                TryGetInstantiatedInterfaceProperty(mutableLibraryArrayInterface, elementType, propertyName, out propertyType))
            {
                return true;
            }
        }

        propertyType = PrimitiveType.Any;
        return false;
    }

    private bool TryGetStringPropertyType(string propertyName, out TsType propertyType)
    {
        if (propertyName == "length")
        {
            propertyType = PrimitiveType.Number;
            return true;
        }

        var hasWrapperInterface = false;
        if (_types.TryGetValue("String", out var localString) &&
            localString is InterfaceSymbol localStringInterface)
        {
            hasWrapperInterface = true;
            if (TryGetInstantiatedInterfaceProperty(localStringInterface, PrimitiveType.String, propertyName, out propertyType))
            {
                return true;
            }
        }

        if (_libraries is not null && _libraries.TryGetType("String", out var libraryString))
        {
            hasWrapperInterface = true;
            if (libraryString is InterfaceSymbol libraryStringInterface &&
                TryGetInstantiatedInterfaceProperty(libraryStringInterface, PrimitiveType.String, propertyName, out propertyType))
            {
                return true;
            }
        }

        if (_types.TryGetValue("Object", out var localObject) &&
            localObject is InterfaceSymbol localObjectInterface &&
            TryGetInstantiatedInterfaceProperty(localObjectInterface, PrimitiveType.String, propertyName, out propertyType))
        {
            return true;
        }

        if (_libraries is not null && _libraries.TryGetType("Object", out var libraryObject) &&
            libraryObject is InterfaceSymbol libraryObjectInterface &&
            TryGetInstantiatedInterfaceProperty(libraryObjectInterface, PrimitiveType.String, propertyName, out propertyType))
        {
            return true;
        }

        if (hasWrapperInterface || _types.ContainsKey("Object") || _libraries is not null && _libraries.TryGetType("Object", out _))
        {
            propertyType = PrimitiveType.Any;
            return false;
        }

        propertyType = PrimitiveType.Any;
        return true;
    }

    private bool TryGetPrimitiveWrapperPropertyType(
        string wrapperName,
        TsType primitive,
        string propertyName,
        out TsType propertyType)
    {
        // Provenance: upstream checker resolves primitive properties through the
        // apparent type (`getApparentType` -> global Number/Boolean/BigInt/Symbol/
        // Object interface) before looking up properties. Returning `any` for every
        // primitive member both hid TS2339 errors and erased method return types
        // such as Number.prototype.toString(): string.
        var hasWrapperInterface = false;
        if (_types.TryGetValue(wrapperName, out var localWrapper) &&
            localWrapper is InterfaceSymbol localWrapperInterface)
        {
            hasWrapperInterface = true;
            if (TryGetInstantiatedInterfaceProperty(localWrapperInterface, primitive, propertyName, out propertyType))
            {
                return true;
            }
        }

        if (_libraries is not null && _libraries.TryGetType(wrapperName, out var libraryWrapper))
        {
            hasWrapperInterface = true;
            if (libraryWrapper is InterfaceSymbol libraryWrapperInterface &&
                TryGetInstantiatedInterfaceProperty(libraryWrapperInterface, primitive, propertyName, out propertyType))
            {
                return true;
            }
        }

        if (wrapperName != "Object" &&
            _types.TryGetValue("Object", out var localObject) &&
            localObject is InterfaceSymbol localObjectInterface &&
            TryGetInstantiatedInterfaceProperty(localObjectInterface, primitive, propertyName, out propertyType))
        {
            return true;
        }

        if (wrapperName != "Object" &&
            _libraries is not null &&
            _libraries.TryGetType("Object", out var libraryObject) &&
            libraryObject is InterfaceSymbol libraryObjectInterface &&
            TryGetInstantiatedInterfaceProperty(libraryObjectInterface, primitive, propertyName, out propertyType))
        {
            return true;
        }

        if (hasWrapperInterface || _types.ContainsKey("Object") ||
            _libraries is not null && _libraries.TryGetType("Object", out _))
        {
            propertyType = PrimitiveType.Any;
            return false;
        }

        propertyType = PrimitiveType.Any;
        return true;
    }

    private static bool TryGetInstantiatedInterfaceProperty(
        InterfaceSymbol interfaceSymbol,
        TsType elementType,
        string propertyName,
        out TsType propertyType)
    {
        var instantiated = interfaceSymbol.Declaration.TypeParameters.Count == 0
            ? interfaceSymbol.Type
            : interfaceSymbol.Instantiate([elementType]);
        if (instantiated is ObjectType objectType)
        {
            var property = objectType.Properties.FirstOrDefault(item => item.Name == propertyName);
            if (property is not null)
            {
                propertyType = property.IsOptional
                    ? new UnionType([property.Type, PrimitiveType.Undefined])
                    : property.Type;
                return true;
            }
        }

        propertyType = PrimitiveType.Any;
        return false;
    }

    private static string GetExpressionDisplayName(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression switch
        {
            IdentifierExpressionSyntax identifier => identifier.Value,
            PropertyAccessExpressionSyntax access => access.Name.Value,
            _ => expression.Text,
        };
    }

    private TsType CheckNamespacePropertyAccess(ModuleNamespaceType namespaceType, PropertyAccessExpressionSyntax access)
    {
        if (!namespaceType.IsCjsModuleExports &&
            access.Name.Value == "default" &&
            ShouldTreatDefaultNamespacePropertyAsCjsExports(namespaceType))
        {
            return new ModuleNamespaceType(
                namespaceType.Target,
                namespaceType.IsTypeOnlyImport,
                isCjsModuleExports: true);
        }

        var result = _linkContext?.LookupExport(namespaceType.Target, access.Name.Value);
        if (result.HasValue &&
            result.Value.Status == ExportLookupStatus.Found &&
            result.Value.Binding is { IsTypeOnly: false, ValueSymbol: { } valueSymbol, Owner: { } owner })
        {
            // Nested namespace binders are synthesized with their own module type table, but
            // their member annotations can reference types declared by the enclosing file
            // (for example PropTypes.number: PropTypeChecker<number>). Resolve those
            // annotations with the enclosing checker so the outer type environment is visible.
            if (namespaceType.Target.Module.IsGeneratedLibrary &&
                namespaceType.Target.Module.FilePath.Contains("::", StringComparison.Ordinal) &&
                valueSymbol.VariableDeclaration is { Type: { } nestedTypeSyntax })
            {
                _resolver.PushNamespaceScope(namespaceType.Target.CreateExportedNamespaceScope(namespaceType.DisplayName));
                try
                {
                    return _resolver.ResolveType(nestedTypeSyntax, CurrentTypeEnvironment);
                }
                finally
                {
                    _resolver.PopNamespaceScopes(1);
                }
            }

            owner.Module.Checker.ResolveValueSymbolType(valueSymbol, topLevel: false);
            if (IsOpaqueExportEqualsNamespaceProperty(valueSymbol) &&
                TryResolveExportEqualsNamespaceMember(namespaceType.Target, access.Name.Value) is { } recovered)
            {
                owner = recovered.Owner;
                valueSymbol = recovered.Symbol;
                owner.Module.Checker.ResolveValueSymbolType(valueSymbol, topLevel: false);
            }

            if (valueSymbol is ImportedValueSymbol imported && imported.Issue != ImportedValueIssue.None)
            {
                if (imported.Issue == ImportedValueIssue.OnlyType)
                {
                    Report(access.Name.Span, 2693, DiagnosticMessages.Format(2693, access.Name.Value));
                }

                return ErrorType.Instance;
            }

            return valueSymbol.Type;
        }

        // Declarations in ambient external modules (`declare module "x" { class C {} }`) are
        // implicitly exported in the pinned checker even without an `export` modifier.
        if (namespaceType.Target.Module.IsAmbientContext &&
            namespaceType.Target.Module.ImplicitExportStatements is null)
        {
            var targetModule = namespaceType.Target.Module;
            if (targetModule.Values.TryGetValue(access.Name.Value, out var ambientValue))
            {
                if (!ambientValue.IsTypeResolved)
                {
                    targetModule.Checker.ResolveValueSymbolType(ambientValue, topLevel: false);
                }

                return ambientValue.Type;
            }

            if (targetModule.Types.TryGetValue(access.Name.Value, out var ambientType))
            {
                return ambientType.Type;
            }
        }

        Report(access.Name.Span, 2339, DiagnosticMessages.Format(2339, access.Name.Value, namespaceType.DisplayName));
        return ErrorType.Instance;
    }

    private bool TryGetNamespaceMemberType(
        ModuleNamespaceType namespaceType,
        string memberName,
        out TsType memberType)
    {
        var result = _linkContext?.LookupExport(namespaceType.Target, memberName);
        if (result.HasValue &&
            result.Value.Status == ExportLookupStatus.Found &&
            result.Value.Binding is { IsTypeOnly: false, ValueSymbol: { } valueSymbol, Owner: { } owner })
        {
            if (namespaceType.Target.Module.IsGeneratedLibrary &&
                namespaceType.Target.Module.FilePath.Contains("::", StringComparison.Ordinal) &&
                valueSymbol.VariableDeclaration is { Type: { } nestedTypeSyntax })
            {
                memberType = _resolver.ResolveType(nestedTypeSyntax, CurrentTypeEnvironment);
                return true;
            }

            owner.Module.Checker.ResolveValueSymbolType(valueSymbol, topLevel: false);
            if (IsOpaqueExportEqualsNamespaceProperty(valueSymbol) &&
                TryResolveExportEqualsNamespaceMember(namespaceType.Target, memberName) is { } recovered)
            {
                owner = recovered.Owner;
                valueSymbol = recovered.Symbol;
                owner.Module.Checker.ResolveValueSymbolType(valueSymbol, topLevel: false);
            }

            if (valueSymbol is ImportedValueSymbol { Issue: not ImportedValueIssue.None })
            {
                memberType = ErrorType.Instance;
                return false;
            }

            memberType = valueSymbol.Type;
            return true;
        }

        if (namespaceType.Target.Module.IsAmbientContext &&
            namespaceType.Target.Module.ImplicitExportStatements is null)
        {
            var targetModule = namespaceType.Target.Module;
            if (targetModule.Values.TryGetValue(memberName, out var ambientValue))
            {
                if (!ambientValue.IsTypeResolved)
                {
                    targetModule.Checker.ResolveValueSymbolType(ambientValue, topLevel: false);
                }

                memberType = ambientValue.Type;
                return true;
            }

            if (targetModule.Types.TryGetValue(memberName, out var ambientType))
            {
                memberType = ambientType.Type;
                return true;
            }
        }

        memberType = PrimitiveType.Any;
        return false;
    }

    private bool ShouldTreatDefaultNamespacePropertyAsCjsExports(ModuleNamespaceType namespaceType) =>
        _module is not null &&
        _linkContext is not null &&
        ModuleFormatHelpers.IsNodeModuleKind(_linkContext.Options.Module) &&
        _module.ImpliedNodeFormat == ModuleFormat.EsModule &&
        namespaceType.Target.Module.ImpliedNodeFormat == ModuleFormat.CommonJs;

    private TsType CheckElementAccess(ElementAccessExpressionSyntax access)
    {
        var expressionType = CheckExpression(access.Expression);
        var indexType = CheckExpression(access.ArgumentExpression);
        RecordPrivateElementAccessReads(expressionType, indexType);
        ReportTupleIndexOutOfRange(expressionType, indexType, access.ArgumentExpression.Span);
        var hasFlowPath = TryGetFlowPath(access, out var flowPath) && flowPath.Root is not null;
        if (hasFlowPath &&
            flowPath.Property is not null &&
            _flow.Paths.TryGetValue(flowPath, out var narrowedPathType))
        {
            // Provenance: checkElementAccessExpression always runs checkIndexedAccessIndexType on
            // the access expression; a narrowed flow path must not suppress generic index errors.
            var validatedType = CheckElementAccessType(expressionType, indexType, access.Span, isAssignmentTarget: false);
            return validatedType is ErrorType ? validatedType : narrowedPathType;
        }

        if (StrictNullChecks && TryGetPossiblyNullishAccessFacts(expressionType, out var hasUndefined, out var hasNull))
        {
            ReportPossiblyNullishAccess(
                access.Expression,
                access.Expression.Span,
                hasUndefined,
                hasNull,
                GetExpressionDisplayName(access.Expression));
            if (!NoUncheckedIndexedAccess)
            {
                return ErrorType.Instance;
            }

            expressionType = RemoveNullish(expressionType);
            if (expressionType is ErrorType or PrimitiveType { IsNever: true })
            {
                return ErrorType.Instance;
            }
        }

        if (hasFlowPath &&
            TryResolveFlowNarrowedTupleElement(expressionType, indexType, flowPath, out var tupleElementType))
        {
            return tupleElementType;
        }

        return CheckElementAccessType(expressionType, indexType, access.Span, isAssignmentTarget: false);
    }

    private void ReportTupleIndexOutOfRange(TsType rawExpressionType, TsType rawIndexType, TextSpan indexSpan)
    {
        var expressionType = TypeRelations.Materialize(rawExpressionType);
        if (expressionType is not TupleType tuple ||
            TypeResolver.TupleHasVariableElement(tuple))
        {
            return;
        }

        var indexType = TypeRelations.Materialize(rawIndexType);
        if (TypeResolver.ContainsNegativeTupleIndex(indexType))
        {
            Report(indexSpan, 2514, DiagnosticMessages.Format(2514));
            return;
        }

        if (TypeOperations.TryGetLiteralKey(indexType, out var key) is false ||
            !int.TryParse(
                key,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var index) ||
            index < 0)
        {
            return;
        }

        if (index >= tuple.ElementTypes.Count)
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // getPropertyTypeForIndexType reports TS2493 for fixed tuples without a
            // variable/rest element.
            Report(indexSpan, 2493, DiagnosticMessages.Format(2493, tuple.DisplayName, tuple.ElementTypes.Count, key));
        }
    }

    private bool TryResolveFlowNarrowedTupleElement(
        TsType rawExpressionType,
        TsType rawIndexType,
        FlowPath flowPath,
        out TsType elementType)
    {
        elementType = null!;
        if (flowPath.Root is null)
        {
            return false;
        }

        var expressionType = TypeRelations.Materialize(rawExpressionType);
        while (expressionType is TypeParameterType { Constraint: not null } constrained)
        {
            expressionType = TypeRelations.Materialize(constrained.Constraint);
        }

        if (expressionType is not TupleType tuple ||
            !TypeOperations.TryGetLiteralKey(TypeRelations.Materialize(rawIndexType), out var indexKey) ||
            !int.TryParse(indexKey, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var position) ||
            position < 0 ||
            !_flow.Paths.TryGetValue(new FlowPath(flowPath.Root, "length"), out var rawLengthType))
        {
            return false;
        }

        var lengths = new List<int>();
        if (!TryCollectNumericFlowLengths(rawLengthType, lengths) || lengths.Count == 0)
        {
            return false;
        }

        var possibleTypes = new List<TsType>();
        foreach (var length in lengths)
        {
            if (position >= length || position >= tuple.ElementTypes.Count)
            {
                possibleTypes.Add(PrimitiveType.Undefined);
                continue;
            }

            var declaredElement = tuple.IsOptionalElement(position) &&
                tuple.DeclaredElementTypes is { } declaredElements &&
                position < declaredElements.Count
                    ? declaredElements[position]
                    : tuple.ElementTypes[position];
            possibleTypes.Add(declaredElement);
        }

        elementType = possibleTypes.Count == 1 ? possibleTypes[0] : new UnionType(possibleTypes);
        return true;
    }

    private static bool TryCollectNumericFlowLengths(TsType rawType, List<int> lengths)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case LiteralType when TypeOperations.TryGetLiteralKey(type, out var key) &&
                int.TryParse(key, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var length):
                if (!lengths.Contains(length))
                {
                    lengths.Add(length);
                }

                return true;
            case UnionType union when union.Types.Count > 0:
                foreach (var member in union.Types)
                {
                    if (!TryCollectNumericFlowLengths(member, lengths))
                    {
                        return false;
                    }
                }

                return true;
            default:
                return false;
        }
    }

    private static bool TryGetPossiblyNullishAccessFacts(TsType rawType, out bool hasUndefined, out bool hasNull)
    {
        hasUndefined = false;
        hasNull = false;
        var type = TypeRelations.Materialize(rawType);
        if (type is TypeParameterType { Constraint: not null } parameter)
        {
            type = TypeRelations.Materialize(parameter.Constraint);
        }

        var members = type is UnionType union ? union.Types : [type];
        foreach (var member in members)
        {
            var materialized = TypeRelations.Materialize(member);
            if (materialized is PrimitiveType { DisplayName: "undefined" })
            {
                hasUndefined = true;
            }
            else if (materialized is PrimitiveType { DisplayName: "null" })
            {
                hasNull = true;
            }
        }

        return hasUndefined || hasNull;
    }

    private static bool TryGetPossiblyNullishAccessCode(TsType rawType, out int code)
    {
        if (!TryGetPossiblyNullishAccessFacts(rawType, out var hasUndefined, out _))
        {
            code = 0;
            return false;
        }

        code = hasUndefined ? 18048 : 18047;
        return true;
    }

    private TsType ResolveElementAccessType(TsType rawExpressionType, TsType indexType) =>
        ResolveElementAccessTypeCore(rawExpressionType, indexType, resolveExplicitArrayLikeKeys: false, out _);

    private TsType ResolveElementAccessTypeForExpression(
        TsType rawExpressionType,
        TsType indexType,
        out bool usedIndexSignatureFallback) =>
        ResolveElementAccessTypeCore(rawExpressionType, indexType, resolveExplicitArrayLikeKeys: true, out usedIndexSignatureFallback);

    private TsType ResolveElementAccessTypeCore(
        TsType rawExpressionType,
        TsType indexType,
        bool resolveExplicitArrayLikeKeys,
        out bool usedIndexSignatureFallback)
    {
        usedIndexSignatureFallback = false;
        var expressionType = TypeRelations.Materialize(rawExpressionType);
        if (expressionType is UnionType union)
        {
            var members = new List<TsType>();
            var allIndexFallback = true;
            var memberCount = 0;
            foreach (var member in union.Types)
            {
                if (member is PrimitiveType { DisplayName: "null" or "undefined" })
                {
                    continue;
                }

                memberCount++;
                members.Add(ResolveElementAccessTypeCore(
                    member,
                    indexType,
                    resolveExplicitArrayLikeKeys,
                    out var memberIndexFallback));
                allIndexFallback &= memberIndexFallback;
            }

            usedIndexSignatureFallback = memberCount > 0 && allIndexFallback;
            return members.Count == 0 ? PrimitiveType.Any : members.Count == 1 ? members[0] : new UnionType(members);
        }

        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
        // internal/checker/checker.go shouldDeferIndexedAccessType / getIndexedAccessTypeOrUndefined
        // and getSimplifiedIndexedAccessTypeWorker. Generic type parameters and generic
        // homomorphic mapped types retain an indexed-access type instead of collapsing to any;
        // homomorphic mapped accesses such as Partial<T>[K] are simplified through the mapped
        // template (for example T[K] | undefined).
        if (IsGenericIndexTypeForElementAccess(indexType))
        {
            if (expressionType is TypeParameterType genericParameter && !HasConcreteTypeParameterConstraint(genericParameter))
            {
                return new IndexedAccessType(genericParameter, indexType);
            }

            if (expressionType is MappedType genericMapped &&
                TryGetHomomorphicTypeParameter(genericMapped, out _) &&
                genericMapped.NameType is null &&
                genericMapped.ValueType is not null)
            {
                return ResolveGenericMappedElementAccess(genericMapped, indexType);
            }
        }

        if (expressionType is TypeParameterType { Constraint: not null } parameter)
        {
            var constraintResult = ResolveElementAccessTypeCore(
                parameter.Constraint,
                indexType,
                resolveExplicitArrayLikeKeys,
                out var constraintFallback);
            if (constraintResult is PrimitiveType { DisplayName: "unknown" } &&
                TypeRelations.Materialize(indexType) is PrimitiveType { DisplayName: "number" })
            {
                // A constrained generic indexed by number preserves the relationship
                // between the source parameter and targets such as `A[number]`.
                usedIndexSignatureFallback = false;
                return new IndexedAccessType(parameter, PrimitiveType.Number);
            }

            usedIndexSignatureFallback = constraintFallback;
            return constraintResult;
        }

        switch (expressionType)
        {
            case ObjectType objectType:
                return ResolveObjectElementAccessWithFallback(objectType, indexType, out usedIndexSignatureFallback);
            case IntersectionType intersection:
                return ResolveIntersectionElementAccess(
                    intersection,
                    indexType,
                    resolveExplicitArrayLikeKeys,
                    out usedIndexSignatureFallback);
            case ArrayType array:
                return ResolveArrayElementAccess(array, indexType, resolveExplicitArrayLikeKeys, out usedIndexSignatureFallback);
            case TupleType tuple:
                return ResolveTupleElementAccess(tuple, indexType, resolveExplicitArrayLikeKeys, out usedIndexSignatureFallback);
            case PrimitiveType { DisplayName: "string" }:
                return ResolveStringElementAccess(indexType, resolveExplicitArrayLikeKeys, out usedIndexSignatureFallback);
            default:
                usedIndexSignatureFallback = false;
                return PrimitiveType.Any;
        }
    }

    private static bool IsGenericIndexTypeForElementAccess(TsType rawIndexType, int depth = 0)
    {
        if (depth > 8)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawIndexType);
        return type switch
        {
            KeyOfType or TypeParameterType or InferTypePlaceholder or DeferredType => true,
            UnionType union => union.Types.Any(member => IsGenericIndexTypeForElementAccess(member, depth + 1)),
            IntersectionType intersection => intersection.Types.Any(member => IsGenericIndexTypeForElementAccess(member, depth + 1)),
            _ => false,
        };
    }

    private static bool HasConcreteTypeParameterConstraint(TypeParameterType parameter)
    {
        var active = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var current = parameter;
        while (true)
        {
            if (!active.Add(current.Identity))
            {
                return false;
            }

            if (current.ActualConstraint is null || ReferenceEquals(current.ActualConstraint, current))
            {
                return false;
            }

            var next = TypeRelations.Materialize(current.ActualConstraint);
            if (next is TypeParameterType nextParameter)
            {
                current = nextParameter;
                continue;
            }

            return true;
        }
    }

    private static bool TryGetHomomorphicTypeParameter(MappedType mapped, out TypeParameterType sourceParameter)
    {
        sourceParameter = null!;
        if (mapped.NameType is not null)
        {
            return false;
        }

        if (mapped.HomomorphicSource is TypeParameterType homomorphic)
        {
            sourceParameter = homomorphic;
            return true;
        }

        if (TypeRelations.Materialize(mapped.Constraint) is KeyOfType { Target: TypeParameterType targetParameter })
        {
            sourceParameter = targetParameter;
            return true;
        }

        return false;
    }

    private static TsType ResolveGenericMappedElementAccess(MappedType mapped, TsType indexType)
    {
        var substituted = TypeRelations.Substitute(
            mapped.ValueType!,
            TypeMapper.Simple(mapped.Parameter, indexType));
        var materialized = TypeRelations.Materialize(substituted);
        if (mapped.IsOptional && !mapped.RemoveOptional &&
            !(materialized is UnionType existingUnion &&
              existingUnion.Types.Any(static type => type is PrimitiveType { DisplayName: "undefined" })))
        {
            return UnionType.CreateFromResolvedTypes([materialized, PrimitiveType.Undefined]);
        }

        return materialized;
    }

    private static TsType GetObjectIndexTypeForGenericAccess(TsType baseType)
    {
        if (baseType is MappedType mapped && TryGetHomomorphicTypeParameter(mapped, out _))
        {
            return TypeRelations.Materialize(mapped.Constraint);
        }

        return new KeyOfType(baseType);
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go checkElementAccessExpression / checkIndexedAccessIndexType.
    // Element access expressions resolve to deferred indexed-access types for generic object
    // and index types, validate the index against keyof objectType (TS2536), and report writes
    // through a readonly mapped type (TS2542).
    private TsType CheckElementAccessType(
        TsType rawBaseType,
        TsType rawIndexType,
        TextSpan span,
        bool isAssignmentTarget)
    {
        var baseType = TypeRelations.Materialize(rawBaseType);
        var indexType = TypeRelations.Materialize(rawIndexType);
        var elementType = ResolveElementAccessTypeForExpression(rawBaseType, rawIndexType, out var usedIndexSignatureFallback);
        if (elementType is ErrorType)
        {
            return elementType;
        }

        if (!isAssignmentTarget && usedIndexSignatureFallback)
        {
            elementType = IncludeIndexSignatureUndefined(elementType);
        }

        var isGenericMappedAccess = baseType is MappedType mapped &&
            TryGetHomomorphicTypeParameter(mapped, out _) &&
            mapped.NameType is null;
        var isGenericParameterAccess = baseType is TypeParameterType parameter &&
            !HasConcreteTypeParameterConstraint(parameter);
        if (!IsGenericIndexTypeForElementAccess(rawIndexType) ||
            (!isGenericMappedAccess && !isGenericParameterAccess))
        {
            return elementType;
        }

        var objectIndexType = GetObjectIndexTypeForGenericAccess(baseType);
        if (!TypeRelations.IsAssignableTo(indexType, objectIndexType))
        {
            Report(span, 2536, DiagnosticMessages.Format(2536, indexType.DisplayName, baseType.DisplayName));
            return ErrorType.Instance;
        }

        if (isAssignmentTarget &&
            baseType is MappedType { IsReadonly: true, RemoveReadonly: false } readonlyMapped)
        {
            Report(span, 2542, DiagnosticMessages.Format(2542, readonlyMapped.DisplayName));
        }

        return elementType;
    }

    private static TsType ResolveObjectElementAccessWithFallback(
        ObjectType objectType,
        TsType indexType,
        out bool usedIndexSignatureFallback)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // getIndexedAccessTypeOrUndefined / getConstraintOfIndexType resolves an indexed access
        // with a generic key through the key type parameter's constraint (for example
        // `K extends keyof Props` yields `Props[K]` = the union of matching property types).
        usedIndexSignatureFallback = false;
        var materializedIndex = TypeRelations.Materialize(indexType);
        if (materializedIndex is TypeParameterType { ActualConstraint: { } indexConstraint } indexParameter &&
            !ReferenceEquals(indexConstraint, indexParameter))
        {
            var resolvedConstraint = TypeRelations.Materialize(indexConstraint);
            if (resolvedConstraint is not TypeParameterType &&
                !ReferenceEquals(resolvedConstraint, indexParameter) &&
                !TypeOperations.ContainsUnresolved(resolvedConstraint))
            {
                var constrainedResult = ResolveObjectElementAccessWithFallback(
                    objectType,
                    resolvedConstraint,
                    out usedIndexSignatureFallback);
                if (constrainedResult is not PrimitiveType { DisplayName: "unknown" })
                {
                    return constrainedResult;
                }

                usedIndexSignatureFallback = false;
            }

            return new IndexedAccessType(objectType, indexParameter);
        }

        return ResolveObjectIndexAccessWithFallback(objectType, indexType, out usedIndexSignatureFallback);
    }

    private static TsType ResolveObjectIndexAccessWithFallback(
        ObjectType objectType,
        TsType indexType,
        out bool usedIndexSignatureFallback)
    {
        usedIndexSignatureFallback = false;
        indexType = TypeRelations.Materialize(indexType);
        if (indexType is UnionType indexUnion)
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // getSimplifiedIndexedAccessTypeWorker distributes T[A | B] over the index
            // constituents (T[A] | T[B]). An invalid constituent still resolves to any,
            // matching the existing non-union fallback.
            var resolvedMembers = new List<TsType>(indexUnion.Types.Count);
            var anyFallback = false;
            foreach (var member in indexUnion.Types)
            {
                resolvedMembers.Add(ResolveObjectIndexAccessWithFallback(objectType, member, out var memberFallback));
                anyFallback |= memberFallback;
            }

            usedIndexSignatureFallback = anyFallback;
            return resolvedMembers.Count == 0
                ? PrimitiveType.Any
                : CreateCollapsedUnion(resolvedMembers);
        }

        if (TypeOperations.TryGetLiteralKey(indexType, out var keyName))
        {
            var property = objectType.Properties.FirstOrDefault(candidate => candidate.Name == keyName);
            if (property is not null)
            {
                return property.IsOptional ? new UnionType([property.Type, PrimitiveType.Undefined]) : property.Type;
            }

            if (TryGetExactIndexSignatureValueType(objectType, indexType, out var exactLiteralIndexType))
            {
                usedIndexSignatureFallback = true;
                return exactLiteralIndexType;
            }

            if (indexType is LiteralType { BaseType.DisplayName: "string" } &&
                IsNumericLiteralPropertyName(keyName) &&
                TryGetExactIndexSignatureValueType(objectType, PrimitiveType.Number, out var numericLiteralIndexType))
            {
                usedIndexSignatureFallback = true;
                return numericLiteralIndexType;
            }

            if (indexType is LiteralType literal && objectType.GetIndexValueType(literal.BaseType) is { } literalIndexType)
            {
                usedIndexSignatureFallback = true;
                return literalIndexType;
            }
        }

        if (indexType is PrimitiveType { DisplayName: "string" or "number" or "symbol" } primitiveIndex &&
            TryGetExactIndexSignatureValueType(objectType, primitiveIndex, out var exactPrimitiveIndexType))
        {
            usedIndexSignatureFallback = true;
            return exactPrimitiveIndexType;
        }

        if (indexType is PrimitiveType { DisplayName: "string" or "number" or "symbol" } primitiveFallback &&
            objectType.GetIndexValueType(primitiveFallback) is { } primitiveIndexType)
        {
            usedIndexSignatureFallback = true;
            return primitiveIndexType;
        }

        if (objectType.IndexValueType is { } indexValueType)
        {
            usedIndexSignatureFallback = true;
            return indexValueType;
        }

        return PrimitiveType.Any;
    }

    private static bool TryGetExactIndexSignatureValueType(
        ObjectType objectType,
        TsType indexType,
        out TsType valueType)
    {
        var keyKind = GetIndexKeyKind(indexType);
        if (keyKind is not null)
        {
            foreach (var signature in objectType.IndexSignatures)
            {
                if (TypeRelations.Materialize(signature.KeyType).DisplayName == keyKind)
                {
                    valueType = signature.ValueType;
                    return true;
                }
            }

            if (keyKind == "number")
            {
                foreach (var signature in objectType.IndexSignatures)
                {
                    if (TypeRelations.Materialize(signature.KeyType).DisplayName == "string")
                    {
                        valueType = signature.ValueType;
                        return true;
                    }
                }
            }
        }

        valueType = PrimitiveType.Any;
        return false;
    }

    private static TsType ResolveTupleIndexAccess(TupleType tuple, TsType indexType)
    {
        indexType = TypeRelations.Materialize(indexType);
        if (TypeOperations.TryGetLiteralKey(indexType, out var keyName))
        {
            if (keyName == "length")
            {
                return PrimitiveType.Number;
            }

            if (int.TryParse(keyName, out var position) && position >= 0 && position < tuple.ElementTypes.Count)
            {
                var elementType = tuple.ElementTypes[position];
                if (tuple.IsRestElement(position) &&
                    TryGetIterableElementType(elementType, out var projectedRestElement))
                {
                    return projectedRestElement;
                }

                return position == tuple.ElementTypes.Count - 1 && elementType is ArrayType restArray
                    ? restArray.ElementType
                    : elementType;
            }
        }

        var elementTypes = new List<TsType>(tuple.ElementTypes.Count + 1);
        for (var i = 0; i < tuple.ElementTypes.Count; i++)
        {
            var elementType = tuple.ElementTypes[i];
            if (tuple.IsRestElement(i) &&
                TryGetIterableElementType(elementType, out var projectedRestElement))
            {
                elementType = projectedRestElement;
            }
            else if (i == tuple.ElementTypes.Count - 1 && elementType is ArrayType restArray)
            {
                elementType = restArray.ElementType;
            }

            elementTypes.Add(elementType);
            if (tuple.IsOptionalElement(i))
            {
                elementTypes.Add(PrimitiveType.Undefined);
            }
        }

        return elementTypes.Count == 0
            ? PrimitiveType.Undefined
            : elementTypes.Count == 1
                ? elementTypes[0]
                : new UnionType(elementTypes);
    }

    private TsType ResolveArrayElementAccess(
        ArrayType array,
        TsType indexType,
        bool resolveExplicitArrayLikeKeys,
        out bool usedIndexSignatureFallback)
    {
        usedIndexSignatureFallback = false;
        if (!resolveExplicitArrayLikeKeys)
        {
            return array.ElementType;
        }

        var materializedIndex = TypeRelations.Materialize(indexType);
        if (TypeOperations.TryGetLiteralKey(materializedIndex, out var keyName) &&
            !IsNumericLiteralPropertyName(keyName) &&
            TryGetPropertyType(array, keyName, out var propertyType))
        {
            return propertyType;
        }

        if (IsNumericIndexType(materializedIndex))
        {
            usedIndexSignatureFallback = true;
        }

        return array.ElementType;
    }

    private TsType ResolveTupleElementAccess(
        TupleType tuple,
        TsType indexType,
        bool resolveExplicitArrayLikeKeys,
        out bool usedIndexSignatureFallback)
    {
        usedIndexSignatureFallback = false;
        if (!resolveExplicitArrayLikeKeys)
        {
            return ResolveTupleIndexAccess(tuple, indexType);
        }

        var materializedIndex = TypeRelations.Materialize(indexType);
        if (TypeOperations.TryGetLiteralKey(materializedIndex, out var keyName))
        {
            if (keyName == "length")
            {
                return PrimitiveType.Number;
            }

            if (int.TryParse(
                    keyName,
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var position) &&
                position >= 0)
            {
                if (position < tuple.ElementTypes.Count)
                {
                    var elementType = tuple.ElementTypes[position];
                    if (tuple.IsRestElement(position) &&
                        TryGetIterableElementType(elementType, out var projectedRestElement))
                    {
                        usedIndexSignatureFallback = position == tuple.ElementTypes.Count - 1;
                        return projectedRestElement;
                    }

                    if (position == tuple.ElementTypes.Count - 1 && elementType is ArrayType restArray)
                    {
                        usedIndexSignatureFallback = true;
                        return restArray.ElementType;
                    }

                    return elementType;
                }

                if (TryGetTupleRestElementType(tuple, out var restElementType))
                {
                    usedIndexSignatureFallback = true;
                    return restElementType;
                }

                return PrimitiveType.Undefined;
            }

            if (!IsNumericLiteralPropertyName(keyName) &&
                TryGetPropertyType(tuple, keyName, out var propertyType))
            {
                return propertyType;
            }
        }

        if (IsNumericIndexType(materializedIndex))
        {
            usedIndexSignatureFallback = true;
        }

        return ResolveTupleIndexAccess(tuple, indexType);
    }

    private TsType ResolveIntersectionElementAccess(
        IntersectionType intersection,
        TsType indexType,
        bool resolveExplicitArrayLikeKeys,
        out bool usedIndexSignatureFallback)
    {
        usedIndexSignatureFallback = false;
        var materializedIndex = TypeRelations.Materialize(indexType);
        if (TypeOperations.TryGetLiteralKey(materializedIndex, out var keyName) &&
            TryGetPropertyType(intersection, keyName, out var propertyType, out var fromIndexSignature))
        {
            usedIndexSignatureFallback = fromIndexSignature;
            return propertyType;
        }

        foreach (var member in intersection.Types)
        {
            var resolved = ResolveElementAccessTypeCore(
                member,
                indexType,
                resolveExplicitArrayLikeKeys,
                out var memberFallback);
            if (memberFallback || resolved is not PrimitiveType { IsAny: true })
            {
                usedIndexSignatureFallback = memberFallback;
                return resolved;
            }
        }

        return PrimitiveType.Any;
    }

    private TsType ResolveStringElementAccess(
        TsType indexType,
        bool resolveExplicitArrayLikeKeys,
        out bool usedIndexSignatureFallback)
    {
        usedIndexSignatureFallback = false;
        if (!resolveExplicitArrayLikeKeys)
        {
            return PrimitiveType.String;
        }

        var materializedIndex = TypeRelations.Materialize(indexType);
        if (TypeOperations.TryGetLiteralKey(materializedIndex, out var keyName) &&
            !IsNumericLiteralPropertyName(keyName) &&
            TryGetStringPropertyType(keyName, out var propertyType))
        {
            return propertyType;
        }

        if (IsNumericIndexType(materializedIndex))
        {
            usedIndexSignatureFallback = true;
        }

        return PrimitiveType.String;
    }

    private static bool TryGetTupleRestElementType(TupleType tuple, out TsType restElementType)
    {
        for (var i = 0; i < tuple.ElementTypes.Count; i++)
        {
            if (!tuple.IsRestElement(i))
            {
                continue;
            }

            var elementType = tuple.ElementTypes[i];
            if (TryGetIterableElementType(elementType, out var projectedRestElement))
            {
                restElementType = projectedRestElement;
                return true;
            }

            restElementType = elementType is ArrayType array ? array.ElementType : elementType;
            return true;
        }

        restElementType = PrimitiveType.Undefined;
        return false;
    }

    private static bool IsNumericIndexType(TsType rawIndexType, int depth = 0)
    {
        if (depth > 8)
        {
            return false;
        }

        var type = TypeRelations.Materialize(rawIndexType);
        return type switch
        {
            PrimitiveType { DisplayName: "number" } => true,
            LiteralType { BaseType.DisplayName: "number" } => true,
            LiteralType when TypeOperations.TryGetLiteralKey(type, out var key) => IsNumericLiteralPropertyName(key),
            UnionType union => union.Types.Any(member => IsNumericIndexType(member, depth + 1)),
            TypeParameterType { Constraint: not null } parameter => IsNumericIndexType(parameter.Constraint, depth + 1),
            _ => false,
        };
    }

    private TsType CheckNew(NewExpressionSyntax expression, TsType? contextualType = null)
    {
        var explicitTypeArguments = expression.TypeArguments.Select(type => _resolver.ResolveType(type, CurrentTypeEnvironment)).ToArray();
        var hasContextualCallbackArgument = expression.Arguments.Any(ContainsFunctionLikeExpression);
        var hasContextualLiteralArgument = expression.Arguments.Any(static argument =>
            UnwrapParentheses(argument) is ArrayLiteralExpressionSyntax);
        if (TryResolveClassSymbol(expression.Expression, out var classSymbol))
        {
            var declaration = classSymbol.Declaration;
            if ((declaration.Modifiers & SyntaxModifiers.Abstract) != 0)
            {
                return ReportAbstractNewExpression(expression);
            }

            using var instantiationSpan = _resolver.PushInstantiationSpan(expression.Span);
            return ResolveClassNewExpression(
                declaration,
                classSymbol.Type,
                classSymbol.Name,
                classSymbol,
                expression,
                explicitTypeArguments,
                contextualType,
                hasContextualCallbackArgument,
                hasContextualLiteralArgument);
        }

        if (UnwrapParentheses(expression.Expression) is ClassExpressionSyntax classExpression)
        {
            var checkedClassExpression = CheckExpression(expression.Expression);
            if ((classExpression.Modifiers & SyntaxModifiers.Abstract) != 0)
            {
                return ReportAbstractNewExpression(expression);
            }

            var instanceType = checkedClassExpression is ConstructorType checkedConstructor
                ? checkedConstructor.InstanceType
                : checkedClassExpression;
            var declaration = new ClassDeclarationSyntax(
                classExpression.Source,
                classExpression.Span,
                classExpression.Modifiers,
                classExpression.Name,
                classExpression.TypeParameters,
                classExpression.HeritageClauses,
                classExpression.Members);
            return ResolveClassNewExpression(
                declaration,
                instanceType,
                classExpression.Name?.Value ?? "anonymous",
                classSymbol: null,
                expression,
                explicitTypeArguments,
                contextualType,
                hasContextualCallbackArgument,
                hasContextualLiteralArgument);
        }

        var checkedCallee = TypeRelations.Materialize(CheckExpression(expression.Expression));
        var isTypeParameterCallee = checkedCallee is TypeParameterType;
        var callee = checkedCallee is TypeParameterType typeParameterCallee
            ? GetApparentTypeOfTypeParameter(typeParameterCallee)
            : checkedCallee;
        if (callee.IsAny)
        {
            foreach (var argument in expression.Arguments)
            {
                CheckExpression(argument);
            }

            return PrimitiveType.Any;
        }

        if (callee is UnionType or IntersectionType && TryCollectConstructSignatures(callee, out var unionConstructors))
        {
            if (ContainsAbstractConstructSignature(unionConstructors))
            {
                return ReportAbstractNewExpression(expression);
            }

            TsType[] unionCheckedArgumentTypes;
            if (hasContextualCallbackArgument || hasContextualLiteralArgument)
            {
                TsType contextCallee = unionConstructors.Count == 1
                    ? unionConstructors[0]
                    : new ObjectType(null, constructSignatures: unionConstructors);
                (unionCheckedArgumentTypes, _) = CheckArgumentsWithContext(
                    contextCallee,
                    expression.Arguments,
                    explicitTypeArguments,
                    contextualReturnType: hasContextualLiteralArgument ? null : contextualType,
                    isNew: true);
            }
            else
            {
                unionCheckedArgumentTypes = expression.Arguments.Select(CheckExpression).ToArray();
            }

            return InvokeConstructOverloads(
                unionConstructors,
                expression.Span,
                expression.Expression.Span,
                expression.Arguments,
                unionCheckedArgumentTypes,
                explicitTypeArguments,
                null,
                2345,
                contextualType);
        }

        if (callee is ObjectType { ConstructSignatures.Count: > 0 } abstractCheckObject &&
            ContainsAbstractConstructSignature(abstractCheckObject.ConstructSignatures))
        {
            return ReportAbstractNewExpression(expression);
        }

        if (callee is ConstructorType abstractCheckConstructor &&
            ClassConstructSignatureMetadataStore.IsAbstract(abstractCheckConstructor))
        {
            return ReportAbstractNewExpression(expression);
        }

        TsType[] checkedArgumentTypes;
        if ((hasContextualCallbackArgument || hasContextualLiteralArgument) &&
            callee is ObjectType { ConstructSignatures.Count: > 0 } or ConstructorType)
        {
            (checkedArgumentTypes, _) = CheckArgumentsWithContext(
                callee,
                expression.Arguments,
                explicitTypeArguments,
                contextualReturnType: hasContextualLiteralArgument ? null : contextualType,
                isNew: true);
        }
        else
        {
            checkedArgumentTypes = expression.Arguments.Select(CheckExpression).ToArray();
        }

        if (callee is ObjectType { ConstructSignatures.Count: > 0 } objectType)
        {
            return InvokeConstructOverloads(
                objectType.ConstructSignatures,
                expression.Span,
                expression.Expression.Span,
                expression.Arguments,
                checkedArgumentTypes,
                explicitTypeArguments,
                null,
                2345,
                contextualType);
        }

        if (callee is ConstructorType constructor)
        {
            return InvokeConstructor(
                constructor,
                expression.Span,
                expression.Expression.Span,
                expression.Arguments,
                checkedArgumentTypes,
                explicitTypeArguments,
                null,
                2345,
                contextualType);
        }

        if (callee is ErrorType)
        {
            return ErrorType.Instance;
        }

        if (isTypeParameterCallee &&
            (callee is PrimitiveType { DisplayName: "unknown" } ||
             callee is ObjectType typeParameterObject &&
             typeParameterObject.ConstructSignatures.Count == 0 &&
             typeParameterObject.CallSignatures.Count == 0))
        {
            Report(
                expression.Expression.Span,
                2351,
                $"This expression is not constructable.\n  Type '{callee.DisplayName}' has no construct signatures.");
            return ErrorType.Instance;
        }

        if (callee is ArrayType || expression.Expression is ArrayLiteralExpressionSyntax)
        {
            var typeName = expression.Expression is ArrayLiteralExpressionSyntax { Elements.Count: 0 } ? "never[]" : callee.DisplayName;
            Report(expression.Expression.Span, 2351, $"This expression is not constructable.\n  Type '{typeName}' has no construct signatures.");
            return ErrorType.Instance;
        }

        return callee is ObjectType namedObject ? new ObjectType(namedObject.Name) : new ObjectType(null);
    }

    private TsType ResolveClassNewExpression(
        ClassDeclarationSyntax declaration,
        TsType instanceType,
        string? name,
        ClassSymbol? classSymbol,
        NewExpressionSyntax expression,
        IReadOnlyList<TsType> explicitTypeArguments,
        TsType? contextualType,
        bool hasContextualCallbackArgument,
        bool hasContextualLiteralArgument)
    {
        var environment = instanceType is ObjectType { TypeArguments: { } instanceEnvironment }
            ? instanceEnvironment
            : _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
        var signatures = OrderConstructSignaturesForOverloadResolution(
            ResolveClassConstructSignatures(declaration, instanceType, environment, name));
        var typeParameters = TypeResolver.GetTypeParameters(environment, declaration.TypeParameters);
        TsType contextualCallee = signatures.Count == 1
            ? signatures[0]
            : new ObjectType($"typeof {name}", constructSignatures: signatures);
        var argumentTypes = hasContextualCallbackArgument ||
            typeParameters.Count == 0 &&
            expression.Arguments.Any(static argument => UnwrapParentheses(argument) is ObjectLiteralExpressionSyntax)
            ? CheckArgumentsWithContext(
                contextualCallee,
                expression.Arguments,
                explicitTypeArguments,
                contextualReturnType: hasContextualLiteralArgument ? null : contextualType,
                isNew: true).ArgumentTypes
            : expression.Arguments.Select(CheckExpression).ToArray();

        var resolution = ResolveConstructOverload(
            signatures,
            expression.Span,
            expression.Expression.Span,
            expression.Arguments,
            argumentTypes,
            explicitTypeArguments,
            inferredTypeArguments: null,
            2345,
            contextualType);
        if (resolution.MatchedParameters is { } matchedParameters)
        {
            CheckArguments(
                matchedParameters,
                argumentTypes,
                expression.Arguments,
                expression.Span,
                expression.Expression.Span,
                2345,
                elaborateArrayLiterals: false);
        }

        if (classSymbol is null)
        {
            return resolution.InstanceType;
        }

        return InstantiateConstructedClass(classSymbol, declaration, resolution.Signature, resolution.Mapping);
    }

    private static TsType InstantiateConstructedClass(
        ClassSymbol classSymbol,
        ClassDeclarationSyntax declaration,
        ConstructorType signature,
        IReadOnlyDictionary<object, TsType>? mapping)
    {
        var argumentCount = declaration.TypeParameters.Count;
        if (argumentCount == 0)
        {
            return classSymbol.Instantiate([]);
        }

        var arguments = new TsType[argumentCount];
        for (var i = 0; i < arguments.Length; i++)
        {
            arguments[i] = mapping is not null &&
                i < signature.TypeParameters.Count &&
                mapping.TryGetValue(signature.TypeParameters[i].Identity, out var mapped)
                ? mapped
                : PrimitiveType.Unknown;
        }

        return classSymbol.Instantiate(arguments);
    }

    private TsType ReportAbstractNewExpression(NewExpressionSyntax expression)
    {
        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
        // internal/checker/checker.go resolveNewExpression: when any apparent construct
        // signature (including one contributed by a union constituent) is abstract, report
        // TS2511 on the new expression and resolveErrorCall checks the arguments untyped
        // before yielding the error type.
        Report(expression.Span, 2511, DiagnosticMessages.Format(2511));
        foreach (var argument in expression.Arguments)
        {
            _ = CheckExpression(argument);
        }

        return ErrorType.Instance;
    }

    private static bool ContainsAbstractConstructSignature(IReadOnlyList<ConstructorType> signatures)
    {
        for (var i = 0; i < signatures.Count; i++)
        {
            if (ClassConstructSignatureMetadataStore.IsAbstract(signatures[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryCollectConstructSignatures(
        TsType rawType,
        out IReadOnlyList<ConstructorType> signatures)
    {
        var collected = new List<ConstructorType>();
        if (Collect(rawType))
        {
            signatures = collected;
            return collected.Count > 0;
        }

        signatures = [];
        return false;

        bool Collect(TsType raw)
        {
            var type = TypeRelations.Materialize(raw);
            switch (type)
            {
                case ConstructorType constructor:
                    collected.Add(constructor);
                    return true;
                case ObjectType { ConstructSignatures.Count: > 0 } objectType:
                    collected.AddRange(objectType.ConstructSignatures);
                    return true;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        CollectConstructableMembers(member, collected);
                    }

                    return collected.Count > 0;
                case UnionType union:
                    foreach (var member in union.Types)
                    {
                        if (!Collect(member))
                        {
                            return false;
                        }
                    }

                    return union.Types.Count > 0;
                default:
                    return false;
            }
        }

        static void CollectConstructableMembers(TsType raw, List<ConstructorType> collected)
        {
            var type = TypeRelations.Materialize(raw);
            switch (type)
            {
                case ConstructorType constructor:
                    collected.Add(constructor);
                    break;
                case ObjectType { ConstructSignatures.Count: > 0 } objectType:
                    collected.AddRange(objectType.ConstructSignatures);
                    break;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        CollectConstructableMembers(member, collected);
                    }

                    break;
            }
        }
    }

    private bool TryResolveClassSymbol(ExpressionSyntax expression, out ClassSymbol classSymbol)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var value))
        {
            if (!value.IsTypeResolved)
            {
                ResolveValueSymbolType(value, topLevel: false);
            }

            if (value.DeclarationTypeSymbol is ClassSymbol symbol)
            {
                classSymbol = symbol;
                return true;
            }
        }

        classSymbol = null!;
        return false;
    }

    private static bool ContainsFunctionLikeExpression(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        return expression switch
        {
            ArrowFunctionSyntax or FunctionExpressionSyntax => true,
            AsExpressionSyntax assertion => ContainsFunctionLikeExpression(assertion.Expression),
            ConditionalExpressionSyntax conditional =>
                ContainsFunctionLikeExpression(conditional.WhenTrue) ||
                ContainsFunctionLikeExpression(conditional.WhenFalse),
            BinaryExpressionSyntax binary => ContainsFunctionLikeExpression(binary.Right),
            ArrayLiteralExpressionSyntax array => array.Elements.Any(ContainsFunctionLikeExpression),
            ObjectLiteralExpressionSyntax literal => literal.Properties.Any(property => property switch
            {
                PropertyAssignmentSyntax assignment => ContainsFunctionLikeExpression(assignment.Initializer),
                SpreadAssignmentSyntax spread => ContainsFunctionLikeExpression(spread.Expression),
                _ => false,
            }),
            _ => false,
        };
    }

    private TsType CheckAssignment(AssignmentExpressionSyntax assignment, TsType? contextualType = null)
    {
        var unwrappedLeft = UnwrapParentheses(assignment.Left);
        if (unwrappedLeft is not ArrayLiteralExpressionSyntax and not ObjectLiteralExpressionSyntax &&
            !ValidateReferenceExpression(assignment.Left, 2364, 2779))
        {
            _ = CheckExpression(assignment.Left);
            return contextualType is null
                ? CheckExpression(assignment.Right)
                : CheckExpressionWithContextPropagated(assignment.Right, contextualType).Type;
        }

        if (assignment.OperatorToken != SyntaxKind.EqualsToken)
        {
            if (assignment.OperatorToken is SyntaxKind.BarBarEqualsToken or
                SyntaxKind.AmpersandAmpersandEqualsToken or
                SyntaxKind.QuestionQuestionEqualsToken)
            {
                var logicalTarget = ResolveAssignmentTarget(assignment.Left, recordRead: true);
                var rightContext = logicalTarget.Type ?? contextualType;
                var logicalRightType = rightContext is null
                    ? CheckExpression(assignment.Right)
                    : CheckExpressionWithContextPropagated(assignment.Right, rightContext).Type;
                if (logicalTarget.IsReadonlyProperty)
                {
                    Report(logicalTarget.ReadonlyNameSpan, 2540, DiagnosticMessages.Format(2540, logicalTarget.ReadonlyName!));
                    return logicalRightType;
                }

                if (logicalTarget.Symbol is { } logicalSymbol)
                {
                    _flow.Assigned[logicalSymbol] = true;
                    SetFlowType(_flow, logicalSymbol, WidenForAssignmentPreservingUniqueSymbols(logicalRightType, logicalSymbol.Type, reduceToDeclared: true));
                    ClearFlowPathsForSymbol(_flow, logicalSymbol);
                }
                else if (logicalTarget.Path is { Root: not null } logicalPath && logicalTarget.Type is not null)
                {
                    _flow.Paths[logicalPath] = WidenForAssignmentPreservingUniqueSymbols(logicalRightType, logicalTarget.Type, reduceToDeclared: true);
                }

                return logicalRightType;
            }

            if (UnwrapParentheses(assignment.Left) is PropertyAccessExpressionSyntax compoundAccess)
            {
                var compoundTarget = ResolveAssignmentTarget(
                    compoundAccess,
                    recordRead: true,
                    includeIndexSignatureUndefined: true);
                var compoundLeftType = compoundTarget.Type;
                if (compoundTarget.IsReadonlyProperty)
                {
                    Report(compoundTarget.ReadonlyNameSpan, 2540, DiagnosticMessages.Format(2540, compoundTarget.ReadonlyName!));
                }

                var compoundRightType = contextualType is null
                    ? CheckExpression(assignment.Right)
                    : CheckExpressionWithContextPropagated(assignment.Right, contextualType).Type;
                if (IsArithmeticCompoundAssignmentOperator(assignment.OperatorToken))
                {
                    CheckArithmeticCompoundAssignmentOperands(assignment, compoundLeftType, compoundRightType);
                }

                return compoundRightType;
            }

            var compoundLeftExpressionType = CheckExpression(assignment.Left);
            var compoundRightExpressionType = contextualType is null
                ? CheckExpression(assignment.Right)
                : CheckExpressionWithContextPropagated(assignment.Right, contextualType).Type;
            if (IsArithmeticCompoundAssignmentOperator(assignment.OperatorToken))
            {
                CheckArithmeticCompoundAssignmentOperands(
                    assignment,
                    compoundLeftExpressionType,
                    compoundRightExpressionType);
            }

            return compoundRightExpressionType;
        }

        var leftExpression = assignment.Left;
        while (leftExpression is ParenthesizedExpressionSyntax leftParenthesized)
        {
            leftExpression = leftParenthesized.Expression;
        }

        if (leftExpression is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax)
        {
            return CheckDestructuringAssignment(assignment, contextualType);
        }

        var target = ResolveAssignmentTarget(leftExpression);

        TsType? assignmentThisType = null;
        if (assignment.Right is FunctionExpressionSyntax && leftExpression is PropertyAccessExpressionSyntax leftAccess)
        {
            assignmentThisType = CheckExpression(leftAccess.Expression);
        }

        var previousThisType = _currentThisType;
        if (assignmentThisType is not null)
        {
            _currentThisType = assignmentThisType;
        }

        TsType rightType;
        var hadContextualError = false;
        try
        {
            if (target.Type is ObjectType targetObject && assignment.Right is ObjectLiteralExpressionSyntax literal)
            {
                RegisterContextualExpressionTypes(literal, targetObject);
                var contextual = CheckObjectLiteralWithContext(literal, targetObject);
                rightType = contextual.Type;
                hadContextualError = contextual.HadError;
            }
            else
            {
                if (target.Type is not null)
                {
                    var contextual = CheckExpressionWithContextPropagated(assignment.Right, target.Type);
                    rightType = contextual.Type;
                    hadContextualError = contextual.HadError;
                }
                else
                {
                    rightType = contextualType is null
                        ? CheckExpression(assignment.Right)
                        : CheckExpressionWithContextPropagated(assignment.Right, contextualType).Type;
                }
            }
        }
        finally
        {
            _currentThisType = previousThisType;
        }

        if (target.IsReadonlyProperty)
        {
            Report(target.ReadonlyNameSpan, 2540, DiagnosticMessages.Format(2540, target.ReadonlyName!));
            if (target.Path is { Root: not null } readonlyPath)
            {
                _flow.Paths.Remove(readonlyPath);
            }

            return rightType;
        }

        var checkedRightType = target.Type is not null ? WidenForAssignmentPreservingUniqueSymbols(rightType, target.Type) : rightType;
        var relationFailed = target.Type is not null && !IsSameInstantiationOrAssignable(checkedRightType, target.Type);
        if (!relationFailed && !hadContextualError && target.Type is not null)
        {
            hadContextualError = ReportFreshObjectLiteralExcessProperties(rightType, target.Type, assignment.Right);
        }

        if (relationFailed && !hadContextualError)
        {
            var displayedRightType = GetFreshLiteralRelationDisplayType(
                checkedRightType,
                target.Type!,
                assignment.Right);
            ReportRelationFailure(displayedRightType, target.Type!, assignment.Span, 2322);
        }

        if (target.Symbol is { } symbol)
        {
            _flow.Assigned[symbol] = true;
            if (_evolvingArraySymbols.Contains(symbol))
            {
                if (IsEmptyArrayLiteral(assignment.Right))
                {
                    SetFlowType(_flow, symbol, CreateEvolvingArrayFlowType(PrimitiveType.Never));
                }
                else if (!relationFailed)
                {
                    var assignedType = WidenType(TypeRelations.Materialize(rightType));
                    SetFlowType(
                        _flow,
                        symbol,
                        IsSameInstantiationOrAssignable(assignedType, symbol.Type)
                            ? assignedType
                            : symbol.Type);
                }
                else
                {
                    SetFlowType(_flow, symbol, symbol.Type);
                }
            }
            else
            {
                // Provenance: internal/checker/flow.go getAssignmentReducedType. A failed
                // assignment keeps the declared type instead of narrowing to the right-hand side.
                SetFlowType(_flow, symbol, relationFailed ? symbol.Type : WidenForAssignmentPreservingUniqueSymbols(rightType, symbol.Type, reduceToDeclared: true));
            }

            ClearFlowPathsForSymbol(_flow, symbol);
        }
        else if (target.Path is { Root: not null } path && target.Type is not null)
        {
            if (relationFailed)
            {
                _flow.Paths.Remove(path);
            }
            else
            {
                AddEvolvingArrayElementFromAssignment(leftExpression, rightType);
                _flow.Paths[path] = WidenForAssignmentPreservingUniqueSymbols(rightType, target.Type, reduceToDeclared: true);
            }
        }

        if (leftExpression is PropertyAccessExpressionSyntax expandoAccess &&
            TryGetFunctionExpandoTarget(expandoAccess, out var expandoSymbol, out var expandoName))
        {
            RecordFunctionExpandoProperty(expandoSymbol, expandoName, rightType);
        }

        return rightType;
    }

    private (TsType? Type, ValueSymbol? Symbol, FlowPath? Path, bool IsReadonlyProperty, TextSpan ReadonlyNameSpan, string? ReadonlyName) ResolveAssignmentTarget(
        ExpressionSyntax expression,
        bool recordRead = false,
        bool includeIndexSignatureUndefined = false)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is IdentifierExpressionSyntax identifier)
        {
            if (TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
            {
                if (IsBlockScopedUsedBeforeDeclaration(symbol, identifier.Span) ||
                    _inStaticBlockControlContext &&
                    symbol.DeclarationKind is SyntaxKind.LetKeyword or SyntaxKind.ConstKeyword &&
                    symbol.Span.Start > identifier.Span.Start)
                {
                    Report(identifier.Span, 2448, DiagnosticMessages.Format(2448, identifier.Value));
                }

                if (!symbol.IsTypeResolved)
                {
                    ResolveValueSymbolType(symbol, topLevel: false);
                }

                return (symbol.Type, symbol, new FlowPath(symbol, null), false, default, null);
            }

            Report(identifier.Span, 2304, DiagnosticMessages.Format(2304, identifier.Value));
            return (ErrorType.Instance, null, null, false, default, null);
        }

        if (expression is PropertyAccessExpressionSyntax access)
        {
            var baseType = CheckExpression(access.Expression);
            var hasExplicitProperty = TryGetPropertyMetadataForWrite(baseType, access.Name.Value, out _);
            TsType targetType;
            if (!hasExplicitProperty &&
                TryGetFunctionExpandoTarget(access, out var expandoSymbol, out var expandoName))
            {
                if (!TryGetPropertyType(baseType, expandoName, out targetType) &&
                    !TryGetFunctionExpandoProperty(expandoSymbol, expandoName, out targetType))
                {
                    targetType = PrimitiveType.Any;
                }
            }
            else
            {
                targetType = ResolvePropertyAccess(
                    baseType,
                    access.Name.Value,
                    access.Name.Span,
                    access.Expression.Span,
                    GetExpressionDisplayName(access.Expression),
                    access.Expression,
                    includeIndexSignatureUndefined);
            }

            if (recordRead)
            {
                RecordPrivatePropertyRead(baseType, access.Name.Value);
            }

            var isReadonlyProperty = hasExplicitProperty && IsReadonlyPropertyWriteTarget(access, baseType, access.Name.Value);
            if (!hasExplicitProperty &&
                TryGetReadonlyIndexSignatureForPropertyWrite(baseType, access.Name.Value, out var readonlyIndexOwner))
            {
                Report(access.Span, 2542, DiagnosticMessages.Format(2542, readonlyIndexOwner));
            }

            FlowPath? path = TryGetFlowPath(access, out var flowPath) && flowPath.Root is not null ? flowPath : null;
            return (targetType, null, path, isReadonlyProperty, isReadonlyProperty ? access.Name.Span : default, isReadonlyProperty ? access.Name.Value : null);
        }

        if (expression is ElementAccessExpressionSyntax element)
        {
            var baseType = IsNumericLikeEvolvingArrayIndexExpression(element.ArgumentExpression) &&
                TryGetIdentifierSymbol(element.Expression, out var evolvingSymbol) &&
                IsCurrentEvolvingArraySymbol(evolvingSymbol)
                ? CheckExpressionWithEvolvingArrayOperationTarget(element.Expression, evolvingSymbol)
                : CheckExpression(element.Expression);
            var indexType = CheckExpression(element.ArgumentExpression);
            var targetType = CheckElementAccessType(baseType, indexType, element.Span, isAssignmentTarget: true);
            if (recordRead)
            {
                RecordPrivateElementAccessReads(baseType, indexType);
            }
            if (TryGetReadonlyIndexSignatureForElementAccess(baseType, indexType, out var readonlyIndexOwner))
            {
                Report(element.Span, 2542, DiagnosticMessages.Format(2542, readonlyIndexOwner));
            }

            FlowPath? path = TryGetFlowPath(element, out var flowPath) && flowPath.Root is not null ? flowPath : null;
            return (targetType, null, path, false, default, null);
        }

        var fallbackType = CheckExpression(expression);
        return (fallbackType, null, null, false, default, null);
    }

    private bool TryGetFunctionExpandoTarget(
        PropertyAccessExpressionSyntax access,
        out ValueSymbol symbol,
        out string propertyName)
    {
        propertyName = access.Name.Value;
        if (UnwrapParentheses(access.Expression) is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var candidate) &&
            (candidate.FunctionDeclaration is not null || IsConstFunctionExpressionHost(candidate)))
        {
            symbol = candidate;
            return true;
        }

        symbol = null!;
        return false;
    }

    private bool TryGetFunctionExpandoProperty(ValueSymbol symbol, string propertyName, out TsType type)
    {
        if (_functionExpandoProperties.TryGetValue(symbol, out var properties) &&
            properties.TryGetValue(propertyName, out type!))
        {
            return true;
        }

        type = null!;
        return false;
    }

    private void RecordFunctionExpandoProperty(ValueSymbol symbol, string propertyName, TsType type)
    {
        if (!_functionExpandoProperties.TryGetValue(symbol, out var properties))
        {
            properties = new Dictionary<string, TsType>(StringComparer.Ordinal);
            _functionExpandoProperties[symbol] = properties;
        }

        properties[propertyName] = WidenForAssignmentPreservingUniqueSymbols(type, PrimitiveType.Any);
    }

    // Provenance: internal/checker/checker.go isAssignmentToReadonlyEntity. Property writes
    // through `this` inside the declaring class constructor remain writable.
    private bool IsReadonlyPropertyWriteTarget(PropertyAccessExpressionSyntax access, TsType baseType, string propertyName)
    {
        if (!TryGetPropertyMetadataForWrite(baseType, propertyName, out var property) || !property.IsReadonly)
        {
            return false;
        }

        if (_constructorWritablePropertyNames is not null &&
            _constructorWritablePropertyNames.Contains(propertyName) &&
            UnwrapParentheses(access.Expression) is ThisExpressionSyntax)
        {
            return false;
        }

        return true;
    }

    private bool TryGetPropertyMetadataForWrite(TsType rawType, string propertyName, out TsProperty property)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case PrimitiveType { IsAny: true }:
            case PrimitiveType { DisplayName: "unknown" }:
            case ErrorType:
                property = null!;
                return false;
            case ObjectType objectType:
                var matches = objectType.Properties.Where(item => item.Name == propertyName).ToArray();
                if (matches.Length > 0)
                {
                    // An accessor pair contributes a getter (read-only) entry followed by a
                    // setter entry for interface declarations; prefer the writable entry.
                    property = matches.FirstOrDefault(static item => !item.IsReadonly) ?? matches[0];
                    return true;
                }

                property = null!;
                return false;
            case MappedType mappedType
                when TypeOperations.TryResolveMappedProperty(mappedType, propertyName, out var mappedProperty):
                property = mappedProperty;
                return true;
            case UnionType union:
                if (_unionOrIntersectionPropertyResolver.GetPropertyOfUnionOrIntersectionType(union, propertyName) is { } resolvedUnion)
                {
                    property = resolvedUnion.Property;
                    return true;
                }

                property = null!;
                return false;
            case IntersectionType intersection:
                if (_unionOrIntersectionPropertyResolver.GetPropertyOfUnionOrIntersectionType(intersection, propertyName) is { } resolvedIntersection)
                {
                    property = resolvedIntersection.Property;
                    return true;
                }

                property = null!;
                return false;
            case TypeParameterType { Constraint: { } constraint }:
                return TryGetPropertyMetadataForWrite(constraint, propertyName, out property);
            case LiteralType literal:
                return TryGetPropertyMetadataForWrite(literal.BaseType, propertyName, out property);
            case ArrayType { IsReadonly: true } when propertyName == "length":
            case TupleType { IsReadonly: true } when propertyName == "length":
                property = new TsProperty(propertyName, PrimitiveType.Number, false, true);
                return true;
            default:
                property = null!;
                return false;
        }
    }

    private HashSet<string>? CollectConstructorWritablePropertyNames(TsType? thisType)
    {
        if (thisType is not ObjectType { Name: { Length: > 0 } className })
        {
            return null;
        }

        var declarations = new List<ClassDeclarationSyntax>();
        if (_types.TryGetValue(className, out var typeSymbol) && typeSymbol is ClassSymbol classSymbol)
        {
            declarations.Add(classSymbol.Declaration);
        }

        if (declarations.Count == 0)
        {
            CollectClassDeclarationsByName(_sourceFile.Statements, className, declarations);
        }

        if (declarations.Count == 0)
        {
            return null;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            foreach (var member in declaration.Members)
            {
                switch (member)
                {
                    case PropertyDeclarationSyntax property when (property.Modifiers & SyntaxModifiers.Static) == 0:
                        names.Add(GetPropertyName(property.Name));
                        break;
                    case ConstructorDeclarationSyntax constructor:
                        foreach (var parameter in constructor.Parameters)
                        {
                            if (parameter.Name is IdentifierNameSyntax parameterName &&
                                (parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) != 0)
                            {
                                names.Add(parameterName.Value);
                            }
                        }

                        break;
                }
            }
        }

        return names;
    }

    private static void CollectClassDeclarationsByName(
        IReadOnlyList<StatementSyntax> statements,
        string className,
        List<ClassDeclarationSyntax> declarations)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case ClassDeclarationSyntax classDeclaration when classDeclaration.Name?.Value == className:
                    declarations.Add(classDeclaration);
                    break;
                case ModuleDeclarationSyntax moduleDeclaration
                    when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(moduleDeclaration) is { } moduleBlock:
                    CollectClassDeclarationsByName(moduleBlock.Statements, className, declarations);
                    break;
            }
        }
    }

    private FunctionType CheckArrow(
        ArrowFunctionSyntax arrow,
        FunctionType? contextualType = null,
        bool checkBody = true,
        bool allowUncontextualizedBlockReturnInference = true,
        IReadOnlyList<ParameterType>? contextualParameters = null,
        bool reportContextualReturnMismatch = false)
    {
        var isImmediatelyInvoked = checkBody && ReferenceEquals(_pendingIifeFunction, arrow);
        if (isImmediatelyInvoked)
        {
            _pendingIifeFunction = null;
        }

        var isAsync = (arrow.Modifiers & SyntaxModifiers.Async) != 0;
        // Arrow type parameters are lexically nested inside any enclosing generic function,
        // method, or outer arrow. Keep the active type-parameter environment so a nested
        // arrow's return annotation can name the outer type parameters.
        var environment = _resolver.CreateTypeArgumentMap(arrow.TypeParameters, CurrentTypeEnvironment);
        if (contextualType is not null &&
            contextualType.TypeParameters.Count > 0 &&
            arrow.TypeParameters.Count > 0)
        {
            var contextualMapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
            var arrowParametersByName = new Dictionary<string, TsType>(StringComparer.Ordinal);
            for (var i = 0; i < arrow.TypeParameters.Count; i++)
            {
                var parameterName = arrow.TypeParameters[i].Name.Value;
                if (environment.TryGetValue(parameterName, out var arrowParameter) &&
                    arrowParameter is TypeParameterType)
                {
                    arrowParametersByName.TryAdd(parameterName, arrowParameter);
                }
            }

            var usedArrowParameters = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < contextualType.TypeParameters.Count; i++)
            {
                var contextualParameter = contextualType.TypeParameters[i];
                if (arrowParametersByName.TryGetValue(contextualParameter.Name, out var mapped) &&
                    usedArrowParameters.Add(mapped))
                {
                    contextualMapping[contextualParameter.Identity] = mapped;
                }
            }

            for (var i = 0; i < contextualType.TypeParameters.Count; i++)
            {
                var contextualParameter = contextualType.TypeParameters[i];
                if (contextualMapping.ContainsKey(contextualParameter.Identity))
                {
                    continue;
                }

                var arrowParameterName = i < arrow.TypeParameters.Count ? arrow.TypeParameters[i].Name.Value : null;
                if (arrowParameterName is not null &&
                    environment.TryGetValue(arrowParameterName, out var mapped) &&
                    mapped is TypeParameterType &&
                    usedArrowParameters.Add(mapped))
                {
                    contextualMapping[contextualParameter.Identity] = mapped;
                }
            }

            var mappedParameters = contextualType.Parameters
                .Select(parameter => parameter with { Type = TypeRelations.Materialize(TypeRelations.Substitute(parameter.Type, contextualMapping)) })
                .ToArray();
            var mappedReturnType = TypeRelations.Materialize(TypeRelations.Substitute(contextualType.ReturnType, contextualMapping));
            var mappedPredicate = contextualType.TypePredicate is null
                ? null
                : contextualType.TypePredicate with
                {
                    AssertedType = TypeRelations.Materialize(TypeRelations.Substitute(contextualType.TypePredicate.AssertedType, contextualMapping)),
                };
            contextualType = new FunctionType(
                mappedParameters,
                mappedReturnType,
                contextualType.Name,
                typeParameters: contextualType.TypeParameters
                    .Select(parameter => contextualMapping.TryGetValue(parameter.Identity, out var mapped) && mapped is TypeParameterType mappedParameter
                        ? mappedParameter
                        : parameter)
                    .ToArray(),
                typePredicate: mappedPredicate);
        }

        if (Strict)
        {
            for (var i = 0; i < arrow.Parameters.Count; i++)
            {
                var parameter = arrow.Parameters[i];
                var hasContextualParameter =
                    contextualType is not null && i < contextualType.Parameters.Count ||
                    contextualParameters is not null && i < contextualParameters.Count;
                if (parameter.Type is null && parameter.Initializer is null && !hasContextualParameter && parameter.Name is IdentifierNameSyntax parameterName)
                {
                    Report(parameter.Span, 7006, DiagnosticMessages.Format(7006, parameterName.Value, "any"));
                }
            }
        }

        var arrowValueBindings = TypeResolver.CreateTypeQueryBindings();
        var parameters = new ParameterType[arrow.Parameters.Count];
        for (var i = 0; i < arrow.Parameters.Count; i++)
        {
            var contextualParameter = contextualType is not null && i < contextualType.Parameters.Count
                ? contextualType.Parameters[i]
                : contextualParameters is not null && i < contextualParameters.Count
                    ? contextualParameters[i]
                    : null;
            parameters[i] = _resolver.ResolveParameterWithTypeQueryBindings(
                arrow.Parameters[i],
                environment,
                arrowValueBindings,
                reportUnusedRenames: false,
                contextualParameter,
                inheritContextualModifiersWhenAnnotated: true);
        }
        var explicitReturnType = arrow.ReturnType is null
            ? null
            : _resolver.ResolveTypeWithTypeQueryBindings(arrow.ReturnType, environment, arrowValueBindings);
        if (isAsync && arrow.ReturnType is not null && explicitReturnType is not null && !IsPromiseReturnType(explicitReturnType))
        {
            Report(arrow.ReturnType.Span, 1064, DiagnosticMessages.Format(1064, explicitReturnType.DisplayName));
        }
        TypePredicateInfo? typePredicate = null;
        if (arrow.ReturnType is TypePredicateSyntax predicate)
        {
            typePredicate = TypePredicateInfo.FromSyntax(
                predicate,
                predicate.Type is null
                    ? null
                    : _resolver.ResolveTypeWithTypeQueryBindings(predicate.Type, environment, arrowValueBindings));
        }

        if (!checkBody)
        {
            var declaredArrowTypeParameters = TypeResolver.GetTypeParameters(environment, arrow.TypeParameters);
            var declaredArrowType = new FunctionType(
                parameters,
                explicitReturnType ?? PrimitiveType.Any,
                typeParameters: declaredArrowTypeParameters,
                typePredicate: typePredicate);
            AttachNonNullReturnMetadata(declaredArrowType, arrow.ReturnType, declaredArrowTypeParameters);
            AttachNestedNonNullReturnMetadata(explicitReturnType ?? PrimitiveType.Any, arrow.ReturnType);
            return declaredArrowType;
        }

        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        var arrowScope = _localScopes.Peek();
        _functionBodyValueScopes.Add(arrowScope);
        var arrowFlow = new FlowState();
        CopyCapturedArrowFlow(arrowFlow);
        _typeEnvironments.Push(environment);
        try
        {
            for (var i = 0; i < arrow.Parameters.Count; i++)
            {
                var contextualParameter = contextualType is not null && i < contextualType.Parameters.Count
                    ? contextualType.Parameters[i]
                    : contextualParameters is not null && i < contextualParameters.Count
                        ? contextualParameters[i]
                        : null;
                var parameterType = ResolveFunctionBodyParameterType(
                    arrow.Parameters[i],
                    parameters[i],
                    contextualParameter,
                    environment);
                BindParameterPattern(arrow.Parameters[i].Name, parameterType, arrowScope, arrowFlow);
            }
        }
        finally
        {
            _typeEnvironments.Pop();
        }

        var previousReturn = _currentReturnType;
        var previousAsyncReturn = _currentAsyncReturnType;
        var previousAsyncReturnExpressionContext = _currentAsyncReturnExpressionContext;
        var previousContextualReturn = _currentReturnTypeIsContextual;
        var previousInferredReturn = _currentReturnTypeWasInferred;
        var previousHasReturn = _hasReturnValue;
        var previousFlow = _flow;
        var previousConstructorWritablePropertyNames = _constructorWritablePropertyNames;
        var previousStaticBlockControlContext = _inStaticBlockControlContext;
        var previousEnumMemberInitializerContext = _inEnumMemberInitializerContext;
        var previousInGenerator = _inGeneratorFunction;
        var previousGeneratorHasReturnType = _currentGeneratorHasReturnType;
        _typeEnvironments.Push(environment);
        _flow = arrowFlow;
        _constructorWritablePropertyNames = null;
        SeedCapturedParameterNarrowings(previousFlow, arrowFlow, arrowScope);
        var declaredReturnType = explicitReturnType ?? contextualType?.ReturnType;
        var arrowAsyncReturnDiagnosticSpan = isAsync &&
            explicitReturnType is not null &&
            IsPromiseReturnType(explicitReturnType)
                ? arrow.Span
                : (TextSpan?)null;
        var bodyReturnType = isAsync && declaredReturnType is not null
            ? UnwrapAwaitType(declaredReturnType, arrowAsyncReturnDiagnosticSpan, asyncReturn: true)
            : declaredReturnType ?? PrimitiveType.Any;
        var asyncReturnType = isAsync && declaredReturnType is not null && IsPromiseReturnType(declaredReturnType)
            ? declaredReturnType
            : null;
        _currentReturnType = bodyReturnType;
        _currentAsyncReturnType = asyncReturnType;
        _currentAsyncReturnExpressionContext = asyncReturnType is not null
            ? CreateAsyncReturnExpressionContext(bodyReturnType)
            : null;
        _currentReturnTypeIsContextual = explicitReturnType is null && contextualType?.ReturnType is not null;
        var collectInferredReturns = explicitReturnType is null &&
            arrow.Body is BlockSyntax &&
            (allowUncontextualizedBlockReturnInference || contextualType?.ReturnType is not null) &&
            (!isAsync || contextualType?.ReturnType is not { IsAny: true });
        _currentReturnTypeWasInferred = collectInferredReturns;
        ReturnTypeCollector? returnTypeCollector = null;
        if (collectInferredReturns)
        {
            returnTypeCollector = new ReturnTypeCollector();
            _returnTypeCollectors.Push(returnTypeCollector);
        }
        _inGeneratorFunction = false;
        _currentGeneratorHasReturnType = false;
        _inStaticBlockControlContext = false;
        _inEnumMemberInitializerContext = false;
        _hasReturnValue = false;
        _functionNestingDepth++;
        if (!isImmediatelyInvoked)
        {
            _controlFlowNestingDepth++;
        }

        _jumpContexts.Push(new JumpContext(JumpContextKind.FunctionBoundary));
        TsType returnType;
        FlowState? propagationFlow = null;
        try
        {
            if (arrow.Body is ExpressionSyntax bodyExpression)
            {
                var expressionContext = declaredReturnType is null
                    ? null
                    : _currentAsyncReturnExpressionContext ?? bodyReturnType;
                var expressionType = expressionContext is null
                    ? CheckExpression(bodyExpression)
                    : CheckExpressionWithContextPropagated(
                        bodyExpression,
                        expressionContext,
                        reportContextualMismatches: explicitReturnType is not null).Type;
                propagationFlow = _flow.Clone();
                if (explicitReturnType is not null)
                {
                    var matchesDeclaredReturn = IsAssignableToConsideringUnconstrainedTypeParameter(expressionType, bodyReturnType);
                    var matchesAsyncPromiseReturn = _currentAsyncReturnType is not null &&
                        IsAssignableToConsideringUnconstrainedTypeParameter(expressionType, _currentAsyncReturnType);
                    if (!matchesDeclaredReturn && !matchesAsyncPromiseReturn)
                    {
                        var displayedExpressionType = GetFreshLiteralRelationDisplayType(
                            expressionType,
                            bodyReturnType,
                            bodyExpression);
                        ReportRelationFailure(displayedExpressionType, bodyReturnType, bodyExpression.Span, 2322);
                    }

                    returnType = explicitReturnType;
                }
                else
                {
                    if (declaredReturnType is not null)
                    {
                        if (reportContextualReturnMismatch &&
                            TypeRelations.Materialize(bodyReturnType) is not PrimitiveType { DisplayName: "void" } &&
                            !IsAssignableToConsideringUnconstrainedTypeParameter(expressionType, bodyReturnType))
                        {
                            var displayedExpressionType = GetContextualReturnDisplayType(
                                GetFreshLiteralRelationDisplayType(
                                    expressionType,
                                    bodyReturnType,
                                    bodyExpression),
                                bodyReturnType);
                            ReportRelationFailure(displayedExpressionType, bodyReturnType, bodyExpression.Span, 2322);
                            returnType = declaredReturnType;
                        }
                        else
                        {
                            returnType = isAsync ? WrapPromiseType(WidenType(expressionType)) : expressionType;
                        }
                    }
                    else
                    {
                        var inferredReturnType = IsConstAssertionExpression(bodyExpression)
                            ? expressionType
                            : WidenInferredReturnValueType(expressionType, contextualReturnType: null);
                        returnType = isAsync ? WrapPromiseType(inferredReturnType) : inferredReturnType;
                    }
                }
            }
            else if (arrow.Body is BlockSyntax bodyBlock)
            {
                PushBlockScopes(bodyBlock, isFunctionBody: true, lexicalTypeEnvironment: environment);
                Dictionary<VariableDeclarationSyntax, ValueSymbol> hoisted;
                try
                {
                    hoisted = HoistFunctionScope(bodyBlock, arrowScope, environment);
                }
                catch
                {
                    PopBlockScopes();
                    throw;
                }

                ReportFunctionBodyEnumScopeConflicts(bodyBlock, arrowScope);

                _hoistedDeclarationScopes.Push(hoisted);
                FlowResult? bodyResult = null;
                try
                {
                    bodyResult = CheckBlockContents(bodyBlock);
                    _flow = MergeStates(bodyResult.Normals) ?? new FlowState { IsUnreachable = true };
                    propagationFlow = MergeStates(bodyResult.Normals.Concat(bodyResult.Terminating)) ?? _flow;
                }
                finally
                {
                    _hoistedDeclarationScopes.Pop();
                    PopBlockScopes();
                }

                var allowsMissingContextualAsyncReturn =
                    isAsync &&
                    explicitReturnType is null &&
                    contextualType?.ReturnType is not null &&
                    AllowsMissingContextualAsyncReturn(bodyReturnType);
                if ((explicitReturnType is not null ||
                     isAsync && contextualType?.ReturnType is not null && !allowsMissingContextualAsyncReturn) &&
                    !ReturnTypeAllowsMissingValue(arrow.ReturnType, bodyReturnType) &&
                    bodyResult is { Normals.Count: > 0 })
                {
                    if (!_hasReturnValue)
                    {
                        Report(arrow.ReturnType?.Span ?? arrow.Span, 2355, DiagnosticMessages.Format(2355));
                    }
                    else
                    {
                        Report(arrow.ReturnType?.Span ?? arrow.Span, 2366, DiagnosticMessages.Format(2366));
                    }
                }

                var reuseContextualAsyncReturnType =
                    isAsync &&
                    collectInferredReturns &&
                    returnTypeCollector is { Types.Count: 0, HasBareReturn: false } &&
                    contextualType?.ReturnType is not null &&
                    !allowsMissingContextualAsyncReturn;
                returnType = explicitReturnType ??
                    (collectInferredReturns && !reuseContextualAsyncReturnType
                        ? FinalizeInferredReturnType(
                            returnTypeCollector!,
                            hasReachableEnd: bodyResult is { Normals.Count: > 0 },
                            contextualReturnType: declaredReturnType is null ? null : bodyReturnType,
                            isAsync: isAsync,
                            inferNeverForUnreachableEnd: true)
                        : contextualType?.ReturnType ?? (isAsync ? WrapPromiseType(PrimitiveType.Any) : PrimitiveType.Any));
            }
            else
            {
                returnType = explicitReturnType ?? (isAsync ? WrapPromiseType(PrimitiveType.Any) : PrimitiveType.Any);
            }
        }
        finally
        {
            _jumpContexts.Pop();
            _functionNestingDepth--;
            if (!isImmediatelyInvoked)
            {
                _controlFlowNestingDepth--;
            }

            if (_iifeCallDepth > 0)
            {
                PropagateIifeAssignments(previousFlow, propagationFlow ?? _flow);
            }

            _flow = previousFlow;
            _constructorWritablePropertyNames = previousConstructorWritablePropertyNames;
            _currentReturnType = previousReturn;
            _currentAsyncReturnType = previousAsyncReturn;
            _currentAsyncReturnExpressionContext = previousAsyncReturnExpressionContext;
            _currentReturnTypeIsContextual = previousContextualReturn;
            _currentReturnTypeWasInferred = previousInferredReturn;
            if (collectInferredReturns)
            {
                _returnTypeCollectors.Pop();
            }
            _hasReturnValue = previousHasReturn;
            _inStaticBlockControlContext = previousStaticBlockControlContext;
            _inEnumMemberInitializerContext = previousEnumMemberInitializerContext;
            _inGeneratorFunction = previousInGenerator;
            _currentGeneratorHasReturnType = previousGeneratorHasReturnType;
            _typeEnvironments.Pop();
            _functionBodyValueScopes.Remove(arrowScope);
            _localScopes.Pop();
        }

        var arrowTypeParameters = TypeResolver.GetTypeParameters(environment, arrow.TypeParameters);
        var arrowType = new FunctionType(
            parameters,
            returnType,
            typeParameters: arrowTypeParameters,
            typePredicate: typePredicate);
        AttachNonNullReturnMetadata(arrowType, arrow.ReturnType, arrowTypeParameters);
        AttachNestedNonNullReturnMetadata(returnType, arrow.ReturnType);
        return arrowType;
    }

    private static void PropagateIifeAssignments(FlowState outer, FlowState inner)
    {
        foreach (var symbol in inner.Assigned.Keys)
        {
            if (!outer.Assigned.ContainsKey(symbol) || !inner.Assigned[symbol])
            {
                continue;
            }

            outer.Assigned[symbol] = true;
            if (inner.Narrowed.TryGetValue(symbol, out var narrowed))
            {
                outer.Narrowed[symbol] = narrowed;
            }
            else
            {
                outer.Narrowed.Remove(symbol);
            }
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // getContextuallyTypedParameterType. When a function expression or arrow is the direct
    // callee of a call, its parameters receive contextual types from the effective call
    // arguments. A rest parameter receives the tuple of the remaining argument types.
    private IReadOnlyList<ParameterType>? TryGetIifeContextualParameters(
        SyntaxNode callee,
        IReadOnlyList<ParameterSyntax> parameters)
    {
        if (_pendingIifeCall is not { } call ||
            parameters.Count == 0 ||
            !ReferenceEquals(UnwrapParentheses(call.Expression), callee) ||
            parameters.Any(static parameter => parameter.Name is IdentifierNameSyntax { Value: "this" }))
        {
            return null;
        }

        if (!TryGetIifeArgumentTypes(call.Arguments, out var argumentTypes))
        {
            return null;
        }

        var contextual = new ParameterType[parameters.Count];
        var argumentIndex = 0;
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (parameter.IsRest)
            {
                var remaining = new TsType[argumentTypes.Count - argumentIndex];
                argumentTypes.CopyTo(argumentIndex, remaining, 0, remaining.Length);
                contextual[i] = new ParameterType(
                    parameter.Name.Value,
                    new TupleType(remaining),
                    parameter.IsOptional,
                    isRest: true);
                argumentIndex = argumentTypes.Count;
                continue;
            }

            if (argumentIndex >= argumentTypes.Count)
            {
                return null;
            }

            contextual[i] = new ParameterType(
                parameter.Name.Value,
                argumentTypes[argumentIndex++],
                parameter.IsOptional || parameter.Initializer is not null,
                isRest: false);
        }

        return contextual;
    }

    private bool TryGetIifeArgumentTypes(
        IReadOnlyList<ExpressionSyntax> arguments,
        out List<TsType> argumentTypes)
    {
        argumentTypes = new List<TsType>(arguments.Count);
        foreach (var argument in arguments)
        {
            if (argument is SpreadElementSyntax spread)
            {
                if (!TryCheckPureIifeArgument(spread.Expression, out var spreadType))
                {
                    return false;
                }

                var materialized = TypeRelations.Materialize(spreadType);
                if (!StrictNullChecks)
                {
                    materialized = RemoveNullish(materialized);
                }

                if (materialized is not TupleType tuple ||
                    TypeResolver.TupleHasVariableElement(tuple) ||
                    tuple.OptionalElements is { } optionals && optionals.Any(static optional => optional))
                {
                    return false;
                }

                argumentTypes.AddRange(tuple.ElementTypes);
            }
            else
            {
                if (!TryCheckPureIifeArgument(argument, out var argumentType))
                {
                    return false;
                }

                argumentTypes.Add(argumentType);
            }
        }

        return true;
    }

    private bool TryCheckPureIifeArgument(ExpressionSyntax expression, out TsType type)
    {
        expression = UnwrapParentheses(expression);
        if (expression is IdentifierExpressionSyntax or
            LiteralExpressionSyntax or
            ThisExpressionSyntax ||
            expression is PropertyAccessExpressionSyntax propertyAccess &&
                IsPureIifeArgument(propertyAccess.Expression) ||
            expression is ElementAccessExpressionSyntax elementAccess &&
                IsPureIifeArgument(elementAccess.Expression) &&
                IsPureIifeArgument(elementAccess.ArgumentExpression))
        {
            _diagnosticSuppressionDepth++;
            try
            {
                type = CheckExpression(expression);
                return true;
            }
            finally
            {
                _diagnosticSuppressionDepth--;
            }
        }

        type = null!;
        return false;
    }

    private static bool IsPureIifeArgument(ExpressionSyntax expression) =>
        UnwrapParentheses(expression) switch
        {
            IdentifierExpressionSyntax or LiteralExpressionSyntax or ThisExpressionSyntax => true,
            PropertyAccessExpressionSyntax propertyAccess => IsPureIifeArgument(propertyAccess.Expression),
            ElementAccessExpressionSyntax elementAccess =>
                IsPureIifeArgument(elementAccess.Expression) &&
                IsPureIifeArgument(elementAccess.ArgumentExpression),
            _ => false,
        };

    private static void SeedCapturedParameterNarrowings(
        FlowState outer,
        FlowState inner,
        IReadOnlyDictionary<string, ValueSymbol> innerScope,
        IEnumerable<ValueSymbol>? innerHoisted = null)
    {
        foreach (var pair in outer.Narrowed)
        {
            var symbol = pair.Key;
            if (symbol.VariableDeclaration is not null ||
                symbol.FunctionDeclaration is not null ||
                symbol.ClassDeclaration is not null ||
                symbol.EnumDeclaration is not null ||
                symbol.ExportExpressionDeclaration is not null ||
                symbol.DeclarationKind is not null)
            {
                continue;
            }

            if (innerScope.TryGetValue(symbol.Name, out var local) &&
                !ReferenceEquals(local, symbol))
            {
                continue;
            }

            if (innerHoisted is not null && innerHoisted.Any(candidate => candidate.Name == symbol.Name))
            {
                continue;
            }

            inner.Narrowed[symbol] = pair.Value;
        }
    }

    // ParameterType folds call-signature optionality into Type for optional/initialized
    // parameters. The parameter binding inside the function body must use the declared or
    // inferred parameter type instead. Mirrors removeOptionalityFromDeclaredType: an
    // initialized parameter drops undefined from its declared type when the initializer itself
    // cannot be undefined, while an explicit `| undefined` remains when the initializer can be
    // undefined. Signature ParameterTypes remain unchanged so callers can still omit the
    // argument.
    private TsType ResolveFunctionBodyParameterType(
        ParameterSyntax parameterSyntax,
        ParameterType parameter,
        ParameterType? contextualParameter,
        IReadOnlyDictionary<string, TsType> environment)
    {
        if (parameterSyntax.Initializer is null)
        {
            return parameter.Type;
        }

        if (parameterSyntax.Type is not null)
        {
            var declaredType = _resolver.ResolveType(parameterSyntax.Type, environment);
            if (declaredType is ErrorType)
            {
                return parameter.Type;
            }

            if (ContainsUndefinedInUnion(declaredType))
            {
                var initializerType = CheckParameterInitializerExpression(parameterSyntax.Initializer);
                if (!ContainsUndefinedInUnion(initializerType))
                {
                    return RemoveUndefinedType(declaredType);
                }
            }

            return declaredType;
        }

        if (contextualParameter is not null)
        {
            var contextualType = contextualParameter.Type;
            if (contextualParameter.IsOptional && !contextualParameter.IsRest)
            {
                var initializerType = CheckParameterInitializerExpression(parameterSyntax.Initializer);
                if (!ContainsUndefinedInUnion(initializerType))
                {
                    return RemoveUndefinedType(contextualType);
                }
            }

            return contextualType;
        }

        var inferredInitializerType = CheckParameterInitializerExpression(parameterSyntax.Initializer);
        return WidenInferredVariableType(parameterSyntax.Initializer, inferredInitializerType, isConst: false);
    }

    private TsType CheckParameterInitializerExpression(ExpressionSyntax initializer)
    {
        var previousFlow = _flow;
        _flow = previousFlow.Clone();
        try
        {
            return CheckExpression(initializer);
        }
        finally
        {
            _flow = previousFlow;
        }
    }

    private void BindParameterPattern(
        NameSyntax name,
        TsType type,
        Dictionary<string, ValueSymbol> scope,
        FlowState flow,
        bool isConst = true)
    {
        var group = name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax
            ? CreateDestructuredBindingGroup(type)
            : null;
        BindParameterPatternCore(name, type, scope, flow, isConst, group, propertyPath: null);
    }

    private void BindDeclaredBindingPattern(
        NameSyntax name,
        TsType type,
        Dictionary<string, ValueSymbol> scope,
        FlowState flow,
        bool isConst,
        VariableDeclarationSyntax declaration,
        SyntaxKind declarationKind)
    {
        var group = CreateDestructuredBindingGroup(type);
        BindParameterPatternCore(
            name,
            type,
            scope,
            flow,
            isConst,
            group,
            propertyPath: null,
            declaration,
            declarationKind);
    }

    private void BindParameterPatternCore(
        NameSyntax name,
        TsType type,
        Dictionary<string, ValueSymbol> scope,
        FlowState flow,
        bool isConst,
        DestructuredBindingGroup? group,
        string? propertyPath,
        VariableDeclarationSyntax? declaration = null,
        SyntaxKind? declarationKind = null)
    {
        if (name is ObjectBindingPatternSyntax objectPattern)
        {
            var keys = new ObjectDestructuringKey?[objectPattern.Elements.Count];
            var excludedKeys = new List<ObjectDestructuringKey>(objectPattern.Elements.Count);
            for (var index = 0; index < objectPattern.Elements.Count; index++)
            {
                var element = objectPattern.Elements[index];
                if (element.IsRest)
                {
                    continue;
                }

                var key = ResolveObjectDestructuringKey(element.PropertyName ?? element.Name);
                keys[index] = key;
                excludedKeys.Add(key);
            }

            for (var index = 0; index < objectPattern.Elements.Count; index++)
            {
                var element = objectPattern.Elements[index];
                TsType elementType;
                string? propertyName = null;
                if (element.IsRest)
                {
                    elementType = GetObjectRestType(type, excludedKeys);
                }
                else
                {
                    var key = keys[index]!.Value;
                    propertyName = key.PropertyName;
                    elementType = ResolveObjectBindingElementTypeForKey(type, key, reportErrors: true);
                }

                if (element.Initializer is not null)
                {
                    elementType = RemoveUndefinedType(elementType);
                }

                var isNestedPattern = element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax;
                BindParameterPatternCore(
                    element.Name,
                    elementType,
                    scope,
                    flow,
                    isConst,
                    isNestedPattern ? null : group,
                    isNestedPattern || propertyName is null
                        ? null
                        : AppendFlowPathProperty(propertyPath, propertyName),
                    declaration,
                    declarationKind);
            }

            return;
        }

        if (name is ArrayBindingPatternSyntax arrayPattern)
        {
            for (var index = 0; index < arrayPattern.Elements.Count; index++)
            {
                var element = arrayPattern.Elements[index];
                var elementType = ResolveArrayBindingElementType(type, index);
                if (element.Initializer is not null)
                {
                    elementType = RemoveUndefinedType(elementType);
                }

                var isNestedPattern = element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax;
                BindParameterPatternCore(
                    element.Name,
                    elementType,
                    scope,
                    flow,
                    isConst,
                    isNestedPattern ? null : group,
                    isNestedPattern ? null : AppendFlowPathProperty(propertyPath, index.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    declaration,
                    declarationKind);
            }

            return;
        }

        ValueSymbol simple;
        var hasExistingScopeSymbol = scope.TryGetValue(name.Value, out var existingScopeSymbol);
        if (declaration is not null &&
            hasExistingScopeSymbol &&
            existingScopeSymbol is not null &&
            ReferenceEquals(existingScopeSymbol.VariableDeclaration, declaration) &&
            existingScopeSymbol.Span == name.Span &&
            existingScopeSymbol.DeclarationKind == declarationKind)
        {
            simple = existingScopeSymbol;
            _predeclaredLexicalTypeResolvers.Remove(simple);
            simple.Type = type;
            simple.IsTypeResolved = true;
        }
        else if (declaration is not null &&
                 declarationKind == SyntaxKind.VarKeyword &&
                 hasExistingScopeSymbol &&
                 existingScopeSymbol is not null &&
                 existingScopeSymbol.DeclarationKind == SyntaxKind.VarKeyword &&
                 existingScopeSymbol.VariableDeclaration is not null &&
                 !ReferenceEquals(existingScopeSymbol.VariableDeclaration, declaration))
        {
            var primaryType = TypeRelations.Materialize(existingScopeSymbol.Type);
            var nextType = TypeRelations.Materialize(type);
            if (primaryType is not ErrorType &&
                nextType is not ErrorType &&
                !AreSecondaryDeclarationTypesIdentical(primaryType, nextType))
            {
                Report(
                    name.Span,
                    2403,
                    DiagnosticMessages.Format(2403, name.Value, primaryType.DisplayName, nextType.DisplayName));
            }

            simple = existingScopeSymbol;
        }
        else
        {
            simple = new ValueSymbol(name.Value, name.Span)
            {
                Type = type,
                IsTypeResolved = true,
                IsConst = isConst,
                DeclarationKind = declarationKind,
                VariableDeclaration = declaration,
            };
            scope[name.Value] = simple;
        }

        flow.Assigned[simple] = true;
        if (propertyPath is not null)
        {
            RegisterDestructuredBindingAlias(group, simple, propertyPath, isConst);
        }
    }

    private TsType ResolveObjectBindingElementType(TsType rawType, string propertyName) =>
        RecordAndResolveObjectBindingElementType(rawType, propertyName);

    private TsType ResolveObjectBindingElementTypeCore(
        TsType type,
        string propertyName,
        bool missingAsUndefined)
    {
        type = TypeRelations.Materialize(type);
        if (type is UnionType union)
        {
            var parts = union.Types
                .Select(member => ResolveObjectBindingElementTypeCore(TypeRelations.Materialize(member), propertyName, missingAsUndefined: true))
                .Where(static part => part is not PrimitiveType { IsNever: true })
                .ToArray();
            return parts.Length == 0
                ? PrimitiveType.Never
                : parts.Length == 1 ? parts[0] : new UnionType(parts);
        }

        if (type is TypeParameterType { Constraint: not null } parameter)
        {
            return ResolveObjectBindingElementTypeCore(parameter.Constraint, propertyName, missingAsUndefined);
        }

        if (type is MappedType mappedType &&
            TryGetExplicitObjectBindingProperty(mappedType, propertyName, out var mappedPropertyType))
        {
            return mappedPropertyType;
        }

        // Provenance: internal/checker/checker.go createUnionOrIntersectionProperty.
        // An intersection exposes a synthetic property when any constituent supplies an
        // explicit property; index signatures are considered only when no constituent does.
        // In particular, `mapped & { [k: string]: unknown }` must not let the index signature
        // erase the mapped property while destructuring.
        if (type is IntersectionType intersection)
        {
            var explicitParts = new List<TsType>();
            foreach (var member in intersection.Types)
            {
                if (TryGetExplicitObjectBindingProperty(member, propertyName, out var part))
                {
                    explicitParts.Add(TypeRelations.Materialize(part));
                }
            }

            if (explicitParts.Count > 0)
            {
                return explicitParts.Count == 1 ? explicitParts[0] : IntersectionType.CreateNormalized(explicitParts);
            }

            var indexParts = new List<TsType>();
            foreach (var member in intersection.Types)
            {
                if (TypeRelations.Materialize(member) is ObjectType memberObject &&
                    memberObject.GetIndexValueType(PrimitiveType.String) is { } memberIndex)
                {
                    indexParts.Add(memberIndex);
                }
            }

            if (indexParts.Count > 0)
            {
                return indexParts.Count == 1 ? indexParts[0] : new IntersectionType(indexParts);
            }
        }

        if (type is ObjectType objectType)
        {
            var property = objectType.GetProperty(propertyName);
            if (property is not null)
            {
                var propertyType = TypeRelations.Materialize(property.Type);
                return property.IsOptional && StrictNullChecks
                    ? new UnionType([propertyType, PrimitiveType.Undefined])
                    : propertyType;
            }

            if (objectType.GetIndexValueType(PrimitiveType.String) is { } indexValueType)
            {
                return indexValueType;
            }
        }

        if (type is PrimitiveType { DisplayName: "null" or "undefined" })
        {
            return PrimitiveType.Undefined;
        }

        return missingAsUndefined ? PrimitiveType.Undefined : PrimitiveType.Any;
    }

    private bool TryGetExplicitObjectBindingProperty(TsType rawType, string propertyName, out TsType propertyType)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case ObjectType objectType:
                var property = objectType.GetProperty(propertyName);
                if (property is not null)
                {
                    var explicitPropertyType = TypeRelations.Materialize(property.Type);
                    propertyType = property.IsOptional && StrictNullChecks
                        ? new UnionType([explicitPropertyType, PrimitiveType.Undefined])
                        : explicitPropertyType;
                    return true;
                }

                break;
            case MappedType mappedType when TypeOperations.TryResolveMappedProperty(
                mappedType,
                propertyName,
                out var mappedProperty):
                var mappedPropertyType = TypeRelations.Materialize(mappedProperty.Type);
                propertyType = mappedProperty.IsOptional && StrictNullChecks
                    ? new UnionType([mappedPropertyType, PrimitiveType.Undefined])
                    : mappedPropertyType;
                return true;
            case TypeParameterType { Constraint: not null } parameter:
                return TryGetExplicitObjectBindingProperty(parameter.Constraint, propertyName, out propertyType);
            case IntersectionType intersection:
                var parts = new List<TsType>();
                foreach (var member in intersection.Types)
                {
                    if (TryGetExplicitObjectBindingProperty(member, propertyName, out var part))
                    {
                        parts.Add(part);
                    }
                }

                if (parts.Count > 0)
                {
                    propertyType = parts.Count == 1 ? parts[0] : IntersectionType.CreateNormalized(parts);
                    return true;
                }

                break;
        }

        propertyType = PrimitiveType.Any;
        return false;
    }

    private TsType ResolveArrayBindingElementType(TsType rawType, int index) =>
        ResolveArrayBindingElementTypeCore(TypeRelations.Materialize(rawType), index, missingAsUndefined: false);

    private TsType ResolveArrayBindingElementTypeCore(
        TsType type,
        int index,
        bool missingAsUndefined)
    {
        type = TypeRelations.Materialize(type);
        if (type is UnionType union)
        {
            var parts = union.Types
                .Select(member => ResolveArrayBindingElementTypeCore(TypeRelations.Materialize(member), index, missingAsUndefined: true))
                .Where(static part => part is not PrimitiveType { IsNever: true })
                .ToArray();
            return parts.Length == 0
                ? PrimitiveType.Never
                : parts.Length == 1 ? parts[0] : new UnionType(parts);
        }

        if (type is TypeParameterType { Constraint: not null } parameter)
        {
            return ResolveArrayBindingElementTypeCore(parameter.Constraint, index, missingAsUndefined);
        }

        if (type is ArrayType array)
        {
            return array.ElementType;
        }

        if (type is TupleType tuple && tuple.ElementTypes.Count > 0)
        {
            if (index < tuple.ElementTypes.Count)
            {
                var element = tuple.ElementTypes[index];
                return tuple.IsRestElement(index) &&
                    TryGetIterableElementType(element, out var projectedRestElement)
                    ? projectedRestElement
                    : element;
            }

            var lastIndex = tuple.ElementTypes.Count - 1;
            var last = tuple.ElementTypes[^1];
            if (tuple.IsRestElement(lastIndex) &&
                TryGetIterableElementType(last, out var projectedTrailingRestElement))
            {
                return projectedTrailingRestElement;
            }

            return last is ArrayType rest ? rest.ElementType : last;
        }

        if (type is PrimitiveType { DisplayName: "null" or "undefined" })
        {
            return PrimitiveType.Undefined;
        }

        return missingAsUndefined ? PrimitiveType.Undefined : PrimitiveType.Any;
    }

    private TsType CheckAssertion(AsExpressionSyntax assertion, TsType? contextualType = null)
    {
        if (IsConstAssertion(assertion))
        {
            // Provenance: pinned typescript-go 89d5d5b internal/checker/checker.go
            // checkAssertion and isConstContext. The operand is checked in a const
            // context so object/array literals preserve regular literal members and
            // readonly object properties instead of widening them at mutable locations.
            return CheckExpression(
                UnwrapParentheses(assertion.Expression),
                contextualType: null,
                inConstContext: true);
        }

        var targetType = _resolver.ResolveType(assertion.Type, CurrentTypeEnvironment);
        if (assertion.Kind == SyntaxKind.SatisfiesExpression)
        {
            if (assertion.Expression is ObjectLiteralExpressionSyntax literal && TypeRelations.Materialize(targetType) is ObjectType targetObject)
            {
                RegisterContextualExpressionTypes(literal, targetObject);
                var result = CheckObjectLiteralWithContext(literal, targetObject);
                if (result.HadError)
                {
                    return result.Type;
                }

                if (!TypeRelations.IsAssignableTo(result.Type, targetObject))
                {
                    ReportRelationFailure(result.Type, targetObject, GetKeywordSpan(assertion.Span, "satisfies"), 1360, usePreferredCode: false);
                }

                return result.Type;
            }

            var sourceType = CheckExpression(assertion.Expression);
            if (!TypeRelations.IsAssignableTo(sourceType, targetType))
            {
                ReportRelationFailure(sourceType, targetType, GetKeywordSpan(assertion.Span, "satisfies"), 1360, usePreferredCode: false);
            }

            return sourceType;
        }

        var assertionSource = UnwrapParentheses(assertion.Expression);
        var asSourceType = assertionSource is ArrowFunctionSyntax or FunctionExpressionSyntax
            ? CheckExpressionWithContextPropagated(assertion.Expression, ResolveAssertionContextType(targetType)).Type
            : CheckExpression(assertion.Expression);
        CheckAssertionCompatibility(asSourceType, targetType, assertion.Span);
        return targetType;
    }

    private static bool IsConstAssertion(AsExpressionSyntax assertion) =>
        assertion.Type is TypeReferenceSyntax { TypeName.Value: "const" } ||
        assertion.Type.Text.Trim() == "const";

    private TsType ResolveAssertionContextType(TsType targetType)
    {
        var materialized = TypeRelations.Materialize(targetType);
        TsType? indexedObject = null;
        TsType? indexedKey = null;
        if (materialized is IndexedAccessType indexedAccess)
        {
            indexedObject = indexedAccess.ObjectType;
            indexedKey = indexedAccess.IndexType;
        }
        else if (materialized is IntersectionAwareIndexedAccess intersectionAware)
        {
            indexedObject = intersectionAware.ObjectType;
            indexedKey = intersectionAware.IndexType;
        }

        if (indexedObject is null ||
            indexedKey is null ||
            !TypeOperations.TryGetLiteralKey(TypeRelations.Materialize(indexedKey), out var propertyName))
        {
            return materialized;
        }

        var objectType = TypeRelations.Materialize(indexedObject);
        if (objectType is ConstructorType { Name: { } constructorName } &&
            TryLookupValueIncludingGlobals(constructorName, out var constructorValue) &&
            constructorValue.DeclarationTypeSymbol is ClassSymbol classSymbol)
        {
            var environment = classSymbol.Declaration.TypeParameters.Count == 0
                ? EmptyTypeEnvironment
                : _resolver.CreateTypeArgumentMap(classSymbol.Declaration.TypeParameters);
            var staticProperty = ResolveClassStaticProperties(classSymbol.Declaration, environment)
                .FirstOrDefault(property => property.Name == propertyName);
            if (staticProperty is not null)
            {
                return TypeRelations.Materialize(staticProperty.Type);
            }
        }

        return materialized;
    }

    private TsType CheckTypeAssertion(TypeAssertionExpressionSyntax assertion)
    {
        var sourceType = CheckExpression(assertion.Expression);
        var targetType = _resolver.ResolveType(assertion.Type, CurrentTypeEnvironment);
        CheckAssertionCompatibility(sourceType, targetType, assertion.Span);
        return targetType;
    }

    private void CheckAssertionCompatibility(TsType sourceType, TsType targetType, TextSpan span)
    {
        if (TypesOverlapForAssertion(sourceType, targetType))
        {
            return;
        }

        var message = DiagnosticMessages.Format(2352, sourceType.DisplayName, targetType.DisplayName);
        if (TypeRelations.Materialize(targetType) is TypeParameterType { ActualConstraint: not null } &&
            !TypeRelations.TryCheckAssignable(sourceType, targetType, out var relationFailure) &&
            relationFailure.Chain.Count > 0)
        {
            message += "\n" + string.Join("\n", relationFailure.Chain);
        }

        Report(span, 2352, message);
    }

    private static bool TypesOverlapForAssertion(TsType rawSource, TsType rawTarget)
    {
        var source = TypeRelations.Materialize(rawSource);
        var target = TypeRelations.Materialize(rawTarget);
        if (source.IsAny || target.IsAny || source is ErrorType || target is ErrorType ||
            source is PrimitiveType { DisplayName: "unknown" } || target is PrimitiveType { DisplayName: "unknown" } ||
            source is DeferredType || target is DeferredType)
        {
            return true;
        }

        if (source is UnionType sourceUnion)
        {
            return sourceUnion.Types.Any(member => TypesOverlapForAssertion(member, target));
        }

        if (target is UnionType targetUnion)
        {
            return targetUnion.Types.Any(member => TypesOverlapForAssertion(source, member));
        }

        // Provenance: upstream isTypeComparableTo uses the comparable relation, where
        // never is comparable to every type in both directions. Only null/undefined
        // themselves are restricted to matching display names.
        if (source.IsNever || target.IsNever)
        {
            return true;
        }

        if (source is PrimitiveType { DisplayName: "null" or "undefined" } ||
            target is PrimitiveType { DisplayName: "null" or "undefined" })
        {
            if (source.DisplayName == target.DisplayName)
            {
                return true;
            }

            if (source is TypeParameterType sourceParameter)
            {
                return sourceParameter.ActualConstraint is null ||
                    AssertionComparableToConstraint(target, sourceParameter.ActualConstraint);
            }

            if (target is TypeParameterType targetParameter)
            {
                return targetParameter.ActualConstraint is null ||
                    AssertionComparableToConstraint(source, targetParameter.ActualConstraint);
            }

            return false;
        }

        if (TypeRelations.IsAssignableTo(source, target) || TypeRelations.IsAssignableTo(target, source))
        {
            return true;
        }

        if (target is TypeParameterType { ActualConstraint: { } targetConstraint })
        {
            targetConstraint = TypeRelations.Materialize(targetConstraint);
            return AssertionComparableToConstraint(source, targetConstraint);
        }

        if (source is TypeParameterType { ActualConstraint: { } sourceConstraint })
        {
            sourceConstraint = TypeRelations.Materialize(sourceConstraint);
            return AssertionComparableToConstraint(target, sourceConstraint);
        }

        return TypeRelations.AreComparable(source, target);
    }

    private static bool AssertionComparableToConstraint(TsType source, TsType rawConstraint)
    {
        var constraint = TypeRelations.Materialize(rawConstraint);
        if (constraint is UnionType union)
        {
            return union.Types.Any(member => AssertionComparableToConstraint(source, member));
        }

        if (constraint is IntersectionType intersection)
        {
            return intersection.Types.Any(member => AssertionComparableToConstraint(source, member));
        }

        return TypeRelations.IsAssignableTo(source, constraint) &&
               (constraint is PrimitiveType || TypeRelations.IsAssignableTo(constraint, source));
    }

    private TsType CheckClassExpression(ClassExpressionSyntax expression)
    {
        CheckClassHeritageExpressions(expression.HeritageClauses);
        if (_diagnosticSuppressionDepth == 0)
        {
            CheckClassMemberComputedPropertyNames(expression.Members);
        }

        CheckClassDecorators(expression.Decorators, isClassExpression: true);
        CheckLegacyClassMemberDecorators(expression.Members, expression.TypeParameters);
        if (_diagnosticSuppressionDepth == 0 && _checkedClassExpressionSuperCalls.Add(expression))
        {
            CheckDerivedClassConstructorSuperCalls(expression.HeritageClauses, expression.Members);
        }

        var constructor = _resolver.ResolveClassExpressionConstructor(expression, CurrentTypeEnvironment);
        CheckClassExpressionMethodBodies(expression, constructor);
        if ((expression.Modifiers & SyntaxModifiers.Abstract) != 0)
        {
            ClassConstructSignatureMetadataStore.MarkAbstract(constructor);
        }

        return constructor;
    }

    private void CheckLegacyClassMemberDecorators(
        IReadOnlyList<ClassElementSyntax> members,
        IReadOnlyList<TypeParameterSyntax> typeParameters)
    {
        var pushedTypeEnvironment = typeParameters.Count > 0;
        if (pushedTypeEnvironment)
        {
            _typeEnvironments.Push(
                _resolver.CreateTypeArgumentMap(typeParameters, CurrentTypeEnvironment));
        }

        try
        {
            if (Options?.EffectiveExperimentalDecorators != true)
            {
                CheckStandardClassMemberDecorators(members);
                CheckStandardParameterDecorators(members);
                return;
            }

            foreach (var member in members)
            {
                if (member.HasDecorators && HasPrivateIdentifierName(member))
                {
                    // Mirrors NodeCanBeDecorated for legacy decorators: private identifiers
                    // cannot be decorated. Grammar checking returns before signature checking.
                    Report(member.Decorators[0].Span, 1206, DiagnosticMessages.Format(1206));
                    continue;
                }

                if (member is PropertyDeclarationSyntax property)
                {
                    var runtimeArguments = (property.Modifiers & SyntaxModifiers.Accessor) != 0 ? 3 : 2;
                    foreach (var decorator in property.Decorators)
                    {
                        CheckLegacyPropertyDecorator(decorator, runtimeArguments);
                    }
                }
                else if (member is MethodDeclarationSyntax or GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax)
                {
                    foreach (var decorator in member.Decorators)
                    {
                        CheckLegacyMethodDecorator(decorator);
                    }
                }
            }
        }
        finally
        {
            if (pushedTypeEnvironment)
            {
                _typeEnvironments.Pop();
            }
        }
    }

    private static bool HasPrivateIdentifierName(ClassElementSyntax member)
    {
        NameSyntax? name = member switch
        {
            PropertyDeclarationSyntax property => property.Name,
            MethodDeclarationSyntax method => method.Name,
            GetAccessorDeclarationSyntax getter => getter.Name,
            SetAccessorDeclarationSyntax setter => setter.Name,
            _ => null,
        };
        return name is LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier };
    }

    private void CheckLegacyPropertyDecorator(DecoratorSyntax decorator, int runtimeArguments)
    {
        // Mirrors the pinned checker's legacy decorator arity resolution
        // (getArgumentArityError / isPotentiallyUncalledDecorator).
        var decoratorType = TypeRelations.Materialize(CheckDecoratorExpressionWithOuterFlow(decorator.Expression));
        IReadOnlyList<FunctionType> signatures = decoratorType switch
        {
            FunctionType function => [function],
            ObjectType { CallSignatures.Count: > 0 } callable => callable.CallSignatures,
            _ => [],
        };
        if (signatures.Count == 0 ||
            signatures.Any(signature => DecoratorAcceptsArguments(signature, runtimeArguments)))
        {
            return;
        }

        if (decorator.Expression is not ParenthesizedExpressionSyntax &&
            signatures.All(signature => IsPotentiallyUncalledDecorator(signature, runtimeArguments)))
        {
            Report(
                decorator.Span,
                1329,
                DiagnosticMessages.Format(1329, decorator.Expression.Text));
            return;
        }

        var arities = signatures.Select(GetDecoratorArity).ToArray();
        var minCount = arities.Min(static arity => arity.Minimum);
        var maxCount = arities.Max(static arity => arity.Maximum);
        var hasRest = arities.Any(static arity => arity.HasRest);
        if (minCount < runtimeArguments && runtimeArguments < maxCount)
        {
            var maxBelow = arities
                .Where(arity => arity.Minimum < runtimeArguments)
                .Select(static arity => arity.Minimum)
                .DefaultIfEmpty(int.MinValue)
                .Max();
            var minAbove = arities
                .Where(arity => runtimeArguments < arity.Maximum)
                .Select(static arity => arity.Maximum)
                .DefaultIfEmpty(int.MaxValue)
                .Min();
            Report(
                decorator.Span,
                1240,
                DiagnosticMessages.Format(1240) + "\n  " +
                DiagnosticMessages.Format(2575, runtimeArguments, maxBelow, minAbove));
            return;
        }

        var expected = hasRest
            ? minCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : minCount == maxCount
                ? minCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{minCount.ToString(System.Globalization.CultureInfo.InvariantCulture)}-{maxCount.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        var chainCode = hasRest ? 1279 : 1278;
        var span = maxCount < runtimeArguments ? decorator.Expression.Span : decorator.Span;
        Report(
            span,
            1240,
            DiagnosticMessages.Format(1240) + "\n  " +
            DiagnosticMessages.Format(chainCode, expected, runtimeArguments));
    }

    private static bool DecoratorAcceptsArguments(FunctionType signature, int runtimeArguments)
    {
        var arity = GetDecoratorArity(signature);
        return runtimeArguments >= arity.Minimum &&
            (arity.HasRest || runtimeArguments <= arity.Maximum);
    }

    private static bool IsPotentiallyUncalledDecorator(FunctionType signature, int runtimeArguments)
    {
        var arity = GetDecoratorArity(signature);
        return arity.Minimum == 0 && !arity.HasRest && arity.Maximum < runtimeArguments;
    }

    private static (int Minimum, int Maximum, bool HasRest) GetDecoratorArity(FunctionType signature)
    {
        var parameters = signature.Parameters
            .Where(static parameter => parameter.Name != "this")
            .ToArray();
        var hasRest = parameters.Any(static parameter => parameter.IsRest);
        var minimum = parameters.Count(static parameter => !parameter.IsRest && !parameter.IsOptional);
        return (minimum, parameters.Length, hasRest);
    }

    private TsType CheckTemplateExpression(TemplateExpressionSyntax expression, TsType? contextualType)
    {
        var spanTypes = new TsType[expression.Spans.Count];
        for (var i = 0; i < expression.Spans.Count; i++)
        {
            spanTypes[i] = CheckExpression(expression.Spans[i].Expression);
        }

        if (TryEvaluateTemplateExpressionConstant(expression, out var evaluated))
        {
            return new LiteralType(
                new ExpressionSyntaxValue(JsStringCodec.Quote(evaluated)),
                PrimitiveType.String,
                isFresh: true);
        }

        // Provenance: pinned typescript-go internal/checker/checker.go checkTemplateExpression.
        // A template expression in a string-literal/template-literal context yields a template
        // literal type; this allows expressions such as `${side}-start` to satisfy a contextual
        // Placement union instead of widening to plain string.
        if (contextualType is not null && IsTemplateLiteralContextualType(contextualType))
        {
            var texts = new string[expression.Spans.Count + 1];
            texts[0] = TemplateLiteralFormatting.DecodeTemplateText(expression.Head.RawText);
            for (var i = 0; i < expression.Spans.Count; i++)
            {
                texts[i + 1] = TemplateLiteralFormatting.DecodeTemplateText(expression.Spans[i].Literal.RawText);
            }

            return TemplateLiteralTypes.Create(texts, spanTypes);
        }

        return PrimitiveType.String;
    }

    private static bool IsTemplateLiteralContextualType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            LiteralType { BaseType.DisplayName: "string" } => true,
            TemplateLiteralType => true,
            UnionType union => union.Types.Any(IsTemplateLiteralContextualType),
            TypeParameterType { Constraint: { } constraint } => IsTemplateLiteralContextualType(constraint),
            IntersectionType intersection => intersection.Types.Any(IsTemplateLiteralContextualType),
            _ => false,
        };
    }

    private bool TryEvaluateTemplateExpressionConstant(TemplateExpressionSyntax expression, out string value) =>
        TryEvaluateTemplateConstantText(expression, null, 0, out value);

    private bool TryEvaluateTemplateConstantText(
        TemplateExpressionSyntax template,
        HashSet<ValueSymbol>? activeVariables,
        int depth,
        out string value)
    {
        if (depth > 64)
        {
            value = string.Empty;
            return false;
        }

        var builder = new System.Text.StringBuilder();
        builder.Append(TemplateLiteralFormatting.DecodeTemplateText(template.Head.RawText));
        foreach (var span in template.Spans)
        {
            if (!TryEvaluateTemplateConstant(span.Expression, activeVariables, depth + 1, out var substitution) ||
                !substitution.IsKnown)
            {
                value = string.Empty;
                return false;
            }

            builder.Append(substitution.IsString
                ? substitution.Text
                : FormatTemplateConstantNumber(substitution.Number));
            builder.Append(TemplateLiteralFormatting.DecodeTemplateText(span.Literal.RawText));
        }

        value = builder.ToString();
        return true;
    }

    private bool TryEvaluateTemplateConstant(
        ExpressionSyntax expression,
        HashSet<ValueSymbol>? activeVariables,
        int depth,
        out CheckerEnumValue value)
    {
        value = CheckerEnumValue.Unknown;
        if (depth > 64)
        {
            return false;
        }

        expression = UnwrapParentheses(expression);
        switch (expression)
        {
            case LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            } literal:
                value = CheckerEnumValue.FromString(literal.CookedValue);
                return true;
            case LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } literal:
                if (TryParseEnumNumber(literal.Text, out var number))
                {
                    value = CheckerEnumValue.FromNumber(number);
                    return true;
                }

                return false;
            case TemplateExpressionSyntax template:
                if (TryEvaluateTemplateConstantText(template, activeVariables, depth + 1, out var templateText))
                {
                    value = CheckerEnumValue.FromString(templateText);
                    return true;
                }

                return false;
            case PrefixUnaryExpressionSyntax prefix:
                if (TryEvaluateTemplateConstant(prefix.Operand, activeVariables, depth + 1, out var operand) &&
                    operand.IsNumber)
                {
                    switch (prefix.OperatorToken)
                    {
                        case SyntaxKind.PlusToken:
                            value = operand;
                            return true;
                        case SyntaxKind.MinusToken:
                            value = CheckerEnumValue.FromNumber(-operand.Number);
                            return true;
                        case SyntaxKind.TildeToken:
                            value = CheckerEnumValue.FromNumber(~ToEnumInt32(operand.Number));
                            return true;
                    }
                }

                return false;
            case BinaryExpressionSyntax binary:
                return TryEvaluateTemplateConstantBinary(binary, activeVariables, depth, out value);
            case IdentifierExpressionSyntax identifier:
                if (identifier.Value is "Infinity" or "NaN" &&
                    IsUnshadowedGlobalNumberConstant(identifier.Value))
                {
                    value = CheckerEnumValue.FromNumber(
                        identifier.Value == "NaN" ? double.NaN : double.PositiveInfinity);
                    return true;
                }

                return TryEvaluateTemplateConstantVariable(identifier, activeVariables, depth, out value);
            case PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax:
                return TryEvaluateTemplateEnumMember(expression, out value);
            default:
                return false;
        }
    }

    private bool TryEvaluateTemplateConstantVariable(
        IdentifierExpressionSyntax identifier,
        HashSet<ValueSymbol>? activeVariables,
        int depth,
        out CheckerEnumValue value)
    {
        value = CheckerEnumValue.Unknown;
        if (!TryLookupValueIncludingGlobals(identifier.Value, out var symbol) ||
            !symbol.IsConst ||
            symbol.VariableDeclaration is not { Type: null, Initializer: { } initializer } declaration ||
            !ReferenceEquals(declaration.Source, identifier.Source) ||
            declaration.Span.Start >= identifier.Span.Start)
        {
            return false;
        }

        activeVariables ??= new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance);
        if (!activeVariables.Add(symbol))
        {
            return false;
        }

        try
        {
            return TryEvaluateTemplateConstant(initializer, activeVariables, depth + 1, out value);
        }
        finally
        {
            activeVariables.Remove(symbol);
        }
    }

    private bool TryEvaluateTemplateConstantBinary(
        BinaryExpressionSyntax binary,
        HashSet<ValueSymbol>? activeVariables,
        int depth,
        out CheckerEnumValue value)
    {
        value = CheckerEnumValue.Unknown;
        if (!TryEvaluateTemplateConstant(binary.Left, activeVariables, depth + 1, out var left) ||
            !TryEvaluateTemplateConstant(binary.Right, activeVariables, depth + 1, out var right) ||
            !left.IsKnown ||
            !right.IsKnown)
        {
            return false;
        }

        if (left.IsString || right.IsString)
        {
            if (binary.OperatorToken != SyntaxKind.PlusToken)
            {
                return false;
            }

            var leftText = left.IsString ? left.Text : FormatTemplateConstantNumber(left.Number);
            var rightText = right.IsString ? right.Text : FormatTemplateConstantNumber(right.Number);
            value = CheckerEnumValue.FromString(leftText + rightText);
            return true;
        }

        if (!left.IsNumber || !right.IsNumber)
        {
            return false;
        }

        double result;
        switch (binary.OperatorToken)
        {
            case SyntaxKind.PlusToken:
                result = left.Number + right.Number;
                break;
            case SyntaxKind.MinusToken:
                result = left.Number - right.Number;
                break;
            case SyntaxKind.AsteriskToken:
                result = left.Number * right.Number;
                break;
            case SyntaxKind.AsteriskAsteriskToken:
                result = Math.Pow(left.Number, right.Number);
                break;
            case SyntaxKind.SlashToken:
                result = left.Number / right.Number;
                break;
            case SyntaxKind.PercentToken:
                result = left.Number % right.Number;
                break;
            case SyntaxKind.LessThanLessThanToken:
                result = ToEnumInt32(left.Number) << (int)(ToEnumUInt32(right.Number) & 31);
                break;
            case SyntaxKind.GreaterThanGreaterThanToken:
                result = ToEnumInt32(left.Number) >> (int)(ToEnumUInt32(right.Number) & 31);
                break;
            case SyntaxKind.GreaterThanGreaterThanGreaterThanToken:
                result = (uint)ToEnumInt32(left.Number) >> (int)(ToEnumUInt32(right.Number) & 31);
                break;
            case SyntaxKind.AmpersandToken:
                result = ToEnumInt32(left.Number) & ToEnumInt32(right.Number);
                break;
            case SyntaxKind.BarToken:
                result = ToEnumInt32(left.Number) | ToEnumInt32(right.Number);
                break;
            case SyntaxKind.CaretToken:
                result = ToEnumInt32(left.Number) ^ ToEnumInt32(right.Number);
                break;
            default:
                return false;
        }

        value = CheckerEnumValue.FromNumber(result);
        return true;
    }

    private bool TryEvaluateTemplateEnumMember(ExpressionSyntax expression, out CheckerEnumValue value)
    {
        value = CheckerEnumValue.Unknown;
        string memberName;
        ExpressionSyntax receiver;
        switch (expression)
        {
            case PropertyAccessExpressionSyntax property:
                memberName = property.Name.Value;
                receiver = UnwrapParentheses(property.Expression);
                break;
            case ElementAccessExpressionSyntax element when
                UnwrapParentheses(element.ArgumentExpression) is LiteralExpressionSyntax
                {
                    Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
                } argument:
                memberName = argument.CookedValue;
                receiver = UnwrapParentheses(element.Expression);
                break;
            default:
                return false;
        }

        if (receiver is not IdentifierExpressionSyntax identifier ||
            !TryLookupValueIncludingGlobals(identifier.Value, out var rootSymbol) ||
            rootSymbol.DeclarationTypeSymbol is not EnumSymbol enumSymbol ||
            enumSymbol.Declaration.Span.Start >= expression.Span.Start)
        {
            return false;
        }

        var group = GetOrCreateTemplateEnumEvaluationGroup(enumSymbol);
        if (group is null ||
            !group.MembersByName.TryGetValue(memberName, out var declaringDeclaration))
        {
            return false;
        }

        var declaringMember = declaringDeclaration.Members
            .FirstOrDefault(member => string.Equals(GetEnumMemberName(member.Name), memberName, StringComparison.Ordinal));
        if (declaringMember is null || declaringMember.Span.Start >= expression.Span.Start)
        {
            return false;
        }

        var values = EnsureEnumDeclarationValues(group, declaringDeclaration);
        if (values.TryGetValue(memberName, out var memberValue) && memberValue.IsKnown)
        {
            value = memberValue;
            return true;
        }

        return false;
    }

    private EnumEvaluationGroup? GetOrCreateTemplateEnumEvaluationGroup(EnumSymbol symbol)
    {
        var declarations = symbol.AllDeclarations
            .Where(declaration => ReferenceEquals(declaration.Source, _sourceFile.Source))
            .ToArray();
        if (declarations.Length == 0)
        {
            return null;
        }

        if (_enumEvaluationGroups.TryGetValue(declarations[0], out var existing))
        {
            return existing;
        }

        var group = new EnumEvaluationGroup(declarations);
        foreach (var declaration in declarations)
        {
            _enumEvaluationGroups[declaration] = group;
            foreach (var member in declaration.Members)
            {
                group.MembersByName.TryAdd(GetEnumMemberName(member.Name), declaration);
            }
        }

        return group;
    }

    private static string FormatTemplateConstantNumber(double value) =>
        TemplateLiteralFormatting.FormatNumberLiteral(
            value.ToString("R", System.Globalization.CultureInfo.InvariantCulture));

    private bool TryLookupValue(string name, out ValueSymbol symbol)
    {
        foreach (var scope in _localScopes)
        {
            if (scope.TryGetValue(name, out symbol!))
            {
                return true;
            }
        }

        return _values.TryGetValue(name, out symbol!);
    }

    private bool TryLookupValueIncludingGlobals(string name, out ValueSymbol symbol)
    {
        if (TryLookupValue(name, out symbol))
        {
            return true;
        }

        if (_libraries is not null && _libraries.TryGetValue(name, out symbol!))
        {
            if (TryLookupProgramGlobalValue(name, out var augmentedGlobal) &&
                !ReferenceEquals(symbol, augmentedGlobal))
            {
                var scope = GetProgramGlobalScope();
                if (!scope.MergedValues.TryGetValue(name, out var merged))
                {
                    var programSignatures = CollectGlobalCallSignatures(augmentedGlobal.Type);
                    var librarySignatures = CollectGlobalCallSignatures(symbol.Type);
                    if (programSignatures.Count > 0)
                    {
                        var signatures = programSignatures.Concat(librarySignatures).ToArray();
                        merged = new ValueSymbol(name, augmentedGlobal.Span)
                        {
                            Type = new ObjectType(name, callSignatures: signatures),
                            IsTypeResolved = true,
                        };
                        scope.MergedValues[name] = merged;
                    }
                    else if (symbol.Type is ModuleNamespaceType || augmentedGlobal.Type is ModuleNamespaceType)
                    {
                        merged = new ValueSymbol(name, augmentedGlobal.Span)
                        {
                            Type = new IntersectionType([symbol.Type, augmentedGlobal.Type]),
                            IsTypeResolved = true,
                        };
                        scope.MergedValues[name] = merged;
                    }
                }

                if (merged is not null)
                {
                    symbol = merged;
                }
            }

            return true;
        }

        if (TryLookupProgramGlobalValue(name, out var programGlobal))
        {
            symbol = programGlobal;
            return true;
        }

        symbol = null!;
        return false;
    }

    private bool TryLookupTypeIncludingGlobals(string name, out TypeSymbol symbol)
    {
        if (LookupLocalType(name) is { } localType)
        {
            symbol = localType;
            return true;
        }

        if (_types.TryGetValue(name, out symbol!))
        {
            return true;
        }

        if (_libraries is not null && _libraries.TryGetType(name, out symbol!))
        {
            return true;
        }

        if (_linkContext is not null && GetProgramGlobalScope().Types.TryGetValue(name, out symbol!))
        {
            return true;
        }

        symbol = null!;
        return false;
    }

    private static List<FunctionType> CollectGlobalCallSignatures(TsType rawType)
    {
        var result = new List<FunctionType>();
        Collect(TypeRelations.Materialize(rawType), result, depth: 0);
        return result;

        static void Collect(TsType type, List<FunctionType> signatures, int depth)
        {
            if (depth > 8)
            {
                return;
            }

            switch (type)
            {
                case FunctionType function:
                    signatures.Add(function);
                    break;
                case ObjectType { CallSignatures.Count: > 0 } callable:
                    signatures.AddRange(callable.CallSignatures);
                    break;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        Collect(TypeRelations.Materialize(member), signatures, depth + 1);
                    }

                    break;
            }
        }
    }

    private sealed class ProgramGlobalScope
    {
        public bool Initialized { get; set; }

        public Dictionary<string, TypeSymbol> Types { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, ValueSymbol> Values { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, ValueSymbol> MergedValues { get; } = new(StringComparer.Ordinal);
    }

    private sealed class ProgramDiagnosticState
    {
        public bool HasBlockingSyntaxErrors { get; init; }
    }

    private static ProgramDiagnosticState GetProgramDiagnosticState(ModuleLinkContext linkContext)
    {
        // Checker construction in ModuleLinkContext.BindModules happens after parsing every
        // module and before binding adds any diagnostics. Capture the program-wide syntax
        // state at that point so later binder, module-resolution, and declaration diagnostics
        // cannot be mistaken for parser errors.
        return ProgramDiagnosticStates.GetValue(linkContext, static context =>
        {
            var hasBlockingSyntaxErrors = false;
            foreach (var module in context.Modules)
            {
                if (module.Diagnostics.Diagnostics.Any(IsBlockingSyntaxDiagnostic))
                {
                    hasBlockingSyntaxErrors = true;
                    break;
                }
            }

            return new ProgramDiagnosticState { HasBlockingSyntaxErrors = hasBlockingSyntaxErrors };
        });
    }

    private static bool IsBlockingSyntaxDiagnostic(Diagnostic diagnostic) =>
        diagnostic.Severity == DiagnosticSeverity.Error &&
        // Matches Compilation's syntax-error module gate: these grammar diagnostics are
        // emitted by the TypeScriptCS parser but reported by the pinned checker, which still
        // runs semantic checks after them. Triple-slash reference diagnostics are program
        // diagnostics that Compilation reports before binding and also leaves checkable.
        diagnostic.Code is not (1071 or 1319 or 2404 or 2483 or 1453 or 2688 or 6053);

    private ProgramGlobalScope GetProgramGlobalScope()
    {
        if (_linkContext is null)
        {
            return new ProgramGlobalScope { Initialized = true };
        }

        var scope = ProgramGlobalScopes.GetOrCreateValue(_linkContext);
        if (scope.Initialized)
        {
            return scope;
        }

        scope.Initialized = true;
        var globalModules = new List<SourceModule>(_linkContext.Modules.Count + _linkContext.AmbientModules.Count);
        globalModules.AddRange(_linkContext.Modules);
        globalModules.AddRange(_linkContext.AmbientModules);
        foreach (var module in globalModules)
        {
            if (!module.Syntax.IsExternalModule)
            {
                foreach (var globalStatement in module.Syntax.Statements)
                {
                    if (globalStatement is not ModuleDeclarationSyntax { Keyword: SyntaxKind.GlobalKeyword } &&
                        (module.IsDeclarationFile || IsAmbientScriptProgramGlobalStatement(globalStatement)))
                    {
                        RegisterProgramGlobalStatement(scope, module, globalStatement);
                    }
                }
            }

            foreach (var statement in module.Syntax.Statements)
            {
                if (statement is not ModuleDeclarationSyntax { Keyword: SyntaxKind.GlobalKeyword, ModuleBlock: { } block })
                {
                    continue;
                }

                foreach (var globalStatement in block.Statements)
                {
                    RegisterProgramGlobalStatement(scope, module, globalStatement);
                }
            }
        }

        return scope;
    }

    private static bool IsAmbientScriptProgramGlobalStatement(StatementSyntax? globalStatement) =>
        globalStatement is ModuleDeclarationSyntax { Keyword: not SyntaxKind.GlobalKeyword };

    private bool TryLookupProgramGlobalValue(string name, out ValueSymbol symbol)
    {
        if (_linkContext is not null && GetProgramGlobalScope().Values.TryGetValue(name, out symbol!))
        {
            return true;
        }

        symbol = null!;
        return false;
    }

    private void AddProgramGlobalType(ProgramGlobalScope scope, TypeSymbol symbol)
    {
        scope.Types.TryAdd(symbol.Name, symbol);
        _libraries?.AddProgramType(symbol);
    }

    private void AddProgramGlobalValue(ProgramGlobalScope scope, ValueSymbol symbol)
    {
        if (scope.Values.TryAdd(symbol.Name, symbol))
        {
            _libraries?.AddProgramValue(symbol);
        }
    }

    private void RegisterProgramGlobalStatement(ProgramGlobalScope scope, SourceModule module, StatementSyntax statement)
    {
        var resolver = module.Checker?.Resolver ?? _resolver;
        switch (statement)
        {
            case InterfaceDeclarationSyntax interfaceDeclaration:
                AddProgramGlobalType(scope, new InterfaceSymbol(interfaceDeclaration, resolver));
                break;
            case TypeAliasDeclarationSyntax aliasDeclaration:
                AddProgramGlobalType(scope, new TypeAliasSymbol(aliasDeclaration, resolver));
                break;
            case ClassDeclarationSyntax classDeclaration when classDeclaration.Name is not null:
                var classSymbol = new ClassSymbol(classDeclaration.Name.Value, classDeclaration, resolver);
                AddProgramGlobalType(scope, classSymbol);
                AddProgramGlobalValue(scope, new ValueSymbol(classDeclaration.Name.Value, classDeclaration.Name.Span)
                {
                    Modifiers = classDeclaration.Modifiers,
                    ClassDeclaration = classDeclaration,
                    DeclarationTypeSymbol = classSymbol,
                });
                break;
            case EnumDeclarationSyntax enumDeclaration:
                var enumSymbol = new EnumSymbol(enumDeclaration);
                AddProgramGlobalType(scope, enumSymbol);
                AddProgramGlobalValue(scope, new ValueSymbol(enumDeclaration.Name.Value, enumDeclaration.Name.Span)
                {
                    Modifiers = enumDeclaration.Modifiers,
                    EnumDeclaration = enumDeclaration,
                    DeclarationTypeSymbol = enumSymbol,
                });
                break;
            case ModuleDeclarationSyntax { Name: IdentifierNameSyntax namespaceName }:
                var namespaceBinder = module.Binder?.GetNestedNamespaceBinder(namespaceName.Value) ??
                    module.Binder?.GetNestedNamespaceBinder("global")?.GetNestedNamespaceBinder(namespaceName.Value);
                if (namespaceBinder is not null)
                {
                    _libraries?.MergeProgramNamespace(
                        namespaceName.Value,
                        namespaceBinder.CreateExportedNamespaceScope(namespaceName.Value));
                    var namespaceValue = new ValueSymbol(namespaceName.Value, namespaceName.Span)
                    {
                        Type = new ModuleNamespaceType(namespaceBinder, isTypeOnlyImport: false),
                        IsTypeResolved = true,
                    };
                    if (scope.Values.TryAdd(namespaceName.Value, namespaceValue) && module.IsDeclarationFile)
                    {
                        _libraries?.AddProgramValue(namespaceValue);
                    }
                }

                break;
            case FunctionDeclarationSyntax functionDeclaration:
                ValueSymbol functionSymbol;
                if (scope.Values.TryGetValue(functionDeclaration.Name.Value, out var existingFunction) &&
                    existingFunction is { IsFunction: true, FunctionDeclaration: not null })
                {
                    existingFunction.AddFunctionDeclaration(functionDeclaration);
                    if (existingFunction.FunctionDeclaration.Body is null && functionDeclaration.Body is not null)
                    {
                        existingFunction.FunctionDeclaration = functionDeclaration;
                    }

                    functionSymbol = existingFunction;
                }
                else
                {
                    functionSymbol = new ValueSymbol(functionDeclaration.Name.Value, functionDeclaration.Name.Span)
                    {
                        Modifiers = functionDeclaration.Modifiers,
                        IsFunction = true,
                        FunctionDeclaration = functionDeclaration,
                    };
                    scope.Values.TryAdd(functionSymbol.Name, functionSymbol);
                }

                if (module.Checker is not null && !functionSymbol.IsTypeResolved)
                {
                    module.Checker.ResolveValueSymbolType(functionSymbol, topLevel: false);
                }

                _libraries?.AddProgramValue(functionSymbol);
                break;
            case VariableStatementSyntax variableStatement:
                var isConst = variableStatement.DeclarationList.DeclarationKind == SyntaxKind.ConstKeyword;
                foreach (var declaration in variableStatement.DeclarationList.Declarations)
                {
                    var declaredType = declaration.Type is null
                        ? PrimitiveType.Any
                        : TypeRelations.Materialize(resolver.ResolveType(declaration.Type));
                    var names = new List<(string Name, TextSpan Span)>();
                    CollectProgramBindingIdentifiers(declaration.Name, names);
                    foreach (var (name, span) in names)
                    {
                        if (scope.Values.ContainsKey(name))
                        {
                            continue;
                        }

                        var variableSymbol = new ValueSymbol(name, span)
                        {
                            Modifiers = variableStatement.Modifiers,
                            IsConst = isConst,
                            VariableDeclaration = declaration,
                            Type = ResolveProgramBindingType(declaredType, declaration.Name, name),
                            IsTypeResolved = true,
                        };
                        scope.Values[name] = variableSymbol;
                        _libraries?.AddProgramValue(variableSymbol);
                    }
                }

                break;
            case ImportEqualsDeclarationSyntax importEquals:
                AddProgramGlobalValue(scope, new ValueSymbol(importEquals.Name.Value, importEquals.Name.Span)
                {
                    Modifiers = importEquals.Modifiers,
                    Type = PrimitiveType.Any,
                    IsTypeResolved = true,
                });
                break;
        }
    }

    private void EnsureTopLevelBindingPatternValuesRegistered()
    {
        if (_topLevelBindingPatternValuesRegistered)
        {
            return;
        }

        _topLevelBindingPatternValuesRegistered = true;
        foreach (var statement in _sourceFile.Statements)
        {
            if (statement is not VariableStatementSyntax variableStatement)
            {
                continue;
            }

            var declarationKind = variableStatement.DeclarationList.DeclarationKind;
            var isConst = declarationKind == SyntaxKind.ConstKeyword;
            foreach (var declaration in variableStatement.DeclarationList.Declarations)
            {
                if (declaration.Name is not (ObjectBindingPatternSyntax or ArrayBindingPatternSyntax))
                {
                    continue;
                }

                var patternSymbol = _values.Values.FirstOrDefault(symbol =>
                    ReferenceEquals(symbol.VariableDeclaration, declaration) &&
                    string.Equals(symbol.Name, declaration.Name.Value, StringComparison.Ordinal));
                if (patternSymbol is null)
                {
                    continue;
                }

                if (!patternSymbol.IsTypeResolved)
                {
                    ResolveValueSymbolType(patternSymbol, topLevel: true);
                }

                BindTopLevelBindingPattern(
                    declaration.Name,
                    patternSymbol.Type,
                    declarationKind,
                    isConst,
                    declaration,
                    CreateDestructuredBindingGroup(patternSymbol.Type),
                    propertyPath: null);
            }
        }

        foreach (var statement in _sourceFile.Statements)
        {
            if (statement is not VariableStatementSyntax
                {
                    DeclarationList.DeclarationKind: SyntaxKind.ConstKeyword,
                } variableStatement)
            {
                continue;
            }

            foreach (var declaration in variableStatement.DeclarationList.Declarations)
            {
                if (declaration.Name is IdentifierNameSyntax identifier &&
                    _values.TryGetValue(identifier.Value, out var symbol))
                {
                    RecordNarrowingConditionAlias(symbol, declaration.Initializer, isConst: true);
                }
            }
        }
    }

    private void BindTopLevelBindingPattern(
        NameSyntax pattern,
        TsType type,
        SyntaxKind declarationKind,
        bool isConst,
        VariableDeclarationSyntax declaration,
        DestructuredBindingGroup? group = null,
        string? propertyPath = null)
    {
        if (pattern is ObjectBindingPatternSyntax objectPattern)
        {
            var keys = new ObjectDestructuringKey?[objectPattern.Elements.Count];
            var excludedKeys = new List<ObjectDestructuringKey>(objectPattern.Elements.Count);
            for (var index = 0; index < objectPattern.Elements.Count; index++)
            {
                var element = objectPattern.Elements[index];
                if (element.IsRest)
                {
                    continue;
                }

                var key = ResolveObjectDestructuringKey(element.PropertyName ?? element.Name);
                keys[index] = key;
                excludedKeys.Add(key);
            }

            for (var index = 0; index < objectPattern.Elements.Count; index++)
            {
                var element = objectPattern.Elements[index];
                TsType elementType;
                string? propertyName = null;
                if (element.IsRest)
                {
                    elementType = GetObjectRestType(type, excludedKeys);
                }
                else
                {
                    var key = keys[index]!.Value;
                    propertyName = key.PropertyName;
                    elementType = ResolveObjectBindingElementTypeForKey(type, key, reportErrors: true);
                }

                if (element.Initializer is not null)
                {
                    elementType = RemoveUndefinedType(elementType);
                }

                var isNestedPattern = element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax;
                BindTopLevelBindingPattern(
                    element.Name,
                    elementType,
                    declarationKind,
                    isConst,
                    declaration,
                    isNestedPattern ? null : group,
                    isNestedPattern || propertyName is null
                        ? null
                        : AppendFlowPathProperty(propertyPath, propertyName));
            }

            return;
        }

        if (pattern is ArrayBindingPatternSyntax arrayPattern)
        {
            for (var index = 0; index < arrayPattern.Elements.Count; index++)
            {
                var element = arrayPattern.Elements[index];
                var elementType = ResolveArrayBindingElementType(type, index);
                if (element.Initializer is not null)
                {
                    elementType = RemoveUndefinedType(elementType);
                }

                var isNestedPattern = element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax;
                BindTopLevelBindingPattern(
                    element.Name,
                    elementType,
                    declarationKind,
                    isConst,
                    declaration,
                    isNestedPattern ? null : group,
                    isNestedPattern ? null : AppendFlowPathProperty(propertyPath, index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            return;
        }

        if (pattern is not IdentifierNameSyntax identifier)
        {
            return;
        }

        ValueSymbol symbol;
        if (_values.TryGetValue(identifier.Value, out var existing) &&
            ReferenceEquals(existing.VariableDeclaration, declaration) &&
            existing.Span == identifier.Span)
        {
            symbol = existing;
            symbol.Type = type;
            symbol.IsTypeResolved = true;
        }
        else if (existing is not null &&
                 declarationKind == SyntaxKind.VarKeyword &&
                 existing.DeclarationKind == SyntaxKind.VarKeyword &&
                 existing.VariableDeclaration is not null &&
                 !ReferenceEquals(existing.VariableDeclaration, declaration))
        {
            if (!existing.IsTypeResolved)
            {
                ResolveValueSymbolType(existing, topLevel: false);
            }

            var primaryType = TypeRelations.Materialize(existing.Type);
            var nextType = TypeRelations.Materialize(type);
            if (primaryType is not ErrorType &&
                nextType is not ErrorType &&
                !AreSecondaryDeclarationTypesIdentical(primaryType, nextType))
            {
                Report(
                    identifier.Span,
                    2403,
                    DiagnosticMessages.Format(2403, identifier.Value, primaryType.DisplayName, nextType.DisplayName));
            }

            return;
        }
        else
        {
            symbol = new ValueSymbol(identifier.Value, identifier.Span)
            {
                IsConst = isConst,
                DeclarationKind = declarationKind,
                VariableDeclaration = declaration,
                Type = type,
                IsTypeResolved = true,
            };
            _values.TryAdd(identifier.Value, symbol);
        }

        if (propertyPath is not null)
        {
            RegisterDestructuredBindingAlias(group, symbol, propertyPath, isConst);
        }
    }

    private TsType ResolveTopLevelBindingElementType(TsType materialized, string propertyName, TsType fallback)
    {
        var resolved = ResolveObjectBindingElementType(materialized, propertyName);
        return resolved is PrimitiveType { IsAny: true } &&
            TypeRelations.Materialize(materialized) is not (ObjectType or UnionType or TypeParameterType)
            ? fallback
            : resolved;
    }

    private static TsType RemoveUndefinedType(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is PrimitiveType { DisplayName: "undefined" })
        {
            return PrimitiveType.Never;
        }

        if (type is not UnionType union)
        {
            return type;
        }

        var remaining = union.Types
            .Where(static member => TypeRelations.Materialize(member) is not PrimitiveType { DisplayName: "undefined" })
            .ToArray();
        return remaining.Length switch
        {
            0 => PrimitiveType.Never,
            1 => remaining[0],
            _ => new UnionType(remaining),
        };
    }

    private static void CollectProgramBindingIdentifiers(NameSyntax name, List<(string Name, TextSpan Span)> names)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                names.Add((identifier.Value, identifier.Span));
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    CollectProgramBindingIdentifiers(element.Name, names);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    CollectProgramBindingIdentifiers(element.Name, names);
                }

                break;
        }
    }

    private static TsType ResolveProgramBindingType(TsType declaredType, NameSyntax pattern, string name)
    {
        if (pattern is ArrayBindingPatternSyntax)
        {
            return declaredType switch
            {
                ArrayType array => array.ElementType,
                TupleType tuple when tuple.ElementTypes.Count > 0 => tuple.ElementTypes[0],
                _ => declaredType,
            };
        }

        if (pattern is ObjectBindingPatternSyntax && declaredType is ObjectType objectType)
        {
            var property = objectType.Properties.FirstOrDefault(candidate => candidate.Name == name);
            return property is null
                ? objectType.GetIndexValueType(PrimitiveType.String) ?? declaredType
                : property.IsOptional ? new UnionType([property.Type, PrimitiveType.Undefined]) : property.Type;
        }

        return declaredType;
    }

    private void ReportTypeMismatch(TsType source, TsType target, TextSpan span)
    {
        Report(span, 2322, DiagnosticMessages.Format(2322, source.DisplayName, target.DisplayName));
    }

    private void Report(TextSpan span, int code, string message)
    {
        if (_diagnosticSuppressionDepth > 0 || (_topLevelInitializerFlowDepth > 0 && code != 2454))
        {
            return;
        }

        _diagnostics.ReportError(_sourceFile.Source, span, code, message);
    }

    private static bool IsStringLike(TsType type) => type is PrimitiveType { DisplayName: "string" } ||
        type is LiteralType { BaseType.DisplayName: "string" } ||
        type is ArrayType or TupleType;

    private static TsType RemoveNullish(TsType type)
    {
        type = TypeRelations.Materialize(type);
        if (type is UnionType union)
        {
            var kept = union.Types
                .Select(RemoveNullish)
                .Where(static item => item is not PrimitiveType { IsNever: true })
                .ToArray();
            return kept.Length switch
            {
                0 => PrimitiveType.Never,
                1 => kept[0],
                _ => new UnionType(kept),
            };
        }

        if (type is PrimitiveType { DisplayName: "null" or "undefined" })
        {
            return PrimitiveType.Never;
        }

        if (type is TypeParameterType parameter && parameter.Constraint is not null)
        {
            var narrowed = RemoveNullish(parameter.Constraint);
            return narrowed is PrimitiveType { IsNever: true } ? PrimitiveType.Never : parameter.Narrow(narrowed);
        }

        return type;
    }

    private TsType RecordAndResolveObjectBindingElementType(TsType rawType, string propertyName)
    {
        RecordPrivatePropertyRead(rawType, propertyName);
        return ResolveObjectBindingElementTypeCore(TypeRelations.Materialize(rawType), propertyName, missingAsUndefined: false);
    }

    private void RecordPrivatePropertyRead(TsType rawType, string propertyName)
    {
        if (!NoUnusedLocals)
        {
            return;
        }

        var visited = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<TsType>();
        pending.Push(rawType);
        while (pending.Count > 0 && visited.Count < 256)
        {
            var type = TypeRelations.Materialize(pending.Pop());
            if (!visited.Add(type))
            {
                continue;
            }

            switch (type)
            {
                case ObjectType objectType:
                    var property = objectType.Properties.FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, propertyName, StringComparison.Ordinal));
                    if (property?.Declaration is PropertyDeclarationSyntax declaration &&
                        IsPrivateUnusedPropertyDeclaration(declaration))
                    {
                        _usedPrivateProperties.Add(declaration);
                    }

                    break;
                case UnionType union:
                    for (var i = 0; i < union.Types.Count; i++)
                    {
                        pending.Push(union.Types[i]);
                    }

                    break;
                case IntersectionType intersection:
                    for (var i = 0; i < intersection.Types.Count; i++)
                    {
                        pending.Push(intersection.Types[i]);
                    }

                    break;
                case TypeParameterType { Constraint: not null } parameter:
                    pending.Push(parameter.Constraint);
                    break;
            }
        }
    }

    private void RecordPrivateElementAccessReads(TsType rawReceiverType, TsType rawIndexType)
    {
        if (!NoUnusedLocals)
        {
            return;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        CollectPrivatePropertyLiteralKeys(
            rawIndexType,
            keys,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance),
            depth: 0);
        foreach (var key in keys)
        {
            RecordPrivatePropertyRead(rawReceiverType, key);
        }
    }

    private static void CollectPrivatePropertyLiteralKeys(
        TsType rawType,
        HashSet<string> keys,
        HashSet<TsType> active,
        int depth)
    {
        if (depth > 16)
        {
            return;
        }

        var type = TypeRelations.Materialize(rawType);
        if (!active.Add(type))
        {
            return;
        }

        try
        {
            switch (type)
            {
                case LiteralType literal when literal.BaseType.DisplayName is "string" or "number":
                    keys.Add(TypeOperations.Unquote(literal.Value));
                    break;
                case UnionType union:
                    for (var i = 0; i < union.Types.Count; i++)
                    {
                        CollectPrivatePropertyLiteralKeys(union.Types[i], keys, active, depth + 1);
                    }

                    break;
                case TypeParameterType { Constraint: not null } parameter:
                    CollectPrivatePropertyLiteralKeys(parameter.Constraint, keys, active, depth + 1);
                    break;
            }
        }
        finally
        {
            active.Remove(type);
        }
    }

    private void ReportUnusedPrivateProperties()
    {
        if (!NoUnusedLocals ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var candidates = new List<PropertyDeclarationSyntax>();
        CollectUnusedPrivatePropertyCandidates(_sourceFile.Statements, inAmbientContext: false, candidates);
        foreach (var property in candidates)
        {
            if (_usedPrivateProperties.Contains(property) ||
                !TryGetDuplicateMemberName(property.Name, out var propertyName))
            {
                continue;
            }

            Report(property.Name.Span, 6133, DiagnosticMessages.Format(6133, propertyName));
        }
    }

    private void CollectUnusedPrivatePropertyCandidates(
        IReadOnlyList<StatementSyntax> statements,
        bool inAmbientContext,
        List<PropertyDeclarationSyntax> candidates)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case ClassDeclarationSyntax classDeclaration
                    when !inAmbientContext &&
                         (classDeclaration.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0:
                    var privateProperties = new List<PropertyDeclarationSyntax>();
                    foreach (var member in classDeclaration.Members)
                    {
                        if (member is PropertyDeclarationSyntax property && IsPrivateUnusedPropertyDeclaration(property))
                        {
                            candidates.Add(property);
                            privateProperties.Add(property);
                        }
                    }

                    if (privateProperties.Count > 0)
                    {
                        RecordPrivatePropertyReadsInInitializers(classDeclaration, privateProperties);
                    }

                    break;
                case ModuleDeclarationSyntax module
                    when NamespaceDeclarationSyntaxHelpers.GetModuleBlock(module) is { } moduleBlock:
                    var ambient = inAmbientContext || (module.Modifiers & SyntaxModifiers.Declare) != 0;
                    if (!ambient)
                    {
                        CollectUnusedPrivatePropertyCandidates(moduleBlock.Statements, inAmbientContext: false, candidates);
                    }

                    break;
            }
        }
    }

    private void RecordPrivatePropertyReadsInInitializers(
        ClassDeclarationSyntax classDeclaration,
        IReadOnlyList<PropertyDeclarationSyntax> privateProperties)
    {
        var className = classDeclaration.Name?.Value;
        foreach (var owner in classDeclaration.Members.OfType<PropertyDeclarationSyntax>())
        {
            if (owner.Initializer is not { } initializer)
            {
                continue;
            }

            var ownerIsStatic = (owner.Modifiers & SyntaxModifiers.Static) != 0;
            var expression = UnwrapParentheses(initializer);
            while (expression is ArrowFunctionSyntax { Body: ExpressionSyntax arrowBody })
            {
                expression = UnwrapParentheses(arrowBody);
            }

            foreach (var access in EnumerateImmediatePropertyAccesses(expression))
            {
                var receiver = UnwrapParentheses(access.Expression);
                var targetsThis = receiver is ThisExpressionSyntax;
                var targetsClass = className is not null &&
                    receiver is IdentifierExpressionSyntax identifier &&
                    string.Equals(identifier.Value, className, StringComparison.Ordinal);
                if (!targetsThis && !targetsClass)
                {
                    continue;
                }

                var propertyName = Unquote(access.Name.Value);
                var property = privateProperties.FirstOrDefault(candidate =>
                    string.Equals(GetPropertyName(candidate.Name), propertyName, StringComparison.Ordinal) &&
                    (targetsThis
                        ? ((candidate.Modifiers & SyntaxModifiers.Static) != 0) == ownerIsStatic
                        : (candidate.Modifiers & SyntaxModifiers.Static) != 0));
                if (property is not null)
                {
                    _usedPrivateProperties.Add(property);
                }
            }
        }
    }

    private static bool IsPrivateUnusedPropertyDeclaration(PropertyDeclarationSyntax property) =>
        (property.Modifiers & SyntaxModifiers.Private) != 0 &&
        (property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0 &&
        property.Name is not LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier } &&
        TryGetDuplicateMemberName(property.Name, out _);

    private static string Unquote(string value) => value.Length >= 2 && (value[0] == '\'' || value[0] == '"') ? value[1..^1] : value;
}
