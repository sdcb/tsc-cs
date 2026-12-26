using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

internal sealed partial class ModuleBinder
{
    private readonly record struct ModuleEntityAliasValidation(
        string LocalName,
        IReadOnlyList<string> TargetPath,
        IReadOnlyList<TextSpan> TargetSpans,
        bool IsExported,
        TextSpan DeclarationSpan);

    private enum AliasResolutionKind
    {
        Unresolved,
        Resolving,
        Resolved,
        Unknown,
        Circular,
        BrokenCircular,
    }

    private enum AliasTargetKind
    {
        None,
        NamespaceScope,
        ModuleNamespace,
        NonNamespace,
    }

    private readonly record struct AliasResolutionResult(
        AliasResolutionKind Kind,
        AliasTargetKind TargetKind = AliasTargetKind.None,
        NamespaceScope? Scope = null,
        ModuleBinder? Module = null,
        string? MissingNamespace = null,
        string? MissingMember = null,
        TextSpan MissingSpan = default,
        bool ReportCircular = false,
        bool IsIntrinsicallyBrokenAlias = false);

    private sealed class AliasResolutionState
    {
        public AliasResolutionKind Kind { get; set; }

        public AliasTargetKind TargetKind { get; set; }

        public NamespaceScope? Scope { get; set; }

        public ModuleBinder? Module { get; set; }

        public string? MissingNamespace { get; set; }

        public string? MissingMember { get; set; }

        public TextSpan MissingSpan { get; set; }

        public bool OnCycle { get; set; }

        public bool ReportCircular { get; set; }

        public bool IsIntrinsicallyBrokenAlias { get; set; }

        public AliasResolutionResult ToResult() => new(
            Kind,
            TargetKind,
            Scope,
            Module,
            MissingNamespace,
            MissingMember,
            MissingSpan,
            ReportCircular,
            IsIntrinsicallyBrokenAlias);

        public void Apply(AliasResolutionResult result)
        {
            Kind = result.Kind;
            TargetKind = result.TargetKind;
            Scope = result.Scope;
            Module = result.Module;
            if (result.MissingMember is not null)
            {
                MissingNamespace = result.MissingNamespace;
                MissingMember = result.MissingMember;
                MissingSpan = result.MissingSpan;
            }

            ReportCircular |= result.ReportCircular;
            IsIntrinsicallyBrokenAlias |= result.IsIntrinsicallyBrokenAlias;
        }
    }

    private static AliasResolutionResult ResolveScopeTarget(NamespaceScope scope) =>
        new(AliasResolutionKind.Resolved, AliasTargetKind.NamespaceScope, Scope: scope);

    private static AliasResolutionResult ResolveModuleTarget(ModuleBinder module) =>
        new(AliasResolutionKind.Resolved, AliasTargetKind.ModuleNamespace, Module: module);

    private static AliasResolutionResult ResolveNonNamespaceTarget() =>
        new(AliasResolutionKind.Resolved, AliasTargetKind.NonNamespace);

    private static AliasResolutionResult UnknownAliasResolution(
        bool intrinsicallyBrokenAlias = false) =>
        new(
            AliasResolutionKind.Unknown,
            IsIntrinsicallyBrokenAlias: intrinsicallyBrokenAlias);

    private static AliasResolutionResult CircularAliasResolution() =>
        new(AliasResolutionKind.Circular);

    private static AliasResolutionResult BrokenCircularAliasResolution() =>
        new(AliasResolutionKind.BrokenCircular);

    private static AliasResolutionResult MissingAliasResolution(
        string namespaceName,
        string memberName,
        TextSpan span,
        bool reportCircular) =>
        new(
            AliasResolutionKind.Unknown,
            MissingNamespace: namespaceName,
            MissingMember: memberName,
            MissingSpan: span,
            ReportCircular: reportCircular);

    private List<ModuleEntityAliasValidation>? _moduleEntityAliasValidations;
    private HashSet<int>? _cyclicModuleAliasPositions;
    private HashSet<int>? _reportedModuleAliasCyclePositions;
    private const int MaxAliasResolutionDepth = 512;

    private void AddModuleEntityAliasValidation(
        string localName,
        IReadOnlyList<string> targetPath,
        IReadOnlyList<TextSpan> targetSpans,
        bool isExported,
        TextSpan declarationSpan)
    {
        (_moduleEntityAliasValidations ??= []).Add(new ModuleEntityAliasValidation(
            localName,
            targetPath.ToArray(),
            targetSpans.ToArray(),
            isExported,
            declarationSpan));
    }

    private bool IsDeclaredNamespaceAliasInLexicalScope(string name)
    {
        for (var binder = this; binder is not null; binder = binder._parentNamespaceBinder)
        {
            if (binder._namespaceAliasValidations is not { } validations)
            {
                continue;
            }

            foreach (var validation in validations)
            {
                if (validation.AliasName == name &&
                    IsNamespacePathPrefix(validation.NamespacePath, NamespacePath))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsNamespacePathPrefix(
        IReadOnlyList<string> prefix,
        IReadOnlyList<string> fullPath)
    {
        if (prefix.Count > fullPath.Count)
        {
            return false;
        }

        for (var i = 0; i < prefix.Count; i++)
        {
            if (prefix[i] != fullPath[i])
            {
                return false;
            }
        }

        return true;
    }

    private bool IsCyclicModuleAliasPosition(int start) =>
        _cyclicModuleAliasPositions?.Contains(start) == true;

    private void MarkCyclicModuleAliasPosition(TextSpan span) =>
        (_cyclicModuleAliasPositions ??= []).Add(span.Start);

    private ModuleBinder GetNamespaceRootBinder()
    {
        var binder = this;
        while (binder._parentNamespaceBinder is not null)
        {
            binder = binder._parentNamespaceBinder;
        }

        return binder;
    }

    private void ReportModuleAliasCircular(TextSpan span, string aliasName)
    {
        var reporter = GetNamespaceRootBinder();
        if (!(reporter._reportedModuleAliasCyclePositions ??= []).Add(span.Start))
        {
            return;
        }

        reporter.Report(span, 2303, DiagnosticMessages.Format(2303, aliasName));
    }

    private bool ShouldReportCannotFindNamespaceForImportEqualsRoot(
        bool hasLocalValue,
        ValueSymbol? rootValue,
        string name)
    {
        if (hasLocalValue)
        {
            return rootValue switch
            {
                NamespaceValueSymbol => false,
                ImportedValueSymbol imported => IsKnownNonNamespaceImportedAlias(imported),
                _ => true,
            };
        }

        for (var binder = this; binder is not null; binder = binder._parentNamespaceBinder)
        {
            if (!binder._module.Values.TryGetValue(name, out var value))
            {
                continue;
            }

            return value switch
            {
                NamespaceValueSymbol => false,
                ImportedValueSymbol imported => IsKnownNonNamespaceImportedAlias(imported),
                _ => ResolveNamespaceTarget(binder, value) is null,
            };
        }

        return true;
    }

    private bool IsKnownNonNamespaceImportedAlias(ImportedValueSymbol imported)
    {
        var visited = new HashSet<ImportedValueSymbol>(ReferenceEqualityComparer.Instance);
        var current = imported;
        while (current.Target is { } target && visited.Add(current))
        {
            var lookup = Context.LookupExport(target, current.ExportName);
            if (lookup.Status != ExportLookupStatus.Found || lookup.Binding is not { } binding)
            {
                if (lookup.Status == ExportLookupStatus.NotFound &&
                    current.Importer._importBindings?.Any(binding =>
                        binding.IsDefault &&
                        binding.LocalName == current.Name) == true)
                {
                    return true;
                }

                return false;
            }

            if (binding.ValueSymbol is NamespaceValueSymbol ||
                binding.ValueSymbol?.Type is ModuleNamespaceType)
            {
                return false;
            }

            if (binding.ValueSymbol is ImportedValueSymbol nested)
            {
                current = nested;
                continue;
            }

            return binding.ValueSymbol is not null;
        }

        return false;
    }

    private static bool ModuleBinderHasValueMeaning(ModuleBinder binder)
    {
        foreach (var value in binder._module.Values.Values)
        {
            if (SymbolFlagsAdapter.GetFlags(value).IsValue())
            {
                return true;
            }
        }

        foreach (var type in binder._module.Types.Values)
        {
            if (SymbolFlagsAdapter.GetFlags(type).IsValue())
            {
                return true;
            }
        }

        return false;
    }

    private void ValidateNamespaceAliasTargets(IReadOnlyList<NamespaceAliasValidation> validations)
    {
        new NamespaceAliasResolver(this, validations).ResolveAll();
    }

    // Provenance: pinned typescript-go internal/checker/checker.go resolveEntityName,
    // resolveQualifiedName, getTargetOfImportEqualsDeclaration, and resolveAlias.
    private sealed class NamespaceAliasResolver
    {
        private readonly ModuleBinder _owner;
        private readonly IReadOnlyList<NamespaceAliasValidation> _validations;
        private readonly Dictionary<string, NamespaceAliasValidation> _aliasesByKey = new(StringComparer.Ordinal);
        private readonly Dictionary<NamespaceScope, string> _keyByAliasScope =
            new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, AliasResolutionState> _states = new(StringComparer.Ordinal);
        private readonly List<string> _stack = [];

        public NamespaceAliasResolver(
            ModuleBinder owner,
            IReadOnlyList<NamespaceAliasValidation> validations)
        {
            _owner = owner;
            _validations = validations;
            foreach (var validation in validations)
            {
                var key = GetNamespaceAliasKey(validation.NamespacePath, validation.AliasName);
                _aliasesByKey.TryAdd(key, validation);
                var shared = _owner._resolver.FindNamespaceScopeUnresolved(
                    validation.NamespacePath,
                    validation.NamespacePath.Count);
                if (shared?.Namespaces.TryGetValue(validation.AliasName, out var aliasScope) == true &&
                    aliasScope.AliasTargetPath is { Count: > 0 })
                {
                    _keyByAliasScope.TryAdd(aliasScope, key);
                }
            }
        }

        public void ResolveAll()
        {
            foreach (var key in _aliasesByKey.Keys)
            {
                ResolveAlias(key);
            }

            foreach (var validation in _validations)
            {
                var key = GetNamespaceAliasKey(validation.NamespacePath, validation.AliasName);
                if (!_states.TryGetValue(key, out var state))
                {
                    continue;
                }

                if (state.ReportCircular)
                {
                    _owner.ReportModuleAliasCircular(validation.DeclarationSpan, validation.AliasName);
                }

                if (state.MissingMember is not null && state.MissingNamespace is not null)
                {
                    _owner.ReportEntityImportError(
                        state.MissingSpan,
                        2694,
                        DiagnosticMessages.Format(2694, state.MissingNamespace, state.MissingMember));
                }
            }
        }

        private AliasResolutionResult ResolveAlias(string key)
        {
            if (_states.TryGetValue(key, out var existing))
            {
                if (existing.Kind != AliasResolutionKind.Resolving)
                {
                    return existing.ToResult();
                }

                MarkCycle(key);
                return CircularAliasResolution();
            }

            if (_stack.Count >= MaxAliasResolutionDepth)
            {
                return UnknownAliasResolution();
            }

            var state = new AliasResolutionState { Kind = AliasResolutionKind.Resolving };
            _states[key] = state;
            _stack.Add(key);
            var result = ResolveTarget(_aliasesByKey[key]);
            _stack.RemoveAt(_stack.Count - 1);

            if (state.OnCycle)
            {
                return CircularAliasResolution();
            }

            if (result.Kind == AliasResolutionKind.Circular)
            {
                result = UnknownAliasResolution();
            }

            state.Apply(result);
            return state.ToResult();
        }

        private void MarkCycle(string startKey)
        {
            var start = _stack.IndexOf(startKey);
            if (start < 0)
            {
                return;
            }

            for (var i = start; i < _stack.Count; i++)
            {
                var state = _states[_stack[i]];
                state.Kind = AliasResolutionKind.Circular;
                state.TargetKind = AliasTargetKind.None;
                state.OnCycle = true;
                state.ReportCircular = true;
            }
        }

        private AliasResolutionResult ResolveTarget(NamespaceAliasValidation validation)
        {
            var targetPath = validation.TargetPath;
            if (targetPath.Count == 0 ||
                !TryResolveLexicalRoot(validation, targetPath[0], out var current))
            {
                return UnknownAliasResolution();
            }

            if (current.Kind != AliasResolutionKind.Resolved)
            {
                return current;
            }

            if (targetPath.Count == 1)
            {
                return current.TargetKind is AliasTargetKind.NamespaceScope or AliasTargetKind.ModuleNamespace
                    ? current
                    : UnknownAliasResolution();
            }

            if (current.TargetKind is not (AliasTargetKind.NamespaceScope or AliasTargetKind.ModuleNamespace))
            {
                return UnknownAliasResolution();
            }

            for (var i = 1; i < targetPath.Count; i++)
            {
                var isFinal = i == targetPath.Count - 1;
                var span = i < validation.TargetSpans.Count
                    ? validation.TargetSpans[i]
                    : validation.DeclarationSpan;
                current = current.TargetKind switch
                {
                    AliasTargetKind.NamespaceScope => ResolveNamespaceSegment(
                        current.Scope!,
                        targetPath[i],
                        span,
                        isFinal,
                        IsTopLevelNamespaceAlias(validation)),
                    AliasTargetKind.ModuleNamespace => ResolveModuleSegment(
                        current.Module!,
                        targetPath[i],
                        span,
                        isFinal,
                        IsTopLevelNamespaceAlias(validation)),
                    _ => UnknownAliasResolution(),
                };
                if (current.Kind != AliasResolutionKind.Resolved)
                {
                    return current;
                }
            }

            return current;
        }

        private bool IsTopLevelNamespaceAlias(NamespaceAliasValidation validation) =>
            validation.IsExported &&
            _owner.NamespacePath.Count + validation.NamespacePath.Count <= 1;

        private bool TryResolveLexicalRoot(
            NamespaceAliasValidation validation,
            string name,
            out AliasResolutionResult result)
        {
            foreach (var scope in _owner._resolver.GetNamespaceLookupChain(validation.BlockScope))
            {
                if (!scope.Namespaces.TryGetValue(name, out var child))
                {
                    continue;
                }

                result = ResolveScopeReference(child);
                return true;
            }

            var rootPath = new[] { name };
            if (_owner._resolver.FindNamespaceScopeUnresolved(rootPath, count: 1) is { } rootScope)
            {
                result = ResolveScopeReference(rootScope);
                return true;
            }

            if (_owner._module.Values.TryGetValue(name, out var value))
            {
                if (value is NamespaceValueSymbol { Target: { } namespaceTarget })
                {
                    result = ResolveModuleTarget(namespaceTarget);
                    return true;
                }

                if (value.Type is ModuleNamespaceType moduleNamespace)
                {
                    result = ResolveModuleTarget(moduleNamespace.Target);
                    return true;
                }

                if (value is ImportedValueSymbol or NamespaceValueSymbol &&
                    ResolveNamespaceTarget(_owner, value) is { } resolvedModule)
                {
                    result = ResolveModuleTarget(resolvedModule);
                    return true;
                }
            }

            result = UnknownAliasResolution();
            return false;
        }

        private AliasResolutionResult ResolveScopeReference(NamespaceScope scope)
        {
            if (scope.AliasTargetPath is not { Count: > 0 })
            {
                return ResolveScopeTarget(scope);
            }

            if (_keyByAliasScope.TryGetValue(scope, out var aliasKey))
            {
                return ResolveAlias(aliasKey);
            }

            var resolved = _owner._resolver.ResolveNamespaceAliasScope(scope);
            return !ReferenceEquals(resolved, scope) && resolved.AliasTargetPath is not { Count: > 0 }
                ? ResolveScopeTarget(resolved)
                : UnknownAliasResolution();
        }

        private AliasResolutionResult ResolveNamespaceSegment(
            NamespaceScope scope,
            string name,
            TextSpan span,
            bool isFinal,
            bool reportCircular)
        {
            if (scope.ExportedNamespaces.Contains(name) &&
                scope.Namespaces.TryGetValue(name, out var child))
            {
                var resolved = ResolveScopeReference(child);
                if (resolved.Kind != AliasResolutionKind.Resolved)
                {
                    return resolved;
                }

                if (isFinal)
                {
                    return resolved;
                }

                return resolved.TargetKind is AliasTargetKind.NamespaceScope or AliasTargetKind.ModuleNamespace
                    ? resolved
                    : UnknownAliasResolution();
            }

            if (isFinal &&
                (scope.ExportedTypes.ContainsKey(name) || scope.ExportedValues.ContainsKey(name)))
            {
                return ResolveNonNamespaceTarget();
            }

            return MissingAliasResolution(
                GetNamespaceScopeDisplayName(scope),
                name,
                span,
                reportCircular);
        }

        private AliasResolutionResult ResolveModuleSegment(
            ModuleBinder module,
            string name,
            TextSpan span,
            bool isFinal,
            bool reportCircular)
        {
            var lookup = _owner.Context.LookupExport(module, name);
            if (lookup.Status != ExportLookupStatus.Found || lookup.Binding is not { } binding)
            {
                return MissingAliasResolution(
                    GetModuleNamespaceDisplayName(module),
                    name,
                    span,
                    reportCircular);
            }

            var namespaceTarget = GetExportNamespaceTarget(binding);
            if (!isFinal)
            {
                return namespaceTarget is not null
                    ? ResolveModuleTarget(namespaceTarget)
                    : MissingAliasResolution(
                        GetModuleNamespaceDisplayName(module),
                        name,
                        span,
                        reportCircular);
            }

            return namespaceTarget is not null
                ? ResolveModuleTarget(namespaceTarget)
                : ResolveNonNamespaceTarget();
        }
    }

    private static ModuleBinder? GetExportNamespaceTarget(ExportBinding binding)
    {
        if (binding.ValueSymbol is null)
        {
            return null;
        }

        if (binding.ValueSymbol is NamespaceValueSymbol { Target: { } namespaceTarget })
        {
            return namespaceTarget;
        }

        return binding.ValueSymbol.Type is ModuleNamespaceType namespaceType
            ? namespaceType.Target
            : null;
    }

    private static string GetNamespaceScopeDisplayName(NamespaceScope scope)
    {
        var name = scope.Name;
        var child = scope;
        for (var parent = scope.Parent;
             parent is not null && parent.ExportedNamespaces.Contains(child.Name);
             parent = parent.Parent)
        {
            name = parent.Name + "." + name;
            child = parent;
        }

        return name;
    }

    private static string GetModuleNamespaceDisplayName(ModuleBinder binder) =>
        binder._parentNamespaceBinder is null || binder.NamespacePath.Count == 0
            ? Quote(binder._module.ModuleId)
            : string.Join('.', binder.NamespacePath);

    // Provenance: pinned typescript-go internal/checker/checker.go resolveAlias,
    // resolveEntityName, resolveESModuleSymbol, getTargetOfAliasDeclaration, and
    // getTargetOfExportSpecifier. Alias targets are resolved through the complete qualified
    // path rather than stopping at the first prefix alias.
    internal static void ValidateModuleAliasCycles(IReadOnlyList<ModuleBinder> binders)
    {
        if (binders.Count == 0)
        {
            return;
        }

        new ModuleAliasResolver(binders).ResolveAll();
    }

    private enum ModuleAliasNodeKind
    {
        ImportBinding,
        RequireImport,
        EntityImportEquals,
        NamespaceAliasImportEquals,
        ModuleExportSpecifier,
        LocalExportSpecifier,
        ExportDefaultAssignment,
        ExportEqualsAssignment,
    }

    private sealed class ModuleAliasNode(
        ModuleBinder owner,
        ModuleBinder mapsBinder,
        string name,
        TextSpan span,
        ModuleAliasNodeKind kind,
        string? exportName = null,
        ImportBindingInfo? importBinding = null,
        ImportEqualsBindingInfo? requireImport = null,
        ModuleEntityAliasValidation? entityImportEquals = null,
        NamespaceAliasValidation? namespaceAliasImportEquals = null,
        ModuleExportDirective? moduleExport = null,
        LocalExportDirective? localExport = null)
    {
        public ModuleBinder Owner { get; } = owner;

        public ModuleBinder MapsBinder { get; } = mapsBinder;

        public string Name { get; } = name;

        public string ExportName { get; } = exportName ?? name;

        public TextSpan Span { get; } = span;

        public ModuleAliasNodeKind Kind { get; } = kind;

        public ImportBindingInfo? ImportBinding { get; } = importBinding;

        public ImportEqualsBindingInfo? RequireImport { get; } = requireImport;

        public ModuleEntityAliasValidation? EntityImportEquals { get; } = entityImportEquals;

        public NamespaceAliasValidation? NamespaceAliasImportEquals { get; } = namespaceAliasImportEquals;

        public ModuleExportDirective? ModuleExport { get; } = moduleExport;

        public LocalExportDirective? LocalExport { get; } = localExport;
    }

    private sealed class ModuleAliasMaps
    {
        public Dictionary<string, ModuleAliasNode> LocalAliases { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, ModuleAliasNode> ExportedAliases { get; } = new(StringComparer.Ordinal);

        public ModuleAliasNode? ExportEqualsAlias { get; set; }
    }

    private sealed class ModuleAliasResolver
    {
        private readonly ModuleBinder _anchor;
        private readonly List<ModuleBinder> _binders;
        private readonly List<ModuleAliasNode> _nodes = [];
        private readonly Dictionary<ModuleBinder, ModuleAliasMaps> _maps =
            new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<NamespaceScope, ModuleAliasNode> _namespaceAliasNodeByScope =
            new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<ModuleAliasNode, AliasResolutionState> _states =
            new(ReferenceEqualityComparer.Instance);
        private readonly List<ModuleAliasNode> _stack = [];

        public ModuleAliasResolver(IReadOnlyList<ModuleBinder> binders)
        {
            _anchor = binders[0];
            _binders = CollectBinders(binders);
            foreach (var binder in _binders)
            {
                _maps[binder] = new ModuleAliasMaps();
            }

            foreach (var binder in _binders)
            {
                var maps = _maps[binder];
                if (binder._importBindings is not null)
                {
                    foreach (var binding in binder._importBindings)
                    {
                        if (string.IsNullOrEmpty(binding.LocalName))
                        {
                            continue;
                        }

                        var node = new ModuleAliasNode(
                            binder,
                            binder,
                            binding.LocalName,
                            binding.NodeSpan,
                            ModuleAliasNodeKind.ImportBinding,
                            importBinding: binding);
                        AddNode(node);
                        maps.LocalAliases.TryAdd(node.Name, node);
                    }
                }

                if (binder._importEqualsBindings is not null)
                {
                    foreach (var binding in binder._importEqualsBindings)
                    {
                        var node = new ModuleAliasNode(
                            binder,
                            binder,
                            binding.LocalName,
                            binding.NodeSpan,
                            ModuleAliasNodeKind.RequireImport,
                            requireImport: binding);
                        AddNode(node);
                        maps.LocalAliases.TryAdd(node.Name, node);
                        if (binding.IsExported)
                        {
                            RegisterExportedAlias(node);
                        }
                    }
                }

                if (binder._moduleEntityAliasValidations is not null)
                {
                    foreach (var validation in binder._moduleEntityAliasValidations)
                    {
                        var node = new ModuleAliasNode(
                            binder,
                            binder,
                            validation.LocalName,
                            validation.DeclarationSpan,
                            ModuleAliasNodeKind.EntityImportEquals,
                            entityImportEquals: validation);
                        AddNode(node);
                        maps.LocalAliases.TryAdd(node.Name, node);
                        if (validation.IsExported)
                        {
                            RegisterExportedAlias(node);
                        }
                    }
                }

                if (binder._parentNamespaceBinder is null &&
                    binder.NamespacePath.Count == 0)
                {
                    var statements = binder._module.Syntax.Statements;
                    for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
                    {
                        if (statements[statementIndex] is not ExportAssignmentSyntax assignment ||
                            assignment.Expression is not IdentifierExpressionSyntax identifier ||
                            !IsLocalModuleAlias(maps, binder, identifier.Value))
                        {
                            continue;
                        }

                        var node = new ModuleAliasNode(
                            binder,
                            binder,
                            identifier.Value,
                            assignment.Span,
                            assignment.IsExportEquals
                                ? ModuleAliasNodeKind.ExportEqualsAssignment
                                : ModuleAliasNodeKind.ExportDefaultAssignment,
                            exportName: assignment.IsExportEquals ? "export=" : "default");
                        AddNode(node);
                        if (assignment.IsExportEquals)
                        {
                            maps.ExportEqualsAlias ??= node;
                            maps.ExportedAliases.TryAdd("export=", node);
                        }
                        else
                        {
                            maps.ExportedAliases.TryAdd("default", node);
                        }
                    }
                }
            }

            foreach (var rootBinder in binders)
            {
                if (rootBinder._namespaceAliasValidations is not { } validations)
                {
                    continue;
                }

                foreach (var validation in validations)
                {
                    var mapsBinder = FindNamespaceBinder(rootBinder, validation.NamespacePath);
                    var node = new ModuleAliasNode(
                        rootBinder,
                        mapsBinder,
                        validation.AliasName,
                        validation.DeclarationSpan,
                        ModuleAliasNodeKind.NamespaceAliasImportEquals,
                        namespaceAliasImportEquals: validation);
                    AddNode(node);
                    if (_maps.TryGetValue(mapsBinder, out var maps))
                    {
                        maps.LocalAliases.TryAdd(node.Name, node);
                    }

                    if (IsNamespaceAliasExported(rootBinder, validation))
                    {
                        RegisterExportedAlias(node);
                    }

                    var shared = rootBinder._resolver.FindNamespaceScopeUnresolved(
                        validation.NamespacePath,
                        validation.NamespacePath.Count);
                    if (shared?.Namespaces.TryGetValue(validation.AliasName, out var aliasScope) == true &&
                        aliasScope.AliasTargetPath is { Count: > 0 })
                    {
                        _namespaceAliasNodeByScope.TryAdd(aliasScope, node);
                    }
                }
            }

            foreach (var binder in _binders)
            {
                if (binder._localExports is not null)
                {
                    foreach (var directive in binder._localExports)
                    {
                        var node = new ModuleAliasNode(
                            binder,
                            binder,
                            directive.ExportedName,
                            directive.Span,
                            ModuleAliasNodeKind.LocalExportSpecifier,
                            localExport: directive);
                        AddNode(node);
                        RegisterExportedAlias(node);
                    }
                }

                if (binder._moduleExports is not null)
                {
                    foreach (var directive in binder._moduleExports)
                    {
                        var node = new ModuleAliasNode(
                            binder,
                            binder,
                            directive.ExportedName,
                            directive.Specifier.LocalName.Span,
                            ModuleAliasNodeKind.ModuleExportSpecifier,
                            moduleExport: directive);
                        AddNode(node);
                        RegisterExportedAlias(node);
                    }
                }
            }
        }

        private void AddNode(ModuleAliasNode node) => _nodes.Add(node);

        private void RegisterExportedAlias(ModuleAliasNode node)
        {
            if (_maps.TryGetValue(node.MapsBinder, out var maps))
            {
                maps.ExportedAliases.TryAdd(node.ExportName, node);
            }
        }

        private static List<ModuleBinder> CollectBinders(IReadOnlyList<ModuleBinder> roots)
        {
            var result = new List<ModuleBinder>();
            var visited = new HashSet<ModuleBinder>(ReferenceEqualityComparer.Instance);
            foreach (var root in roots)
            {
                Visit(root);
            }

            return result;

            void Visit(ModuleBinder binder)
            {
                if (!visited.Add(binder))
                {
                    return;
                }

                result.Add(binder);
                if (binder._nestedNamespaceBinders is not null)
                {
                    foreach (var nested in binder._nestedNamespaceBinders)
                    {
                        Visit(nested);
                    }
                }

                if (binder._mergedNamespaceBinders is not null)
                {
                    foreach (var merged in binder._mergedNamespaceBinders)
                    {
                        Visit(merged);
                    }
                }
            }
        }

        private static ModuleBinder FindNamespaceBinder(
            ModuleBinder rootBinder,
            IReadOnlyList<string> namespacePath)
        {
            var binder = rootBinder;
            for (var i = 0; i < namespacePath.Count; i++)
            {
                if (binder.GetNestedNamespaceBinder(namespacePath[i]) is not { } nested)
                {
                    return rootBinder;
                }

                binder = nested;
            }

            return binder;
        }

        private static bool IsNamespaceAliasExported(
            ModuleBinder rootBinder,
            NamespaceAliasValidation validation)
        {
            if (validation.IsExported)
            {
                return true;
            }

            var scope = rootBinder._resolver.FindNamespaceScopeUnresolved(
                validation.NamespacePath,
                validation.NamespacePath.Count);
            return scope?.ExportedNamespaces.Contains(validation.AliasName) == true;
        }

        private static bool IsLocalModuleAlias(
            ModuleAliasMaps maps,
            ModuleBinder binder,
            string name) =>
            maps.LocalAliases.ContainsKey(name) ||
            binder._module.Values.TryGetValue(name, out var value) &&
            value is ImportedValueSymbol or NamespaceValueSymbol;

        public void ResolveAll()
        {
            foreach (var node in _nodes)
            {
                ResolveNode(node);
            }

            foreach (var node in _nodes)
            {
                if (!_states.TryGetValue(node, out var state))
                {
                    continue;
                }

                if (state.ReportCircular)
                {
                    node.Owner.ReportModuleAliasCircular(node.Span, node.Name);
                    MarkCyclicNode(node);
                }

                if (node.Kind != ModuleAliasNodeKind.NamespaceAliasImportEquals &&
                    state.MissingMember is not null &&
                    state.MissingNamespace is not null)
                {
                    node.Owner.Report(
                        state.MissingSpan,
                        2694,
                        DiagnosticMessages.Format(2694, state.MissingNamespace, state.MissingMember));
                }
            }
        }

        private AliasResolutionResult ResolveNode(ModuleAliasNode node)
        {
            if (_states.TryGetValue(node, out var existing))
            {
                if (existing.Kind != AliasResolutionKind.Resolving)
                {
                    return existing.ToResult();
                }

                MarkCycle(node);
                return CircularAliasResolution();
            }

            if (_stack.Count >= MaxAliasResolutionDepth)
            {
                return UnknownAliasResolution();
            }

            var state = new AliasResolutionState { Kind = AliasResolutionKind.Resolving };
            _states[node] = state;
            _stack.Add(node);
            var result = ResolveNodeTarget(node);
            _stack.RemoveAt(_stack.Count - 1);

            if (state.OnCycle)
            {
                if (result.MissingMember is not null && result.MissingNamespace is not null)
                {
                    state.MissingNamespace = result.MissingNamespace;
                    state.MissingMember = result.MissingMember;
                    state.MissingSpan = result.MissingSpan;
                }

                return state.Kind == AliasResolutionKind.BrokenCircular
                    ? BrokenCircularAliasResolution()
                    : CircularAliasResolution();
            }

            if (result.Kind == AliasResolutionKind.Circular)
            {
                result = UnknownAliasResolution();
            }
            else if (result.Kind == AliasResolutionKind.BrokenCircular)
            {
                state.Kind = AliasResolutionKind.BrokenCircular;
                state.TargetKind = AliasTargetKind.None;
                state.OnCycle = true;
                state.ReportCircular = true;
                return BrokenCircularAliasResolution();
            }

            state.Apply(result);
            return state.ToResult();
        }

        private void MarkCycle(ModuleAliasNode startNode)
        {
            var start = _stack.IndexOf(startNode);
            if (start < 0)
            {
                return;
            }

            for (var i = start; i < _stack.Count; i++)
            {
                var state = _states[_stack[i]];
                state.Kind = AliasResolutionKind.Circular;
                state.TargetKind = AliasTargetKind.None;
                state.OnCycle = true;
                state.ReportCircular = true;
            }
        }

        private void MarkBrokenCircular(ModuleAliasNode node)
        {
            if (_states.TryGetValue(node, out var state))
            {
                state.Kind = AliasResolutionKind.BrokenCircular;
                state.TargetKind = AliasTargetKind.None;
                state.OnCycle = true;
                state.ReportCircular = true;
                return;
            }

            _states[node] = new AliasResolutionState
            {
                Kind = AliasResolutionKind.BrokenCircular,
                OnCycle = true,
                ReportCircular = true,
            };
        }

        private AliasResolutionResult ResolveAliasReference(
            ModuleAliasNode referringNode,
            ModuleAliasNode targetNode)
        {
            var result = ResolveNode(targetNode);
            if (result.Kind == AliasResolutionKind.BrokenCircular)
            {
                MarkBrokenCircular(referringNode);
                return BrokenCircularAliasResolution();
            }

            if (result.Kind == AliasResolutionKind.Unknown &&
                result.MissingMember is null &&
                result.IsIntrinsicallyBrokenAlias &&
                targetNode.Kind is ModuleAliasNodeKind.EntityImportEquals or
                    ModuleAliasNodeKind.NamespaceAliasImportEquals)
            {
                MarkBrokenCircular(targetNode);
                MarkBrokenCircular(referringNode);
                return BrokenCircularAliasResolution();
            }

            return result;
        }

        private static void MarkCyclicNode(ModuleAliasNode node)
        {
            node.Owner.MarkCyclicModuleAliasPosition(node.Span);
            if (!ReferenceEquals(node.MapsBinder, node.Owner))
            {
                node.MapsBinder.MarkCyclicModuleAliasPosition(node.Span);
            }
        }

        private AliasResolutionResult ResolveNodeTarget(ModuleAliasNode node) =>
            node.Kind switch
            {
                ModuleAliasNodeKind.ImportBinding => ResolveImportBinding(node),
                ModuleAliasNodeKind.RequireImport => ResolveModuleNamespaceSymbol(node.RequireImport!.Target),
                ModuleAliasNodeKind.EntityImportEquals => ResolveEntityImportEquals(node),
                ModuleAliasNodeKind.NamespaceAliasImportEquals => ResolveNamespaceAliasImportEquals(node),
                ModuleAliasNodeKind.ModuleExportSpecifier => ResolveModuleExportSpecifier(node),
                ModuleAliasNodeKind.LocalExportSpecifier => ResolveLocalExportSpecifier(node),
                ModuleAliasNodeKind.ExportDefaultAssignment or ModuleAliasNodeKind.ExportEqualsAssignment =>
                    ResolveExportAssignment(node),
                _ => UnknownAliasResolution(),
            };

        private AliasResolutionResult ResolveImportBinding(ModuleAliasNode node)
        {
            var binding = node.ImportBinding!;
            var target = binding.Target.Binder;
            if (binding.IsNamespace)
            {
                EagerResolveExportedAliases(target);
                return ResolveModuleNamespaceSymbol(target);
            }

            if (binding.IsDefault &&
                _maps.TryGetValue(target, out var targetMaps) &&
                targetMaps.ExportEqualsAlias is { } exportEqualsAlias)
            {
                return ResolveAliasReference(node, exportEqualsAlias);
            }

            if (FindExportedAliasNode(target, binding.ImportedName) is { } targetAlias)
            {
                return ResolveAliasReference(node, targetAlias);
            }

            var lookup = _anchor.Context.LookupExport(target, binding.ImportedName);
            if (lookup.Status == ExportLookupStatus.Found && lookup.Binding is { } exportBinding)
            {
                return GetExportNamespaceTarget(exportBinding) is { } namespaceTarget
                    ? ResolveModuleTarget(namespaceTarget)
                    : ResolveNonNamespaceTarget();
            }

            return UnknownAliasResolution();
        }

        private AliasResolutionResult ResolveEntityImportEquals(ModuleAliasNode node)
        {
            var validation = node.EntityImportEquals!.Value;
            var targetPath = validation.TargetPath;
            if (targetPath.Count == 0)
            {
                return UnknownAliasResolution(intrinsicallyBrokenAlias: true);
            }

            var rootName = targetPath[0];
            ModuleBinder? currentModule = null;
            if (_maps.TryGetValue(node.Owner, out var ownerMaps) &&
                ownerMaps.LocalAliases.TryGetValue(rootName, out var rootAlias))
            {
                if (rootAlias.Kind == ModuleAliasNodeKind.RequireImport)
                {
                    var requireTarget = rootAlias.RequireImport!.Target;
                    EagerResolveExportedAliases(requireTarget);

                    if (targetPath.Count == 1)
                    {
                        return ResolveModuleNamespaceSymbol(requireTarget);
                    }

                    var moduleResolution = ResolveModuleNamespaceSymbol(requireTarget);
                    if (moduleResolution.Kind != AliasResolutionKind.Resolved)
                    {
                        return moduleResolution;
                    }

                    if (moduleResolution.TargetKind != AliasTargetKind.ModuleNamespace)
                    {
                        return UnknownAliasResolution(intrinsicallyBrokenAlias: true);
                    }

                    currentModule = moduleResolution.Module;
                }
                else
                {
                    var rootResolution = ResolveAliasReference(node, rootAlias);
                    if (rootResolution.Kind != AliasResolutionKind.Resolved)
                    {
                        return rootResolution;
                    }

                    if (targetPath.Count == 1)
                    {
                        return rootResolution;
                    }

                    if (rootResolution.TargetKind != AliasTargetKind.ModuleNamespace)
                    {
                        return UnknownAliasResolution(intrinsicallyBrokenAlias: true);
                    }

                    currentModule = rootResolution.Module;
                }
            }
            else if (node.Owner.GetNestedNamespaceBinder(rootName) is { } nestedNamespace)
            {
                currentModule = nestedNamespace;
            }
            else if (node.Owner._module.Values.TryGetValue(rootName, out var rootValue) &&
                     ResolveNamespaceTarget(node.Owner, rootValue) is { } namespaceTarget)
            {
                currentModule = namespaceTarget;
            }

            if (currentModule is null)
            {
                return UnknownAliasResolution(intrinsicallyBrokenAlias: true);
            }

            if (targetPath.Count == 1)
            {
                return ResolveModuleNamespaceSymbol(currentModule);
            }

            for (var i = 1; i < targetPath.Count; i++)
            {
                var isFinal = i == targetPath.Count - 1;
                var span = i < validation.TargetSpans.Count
                    ? validation.TargetSpans[i]
                    : validation.DeclarationSpan;
                if (currentModule is null)
                {
                    return UnknownAliasResolution(intrinsicallyBrokenAlias: true);
                }

                var segmentResolution = ResolveModuleExportSegment(
                    node,
                    currentModule,
                    targetPath[i],
                    span,
                    isFinal);
                if (segmentResolution.Kind != AliasResolutionKind.Resolved)
                {
                    return segmentResolution;
                }

                currentModule = segmentResolution.Module;
                if (!isFinal && currentModule is null)
                {
                    return UnknownAliasResolution(intrinsicallyBrokenAlias: true);
                }
            }

            return currentModule is not null
                ? ResolveModuleTarget(currentModule)
                : ResolveNonNamespaceTarget();
        }

        private AliasResolutionResult ResolveModuleExportSegment(
            ModuleAliasNode referringNode,
            ModuleBinder targetModule,
            string memberName,
            TextSpan span,
            bool isFinal)
        {
            if (FindExportedAliasNode(targetModule, memberName) is { } exportedAlias)
            {
                var aliasResolution = ResolveAliasReference(referringNode, exportedAlias);
                if (aliasResolution.Kind != AliasResolutionKind.Resolved)
                {
                    return aliasResolution;
                }

                if (isFinal)
                {
                    return aliasResolution;
                }

                return aliasResolution.TargetKind is AliasTargetKind.ModuleNamespace or AliasTargetKind.NamespaceScope
                    ? aliasResolution
                    : UnknownAliasResolution();
            }

            var lookup = _anchor.Context.LookupExport(targetModule, memberName);
            if (lookup.Status != ExportLookupStatus.Found || lookup.Binding is not { } binding)
            {
                return MissingAliasResolution(
                    GetModuleNamespaceDisplayName(targetModule),
                    memberName,
                    span,
                    reportCircular: false);
            }

            var namespaceTarget = GetExportNamespaceTarget(binding);
            if (!isFinal)
            {
                return namespaceTarget is not null
                    ? ResolveModuleNamespaceSymbol(namespaceTarget)
                    : UnknownAliasResolution();
            }

            return namespaceTarget is not null
                ? ResolveModuleNamespaceSymbol(namespaceTarget)
                : ResolveNonNamespaceTarget();
        }

        private AliasResolutionResult ResolveModuleExportSpecifier(ModuleAliasNode node)
        {
            var directive = node.ModuleExport!;
            var target = directive.Target;
            if (FindExportedAliasNode(target, directive.ImportedName) is { } exportedAlias)
            {
                return ResolveAliasReference(node, exportedAlias);
            }

            var lookup = _anchor.Context.LookupExport(target, directive.ImportedName);
            if (lookup.Status == ExportLookupStatus.Found && lookup.Binding is { } binding)
            {
                return GetExportNamespaceTarget(binding) is { } namespaceTarget
                    ? ResolveModuleNamespaceSymbol(namespaceTarget)
                    : ResolveNonNamespaceTarget();
            }

            return UnknownAliasResolution();
        }

        private AliasResolutionResult ResolveLocalExportSpecifier(ModuleAliasNode node)
        {
            var directive = node.LocalExport!;
            if (_maps.TryGetValue(node.MapsBinder, out var ownerMaps) &&
                ownerMaps.LocalAliases.TryGetValue(directive.LocalName, out var localAlias))
            {
                return ResolveAliasReference(node, localAlias);
            }

            return node.MapsBinder.DeclaresLocally(directive.LocalName)
                ? ResolveNonNamespaceTarget()
                : UnknownAliasResolution();
        }

        private void EagerResolveExportedAliases(ModuleBinder target)
        {
            if (!_maps.TryGetValue(target, out var targetMaps))
            {
                return;
            }

            foreach (var exportedAlias in targetMaps.ExportedAliases.Values)
            {
                _ = ResolveNode(exportedAlias);
            }
        }

        private AliasResolutionResult ResolveModuleNamespaceSymbol(ModuleBinder target)
        {
            if (_maps.TryGetValue(target, out var targetMaps) &&
                targetMaps.ExportEqualsAlias is { } exportEqualsAlias)
            {
                return ResolveNode(exportEqualsAlias);
            }

            return ResolveModuleTarget(target);
        }

        private ModuleAliasNode? FindExportedAliasNode(ModuleBinder module, string name) =>
            FindExportedAliasNode(
                module,
                name,
                depth: 0,
                new HashSet<(ModuleBinder Module, string Name)>());

        private ModuleAliasNode? FindExportedAliasNode(
            ModuleBinder module,
            string name,
            int depth,
            HashSet<(ModuleBinder Module, string Name)> active)
        {
            if (depth >= MaxAliasResolutionDepth)
            {
                return null;
            }

            if (_maps.TryGetValue(module, out var maps) &&
                maps.ExportedAliases.TryGetValue(name, out var directAlias))
            {
                return directAlias;
            }

            if (name == "default")
            {
                return null;
            }

            var key = (module, name);
            if (!active.Add(key))
            {
                return null;
            }

            try
            {
                if (module._mergedNamespaceBinders is not null)
                {
                    foreach (var merged in module._mergedNamespaceBinders)
                    {
                        if (FindExportedAliasNode(merged, name, depth + 1, active) is { } mergedAlias)
                        {
                            return mergedAlias;
                        }
                    }
                }

                if (module._starExports is not null)
                {
                    foreach (var star in module._starExports)
                    {
                        if (FindExportedAliasNode(star.Target, name, depth + 1, active) is { } starAlias)
                        {
                            return starAlias;
                        }
                    }
                }

                return null;
            }
            finally
            {
                active.Remove(key);
            }
        }

        private AliasResolutionResult ResolveExportAssignment(ModuleAliasNode node)
        {
            if (_maps.TryGetValue(node.Owner, out var maps) &&
                maps.LocalAliases.TryGetValue(node.Name, out var localAlias))
            {
                return ResolveAliasReference(node, localAlias);
            }

            return ResolveLocalSymbolTarget(node.Owner, node.Name);
        }

        private AliasResolutionResult ResolveLocalSymbolTarget(ModuleBinder binder, string name)
        {
            if (_maps.TryGetValue(binder, out var maps) &&
                maps.LocalAliases.TryGetValue(name, out var localAlias))
            {
                return ResolveNode(localAlias);
            }

            if (binder.GetNestedNamespaceBinder(name) is { } nestedNamespace)
            {
                return ResolveModuleTarget(nestedNamespace);
            }

            if (binder._module.Values.TryGetValue(name, out var value))
            {
                if (value is NamespaceValueSymbol { Target: { } namespaceTarget })
                {
                    return ResolveModuleTarget(namespaceTarget);
                }

                if (value.Type is ModuleNamespaceType namespaceType)
                {
                    return ResolveModuleTarget(namespaceType.Target);
                }

                if (value is ImportedValueSymbol &&
                    ResolveNamespaceTarget(binder, value) is { } resolvedNamespace)
                {
                    return ResolveModuleTarget(resolvedNamespace);
                }

                return ResolveNonNamespaceTarget();
            }

            return binder._module.Types.ContainsKey(name)
                ? ResolveNonNamespaceTarget()
                : UnknownAliasResolution();
        }

        private AliasResolutionResult ResolveNamespaceAliasImportEquals(ModuleAliasNode node)
        {
            var validation = node.NamespaceAliasImportEquals!.Value;
            var targetPath = validation.TargetPath;
            if (targetPath.Count == 0)
            {
                return UnknownAliasResolution(intrinsicallyBrokenAlias: true);
            }

            if (!TryResolveNamespaceAliasLexicalRoot(
                    node,
                    validation,
                    targetPath[0],
                    out var current))
            {
                return UnknownAliasResolution(intrinsicallyBrokenAlias: true);
            }

            if (current.Kind != AliasResolutionKind.Resolved)
            {
                return current;
            }

            if (targetPath.Count == 1)
            {
                return current.TargetKind is AliasTargetKind.NamespaceScope or AliasTargetKind.ModuleNamespace
                    ? current
                    : UnknownAliasResolution(intrinsicallyBrokenAlias: true);
            }

            if (current.TargetKind is not (AliasTargetKind.NamespaceScope or AliasTargetKind.ModuleNamespace))
            {
                return UnknownAliasResolution(intrinsicallyBrokenAlias: true);
            }

            var reportCircular = IsTopLevelNamespaceAlias(node.Owner, validation);
            for (var i = 1; i < targetPath.Count; i++)
            {
                var isFinal = i == targetPath.Count - 1;
                var span = i < validation.TargetSpans.Count
                    ? validation.TargetSpans[i]
                    : validation.DeclarationSpan;
                current = current.TargetKind switch
                {
                    AliasTargetKind.NamespaceScope => ResolveNamespaceAliasScopeSegment(
                        node,
                        current.Scope!,
                        targetPath[i],
                        span,
                        isFinal,
                        reportCircular),
                    AliasTargetKind.ModuleNamespace => ResolveModuleSegment(
                        node,
                        current.Module!,
                        targetPath[i],
                        span,
                        isFinal,
                        reportCircular),
                    _ => UnknownAliasResolution(),
                };
                if (current.Kind != AliasResolutionKind.Resolved)
                {
                    return current;
                }
            }

            return current;
        }

        private static bool IsTopLevelNamespaceAlias(
            ModuleBinder owner,
            NamespaceAliasValidation validation) =>
            validation.IsExported &&
            owner.NamespacePath.Count + validation.NamespacePath.Count <= 1;

        private bool TryResolveNamespaceAliasLexicalRoot(
            ModuleAliasNode node,
            NamespaceAliasValidation validation,
            string name,
            out AliasResolutionResult result)
        {
            foreach (var scope in node.Owner._resolver.GetNamespaceLookupChain(validation.BlockScope))
            {
                if (!scope.Namespaces.TryGetValue(name, out var child))
                {
                    continue;
                }

                result = ResolveNamespaceScopeReference(node, child);
                return true;
            }

            var rootPath = new[] { name };
            if (node.Owner._resolver.FindNamespaceScopeUnresolved(rootPath, count: 1) is { } rootScope)
            {
                result = ResolveNamespaceScopeReference(node, rootScope);
                return true;
            }

            for (var binder = node.MapsBinder; binder is not null; binder = binder._parentNamespaceBinder)
            {
                if (!binder._module.Values.TryGetValue(name, out var value))
                {
                    continue;
                }

                if (value is NamespaceValueSymbol { Target: { } namespaceTarget })
                {
                    result = ResolveModuleNamespaceSymbol(namespaceTarget);
                    return true;
                }

                if (value.Type is ModuleNamespaceType namespaceType)
                {
                    result = ResolveModuleNamespaceSymbol(namespaceType.Target);
                    return true;
                }

                if (value is ImportedValueSymbol or NamespaceValueSymbol &&
                    ResolveNamespaceTarget(binder, value) is { } resolvedModule)
                {
                    result = ResolveModuleNamespaceSymbol(resolvedModule);
                    return true;
                }
            }

            result = UnknownAliasResolution();
            return false;
        }

        private AliasResolutionResult ResolveNamespaceScopeReference(
            ModuleAliasNode referringNode,
            NamespaceScope scope)
        {
            if (scope.AliasTargetPath is not { Count: > 0 })
            {
                return ResolveScopeTarget(scope);
            }

            if (_namespaceAliasNodeByScope.TryGetValue(scope, out var aliasNode))
            {
                return ResolveAliasReference(referringNode, aliasNode);
            }

            var owner = referringNode.Owner;
            var resolved = owner._resolver.ResolveNamespaceAliasScope(scope);
            return !ReferenceEquals(resolved, scope) &&
                   resolved.AliasTargetPath is not { Count: > 0 }
                ? ResolveScopeTarget(resolved)
                : UnknownAliasResolution();
        }

        private AliasResolutionResult ResolveNamespaceAliasScopeSegment(
            ModuleAliasNode referringNode,
            NamespaceScope scope,
            string name,
            TextSpan span,
            bool isFinal,
            bool reportCircular)
        {
            if (scope.ExportedNamespaces.Contains(name) &&
                scope.Namespaces.TryGetValue(name, out var child))
            {
                var resolved = ResolveNamespaceScopeReference(referringNode, child);
                if (resolved.Kind != AliasResolutionKind.Resolved)
                {
                    return resolved;
                }

                if (isFinal)
                {
                    return resolved;
                }

                return resolved.TargetKind is AliasTargetKind.NamespaceScope or AliasTargetKind.ModuleNamespace
                    ? resolved
                    : UnknownAliasResolution();
            }

            if (isFinal &&
                (scope.ExportedTypes.ContainsKey(name) || scope.ExportedValues.ContainsKey(name)))
            {
                return ResolveNonNamespaceTarget();
            }

            return MissingAliasResolution(
                GetNamespaceScopeDisplayName(scope),
                name,
                span,
                reportCircular);
        }

        private AliasResolutionResult ResolveModuleSegment(
            ModuleAliasNode referringNode,
            ModuleBinder module,
            string name,
            TextSpan span,
            bool isFinal,
            bool reportCircular)
        {
            if (FindExportedAliasNode(module, name) is { } exportedAlias)
            {
                var aliasResolution = ResolveAliasReference(referringNode, exportedAlias);
                if (aliasResolution.Kind != AliasResolutionKind.Resolved)
                {
                    return aliasResolution;
                }

                if (isFinal)
                {
                    return aliasResolution;
                }

                return aliasResolution.TargetKind is AliasTargetKind.NamespaceScope or AliasTargetKind.ModuleNamespace
                    ? aliasResolution
                    : UnknownAliasResolution();
            }

            var lookup = _anchor.Context.LookupExport(module, name);
            if (lookup.Status != ExportLookupStatus.Found || lookup.Binding is not { } binding)
            {
                return MissingAliasResolution(
                    GetModuleNamespaceDisplayName(module),
                    name,
                    span,
                    reportCircular);
            }

            var namespaceTarget = GetExportNamespaceTarget(binding);
            if (!isFinal)
            {
                return namespaceTarget is not null
                    ? ResolveModuleNamespaceSymbol(namespaceTarget)
                    : MissingAliasResolution(
                        GetModuleNamespaceDisplayName(module),
                        name,
                        span,
                        reportCircular);
            }

            return namespaceTarget is not null
                ? ResolveModuleNamespaceSymbol(namespaceTarget)
                : ResolveNonNamespaceTarget();
        }
    }
}
