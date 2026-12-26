using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

internal sealed partial class ModuleBinder
{
    private readonly record struct NamespaceAliasValidation(
        IReadOnlyList<string> NamespacePath,
        string AliasName,
        IReadOnlyList<string> TargetPath,
        bool IsExported,
        TextSpan DeclarationSpan,
        IReadOnlyDictionary<string, SymbolFlags> BlockDeclarations);

    private readonly record struct DefaultExportDeclaration(
        SymbolFlags Flags,
        SymbolFlags Excludes,
        TextSpan ErrorSpan);

    private sealed class DefaultExportState
    {
        public SymbolFlags Flags { get; set; }

        public List<TextSpan> Declarations { get; } = [];
    }

    private List<NamespaceAliasValidation>? _namespaceAliasValidations;

    private void AddNamespaceAliasValidation(
        IReadOnlyList<string> namespacePath,
        string aliasName,
        IReadOnlyList<string> targetPath,
        bool isExported,
        TextSpan declarationSpan,
        IReadOnlyDictionary<string, SymbolFlags> blockDeclarations)
    {
        (_namespaceAliasValidations ??= []).Add(new NamespaceAliasValidation(
            namespacePath.ToArray(),
            aliasName,
            targetPath.ToArray(),
            isExported,
            declarationSpan,
            blockDeclarations));
    }

    private void ValidateNamespaceAliasConflicts()
    {
        if (_namespaceAliasValidations is null)
        {
            return;
        }

        ReportCircularNamespaceAliases(_namespaceAliasValidations);

        foreach (var validation in _namespaceAliasValidations)
        {
            SymbolFlags existingFlags;
            if (validation.IsExported)
            {
                var scope = _resolver.FindNamespaceScope(validation.NamespacePath);
                existingFlags = scope is null
                    ? SymbolFlags.None
                    : GetExportedMemberDeclarationFlags(scope, validation.AliasName);
            }
            else
            {
                existingFlags = validation.BlockDeclarations.TryGetValue(validation.AliasName, out var blockFlags)
                    ? blockFlags
                    : SymbolFlags.None;
            }

            var excludedMeanings = GetExcludedAliasMeanings(existingFlags);
            if (excludedMeanings == SymbolFlags.None)
            {
                continue;
            }

            var targetFlags = ResolveNamespaceAliasTargetFlags(
                validation.TargetPath,
                validation.NamespacePath);
            if ((targetFlags & excludedMeanings) == 0)
            {
                continue;
            }

            Report(
                validation.DeclarationSpan,
                2440,
                DiagnosticMessages.Format(2440, validation.AliasName));
        }
    }

    private void ReportCircularNamespaceAliases(IReadOnlyList<NamespaceAliasValidation> validations)
    {
        var aliasesByKey = new Dictionary<string, NamespaceAliasValidation>(StringComparer.Ordinal);
        foreach (var validation in validations)
        {
            aliasesByKey.TryAdd(GetNamespaceAliasKey(validation.NamespacePath, validation.AliasName), validation);
        }

        var reportedStarts = new HashSet<int>();
        foreach (var validation in validations)
        {
            var startKey = GetNamespaceAliasKey(validation.NamespacePath, validation.AliasName);
            var visited = new HashSet<string>(StringComparer.Ordinal) { startKey };
            var current = validation;
            while (TryGetNamespaceAliasTarget(current, aliasesByKey, out var target))
            {
                var targetKey = GetNamespaceAliasKey(target.NamespacePath, target.AliasName);
                if (targetKey == startKey)
                {
                    if (reportedStarts.Add(validation.DeclarationSpan.Start))
                    {
                        Report(
                            validation.DeclarationSpan,
                            2303,
                            DiagnosticMessages.Format(2303, validation.AliasName));
                    }

                    break;
                }

                if (!visited.Add(targetKey))
                {
                    break;
                }

                current = target;
            }
        }
    }

    private static bool TryGetNamespaceAliasTarget(
        NamespaceAliasValidation validation,
        IReadOnlyDictionary<string, NamespaceAliasValidation> aliasesByKey,
        out NamespaceAliasValidation target)
    {
        if (validation.TargetPath.Count == 0)
        {
            target = default;
            return false;
        }

        for (var prefixLength = validation.NamespacePath.Count; prefixLength >= 0; prefixLength--)
        {
            var candidateLength = prefixLength + validation.TargetPath.Count;
            var candidateNamespace = new string[candidateLength - 1];
            for (var i = 0; i < prefixLength; i++)
            {
                candidateNamespace[i] = validation.NamespacePath[i];
            }

            for (var i = 0; i < validation.TargetPath.Count - 1; i++)
            {
                candidateNamespace[prefixLength + i] = validation.TargetPath[i];
            }

            var candidateName = validation.TargetPath[^1];
            if (aliasesByKey.TryGetValue(GetNamespaceAliasKey(candidateNamespace, candidateName), out target))
            {
                return true;
            }
        }

        target = default;
        return false;
    }

    private static string GetNamespaceAliasKey(IReadOnlyList<string> namespacePath, string aliasName) =>
        string.Join('\u0001', namespacePath) + '\u0002' + aliasName;

    // Provenance: pinned typescript-go internal/checker/checker.go checkAliasSymbol.
    // The alias declaration merges with declarations in its target symbol table; a target
    // that supplies a meaning already present on that merged symbol is reported as TS2440.
    private static SymbolFlags GetExcludedAliasMeanings(SymbolFlags symbolFlags)
    {
        var excluded = SymbolFlags.None;
        if ((symbolFlags & (SymbolFlags.Value | SymbolFlags.ExportValue)) != 0)
        {
            excluded |= SymbolFlags.Value;
        }

        if ((symbolFlags & SymbolFlags.Type) != 0)
        {
            excluded |= SymbolFlags.Type;
        }

        if ((symbolFlags & SymbolFlags.Namespace) != 0)
        {
            excluded |= SymbolFlags.Namespace;
        }

        return excluded;
    }

    private static SymbolFlags GetExportedMemberDeclarationFlags(NamespaceScope scope, string name)
    {
        var flags = SymbolFlags.None;
        if (scope.ExportedTypes.TryGetValue(name, out var typeSymbol))
        {
            flags |= SymbolFlagsAdapter.GetFlags(typeSymbol);
        }

        if (scope.ExportedValues.TryGetValue(name, out var valueSymbol))
        {
            flags |= SymbolFlagsAdapter.GetFlags(valueSymbol);
        }

        if (scope.ExportedNamespaces.Contains(name) &&
            (!scope.Namespaces.TryGetValue(name, out var nested) ||
             nested.AliasTargetPath is not { Count: > 0 }))
        {
            flags |= SymbolFlags.NamespaceModule;
        }

        return flags;
    }

    private SymbolFlags ResolveNamespaceAliasTargetFlags(
        IReadOnlyList<string> targetPath,
        IReadOnlyList<string> fromNamespacePath,
        int depth = 0,
        HashSet<string>? activeTargets = null)
    {
        if (depth > 4096 || targetPath.Count == 0)
        {
            return SymbolFlags.None;
        }

        activeTargets ??= new HashSet<string>(StringComparer.Ordinal);
        var activeKey =
            string.Join('\u0001', fromNamespacePath) + '\u0002' + string.Join('\u0001', targetPath);
        if (!activeTargets.Add(activeKey))
        {
            return SymbolFlags.None;
        }

        try
        {
            for (var prefixLength = fromNamespacePath.Count; prefixLength >= 0; prefixLength--)
            {
                var candidate = new List<string>(prefixLength + targetPath.Count);
                for (var i = 0; i < prefixLength; i++)
                {
                    candidate.Add(fromNamespacePath[i]);
                }

                for (var i = 0; i < targetPath.Count; i++)
                {
                    candidate.Add(targetPath[i]);
                }

                var candidateFlags = ResolveNamespaceTargetFlagsAtPath(candidate, depth, activeTargets);
                if (candidateFlags != SymbolFlags.None)
                {
                    return candidateFlags;
                }
            }

            return SymbolFlags.None;
        }
        finally
        {
            activeTargets.Remove(activeKey);
        }
    }

    private SymbolFlags ResolveNamespaceTargetFlagsAtPath(
        IReadOnlyList<string> path,
        int depth,
        HashSet<string> activeTargets)
    {
        if (path.Count == 1)
        {
            var root = path[0];
            var scope = _resolver.FindNamespaceScope(path);
            if (scope?.AliasTargetPath is { Count: > 0 } aliasTarget)
            {
                return ResolveNamespaceAliasTargetFlags(aliasTarget, [], depth + 1, activeTargets);
            }

            var rootFlags = SymbolFlags.None;
            if (_module.Types.TryGetValue(root, out var typeSymbol))
            {
                rootFlags |= SymbolFlagsAdapter.GetFlags(typeSymbol);
            }

            if (_module.Values.TryGetValue(root, out var valueSymbol))
            {
                rootFlags |= SymbolFlagsAdapter.GetFlags(valueSymbol);
            }

            if (rootFlags == SymbolFlags.None && scope is not null)
            {
                rootFlags = SymbolFlags.NamespaceModule;
            }

            return rootFlags;
        }

        var memberName = path[^1];
        var prefixPath = new string[path.Count - 1];
        for (var i = 0; i < prefixPath.Length; i++)
        {
            prefixPath[i] = path[i];
        }

        var prefixScope = _resolver.FindNamespaceScope(prefixPath);
        if (prefixScope?.AliasTargetPath is { Count: > 0 } prefixAliasTarget)
        {
            var resolvedPath = new List<string>(prefixAliasTarget.Count + 1);
            resolvedPath.AddRange(prefixAliasTarget);
            resolvedPath.Add(memberName);
            return ResolveNamespaceAliasTargetFlags(resolvedPath, [], depth + 1, activeTargets);
        }

        if (prefixScope is null)
        {
            var importedPrefix = ResolveImportedNamespacePrefixBinder(prefixPath);
            return importedPrefix is null
                ? SymbolFlags.None
                : ResolveExportedNamespaceMemberFlags(importedPrefix, memberName);
        }

        var flags = SymbolFlags.None;
        if (prefixScope.ExportedTypes.TryGetValue(memberName, out var memberType))
        {
            flags |= SymbolFlagsAdapter.GetFlags(memberType);
        }

        if (prefixScope.ExportedValues.TryGetValue(memberName, out var memberValue))
        {
            flags |= SymbolFlagsAdapter.GetFlags(memberValue);
        }

        if (prefixScope.ExportedNamespaces.Contains(memberName) &&
            prefixScope.Namespaces.TryGetValue(memberName, out var nested))
        {
            if (nested.AliasTargetPath is { Count: > 0 } nestedAliasTarget)
            {
                flags |= ResolveNamespaceAliasTargetFlags(
                    nestedAliasTarget,
                    prefixPath,
                    depth + 1,
                    activeTargets);
            }
            else
            {
                flags |= SymbolFlags.NamespaceModule;
            }
        }

        return flags;
    }

    private ModuleBinder? ResolveImportedNamespacePrefixBinder(IReadOnlyList<string> path)
    {
        if (path.Count == 0 ||
            !_module.Values.TryGetValue(path[0], out var rootValue) ||
            rootValue is null)
        {
            return null;
        }

        var binder = ResolveNamespaceTarget(this, rootValue);
        for (var i = 1; i < path.Count && binder is not null; i++)
        {
            var lookup = Context.LookupExport(binder, path[i]);
            if (lookup.Status != ExportLookupStatus.Found ||
                lookup.Binding is not { ValueSymbol: { } valueSymbol } binding ||
                ResolveNamespaceTarget(binding.Owner, valueSymbol) is not { } nested)
            {
                return null;
            }

            binder = nested;
        }

        return binder;
    }

    private SymbolFlags ResolveExportedNamespaceMemberFlags(ModuleBinder binder, string memberName)
    {
        var lookup = Context.LookupExport(binder, memberName);
        if (lookup.Status != ExportLookupStatus.Found || lookup.Binding is not { } binding)
        {
            return SymbolFlags.None;
        }

        var flags = SymbolFlags.None;
        if (binding.TypeSymbol is { } typeSymbol)
        {
            flags |= SymbolFlagsAdapter.GetFlags(typeSymbol);
        }

        if (binding.ValueSymbol is { } valueSymbol)
        {
            flags |= SymbolFlagsAdapter.GetFlags(valueSymbol);
        }

        return flags;
    }

    // Provenance: pinned typescript-go internal/binder/binder.go declareSymbolEx and
    // bindEachStatementFunctionsFirst. Default exports share the export-table name "default";
    // functions bind before the other statements in each list, and incompatible declarations
    // report TS2528 on the declarations already attached to the export symbol and on the
    // incoming declaration. Overload signatures merge with a single implementation; only
    // multiple implementations report TS2393 on every declaration and TS2323 on the bodies.
    private void ReportMultipleDefaultExports(ref HashSet<int>? reportedDuplicateFunctionStarts)
    {
        var statements = _module.Syntax.Statements;
        List<FunctionDeclarationSyntax>? defaultFunctions = null;
        for (var i = 0; i < statements.Count; i++)
        {
            if (statements[i] is FunctionDeclarationSyntax functionDeclaration &&
                IsDefaultExportDeclaration(functionDeclaration.Modifiers))
            {
                (defaultFunctions ??= []).Add(functionDeclaration);
            }
        }

        if (defaultFunctions is { Count: > 1 })
        {
            var implementationCount = 0;
            for (var i = 0; i < defaultFunctions.Count; i++)
            {
                if (defaultFunctions[i].Body is not null)
                {
                    implementationCount++;
                }
            }

            if (implementationCount > 1)
            {
                reportedDuplicateFunctionStarts ??= [];
                for (var i = 0; i < defaultFunctions.Count; i++)
                {
                    var declaration = defaultFunctions[i];
                    var span = declaration.Name.Span.Length == 0
                        ? declaration.Span
                        : declaration.Name.Span;
                    reportedDuplicateFunctionStarts.Add(declaration.Name.Span.Start);
                    if (declaration.Body is not null)
                    {
                        Report(span, 2323, DiagnosticMessages.Format(2323, "default"));
                    }

                    Report(span, 2393, DiagnosticMessages.Format(2393));
                }
            }
        }

        List<DefaultExportDeclaration>? declarations = null;
        if (defaultFunctions is not null)
        {
            foreach (var functionDeclaration in defaultFunctions)
            {
                (declarations ??= []).Add(new DefaultExportDeclaration(
                    SymbolFlags.Function,
                    SymbolFlags.FunctionExcludes,
                    functionDeclaration.Name.Span.Length == 0
                        ? functionDeclaration.Span
                        : functionDeclaration.Name.Span));
            }
        }

        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            switch (statement)
            {
                case FunctionDeclarationSyntax:
                    break;
                case ClassDeclarationSyntax classDeclaration when IsDefaultExportDeclaration(classDeclaration.Modifiers):
                    (declarations ??= []).Add(new DefaultExportDeclaration(
                        SymbolFlags.Class,
                        SymbolFlags.ClassExcludes,
                        classDeclaration.Name is { Span.Length: > 0 } className
                            ? className.Span
                            : classDeclaration.Span));
                    break;
                case InterfaceDeclarationSyntax interfaceDeclaration when IsDefaultExportDeclaration(interfaceDeclaration.Modifiers):
                    (declarations ??= []).Add(new DefaultExportDeclaration(
                        SymbolFlags.Interface,
                        SymbolFlags.InterfaceExcludes,
                        interfaceDeclaration.Name.Span.Length > 0
                            ? interfaceDeclaration.Name.Span
                            : interfaceDeclaration.Span));
                    break;
                case EnumDeclarationSyntax enumDeclaration when IsDefaultExportDeclaration(enumDeclaration.Modifiers):
                    var enumFlags = SymbolFlagsAdapter.GetFlags(new EnumSymbol(enumDeclaration));
                    (declarations ??= []).Add(new DefaultExportDeclaration(
                        enumFlags,
                        (enumFlags & SymbolFlags.ConstEnum) != 0
                            ? SymbolFlags.ConstEnumExcludes
                            : SymbolFlags.RegularEnumExcludes,
                        enumDeclaration.Name.Span.Length > 0
                            ? enumDeclaration.Name.Span
                            : enumDeclaration.Span));
                    break;
                case ExportAssignmentSyntax assignment when !assignment.IsExportEquals:
                    var assignmentFlags = IsAliasExportExpression(assignment.Expression)
                        ? SymbolFlags.Alias
                        : SymbolFlags.Property;
                    var assignmentSpan = assignment.Expression is IdentifierExpressionSyntax identifier
                        ? identifier.Span
                        : assignment.Span;
                    (declarations ??= []).Add(new DefaultExportDeclaration(
                        assignmentFlags,
                        SymbolFlags.All,
                        assignmentSpan));
                    break;
                case ExportDeclarationSyntax exportDeclaration:
                    for (var specifierIndex = 0; specifierIndex < exportDeclaration.NamedExports.Count; specifierIndex++)
                    {
                        var specifier = exportDeclaration.NamedExports[specifierIndex];
                        if (specifier.ExportedName.Value != "default")
                        {
                            continue;
                        }

                        (declarations ??= []).Add(new DefaultExportDeclaration(
                            SymbolFlags.Alias,
                            SymbolFlags.AliasExcludes,
                            specifier.ExportedName.Span));
                    }

                    break;
            }
        }

        if (declarations is null)
        {
            return;
        }

        DefaultExportState? state = null;
        foreach (var declaration in declarations)
        {
            if (state is null)
            {
                state = new DefaultExportState { Flags = declaration.Flags };
                state.Declarations.Add(declaration.ErrorSpan);
                continue;
            }

            if ((state.Flags & declaration.Excludes) != 0)
            {
                for (var i = 0; i < state.Declarations.Count; i++)
                {
                    Report(state.Declarations[i], 2528, DiagnosticMessages.Format(2528));
                }

                Report(declaration.ErrorSpan, 2528, DiagnosticMessages.Format(2528));
                continue;
            }

            state.Flags |= declaration.Flags;
            state.Declarations.Add(declaration.ErrorSpan);
        }
    }

    private static bool IsDefaultExportDeclaration(SyntaxModifiers modifiers) =>
        IsExported(modifiers) && IsDefaultExport(modifiers);

    private static bool IsAliasExportExpression(ExpressionSyntax expression) => expression switch
    {
        IdentifierExpressionSyntax => true,
        PropertyAccessExpressionSyntax propertyAccess => IsAliasExportExpression(propertyAccess.Expression),
        ClassExpressionSyntax => true,
        _ => false,
    };
}

