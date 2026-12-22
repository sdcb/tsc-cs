using System.Collections.ObjectModel;
using TypeScriptCS.Diagnostics;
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

internal sealed class ModuleLinkContext
{
    private readonly Dictionary<string, SourceModule> _modules;
    private readonly ReadOnlyCollection<SourceModule> _orderedModules;

    public ModuleLinkContext(IEnumerable<SourceModule> modules)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        _modules = new Dictionary<string, SourceModule>(comparer);
        var ordered = new List<SourceModule>();
        foreach (var module in modules)
        {
            if (_modules.TryAdd(module.FilePath, module))
            {
                ordered.Add(module);
            }
        }

        _orderedModules = ordered.AsReadOnly();
    }

    public IReadOnlyList<SourceModule> Modules => _orderedModules;

    public SourceModule? GetModule(string filePath) => _modules.GetValueOrDefault(filePath);

    public void BindModules(BundledLibraryLoader? libraries)
    {
        var binders = new List<ModuleBinder>(_orderedModules.Count);
        foreach (var module in _orderedModules)
        {
            var checker = new Checker(module, this, libraries);
            module.Checker = checker;
            var binder = new ModuleBinder(module, this, checker.Resolver);
            module.Binder = binder;
            binders.Add(binder);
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

        foreach (var binder in binders)
        {
            binder.BindExports();
        }

        foreach (var binder in binders)
        {
            binder.ValidateBindings();
        }
    }

    public ExportLookupResult LookupExport(ModuleBinder module, string exportName)
    {
        var active = new HashSet<ExportLookupKey>();
        return module.ResolveExportCore(exportName, active);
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

    private static void ReportCrossFileNamespaceMerges(IReadOnlyList<ModuleBinder> binders)
    {
        var scriptBinders = binders.Where(static binder => !binder.Module.Syntax.IsExternalModule).ToArray();
        if (scriptBinders.Length < 2)
        {
            return;
        }

        foreach (var binder in scriptBinders)
        {
            var otherValueNames = scriptBinders
                .Where(other => !ReferenceEquals(other, binder))
                .SelectMany(static other => other.Module.Syntax.Statements)
                .Select(static statement => statement switch
                {
                    ClassDeclarationSyntax @class => @class.Name?.Value,
                    FunctionDeclarationSyntax function => function.Name.Value,
                    _ => null,
                })
                .Where(static name => name is not null)
                .ToHashSet(StringComparer.Ordinal);
            if (otherValueNames.Count == 0)
            {
                continue;
            }

            foreach (var statement in binder.Module.Syntax.Statements)
            {
                if (statement is ModuleDeclarationSyntax { Name: IdentifierNameSyntax namespaceName } &&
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

internal sealed class ModuleBinder
{
    private readonly SourceModule _module;
    private readonly TypeResolver _resolver;
    private readonly Dictionary<string, ExportBinding> _directExports = new(StringComparer.Ordinal);
    private readonly List<LocalExportDirective> _localExports = [];
    private readonly List<ModuleExportDirective> _moduleExports = [];
    private readonly List<StarExportDirective> _starExports = [];
    private readonly List<ImportValidation> _importValidations = [];

    public ModuleBinder(SourceModule module, ModuleLinkContext context, TypeResolver resolver)
    {
        _module = module;
        Context = context;
        _resolver = resolver;
    }

    public ModuleLinkContext Context { get; }

    public SourceModule Module => _module;

    public void RegisterDeclarations()
    {
        foreach (var statement in _module.Syntax.Statements)
        {
            switch (statement)
            {
                case InterfaceDeclarationSyntax declaration:
                    var interfaceSymbol = new InterfaceSymbol(declaration, _resolver);
                    RegisterType(interfaceSymbol, declaration.Name.Span);
                    AddDeclarationExport(declaration.Modifiers, interfaceSymbol, valueSymbol: null);
                    break;
                case TypeAliasDeclarationSyntax declaration:
                    var aliasSymbol = new TypeAliasSymbol(declaration, _resolver);
                    RegisterType(aliasSymbol, declaration.Name.Span);
                    AddDeclarationExport(declaration.Modifiers, aliasSymbol, valueSymbol: null);
                    break;
                case ClassDeclarationSyntax declaration:
                    var className = declaration.Name?.Value ?? "default";
                    var classSymbol = new ClassSymbol(className, declaration, _resolver);
                    RegisterType(classSymbol, declaration.Name?.Span ?? declaration.Span);
                    AddDeclarationExport(declaration.Modifiers, classSymbol, valueSymbol: null);
                    break;
                case EnumDeclarationSyntax declaration:
                    var enumSymbol = new EnumSymbol(declaration);
                    RegisterType(enumSymbol, declaration.Name.Span);
                    AddDeclarationExport(declaration.Modifiers, enumSymbol, valueSymbol: null);
                    break;
                case ModuleDeclarationSyntax { Name: IdentifierNameSyntax namespaceName, ModuleBlock: { } namespaceBlock }:
                    RegisterNamespaceDeclarations([namespaceName.Value], namespaceBlock);
                    break;
            }
        }

        foreach (var statement in _module.Syntax.Statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax variableStatement:
                    var isConst = variableStatement.DeclarationList.DeclarationKind == SyntaxKind.ConstKeyword;
                    var isDefaultVariable = IsDefaultExport(variableStatement.Modifiers);
                    for (var index = 0; index < variableStatement.DeclarationList.Declarations.Count; index++)
                    {
                        var declaration = variableStatement.DeclarationList.Declarations[index];
                        var symbol = new ValueSymbol(declaration.Name.Value, declaration.Name.Span)
                        {
                            Modifiers = variableStatement.Modifiers,
                            IsConst = isConst,
                            VariableDeclaration = declaration,
                        };
                        RegisterValue(symbol);
                        if (IsExported(variableStatement.Modifiers) && (!isDefaultVariable || index == 0))
                        {
                            var exportName = isDefaultVariable ? "default" : declaration.Name.Value;
                            AddDirectExport(exportName, typeSymbol: null, symbol);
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
                    RegisterValue(functionSymbol);
                    AddDeclarationExport(functionDeclaration.Modifiers, typeSymbol: null, functionSymbol);
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    var className = classDeclaration.Name?.Value ?? "default";
                    var classValue = new ValueSymbol(className, classDeclaration.Name?.Span ?? classDeclaration.Span)
                    {
                        Modifiers = classDeclaration.Modifiers,
                        ClassDeclaration = classDeclaration,
                        DeclarationTypeSymbol = _module.Types.GetValueOrDefault(className),
                    };
                    RegisterValue(classValue);
                    AddDeclarationExport(classDeclaration.Modifiers, typeSymbol: null, classValue);
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    var enumValue = new ValueSymbol(enumDeclaration.Name.Value, enumDeclaration.Name.Span)
                    {
                        Modifiers = enumDeclaration.Modifiers,
                        EnumDeclaration = enumDeclaration,
                        DeclarationTypeSymbol = _module.Types.GetValueOrDefault(enumDeclaration.Name.Value),
                    };
                    RegisterValue(enumValue);
                    AddDeclarationExport(enumDeclaration.Modifiers, typeSymbol: null, enumValue);
                    break;
                case ModuleDeclarationSyntax { Name: IdentifierNameSyntax namespaceName, ModuleBlock: { } moduleBlock } moduleDeclaration:
                    RegisterValue(CreateNamespaceValueSymbol(namespaceName, moduleBlock));
                    AddDeclarationExport(moduleDeclaration.Modifiers, typeSymbol: null, _module.Values.GetValueOrDefault(namespaceName.Value));
                    break;
            }
        }
    }

    private ValueSymbol CreateNamespaceValueSymbol(IdentifierNameSyntax name, ModuleBlockSyntax block)
    {
        var properties = new List<TsProperty>();
        foreach (var statement in block.Statements)
        {
            if ((statement switch
                {
                    VariableStatementSyntax variable => variable.Modifiers,
                    FunctionDeclarationSyntax function => function.Modifiers,
                    ClassDeclarationSyntax @class => @class.Modifiers,
                    EnumDeclarationSyntax @enum => @enum.Modifiers,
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
                            ? _resolver.ResolveType(declaration.Type)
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
            }
        }

        return new ValueSymbol(name.Value, name.Span)
        {
            Type = new ObjectType(name.Value, () => properties),
            IsTypeResolved = true,
        };
    }

    public void BindImports()
    {
        foreach (var statement in _module.Syntax.Statements)
        {
            if (statement is ImportEqualsDeclarationSyntax importEquals)
            {
                BindImportEquals(importEquals);
                continue;
            }

            if (statement is not ImportDeclarationSyntax import)
            {
                continue;
            }

            var edge = _module.Edges[import];
            var target = edge.Resolution is null ? null : Context.GetModule(edge.Resolution.FilePath);
            var targetBinder = target?.Binder;
            var hasBinding = import.DefaultImport is not null || import.NamespaceImport is not null || import.NamedImports.Count > 0;
            _module.Imports.Add(new ModuleImport(edge.Specifier, target?.FilePath, import.IsTypeOnly, edge.SpecifierSpan));

            if (target is null)
            {
                ReportMissingModule(edge);
                BindMissingModuleImports(import);
                continue;
            }

            if (hasBinding && !target.Syntax.IsExternalModule)
            {
                ReportNotAModule(edge, target);
            }

            var validateTarget = target.Syntax.IsExternalModule;
            if (import.DefaultImport is { } defaultImport)
            {
                var defaultValueAlias = BindAlias(defaultImport.Value, defaultImport.Span, "default", import.IsTypeOnly, targetBinder);
                if (validateTarget)
                {
                    _importValidations.Add(new ImportValidation(edge, target, "default", defaultImport.Span, IsDefault: true, defaultValueAlias));
                }
            }

            if (import.NamespaceImport is { } namespaceImport)
            {
                var symbol = new NamespaceValueSymbol(validateTarget ? targetBinder : null, namespaceImport.Value, namespaceImport.Span, import.IsTypeOnly);
                symbol.Type = symbol.NamespaceType is { } namespaceType ? namespaceType : ErrorType.Instance;
                symbol.IsTypeResolved = true;
                RegisterImportedValue(symbol);
            }

            foreach (var specifier in import.NamedImports)
            {
                var isTypeOnly = import.IsTypeOnly || specifier.IsTypeOnly;
                BindAlias(specifier.LocalName.Value, specifier.LocalName.Span, specifier.ImportedName.Value, isTypeOnly, targetBinder);
                if (validateTarget)
                {
                    _importValidations.Add(new ImportValidation(edge, target, specifier.ImportedName.Value, specifier.ImportedName.Span, IsDefault: false));
                }
            }
        }
    }

    private void BindImportEquals(ImportEqualsDeclarationSyntax importEquals)
    {
        if (importEquals.ModuleReference is not ExternalModuleReferenceSyntax || !_module.Edges.TryGetValue(importEquals, out var edge))
        {
            return;
        }

        var target = edge.Resolution is null ? null : Context.GetModule(edge.Resolution.FilePath);
        _module.Imports.Add(new ModuleImport(edge.Specifier, target?.FilePath, importEquals.IsTypeOnly, edge.SpecifierSpan));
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

        var symbol = new NamespaceValueSymbol(isExternalModule ? target.Binder : null, importEquals.Name.Value, importEquals.Name.Span, importEquals.IsTypeOnly);
        symbol.Type = symbol.NamespaceType is { } namespaceType ? namespaceType : ErrorType.Instance;
        symbol.IsTypeResolved = true;
        RegisterImportedValue(symbol);
    }

    public void BindExports()
    {
        foreach (var statement in _module.Syntax.Statements)
        {
            if (statement is ExportAssignmentSyntax assignment)
            {
                BindExportAssignment(assignment);
                continue;
            }

            if (statement is ImportEqualsDeclarationSyntax importEquals && IsExported(importEquals.Modifiers))
            {
                if (_module.Values.TryGetValue(importEquals.Name.Value, out var valueSymbol))
                {
                    _directExports[importEquals.Name.Value] = new ExportBinding(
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

            if (export.ModuleSpecifier is null)
            {
                foreach (var specifier in export.NamedExports)
                {
                    _localExports.Add(new LocalExportDirective(
                        specifier.LocalName.Value,
                        specifier.ExportedName.Value,
                        export.IsTypeOnly || specifier.IsTypeOnly,
                        specifier.LocalName.Span));
                }

                continue;
            }

            var edge = _module.Edges[export];
            var target = edge.Resolution is null ? null : Context.GetModule(edge.Resolution.FilePath);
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

            var targetBinder = target.Binder;
            if (export.NamespaceExport is { } namespaceExport)
            {
                var namespaceSymbol = new NamespaceValueSymbol(targetBinder, namespaceExport.Value, namespaceExport.Span, export.IsTypeOnly);
                namespaceSymbol.Type = namespaceSymbol.NamespaceType is { } namespaceType ? namespaceType : ErrorType.Instance;
                namespaceSymbol.IsTypeResolved = true;
                AddDirectExport(namespaceExport.Value, typeSymbol: null, namespaceSymbol, export.IsTypeOnly);
                continue;
            }

            if (export.NamedExports.Count == 0)
            {
                _starExports.Add(new StarExportDirective(targetBinder, edge.RawSpecifier, export.Span, export.IsTypeOnly));
                continue;
            }

            foreach (var specifier in export.NamedExports)
            {
                _moduleExports.Add(new ModuleExportDirective(
                    targetBinder,
                    edge.Specifier,
                    specifier.LocalName.Value,
                    specifier.ExportedName.Value,
                    export.IsTypeOnly || specifier.IsTypeOnly,
                    specifier));
            }
        }
    }

    private void BindExportAssignment(ExportAssignmentSyntax assignment)
    {
        if (assignment.IsExportEquals)
        {
            return;
        }

        if (assignment.Expression is IdentifierExpressionSyntax identifier &&
            _module.Values.TryGetValue(identifier.Value, out var existing))
        {
            AddDirectExport("default", typeSymbol: null, existing);
            return;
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

    public void ValidateBindings()
    {
        foreach (var validation in _importValidations)
        {
            var targetBinder = validation.Target.Binder;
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

                var namedExports = targetBinder.GetNamedExportNames();
                var moduleId = Quote(validation.Target.ModuleId);
                if (namedExports.Count == 1)
                {
                    Report(
                        validation.Span,
                        2613,
                        $"Module '{moduleId}' has no default export. Did you mean to use 'import {{ {namedExports[0]} }} from {moduleId}' instead?");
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

        foreach (var directive in _localExports)
        {
            if (!DeclaresLocally(directive.LocalName))
            {
                Report(directive.Span, 2304, DiagnosticMessages.Format(2304, directive.LocalName));
            }
        }

        foreach (var directive in _moduleExports)
        {
            var result = directive.Target.ResolveExportCore(directive.ImportedName, new HashSet<ExportLookupKey>());
            if (result.Status != ExportLookupStatus.Found)
            {
                Report(
                    directive.Specifier.LocalName.Span,
                    2305,
                    DiagnosticMessages.Format(2305, Quote(directive.ModuleSpecifier), directive.ImportedName));
            }
        }

        ValidateStarExportConflicts();
    }

    private void ValidateStarExportConflicts()
    {
        if (_starExports.Count < 2)
        {
            return;
        }

        var firstExports = new Dictionary<string, StarExportOrigin>(StringComparer.Ordinal);
        foreach (var star in _starExports)
        {
            foreach (var name in star.Target.GetNamedExportNames())
            {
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

    private bool IsExplicitlyExported(string name) =>
        _directExports.ContainsKey(name) ||
        _localExports.Any(export => export.ExportedName == name) ||
        _moduleExports.Any(export => export.ExportedName == name);

    private static bool SameExportBinding(ExportBinding left, ExportBinding right) =>
        ReferenceEquals(left.Owner, right.Owner) &&
        ReferenceEquals(left.TypeSymbol, right.TypeSymbol) &&
        ReferenceEquals(left.ValueSymbol, right.ValueSymbol) &&
        left.IsTypeOnly == right.IsTypeOnly;

    internal ExportLookupResult ResolveExportCore(string exportName, HashSet<ExportLookupKey> active)
    {
        var key = new ExportLookupKey(this, exportName);
        if (!active.Add(key))
        {
            return ExportLookupResult.Circular;
        }

        try
        {
            if (_directExports.TryGetValue(exportName, out var direct))
            {
                return new ExportLookupResult(ExportLookupStatus.Found, direct);
            }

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

            foreach (var moduleExport in _moduleExports)
            {
                if (moduleExport.ExportedName != exportName)
                {
                    continue;
                }

                var result = moduleExport.Target.ResolveExportCore(moduleExport.ImportedName, active);
                if (result.Status == ExportLookupStatus.Found && result.Binding is { } binding && moduleExport.IsTypeOnly)
                {
                    return new ExportLookupResult(
                        ExportLookupStatus.Found,
                        new ExportBinding(binding.Owner, binding.TypeSymbol, binding.ValueSymbol, isTypeOnly: true));
                }

                return result;
            }

            if (exportName == "default")
            {
                return ExportLookupResult.NotFound;
            }

            var starMatch = default(ExportLookupResult);
            var hasStarMatch = false;
            var sawCycle = false;
            foreach (var star in _starExports)
            {
                var result = star.Target.ResolveExportCore(exportName, active);
                if (result.Status == ExportLookupStatus.Found && result.Binding is { } starBinding && star.IsTypeOnly)
                {
                    result = new ExportLookupResult(
                        ExportLookupStatus.Found,
                        new ExportBinding(starBinding.Owner, starBinding.TypeSymbol, starBinding.ValueSymbol, isTypeOnly: true));
                }

                if (result.Status == ExportLookupStatus.Found && !hasStarMatch)
                {
                    starMatch = result;
                    hasStarMatch = true;
                }
                else if (result.Status == ExportLookupStatus.Circular)
                {
                    sawCycle = true;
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

    internal IReadOnlyList<string> GetNamedExportNames()
    {
        var names = new List<string>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var visitedModules = new HashSet<ModuleBinder>(ReferenceEqualityComparer.Instance);
        CollectExportedNames(this, names, seenNames, visitedModules);
        return names;
    }

    internal bool DeclaresLocally(string name) => _module.Types.ContainsKey(name) || _module.Values.ContainsKey(name);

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

        foreach (var name in binder._directExports.Keys)
        {
            AddName(name);
        }

        foreach (var local in binder._localExports)
        {
            AddName(local.ExportedName);
        }

        foreach (var moduleExport in binder._moduleExports)
        {
            AddName(moduleExport.ExportedName);
        }

        foreach (var star in binder._starExports)
        {
            CollectExportedNames(star.Target, names, seenNames, visitedModules);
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
        foreach (var directive in _localExports)
        {
            if (directive.LocalName == localName && directive.ExportedName != localName)
            {
                return directive.ExportedName;
            }
        }

        return null;
    }

    private ImportedValueSymbol BindAlias(string localName, TextSpan span, string importedName, bool isTypeOnly, ModuleBinder? target)
    {
        var typeSymbol = new ImportedTypeSymbol(this, target, importedName, localName, span, isTypeOnly);
        var valueSymbol = new ImportedValueSymbol(this, target, importedName, localName, span, isTypeOnly);
        RegisterImportedAlias(typeSymbol, valueSymbol);
        return valueSymbol;
    }

    internal bool CanHaveSyntheticDefault()
    {
        if (_module.IsDeclarationFile)
        {
            return ResolveExportCore("__esModule", new HashSet<ExportLookupKey>()).Status != ExportLookupStatus.Found;
        }

        return _module.Syntax.Statements
            .OfType<ExportAssignmentSyntax>()
            .Any(static assignment => assignment.IsExportEquals);
    }

    private void BindMissingModuleImports(ImportDeclarationSyntax import)
    {
        if (import.DefaultImport is { } defaultImport)
        {
            BindErrorBinding(defaultImport.Value, defaultImport.Span, import.IsTypeOnly);
        }

        foreach (var specifier in import.NamedImports)
        {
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
        if (_module.Types.TryGetValue(symbol.Name, out var existing))
        {
            if (existing is ClassSymbol or InterfaceSymbol && symbol is ClassSymbol or InterfaceSymbol)
            {
                if (symbol is ClassSymbol)
                {
                    _module.Types[symbol.Name] = symbol;
                }

                return;
            }

            Report(span, 2300, DiagnosticMessages.Format(2300, symbol.Name));
            return;
        }

        _module.Types[symbol.Name] = symbol;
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
                case ModuleDeclarationSyntax { Name: IdentifierNameSyntax nestedName, ModuleBlock: { } nestedBlock }:
                    RegisterNamespaceDeclarations([.. namespacePath, nestedName.Value], nestedBlock);
                    break;
            }
        }
    }

    private void RegisterValue(ValueSymbol symbol)
    {
        if (_module.Values.TryGetValue(symbol.Name, out var existing))
        {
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

            Report(symbol.Span, 2300, DiagnosticMessages.Format(2300, symbol.Name));
            return;
        }

        _module.Values[symbol.Name] = symbol;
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

    private void RegisterImportedValue(ValueSymbol symbol)
    {
        if (!_module.Values.TryAdd(symbol.Name, symbol))
        {
            Report(symbol.Span, 2300, DiagnosticMessages.Format(2300, symbol.Name));
        }
    }

    private void AddDeclarationExport(SyntaxModifiers modifiers, TypeSymbol? typeSymbol, ValueSymbol? valueSymbol)
    {
        if (!IsExported(modifiers))
        {
            return;
        }

        var exportName = IsDefaultExport(modifiers) ? "default" : (typeSymbol?.Name ?? valueSymbol!.Name);
        AddDirectExport(exportName, typeSymbol, valueSymbol);
    }

    private void AddDirectExport(string exportName, TypeSymbol? typeSymbol, ValueSymbol? valueSymbol, bool isTypeOnly = false)
    {
        if (_directExports.TryGetValue(exportName, out var existing))
        {
            _directExports[exportName] = new ExportBinding(
                this,
                existing.TypeSymbol ?? typeSymbol,
                existing.ValueSymbol ?? valueSymbol,
                isTypeOnly: existing.IsTypeOnly || isTypeOnly);
            return;
        }

        _directExports[exportName] = new ExportBinding(this, typeSymbol, valueSymbol, isTypeOnly);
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

    private static bool IsExported(SyntaxModifiers modifiers) => (modifiers & SyntaxModifiers.Export) != 0;

    private static bool IsDefaultExport(SyntaxModifiers modifiers) => (modifiers & SyntaxModifiers.Default) != 0;

    private static string Quote(string value) => $"\"{value}\"";

    private sealed record LocalExportDirective(string LocalName, string ExportedName, bool IsTypeOnly, TextSpan Span);

    private sealed record ModuleExportDirective(
        ModuleBinder Target,
        string ModuleSpecifier,
        string ImportedName,
        string ExportedName,
        bool IsTypeOnly,
        ExportSpecifierSyntax Specifier);

    private sealed record ImportValidation(
        ModuleEdge Edge,
        SourceModule Target,
        string ImportedName,
        TextSpan Span,
        bool IsDefault,
        ImportedValueSymbol? ValueAlias = null);

    private sealed record StarExportDirective(ModuleBinder Target, string RawSpecifier, TextSpan StatementSpan, bool IsTypeOnly);

    private sealed record StarExportOrigin(StarExportDirective Star, ExportBinding Binding);
}
