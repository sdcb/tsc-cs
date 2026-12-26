using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private Dictionary<ClassDeclarationSyntax, ClassHeritageDeclarationInfo>? _classHeritageDeclarations;
    private IReadOnlyList<ClassDeclarationSyntax>? _classHeritageDeclarationOrder;
    private HashSet<ClassDeclarationSyntax>? _cyclicClassHeritageDeclarations;
    private readonly HashSet<ClassDeclarationSyntax> _reportedClassHeritageDeclarations =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _reportedClassHeritageTypeArgumentDiagnostics =
        new(SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);

    private sealed class ClassHeritageDeclarationInfo(
        ClassDeclarationSyntax declaration,
        IReadOnlyList<string> namespacePath,
        ModuleBlockSyntax? namespaceBlock,
        bool inAmbientContext,
        bool isAmbient)
    {
        public ClassDeclarationSyntax Declaration { get; } = declaration;
        public IReadOnlyList<string> NamespacePath { get; } = namespacePath;
        public ModuleBlockSyntax? NamespaceBlock { get; } = namespaceBlock;
        public bool IsInAmbientContext { get; } = inAmbientContext;
        public bool IsAmbient { get; } = isAmbient;
        public List<ClassHeritageBaseInfo> Bases { get; } = [];
    }

    private sealed class ClassHeritageBaseInfo(ExpressionWithTypeArgumentsSyntax heritage)
    {
        public ExpressionWithTypeArgumentsSyntax Heritage { get; } = heritage;
        public ClassDeclarationSyntax? TargetClass { get; set; }
        public ClassSymbol? TargetClassSymbol { get; set; }
        public IdentifierExpressionSyntax? MissingRoot { get; set; }
        public IdentifierNameSyntax? MissingMember { get; set; }
        public List<ClassHeritageClassReference> ClassReferences { get; } = [];
    }

    private readonly record struct ClassHeritageClassReference(
        ClassDeclarationSyntax Declaration,
        TextSpan ReferenceSpan);

    private readonly record struct HeritageRootResolution(
        bool Found,
        ClassDeclarationSyntax? ClassDeclaration,
        NamespaceScope? NamespaceScope,
        ModuleBinder? NamespaceBinder,
        bool IsAlias,
        ClassSymbol? TargetClassSymbol = null);

    private readonly record struct HeritageMemberResolution(
        bool Found,
        ClassDeclarationSyntax? ClassDeclaration,
        NamespaceScope? NamespaceScope,
        ModuleBinder? NamespaceBinder,
        bool HasNamespace,
        bool IsAlias,
        ClassSymbol? TargetClassSymbol = null);

    private void PrepareClassHeritageDeclarations()
    {
        if (_classHeritageDeclarations is not null)
        {
            return;
        }

        if (_sourceFile.Source.Bytes.IndexOf("class"u8) < 0)
        {
            _classHeritageDeclarations = new Dictionary<ClassDeclarationSyntax, ClassHeritageDeclarationInfo>(
                SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
            _classHeritageDeclarationOrder = [];
            _cyclicClassHeritageDeclarations = new HashSet<ClassDeclarationSyntax>(
                SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
            return;
        }

        var collected = new List<ClassHeritageDeclarationInfo>();
        var inDeclarationFile = _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase);
        CollectClassHeritageDeclarations(
            _sourceFile.Statements,
            [],
            inAmbientContext: inDeclarationFile,
            namespaceBlock: null,
            collected);

        var declarations = new Dictionary<ClassDeclarationSyntax, ClassHeritageDeclarationInfo>(
            SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
        foreach (var info in collected)
        {
            declarations[info.Declaration] = info;
            foreach (var heritage in info.Declaration.HeritageClauses
                .Where(static clause => clause.Token == SyntaxKind.ExtendsKeyword)
                .SelectMany(static clause => clause.Types))
            {
                var baseInfo = new ClassHeritageBaseInfo(heritage);
                ResolveClassHeritageBase(heritage, info.NamespacePath, info.NamespaceBlock, baseInfo);
                info.Bases.Add(baseInfo);
            }
        }

        _classHeritageDeclarations = declarations;
        _classHeritageDeclarationOrder = collected.Select(static info => info.Declaration).ToArray();
        _cyclicClassHeritageDeclarations = FindCyclicClassHeritageDeclarations(collected, declarations);
    }

    private void CollectClassHeritageDeclarations(
        IReadOnlyList<StatementSyntax> statements,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext,
        ModuleBlockSyntax? namespaceBlock,
        List<ClassHeritageDeclarationInfo> collected)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case ClassDeclarationSyntax classDeclaration:
                    collected.Add(new ClassHeritageDeclarationInfo(
                        classDeclaration,
                        namespacePath,
                        namespaceBlock,
                        inAmbientContext,
                        inAmbientContext || (classDeclaration.Modifiers & SyntaxModifiers.Declare) != 0));
                    break;
                case ModuleDeclarationSyntax moduleDeclaration:
                    CollectClassHeritageModuleDeclaration(
                        moduleDeclaration,
                        namespacePath,
                        inAmbientContext,
                        null,
                        collected);
                    break;
            }
        }
    }

    private void CollectClassHeritageModuleDeclaration(
        ModuleDeclarationSyntax moduleDeclaration,
        IReadOnlyList<string> namespacePath,
        bool inAmbientContext,
        ModuleBlockSyntax? namespaceBlock,
        List<ClassHeritageDeclarationInfo> collected)
    {
        if (moduleDeclaration.Keyword == SyntaxKind.GlobalKeyword ||
            moduleDeclaration.Name is not IdentifierNameSyntax namespaceName)
        {
            return;
        }

        IReadOnlyList<string> nestedPath = namespacePath.Count == 0
            ? [namespaceName.Value]
            : [.. namespacePath, namespaceName.Value];
        var nestedAmbient = inAmbientContext || (moduleDeclaration.Modifiers & SyntaxModifiers.Declare) != 0;
        switch (moduleDeclaration.Body)
        {
            case ModuleBlockSyntax moduleBlock:
                CollectClassHeritageDeclarations(moduleBlock.Statements, nestedPath, nestedAmbient, moduleBlock, collected);
                break;
            case ModuleDeclarationSyntax nestedModule:
                CollectClassHeritageModuleDeclaration(nestedModule, nestedPath, nestedAmbient, namespaceBlock, collected);
                break;
        }
    }

    private void ResolveClassHeritageBase(
        ExpressionWithTypeArgumentsSyntax heritage,
        IReadOnlyList<string> namespacePath,
        ModuleBlockSyntax? namespaceBlock,
        ClassHeritageBaseInfo baseInfo)
    {
        if (!TryExtractHeritageEntityName(heritage.Expression, out var root, out var segments))
        {
            return;
        }

        var rootResolution = ResolveHeritageRoot(root.Value, namespacePath, namespaceBlock);
        if (!rootResolution.Found)
        {
            baseInfo.MissingRoot = root;
            return;
        }

        if (segments.Count == 0)
        {
            baseInfo.TargetClassSymbol = rootResolution.TargetClassSymbol;
            if (rootResolution.ClassDeclaration is { } directClass)
            {
                if (!rootResolution.IsAlias)
                {
                    baseInfo.ClassReferences.Add(new ClassHeritageClassReference(directClass, root.Span));
                }

                baseInfo.TargetClass = directClass;
            }

            return;
        }

        if (!rootResolution.IsAlias && rootResolution.ClassDeclaration is { } rootClass)
        {
            baseInfo.ClassReferences.Add(new ClassHeritageClassReference(rootClass, root.Span));
        }

        var namespaceScope = rootResolution.NamespaceScope;
        var namespaceBinder = rootResolution.NamespaceBinder;
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            HeritageMemberResolution member;
            if (namespaceScope is not null)
            {
                member = ResolveExportedNamespaceMember(namespaceScope, segment.Value);
            }
            else if (namespaceBinder is not null)
            {
                member = ResolveExportedBinderMember(namespaceBinder, segment.Value);
            }
            else
            {
                baseInfo.MissingMember = segment;
                return;
            }

            if (!member.Found)
            {
                baseInfo.MissingMember = segment;
                return;
            }

            if (!member.IsAlias && member.ClassDeclaration is { } referencedClass)
            {
                baseInfo.ClassReferences.Add(new ClassHeritageClassReference(referencedClass, segment.Span));
            }

            if (i == segments.Count - 1)
            {
                baseInfo.TargetClass = member.ClassDeclaration;
                baseInfo.TargetClassSymbol = member.TargetClassSymbol;
                return;
            }

            if (!member.HasNamespace)
            {
                if (i + 1 < segments.Count)
                {
                    baseInfo.MissingMember = segments[i + 1];
                }

                return;
            }

            namespaceScope = member.NamespaceScope;
            namespaceBinder = member.NamespaceBinder;
        }
    }

    private static bool TryExtractHeritageEntityName(
        ExpressionSyntax expression,
        out IdentifierExpressionSyntax root,
        out IReadOnlyList<IdentifierNameSyntax> segments)
    {
        var names = new List<IdentifierNameSyntax>();
        while (true)
        {
            while (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
            }

            switch (expression)
            {
                case IdentifierExpressionSyntax identifier:
                    names.Reverse();
                    root = identifier;
                    segments = names;
                    return true;
                case PropertyAccessExpressionSyntax { IsOptional: false } access:
                    names.Add(access.Name);
                    expression = access.Expression;
                    continue;
                case NonNullExpressionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                default:
                    root = null!;
                    segments = [];
                    return false;
            }
        }
    }

    private HeritageRootResolution ResolveHeritageRoot(
        string name,
        IReadOnlyList<string> namespacePath,
        ModuleBlockSyntax? namespaceBlock)
    {
        var blockScope = namespaceBlock is null
            ? null
            : _resolver.FindNamespaceBlockScope(namespaceBlock);
        if (blockScope is not null)
        {
            foreach (var scope in _resolver.GetNamespaceLookupChain(blockScope))
            {
                var resolution = ResolveHeritageRootInNamespaceScope(scope, name);
                if (resolution.Found)
                {
                    return resolution;
                }
            }
        }
        else
        {
            for (var length = namespacePath.Count; length > 0; length--)
            {
                var scope = _resolver.FindNamespaceScope(namespacePath.Take(length).ToArray());
                if (scope is null)
                {
                    continue;
                }

                var resolution = ResolveHeritageRootInNamespaceScope(scope, name);
                if (resolution.Found)
                {
                    return resolution;
                }
            }
        }

        if (_values.TryGetValue(name, out var value))
        {
            var classDeclaration = GetClassDeclaration(value);
            var classSymbol = GetClassSymbol(value);
            if (classSymbol is null &&
                _types.TryGetValue(name, out var matchingType) &&
                matchingType is ClassSymbol declaredClassSymbol)
            {
                classSymbol = declaredClassSymbol;
                classDeclaration ??= declaredClassSymbol.Declaration;
            }

            var namespaceBinder = GetNamespaceBinder(value);
            if (classSymbol is null &&
                value is ImportedValueSymbol imported &&
                TryResolveImportedHeritageValue(imported, out var importedClassSymbol, out var importedNamespaceBinder))
            {
                classSymbol = importedClassSymbol;
                namespaceBinder ??= importedNamespaceBinder;
            }

            var namespaceScope = classDeclaration is not null ||
                                 namespaceBinder is not null ||
                                 ValueSymbol.IsNamespaceValueSymbol(value) ||
                                 classSymbol is not null
                ? _resolver.FindNamespaceScope([name])
                : null;
            if (classDeclaration is not null ||
                namespaceScope is not null ||
                namespaceBinder is not null ||
                classSymbol is not null)
            {
                return new HeritageRootResolution(
                    true,
                    classDeclaration,
                    namespaceScope,
                    namespaceBinder,
                    IsAlias: false,
                    classSymbol);
            }

            return new HeritageRootResolution(true, null, null, null, IsAlias: false);
        }

        if (_resolver.FindNamespaceScope([name]) is { } topLevelScope)
        {
            return new HeritageRootResolution(true, null, topLevelScope, null, IsAlias: false);
        }

        if (_types.TryGetValue(name, out var type))
        {
            if (type is ClassSymbol classSymbol)
            {
                return new HeritageRootResolution(true, classSymbol.Declaration, null, null, IsAlias: false, classSymbol);
            }

            if (type is ImportedTypeSymbol importedType &&
                TryResolveImportedHeritageType(importedType, out var importedClassSymbol))
            {
                return new HeritageRootResolution(true, null, null, null, IsAlias: false, importedClassSymbol);
            }
        }

        if (_resolver.FindGlobalNamespaceScope([name]) is { } globalScope)
        {
            return new HeritageRootResolution(true, null, globalScope, null, IsAlias: false);
        }

        if (TryLookupTypeIncludingGlobals(name, out _) || TryLookupValueIncludingGlobals(name, out _))
        {
            return new HeritageRootResolution(true, null, null, null, IsAlias: false);
        }

        return default;
    }

    private HeritageRootResolution ResolveHeritageRootInNamespaceScope(
        NamespaceScope rawScope,
        string name)
    {
        var scope = ResolveNamespaceAlias(rawScope);
        ValueSymbol? value = null;
        var hasValue = scope.Values.TryGetValue(name, out value) ||
                       scope.NamespaceValueDeclarations.TryGetValue(name, out value);
        var hasNested = scope.Namespaces.TryGetValue(name, out var rawNested);
        if (hasValue)
        {
            var classDeclaration = GetClassDeclaration(value!);
            var classSymbol = GetClassSymbol(value!);
            var namespaceBinder = GetNamespaceBinder(value!);
            if (classSymbol is null &&
                value is ImportedValueSymbol imported &&
                TryResolveImportedHeritageValue(imported, out var importedClassSymbol, out var importedNamespaceBinder))
            {
                classSymbol = importedClassSymbol;
                namespaceBinder ??= importedNamespaceBinder;
            }

            var namespaceCapable = classDeclaration is not null ||
                                   classSymbol is not null ||
                                   namespaceBinder is not null ||
                                   ValueSymbol.IsNamespaceValueSymbol(value!);
            NamespaceScope? namespaceScope = null;
            if (hasNested && namespaceCapable)
            {
                namespaceScope = ResolveNamespaceAlias(rawNested!);
                if (ReferenceEquals(namespaceScope, rawNested) && rawNested!.AliasTargetPath is { } aliasPath)
                {
                    var aliasResolution = ResolveNamespaceAliasTarget(aliasPath);
                    if (aliasResolution.Found)
                    {
                        classDeclaration ??= aliasResolution.ClassDeclaration;
                        classSymbol ??= aliasResolution.TargetClassSymbol;
                        namespaceScope = aliasResolution.NamespaceScope ?? namespaceScope;
                        namespaceBinder ??= aliasResolution.NamespaceBinder;
                    }
                }
            }

            if (classDeclaration is not null ||
                namespaceScope is not null ||
                namespaceBinder is not null ||
                classSymbol is not null)
            {
                return new HeritageRootResolution(
                    true,
                    classDeclaration,
                    namespaceScope,
                    namespaceBinder,
                    IsAlias: false,
                    classSymbol);
            }

            return new HeritageRootResolution(true, null, null, null, IsAlias: false);
        }

        if (hasNested)
        {
            var namespaceScope = ResolveNamespaceAlias(rawNested!);
            if (!ReferenceEquals(namespaceScope, rawNested) || rawNested!.AliasTargetPath is null)
            {
                return new HeritageRootResolution(true, null, namespaceScope, null, IsAlias: false);
            }

            var aliasResolution = ResolveNamespaceAliasTarget(rawNested.AliasTargetPath);
            if (aliasResolution.Found)
            {
                return aliasResolution with { IsAlias = true };
            }

            return new HeritageRootResolution(true, null, null, null, IsAlias: true);
        }

        if (scope.Types.TryGetValue(name, out var type))
        {
            if (type is ClassSymbol classSymbol)
            {
                return new HeritageRootResolution(true, classSymbol.Declaration, null, null, IsAlias: false, classSymbol);
            }

            if (type is ImportedTypeSymbol importedType &&
                TryResolveImportedHeritageType(importedType, out var importedClassSymbol))
            {
                return new HeritageRootResolution(true, null, null, null, IsAlias: false, importedClassSymbol);
            }

            return new HeritageRootResolution(true, null, null, null, IsAlias: false);
        }

        return default;
    }

    private HeritageMemberResolution ResolveExportedNamespaceMember(
        NamespaceScope rawScope,
        string name)
    {
        var scope = ResolveNamespaceAlias(rawScope);
        var hasValue = scope.ExportedValues.TryGetValue(name, out var value);
        var hasType = scope.ExportedTypes.TryGetValue(name, out var type);
        var classDeclaration = hasValue ? GetClassDeclaration(value!) : null;
        classDeclaration ??= type is ClassSymbol classSymbol ? classSymbol.Declaration : null;
        var targetClassSymbol = hasValue ? GetClassSymbol(value!) : null;
        targetClassSymbol ??= type as ClassSymbol;
        var namespaceBinder = hasValue ? GetNamespaceBinder(value!) : null;
        if (hasValue &&
            targetClassSymbol is null &&
            value is ImportedValueSymbol imported &&
            TryResolveImportedHeritageValue(imported, out var importedClassSymbol, out var importedNamespaceBinder))
        {
            targetClassSymbol = importedClassSymbol;
            namespaceBinder ??= importedNamespaceBinder;
        }

        if (hasType &&
            targetClassSymbol is null &&
            type is ImportedTypeSymbol importedType &&
            TryResolveImportedHeritageType(importedType, out var importedTypeClassSymbol))
        {
            targetClassSymbol = importedTypeClassSymbol;
        }

        var namespaceCapable = !hasValue ||
                               classDeclaration is not null ||
                               targetClassSymbol is not null ||
                               namespaceBinder is not null ||
                               ValueSymbol.IsNamespaceValueSymbol(value!);

        NamespaceScope? namespaceScope = null;
        var hasNamespace = false;
        var isAlias = false;
        if (namespaceCapable && scope.Namespaces.TryGetValue(name, out var rawNested))
        {
            var exportedNamespace = scope.ExportedNamespaces.Contains(name);
            if (exportedNamespace || classDeclaration is not null)
            {
                var resolvedNamespace = ResolveNamespaceAlias(rawNested);
                if (!ReferenceEquals(resolvedNamespace, rawNested) || rawNested.AliasTargetPath is null)
                {
                    namespaceScope = resolvedNamespace;
                    hasNamespace = true;
                }
                else
                {
                    var aliasResolution = ResolveNamespaceAliasTarget(rawNested.AliasTargetPath);
                    if (aliasResolution.Found)
                    {
                        classDeclaration ??= aliasResolution.ClassDeclaration;
                        targetClassSymbol ??= aliasResolution.TargetClassSymbol;
                        namespaceScope = aliasResolution.NamespaceScope;
                        namespaceBinder ??= aliasResolution.NamespaceBinder;
                        hasNamespace = namespaceScope is not null || namespaceBinder is not null;
                        isAlias = classDeclaration is not null || aliasResolution.IsAlias;
                    }
                }
            }
        }

        if (!hasValue && !hasType && !hasNamespace && namespaceBinder is null)
        {
            return default;
        }

        return new HeritageMemberResolution(
            true,
            classDeclaration,
            namespaceScope,
            namespaceBinder,
            hasNamespace || namespaceBinder is not null,
            isAlias,
            targetClassSymbol);
    }

    private HeritageMemberResolution ResolveExportedBinderMember(ModuleBinder binder, string name)
    {
        var lookup = binder.ResolveExportCore(name, new HashSet<ExportLookupKey>());
        if (lookup.Status != ExportLookupStatus.Found || lookup.Binding is not { } binding)
        {
            return default;
        }

        var classDeclaration = GetClassDeclaration(binding.ValueSymbol) ??
            (binding.TypeSymbol as ClassSymbol)?.Declaration;
        var classSymbol = binding.TypeSymbol as ClassSymbol ??
            GetClassSymbol(binding.ValueSymbol);
        var namespaceBinder = GetNamespaceBinder(binding.ValueSymbol);
        if (classSymbol is null &&
            binding.ValueSymbol is ImportedValueSymbol imported &&
            TryResolveImportedHeritageValue(imported, out var importedClassSymbol, out var importedNamespaceBinder))
        {
            classSymbol = importedClassSymbol;
            namespaceBinder ??= importedNamespaceBinder;
        }

        if (classSymbol is null &&
            binding.TypeSymbol is ImportedTypeSymbol importedType &&
            TryResolveImportedHeritageType(importedType, out var importedTypeClassSymbol))
        {
            classSymbol = importedTypeClassSymbol;
        }

        return new HeritageMemberResolution(
            true,
            classDeclaration,
            null,
            namespaceBinder,
            namespaceBinder is not null,
            IsAlias: false,
            classSymbol);
    }

    private NamespaceScope ResolveNamespaceAlias(NamespaceScope scope)
    {
        for (var depth = 0; depth < 16 && scope.AliasTargetPath is { Count: > 0 } targetPath; depth++)
        {
            var target = _resolver.FindNamespaceScope(targetPath);
            if (target is null || ReferenceEquals(target, scope))
            {
                break;
            }

            scope = target;
        }

        return scope;
    }

    private HeritageRootResolution ResolveNamespaceAliasTarget(IReadOnlyList<string> targetPath)
    {
        if (targetPath.Count == 0)
        {
            return default;
        }

        if (_resolver.FindNamespaceScope(targetPath) is { } targetScope)
        {
            return new HeritageRootResolution(true, null, targetScope, null, IsAlias: true);
        }

        if (targetPath.Count >= 2)
        {
            var prefixScope = _resolver.FindNamespaceScope(targetPath.Take(targetPath.Count - 1).ToArray());
            if (prefixScope is not null)
            {
                var member = ResolveExportedNamespaceMember(prefixScope, targetPath[^1]);
                if (member.Found)
                {
                    return new HeritageRootResolution(
                        true,
                        member.ClassDeclaration,
                        member.NamespaceScope,
                        member.NamespaceBinder,
                        IsAlias: true,
                        member.TargetClassSymbol);
                }
            }
        }

        if (targetPath.Count == 1 && _values.TryGetValue(targetPath[0], out var value))
        {
            var classDeclaration = GetClassDeclaration(value);
            var namespaceScope = _resolver.FindNamespaceScope([targetPath[0]]);
            var namespaceBinder = GetNamespaceBinder(value);
            var classSymbol = GetClassSymbol(value);
            if (classSymbol is null &&
                value is ImportedValueSymbol imported &&
                TryResolveImportedHeritageValue(imported, out var importedClassSymbol, out var importedNamespaceBinder))
            {
                classSymbol = importedClassSymbol;
                namespaceBinder ??= importedNamespaceBinder;
            }

            if (classDeclaration is not null ||
                namespaceScope is not null ||
                namespaceBinder is not null ||
                classSymbol is not null)
            {
                return new HeritageRootResolution(
                    true,
                    classDeclaration,
                    namespaceScope,
                    namespaceBinder,
                    IsAlias: true,
                    classSymbol);
            }
        }

        return default;
    }

    private static ClassDeclarationSyntax? GetClassDeclaration(ValueSymbol? value) =>
        value?.ClassDeclaration ?? (value?.DeclarationTypeSymbol as ClassSymbol)?.Declaration;

    private static ClassSymbol? GetClassSymbol(ValueSymbol? value) =>
        value?.DeclarationTypeSymbol as ClassSymbol;

    private bool TryResolveImportedHeritageValue(
        ImportedValueSymbol imported,
        out ClassSymbol? classSymbol,
        out ModuleBinder? namespaceBinder)
    {
        classSymbol = null;
        namespaceBinder = null;
        if (_linkContext is null)
        {
            return false;
        }

        var resolution = _linkContext.ResolveImportedValue(imported);
        if (resolution.Symbol is not { } resolved)
        {
            return false;
        }

        classSymbol = GetClassSymbol(resolved);
        namespaceBinder = GetNamespaceBinder(resolved);
        return classSymbol is not null || namespaceBinder is not null;
    }

    private bool TryResolveImportedHeritageType(
        ImportedTypeSymbol imported,
        out ClassSymbol? classSymbol)
    {
        var visited = new HashSet<ImportedTypeSymbol>(ReferenceEqualityComparer.Instance);
        TypeSymbol current = imported;
        while (current is ImportedTypeSymbol importedType && visited.Add(importedType))
        {
            var lookup = importedType.LookupTarget();
            if (lookup.Status != ExportLookupStatus.Found || lookup.Binding is not { } binding)
            {
                break;
            }

            classSymbol = binding.TypeSymbol as ClassSymbol ?? GetClassSymbol(binding.ValueSymbol);
            if (classSymbol is not null)
            {
                return true;
            }

            if (binding.ValueSymbol is ImportedValueSymbol importedValue &&
                TryResolveImportedHeritageValue(importedValue, out classSymbol, out _) &&
                classSymbol is not null)
            {
                return true;
            }

            if (binding.TypeSymbol is not ImportedTypeSymbol nested)
            {
                break;
            }

            current = nested;
        }

        classSymbol = null;
        return false;
    }

    private static ModuleBinder? GetNamespaceBinder(ValueSymbol? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is NamespaceValueSymbol { Target: { } target })
        {
            return target;
        }

        if (value.Type is ModuleNamespaceType namespaceType)
        {
            return namespaceType.Target;
        }

        foreach (var mergedNamespace in value.MergedNamespaceValues)
        {
            if (mergedNamespace.Type is ModuleNamespaceType mergedType)
            {
                return mergedType.Target;
            }
        }

        return null;
    }

    private static HashSet<ClassDeclarationSyntax> FindCyclicClassHeritageDeclarations(
        IReadOnlyList<ClassHeritageDeclarationInfo> declarations,
        IReadOnlyDictionary<ClassDeclarationSyntax, ClassHeritageDeclarationInfo> byDeclaration)
    {
        var state = new Dictionary<ClassDeclarationSyntax, int>(
            SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
        var stack = new List<ClassDeclarationSyntax>();
        var stackIndex = new Dictionary<ClassDeclarationSyntax, int>(
            SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);
        var cyclic = new HashSet<ClassDeclarationSyntax>(
            SyntaxIdentityComparer<ClassDeclarationSyntax>.Instance);

        void Visit(ClassDeclarationSyntax declaration)
        {
            state[declaration] = 1;
            stackIndex[declaration] = stack.Count;
            stack.Add(declaration);

            foreach (var baseInfo in byDeclaration[declaration].Bases)
            {
                var target = baseInfo.TargetClass;
                if (target is null || !byDeclaration.ContainsKey(target))
                {
                    continue;
                }

                var targetState = state.GetValueOrDefault(target);
                if (targetState == 0)
                {
                    Visit(target);
                }
                else if (targetState == 1 && stackIndex.TryGetValue(target, out var cycleStart))
                {
                    for (var i = cycleStart; i < stack.Count; i++)
                    {
                        cyclic.Add(stack[i]);
                    }
                }
            }

            stackIndex.Remove(declaration);
            stack.RemoveAt(stack.Count - 1);
            state[declaration] = 2;
        }

        foreach (var declaration in declarations)
        {
            if (!state.ContainsKey(declaration.Declaration))
            {
                Visit(declaration.Declaration);
            }
        }

        return cyclic;
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go getBaseConstructorTypeOfClass reports TS2506 when base
    // constructor resolution re-enters a class declaration. checkPropertyNotUsedBeforeDeclaration
    // and checkResolvedBlockScopedVariable report TS2449 for a non-ambient class referenced in
    // a heritage expression before its declaration in the same source file. The follow-up
    // pass after class checking also validates heritage type argument counts once any resolver
    // paths that materialize the base type have run.
    private void CheckClassHeritageDeclarationDiagnostics(ClassDeclarationSyntax declaration)
    {
        PrepareClassHeritageDeclarations();
        if (_classHeritageDeclarations is null ||
            _cyclicClassHeritageDeclarations is null ||
            !_classHeritageDeclarations.TryGetValue(declaration, out var info))
        {
            return;
        }

        var firstPass = _reportedClassHeritageDeclarations.Add(declaration);
        if (firstPass && declaration.Name is { } className)
        {
            if (_cyclicClassHeritageDeclarations.Contains(declaration))
            {
                Report(className.Span, 2506, DiagnosticMessages.Format(2506, className.Value));
            }

            ReportUnresolvedFirstClassHeritageName(info);

            foreach (var baseInfo in info.Bases)
            {
                foreach (var reference in baseInfo.ClassReferences)
                {
                    if (!_classHeritageDeclarations.TryGetValue(reference.Declaration, out var targetInfo) ||
                        targetInfo.IsAmbient ||
                        !ReferenceEquals(reference.Declaration.Source, declaration.Source) ||
                        reference.Declaration.Span.Start <= reference.ReferenceSpan.Start ||
                        reference.Declaration.Name is not { } targetName)
                    {
                        continue;
                    }

                    Report(reference.ReferenceSpan, 2449, DiagnosticMessages.Format(2449, targetName.Value));
                }
            }
        }

        // Classes in an inherited ambient context are skipped during the first class pass and
        // first reach this method from the final declaration-order pass. Other declarations are
        // checked for heritage arity on their second invocation, after their class body has run.
        if ((firstPass && !info.IsInAmbientContext) ||
            _cyclicClassHeritageDeclarations.Contains(declaration) ||
            !_reportedClassHeritageTypeArgumentDiagnostics.Add(declaration))
        {
            return;
        }

        foreach (var baseInfo in info.Bases)
        {
            CheckClassHeritageTypeArgumentDiagnostics(baseInfo);
        }
    }

    private void ReportUnresolvedFirstClassHeritageName(ClassHeritageDeclarationInfo info)
    {
        var firstExtends = info.Declaration.HeritageClauses
            .FirstOrDefault(static clause => clause.Token == SyntaxKind.ExtendsKeyword)?
            .Types.FirstOrDefault();
        if (firstExtends is null)
        {
            return;
        }

        var baseInfo = info.Bases.FirstOrDefault(candidate => ReferenceEquals(candidate.Heritage, firstExtends));
        if (baseInfo is null)
        {
            return;
        }

        if (baseInfo.MissingRoot is { } missingRoot)
        {
            Report(missingRoot.Span, 2304, DiagnosticMessages.Format(2304, missingRoot.Value));
            return;
        }

        if (baseInfo.MissingMember is null ||
            _diagnostics.Diagnostics.Any(diagnostic =>
                diagnostic.Code is 2304 or 2339 or 2694 &&
                diagnostic.Span.Start >= baseInfo.Heritage.Expression.Span.Start &&
                diagnostic.Span.End <= baseInfo.Heritage.Expression.Span.End))
        {
            return;
        }

        var pushedScopes = _resolver.PushNamespaceLookupScopes(info.NamespaceBlock, info.NamespacePath);
        try
        {
            _ = EvaluateHeritageExpression(
                baseInfo.Heritage.Expression,
                _resolver.CreateTypeArgumentMap(info.Declaration.TypeParameters));
        }
        finally
        {
            if (pushedScopes > 0)
            {
                _resolver.PopNamespaceScopes(pushedScopes);
            }
        }
    }

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go getTypeFromClassOrInterfaceReference reports TS2314 when the
    // supplied arguments are outside the base class's required/total parameter range, switching
    // to TS2707 when defaults make the minimum smaller than the total.
    private void CheckClassHeritageTypeArgumentDiagnostics(ClassHeritageBaseInfo baseInfo)
    {
        if (baseInfo.TargetClassSymbol is not { } classSymbol)
        {
            return;
        }

        var typeParameters = classSymbol.Declaration.TypeParameters;
        if (typeParameters.Count == 0)
        {
            return;
        }

        var suppliedCount = baseInfo.Heritage.TypeArguments.Count;
        var requiredCount = GetRequiredClassHeritageTypeArgumentCount(classSymbol);
        if (suppliedCount >= requiredCount && suppliedCount <= typeParameters.Count)
        {
            return;
        }

        // Materializing a base in another checker path can already report TS2314 at this span.
        // Avoid adding a second diagnostic for the same heritage reference.
        if (_diagnostics.Diagnostics.Any(diagnostic =>
                diagnostic.Span == baseInfo.Heritage.Span &&
                diagnostic.Code is 2314 or 2707))
        {
            return;
        }

        var displayName = $"{classSymbol.Name}<{string.Join(", ", typeParameters.Select(static parameter => parameter.Name.Value))}>";
        if (requiredCount == typeParameters.Count)
        {
            Report(
                baseInfo.Heritage.Span,
                2314,
                DiagnosticMessages.Format(2314, displayName, typeParameters.Count));
            return;
        }

        Report(
            baseInfo.Heritage.Span,
            2707,
            DiagnosticMessages.Format(2707, displayName, requiredCount, typeParameters.Count));
    }

    private static int GetRequiredClassHeritageTypeArgumentCount(ClassSymbol classSymbol)
    {
        var typeParameters = classSymbol.Declaration.TypeParameters;
        var requiredCount = 0;
        for (var index = 0; index < typeParameters.Count; index++)
        {
            if (typeParameters[index].Default is not null)
            {
                continue;
            }

            var hasMergedDefault = classSymbol.MergedInterfaceDeclarations.Any(merged =>
                index < merged.TypeParameters.Count &&
                merged.TypeParameters[index].Default is not null);
            if (!hasMergedDefault)
            {
                requiredCount = index + 1;
            }
        }

        return requiredCount;
    }
}

