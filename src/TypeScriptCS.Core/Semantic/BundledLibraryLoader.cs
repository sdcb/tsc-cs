using System.Collections.Frozen;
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
internal sealed class BundledLibraryLoader(CompilerOptions options, IReadOnlyList<string>? additionalLibs = null)
{
    private readonly IReadOnlyList<string> _additionalLibs = additionalLibs ?? [];

    private static readonly FrozenDictionary<string, string> ReferenceLibraryMap = BuildReferenceLibraryMap();
    private static readonly FrozenSet<string> ReferenceLibraryFileNames =
        ReferenceLibraryMap.Values.Distinct(StringComparer.Ordinal).ToFrozenSet(StringComparer.Ordinal);
    private static readonly string[] ReferenceLibraryKeys =
        ReferenceLibraryMap.Keys.Order(StringComparer.Ordinal).ToArray();

    // Parallel checker workers are only admitted for modules that cannot resolve any
    // bundled-library symbol. Keep that invariant explicit so an eligibility regression
    // fails deterministically instead of racing the loader's lazy declaration caches.
    [ThreadStatic]
    private static int t_parallelReadOnlyCheckCount;

    internal CompilerOptions Options => options;

    internal static void EnterParallelReadOnlyCheck() => t_parallelReadOnlyCheckCount++;

    internal static void ExitParallelReadOnlyCheck() => t_parallelReadOnlyCheckCount--;

    private static void ThrowIfInParallelReadOnlyCheck()
    {
        if (t_parallelReadOnlyCheckCount != 0)
        {
            throw new InvalidOperationException(
                "A parallel-eligible module attempted to access bundled library state.");
        }
    }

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
    private readonly Dictionary<string, List<TypeSymbol>> _programTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ValueSymbol> _programValues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NamespaceScope> _programNamespaceScopes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NamespaceScope> _mergedNamespaceScopes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ValueSymbol> _mergedNamespaceValues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProgramNamespaceMergeState> _programNamespaceMergeStates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProgramNamespaceTypeGroup> _programNamespaceTypeGroups = new(StringComparer.Ordinal);
    private readonly Dictionary<ValueSymbol, ModuleBinder> _programNamespaceValueOwners =
        new(ReferenceEqualityComparer.Instance);
    private Dictionary<string, List<string>>? _declarationIndex;

    internal sealed class ProgramNamespaceMergeState
    {
        public Dictionary<string, TypeSymbol> ExportedTypes { get; } = new(StringComparer.Ordinal);

        public Dictionary<TypeSymbol, TypeSymbol> Replacements { get; } =
            new(ReferenceEqualityComparer.Instance);

        public Dictionary<ModuleBinder, HashSet<string>> ExportedTypeNamesByBinder { get; } =
            new(ReferenceEqualityComparer.Instance);
    }

    private sealed class ProgramNamespaceTypeGroup
    {
        public List<TypeSymbol> OriginalSymbols { get; } = [];

        public TypeSymbol Canonical { get; set; } = null!;
    }

    internal IReadOnlyDictionary<string, ProgramNamespaceMergeState> ProgramNamespaceMergeStates =>
        _programNamespaceMergeStates;

    public IReadOnlyList<string> LoadedFileNames => _loadedFileNames;

    internal void AddProgramType(TypeSymbol symbol)
    {
        ThrowIfInParallelReadOnlyCheck();
        if (!_programTypes.TryGetValue(symbol.Name, out var symbols))
        {
            symbols = [];
            _programTypes[symbol.Name] = symbols;
        }

        if (!symbols.Any(existing => ReferenceEquals(existing, symbol)))
        {
            symbols.Add(symbol);
            if (symbol is InterfaceSymbol)
            {
                _mergedTypes.Remove(symbol.Name);
            }
        }
    }

    internal void AddProgramValue(ValueSymbol symbol)
    {
        ThrowIfInParallelReadOnlyCheck();
        _programValues.TryAdd(symbol.Name, symbol);
    }

    internal void MergeProgramNamespace(string name, NamespaceScope source, ModuleBinder owner)
    {
        ThrowIfInParallelReadOnlyCheck();
        _mergedNamespaceScopes.Remove(name);
        if (!_programNamespaceScopes.TryGetValue(name, out var target))
        {
            target = new NamespaceScope(name);
            _programNamespaceScopes[name] = target;
        }

        if (!_programNamespaceMergeStates.TryGetValue(name, out var state))
        {
            state = new ProgramNamespaceMergeState();
            _programNamespaceMergeStates[name] = state;
        }

        if (!state.ExportedTypeNamesByBinder.TryGetValue(owner, out var ownerExportedNames))
        {
            ownerExportedNames = new HashSet<string>(StringComparer.Ordinal);
            state.ExportedTypeNamesByBinder[owner] = ownerExportedNames;
        }

        ownerExportedNames.UnionWith(source.ExportedTypes.Keys);

        foreach (var pair in source.Types)
        {
            var canonical = MergeProgramNamespaceType(name, pair.Key, pair.Value, state);
            target.Types[pair.Key] = canonical;
        }

        foreach (var pair in source.ExportedTypes)
        {
            var canonical = MergeProgramNamespaceType(name, pair.Key, pair.Value, state);
            target.ExportedTypes[pair.Key] = canonical;
            state.ExportedTypes[pair.Key] = canonical;
        }

        foreach (var pair in source.Values)
        {
            target.Values.TryAdd(pair.Key, pair.Value);
            _programNamespaceValueOwners.TryAdd(pair.Value, owner);
        }

        foreach (var pair in source.ExportedValues)
        {
            target.ExportedValues.TryAdd(pair.Key, pair.Value);
            _programNamespaceValueOwners.TryAdd(pair.Value, owner);
        }
    }

    internal bool TryGetProgramNamespaceValueOwner(ValueSymbol value, out ModuleBinder owner) =>
        _programNamespaceValueOwners.TryGetValue(value, out owner!);

    private TypeSymbol MergeProgramNamespaceType(
        string namespaceName,
        string typeName,
        TypeSymbol incoming,
        ProgramNamespaceMergeState state)
    {
        var key = namespaceName + "\0" + typeName;
        if (!_programNamespaceTypeGroups.TryGetValue(key, out var group))
        {
            group = new ProgramNamespaceTypeGroup { Canonical = incoming };
            group.OriginalSymbols.Add(incoming);
            _programNamespaceTypeGroups[key] = group;
            return incoming;
        }

        if (group.OriginalSymbols.Any(existing => ReferenceEquals(existing, incoming)))
        {
            return group.Canonical;
        }

        group.OriginalSymbols.Add(incoming);
        var canonical = BuildCanonicalProgramNamespaceType(group.OriginalSymbols);
        if (!ReferenceEquals(canonical, group.Canonical))
        {
            if (!ReferenceEquals(group.Canonical, canonical))
            {
                state.Replacements[group.Canonical] = canonical;
            }

            group.Canonical = canonical;
        }

        foreach (var original in group.OriginalSymbols)
        {
            if (!ReferenceEquals(original, canonical))
            {
                state.Replacements[original] = canonical;
            }
        }

        return canonical;
    }

    private static TypeSymbol BuildCanonicalProgramNamespaceType(IReadOnlyList<TypeSymbol> symbols)
    {
        if (symbols.Count <= 1)
        {
            return symbols[0];
        }

        var classIndex = -1;
        for (var i = 0; i < symbols.Count; i++)
        {
            if (symbols[i] is ClassSymbol)
            {
                classIndex = i;
                break;
            }
        }

        if (classIndex >= 0)
        {
            var classSymbol = (ClassSymbol)symbols[classIndex];
            // Provenance: pinned typescript-go internal/checker/checker.go
            // mergeSymbol merges a class and compatible interface declarations into one
            // symbol whose members include both class and interface declarations. Preserve
            // encounter order on either side of the class so the first declaration owns
            // conflicting properties.
            var mergedClass = new ClassSymbol(
                classSymbol.Name,
                classSymbol.Declaration,
                classSymbol.Resolver,
                classSymbol.NamespacePath);
            for (var i = 0; i < classIndex; i++)
            {
                if (symbols[i] is not InterfaceSymbol precedingInterface)
                {
                    continue;
                }

                foreach (var (declaration, resolver) in precedingInterface.AllDeclarations)
                {
                    mergedClass.AddMergedInterface(declaration, resolver, precedesClass: true);
                }
            }

            foreach (var (declaration, resolver) in classSymbol.MergedInterfacesBeforeClass)
            {
                mergedClass.AddMergedInterface(declaration, resolver, precedesClass: true);
            }

            foreach (var (declaration, resolver) in classSymbol.MergedInterfacesAfterClass)
            {
                mergedClass.AddMergedInterface(declaration, resolver);
            }

            for (var i = classIndex + 1; i < symbols.Count; i++)
            {
                if (symbols[i] is not InterfaceSymbol followingInterface)
                {
                    continue;
                }

                foreach (var (declaration, resolver) in followingInterface.AllDeclarations)
                {
                    mergedClass.AddMergedInterface(declaration, resolver);
                }
            }

            return mergedClass;
        }

        if (symbols.All(static symbol => symbol is InterfaceSymbol))
        {
            return BuildMergedProgramInterface(symbols.Cast<InterfaceSymbol>().ToArray());
        }

        if (symbols.All(static symbol => symbol is EnumSymbol))
        {
            var firstEnum = (EnumSymbol)symbols[0];
            var mergedEnum = new EnumSymbol(firstEnum.Declaration);
            foreach (var symbol in symbols.Cast<EnumSymbol>())
            {
                foreach (var declaration in symbol.AllDeclarations)
                {
                    if (!ReferenceEquals(declaration, firstEnum.Declaration))
                    {
                        mergedEnum.AddMergedDeclaration(declaration);
                    }
                }
            }

            return mergedEnum;
        }

        return symbols[0];
    }

    private static InterfaceSymbol BuildMergedProgramInterface(IReadOnlyList<InterfaceSymbol> symbols)
    {
        var declarations = new List<(InterfaceDeclarationSyntax Declaration, TypeResolver Resolver)>();
        foreach (var symbol in symbols)
        {
            foreach (var declaration in symbol.AllDeclarations)
            {
                if (!declarations.Any(existing => ReferenceEquals(existing.Declaration, declaration.Declaration)))
                {
                    declarations.Add(declaration);
                }
            }
        }

        if (declarations.Count <= 1)
        {
            return symbols[0];
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // getLocalTypeParametersOfClassOrInterfaceOrTypeAlias and
        // getTypeParameterFromDeclarations merge parameter symbols by name; a later
        // declaration may add a default/constraint, while a distinct name adds an arity slot.
        var baseDeclaration = declarations
            .OrderByDescending(static item => item.Declaration.TypeParameters.Count)
            .ThenByDescending(static item => item.Declaration.TypeParameters.Count(static parameter => parameter.Default is not null))
            .ThenByDescending(static item => item.Declaration.TypeParameters.Count(static parameter => parameter.Constraint is not null))
            .First();
        var merged = new InterfaceSymbol(baseDeclaration.Declaration, baseDeclaration.Resolver);
        var effectiveParameters = new List<TypeParameterSyntax>(baseDeclaration.Declaration.TypeParameters);
        foreach (var declaration in declarations)
        {
            foreach (var parameter in declaration.Declaration.TypeParameters)
            {
                if (!effectiveParameters.Any(existing =>
                        string.Equals(existing.Name.Value, parameter.Name.Value, StringComparison.Ordinal)))
                {
                    effectiveParameters.Add(parameter);
                }
            }
        }

        if (effectiveParameters.Count != baseDeclaration.Declaration.TypeParameters.Count)
        {
            merged.SetEffectiveTypeParameters(effectiveParameters);
        }

        foreach (var declaration in declarations)
        {
            if (!ReferenceEquals(declaration.Declaration, baseDeclaration.Declaration))
            {
                merged.AddMergedDeclaration(declaration.Declaration, declaration.Resolver);
            }
        }

        return merged;
    }

    internal NamespaceScope? GetProgramNamespaceScope(string name)
    {
        ThrowIfInParallelReadOnlyCheck();
        return _programNamespaceScopes.GetValueOrDefault(name);
    }

    internal NamespaceScope? GetNamespaceScope(string name)
    {
        ThrowIfInParallelReadOnlyCheck();
        EnsureCandidatesLoaded(name);
        if (_mergedNamespaceScopes.TryGetValue(name, out var cached))
        {
            return cached;
        }

        var merged = new NamespaceScope(name);
        var found = false;
        if (_programNamespaceScopes.TryGetValue(name, out var programScope))
        {
            MergeNamespaceScope(merged, programScope);
            found = true;
        }

        foreach (var library in _loaded.Values.ToArray())
        {
            if (library.Checker.Resolver.FindNamespaceScope([name]) is not { } libraryScope)
            {
                continue;
            }

            MergeNamespaceScope(merged, libraryScope);
            found = true;
        }

        if (!found)
        {
            return null;
        }

        _mergedNamespaceScopes[name] = merged;
        return merged;
    }

    public bool TryGetType(string name, out TypeSymbol symbol)
    {
        ThrowIfInParallelReadOnlyCheck();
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

        if (_programTypes.TryGetValue(name, out var programTypes) && programTypes.Count > 0)
        {
            symbol = programTypes[0];
            return true;
        }

        symbol = null!;
        return false;
    }

    public bool TryGetValue(string name, out ValueSymbol symbol)
    {
        ThrowIfInParallelReadOnlyCheck();
        EnsureCandidatesLoaded(name);
        MergeLoadedInterfaces(name);
        if (_mergedNamespaceValues.TryGetValue(name, out symbol!))
        {
            return true;
        }

        ValueSymbol? firstValue = null;
        List<ValueSymbol>? namespaceValues = null;
        foreach (var library in _loaded.Values.ToArray())
        {
            if (!library.Model.Values.TryGetValue(name, out var candidate))
            {
                continue;
            }

            ResolveLoadedValue(library.Checker, candidate);
            if (firstValue is null)
            {
                firstValue = candidate;
                if (!ValueSymbol.IsNamespaceValueSymbol(candidate))
                {
                    symbol = candidate;
                    return true;
                }
            }

            if (ValueSymbol.IsNamespaceValueSymbol(candidate))
            {
                (namespaceValues ??= []).Add(candidate);
            }
        }

        if (namespaceValues is { Count: > 0 })
        {
            symbol = MergeNamespaceValues(name, namespaceValues);
            _mergedNamespaceValues[name] = symbol;
            return true;
        }

        if (firstValue is not null)
        {
            symbol = firstValue;
            return true;
        }

        if (_programValues.TryGetValue(name, out symbol!))
        {
            return true;
        }

        symbol = null!;
        return false;
    }

    private static void ResolveLoadedValue(Checker checker, ValueSymbol symbol)
    {
        // Resolving a value can pull in additional library files (for example
        // `Int8Array` -> `Int8ArrayConstructor` -> es2017.typedarrays). Loading those
        // files invalidates the resolved value caches, so keep resolving until the
        // value's type has been produced against the complete set of candidates.
        var attempts = 0;
        while (!symbol.IsTypeResolved && attempts++ < 16)
        {
            checker.ResolveValueSymbolType(symbol, topLevel: false);
        }
    }

    private static ValueSymbol MergeNamespaceValues(string name, IReadOnlyList<ValueSymbol> values)
    {
        var first = values[0];
        if (values.Count == 1 && !first.HasMergedNamespaces)
        {
            return first;
        }

        // Reuse ValueSymbol's namespace merge projection without mutating any model-owned
        // symbol. Each source namespace already owns its declaration-bound ObjectType.
        var merged = new ValueSymbol(name, first.Span)
        {
            Type = first.Type,
            IsTypeResolved = true,
        };
        foreach (var namespaceValue in values)
        {
            foreach (var pending in namespaceValue.MergedNamespaceValues)
            {
                merged.AddMergedNamespaceValue(pending);
            }

            if (!ReferenceEquals(namespaceValue, first))
            {
                merged.AddMergedNamespaceValue(namespaceValue);
            }
        }

        merged.Type = merged.ApplyMergedNamespaces(merged.Type);
        return merged;
    }

    private void MergeLoadedInterfaces(string name)
    {
        if (_mergedTypes.ContainsKey(name))
        {
            return;
        }

        var matches = new List<(InterfaceSymbol Symbol, TypeResolver Resolver)>();
        foreach (var library in _loaded.Values)
        {
            if (library.Model.Types.TryGetValue(name, out var candidate) && candidate is InterfaceSymbol interfaceSymbol)
            {
                matches.Add((interfaceSymbol, library.Checker.Resolver));
            }
        }

        var libraryMatchCount = matches.Count;
        if (_programTypes.TryGetValue(name, out var programTypes))
        {
            foreach (var programType in programTypes)
            {
                if (programType is InterfaceSymbol programInterface &&
                    !matches.Any(match => ReferenceEquals(match.Symbol.Declaration, programInterface.Declaration)))
                {
                    matches.Add((programInterface, programInterface.Resolver));
                }
            }
        }

        if (matches.Count == 0)
        {
            return;
        }

        if (matches.Count > 1)
        {
            var canonicalMatches = libraryMatchCount > 0
                ? matches.Take(libraryMatchCount).ToArray()
                : matches.ToArray();
            if (MergeInterfaceSymbols(canonicalMatches, matches) is { } merged)
            {
                _mergedTypes[name] = merged;
                return;
            }
        }

        _mergedTypes[name] = matches[0].Symbol;
    }

    private static InterfaceSymbol? MergeInterfaceSymbols(
        IReadOnlyList<(InterfaceSymbol Symbol, TypeResolver Resolver)> canonicalMatches,
        IReadOnlyList<(InterfaceSymbol Symbol, TypeResolver Resolver)> allMatches)
    {
        if (canonicalMatches.Count == 0 || allMatches.Count == 0)
        {
            return null;
        }

        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
        // internal/checker/checker.go areTypeParametersIdentical accepts an augmentation
        // whose arity lies between the canonical declaration's required and maximum arity.
        // For example, @types/node augments BigInt64Array without type parameters while the
        // library's canonical declaration has one optional TArrayBuffer parameter.
        var parameterDeclaration = canonicalMatches
            .Select(static match => match.Symbol.Declaration)
            .OrderByDescending(static declaration => declaration.TypeParameters.Count)
            .ThenByDescending(static declaration => declaration.TypeParameters.Count(static parameter => parameter.Default is not null))
            .ThenByDescending(static declaration => declaration.TypeParameters.Count(static parameter => parameter.Constraint is not null))
            .First();
        var maximumTypeParameterCount = parameterDeclaration.TypeParameters.Count;
        var minimumTypeArgumentCount = GetMinTypeArgumentCount(parameterDeclaration.TypeParameters);
        foreach (var match in allMatches)
        {
            var count = match.Symbol.Declaration.TypeParameters.Count;
            if (count < minimumTypeArgumentCount || count > maximumTypeParameterCount)
            {
                return null;
            }
        }

        // Keep each merged declaration paired with its original resolver. Global DOM/node
        // augmentations frequently reference module-local aliases (for example @types/node's
        // EventTarget extends __EventTarget); flattening them into one resolver loses that
        // lexical module scope.
        var declarations = new List<(InterfaceDeclarationSyntax Declaration, TypeResolver Resolver)>();
        foreach (var match in allMatches)
        {
            foreach (var merged in match.Symbol.AllDeclarations)
            {
                if (!declarations.Any(existing => ReferenceEquals(existing.Declaration, merged.Declaration)))
                {
                    declarations.Add(merged);
                }
            }
        }

        var baseIndex = declarations.FindIndex(item => ReferenceEquals(item.Declaration, parameterDeclaration));
        if (baseIndex < 0)
        {
            baseIndex = 0;
        }

        var baseMatch = declarations[baseIndex];
        var mergedSymbol = new InterfaceSymbol(baseMatch.Declaration, baseMatch.Resolver);
        for (var i = 0; i < declarations.Count; i++)
        {
            if (i == baseIndex)
            {
                continue;
            }

            mergedSymbol.AddMergedDeclaration(declarations[i].Declaration, declarations[i].Resolver);
        }

        return mergedSymbol;
    }

    private static int GetMinTypeArgumentCount(IReadOnlyList<TypeParameterSyntax> typeParameters)
    {
        var minimum = 0;
        for (var i = 0; i < typeParameters.Count; i++)
        {
            if (typeParameters[i].Default is null)
            {
                minimum = i + 1;
            }
        }

        return minimum;
    }

    private static void MergeNamespaceScope(NamespaceScope target, NamespaceScope source)
    {
        foreach (var pair in source.Types)
        {
            if (target.Types.TryGetValue(pair.Key, out var existing) && !ReferenceEquals(existing, pair.Value))
            {
                target.Types[pair.Key] = MergeNamespaceTypeSymbols(existing, pair.Value);
            }
            else
            {
                target.Types.TryAdd(pair.Key, pair.Value);
            }
        }

        foreach (var pair in source.ExportedTypes)
        {
            if (target.ExportedTypes.TryGetValue(pair.Key, out var existing) && !ReferenceEquals(existing, pair.Value))
            {
                target.ExportedTypes[pair.Key] = MergeNamespaceTypeSymbols(existing, pair.Value);
            }
            else
            {
                target.ExportedTypes.TryAdd(pair.Key, pair.Value);
            }
        }

        foreach (var pair in source.Values)
        {
            if (target.Values.TryGetValue(pair.Key, out var existing) && !ReferenceEquals(existing, pair.Value))
            {
                target.Values[pair.Key] = MergeNamespaceValueSymbols(pair.Key, existing, pair.Value);
            }
            else
            {
                target.Values.TryAdd(pair.Key, pair.Value);
            }
        }

        foreach (var pair in source.ExportedValues)
        {
            if (target.ExportedValues.TryGetValue(pair.Key, out var existing) && !ReferenceEquals(existing, pair.Value))
            {
                target.ExportedValues[pair.Key] = MergeNamespaceValueSymbols(pair.Key, existing, pair.Value);
            }
            else
            {
                target.ExportedValues.TryAdd(pair.Key, pair.Value);
            }
        }

        foreach (var pair in source.NamespaceValueDeclarations)
        {
            target.NamespaceValueDeclarations.TryAdd(pair.Key, pair.Value);
        }

        target.ExportedNamespaces.UnionWith(source.ExportedNamespaces);
        foreach (var pair in source.Namespaces)
        {
            if (!target.Namespaces.TryGetValue(pair.Key, out var nestedTarget))
            {
                nestedTarget = new NamespaceScope(pair.Key) { Parent = target };
                target.Namespaces[pair.Key] = nestedTarget;
            }

            MergeNamespaceScope(nestedTarget, pair.Value);
        }
    }

    private static TypeSymbol MergeNamespaceTypeSymbols(TypeSymbol existing, TypeSymbol incoming)
    {
        if (existing is InterfaceSymbol existingInterface && incoming is InterfaceSymbol incomingInterface)
        {
            var matches = new[]
            {
                (existingInterface, existingInterface.Resolver),
                (incomingInterface, incomingInterface.Resolver),
            };
            return MergeInterfaceSymbols(matches, matches) ?? existingInterface;
        }

        return existing;
    }

    private static ValueSymbol MergeNamespaceValueSymbols(string name, ValueSymbol existing, ValueSymbol incoming)
    {
        if (ValueSymbol.IsNamespaceValueSymbol(existing) && ValueSymbol.IsNamespaceValueSymbol(incoming))
        {
            return MergeNamespaceValues(name, [existing, incoming]);
        }

        return existing;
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

            var checker = new Checker(syntax, diagnostics, this);
            var model = checker.Check();
            _loaded[fileName] = new ParsedLibrary(checker, model);
            _loadedFileNames.Add(fileName);
            InvalidateLoadedCaches(model);
        }

        _searchedNames.Add(name);
    }

    private void InvalidateLoadedCaches(SemanticModel newlyLoadedModel)
    {
        _mergedNamespaceScopes.Clear();
        _mergedNamespaceValues.Clear();

        // Only interfaces declared by the newly loaded file can change merge results. Keeping
        // unrelated merged symbols intact avoids re-creating a merged declaration while its own
        // members are still being resolved (for example Array/Promise self references).
        foreach (var type in newlyLoadedModel.Types.Values)
        {
            if (type is InterfaceSymbol)
            {
                _mergedTypes.Remove(type.Name);
            }
        }

        // A newly loaded augmentation can change the resolved type of an already resolved value
        // symbol (for example ErrorConstructor gaining constructor overloads). Resetting the
        // flags lets the next lookup resolve against the merged declarations.
        foreach (var library in _loaded.Values)
        {
            foreach (var value in library.Model.Values.Values)
            {
                if (value.IsTypeResolved)
                {
                    value.IsTypeResolved = false;
                    value.Type = PrimitiveType.Any;
                }
            }
        }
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
        if (options.NoLib)
        {
            return [];
        }

        var directiveRoots = _additionalLibs
            .Select(static name => TryResolveReferenceLibrary(name, out var fileName) ? fileName : null)
            .OfType<string>();
        var roots = options.HasExplicitLib
            ? options.Lib.Select(NormalizeLibraryName).Concat(directiveRoots).ToArray()
            : new[] { GetDefaultLibraryName(options.Target) }.Concat(directiveRoots).ToArray();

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
                if (TryResolveReferenceLibrary(match.Groups["name"].Value, out var referencedLibrary))
                {
                    queue.Enqueue(referencedLibrary);
                }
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

    internal static bool TryResolveReferenceLibrary(string name, out string fileName)
    {
        // Provenance: pinned typescript-go internal/tsoptions/enummaps.go GetLibFileName.
        // Only an exact LibMap key or an exact mapped .d.ts filename is accepted after
        // ToFileNameLowerCase; paths and missing extensions are not invented.
        var normalized = name.ToLowerInvariant();
        if (ReferenceLibraryFileNames.Contains(normalized))
        {
            fileName = normalized;
            return true;
        }

        return ReferenceLibraryMap.TryGetValue(normalized, out fileName!);
    }

    internal static bool IsReferenceLibraryKey(string name) =>
        ReferenceLibraryMap.ContainsKey(name.ToLowerInvariant());

    internal static string GetReferenceLibrarySpellingSuggestion(string name)
    {
        // Provenance: pinned typescript-go internal/core/core.go GetSpellingSuggestionForStrings.
        var runeName = name.EnumerateRunes().ToArray();
        var maximumLengthDifference = Math.Max(2, (int)(runeName.Length * 0.34));
        var bestDistance = Math.Floor(runeName.Length * 0.4) + 0.9;
        string? bestCandidate = null;
        foreach (var candidate in ReferenceLibraryKeys)
        {
            if (string.Equals(candidate, name, StringComparison.Ordinal))
            {
                continue;
            }

            var candidateRunes = candidate.EnumerateRunes().ToArray();
            var maximumLength = Math.Max(candidateRunes.Length, runeName.Length);
            var minimumLength = Math.Min(candidateRunes.Length, runeName.Length);
            if (candidateRunes.Length < 3 &&
                !string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (maximumLength - minimumLength > maximumLengthDifference)
            {
                continue;
            }

            var distance = LevenshteinDistance(runeName, candidateRunes);
            if (distance < bestDistance ||
                distance == bestDistance &&
                (bestCandidate is null || string.CompareOrdinal(candidate, bestCandidate) < 0))
            {
                bestDistance = distance;
                bestCandidate = candidate;
            }
        }

        return bestCandidate ?? string.Empty;
    }

    private static int LevenshteinDistance(Rune[] left, Rune[] right)
    {
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var j = 0; j <= right.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    private static FrozenDictionary<string, string> BuildReferenceLibraryMap()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fileName in BundledLibs.Names)
        {
            if (fileName == "lib.d.ts" ||
                !fileName.StartsWith("lib.", StringComparison.Ordinal) ||
                !fileName.EndsWith(".d.ts", StringComparison.Ordinal) ||
                fileName.EndsWith(".full.d.ts", StringComparison.Ordinal))
            {
                continue;
            }

            map[fileName[4..^5]] = fileName;
        }

        map["es6"] = "lib.es2015.d.ts";
        map["es7"] = "lib.es2016.d.ts";
        map["esnext.asynciterable"] = "lib.es2018.asynciterable.d.ts";
        map["esnext.symbol"] = "lib.es2019.symbol.d.ts";
        map["esnext.bigint"] = "lib.es2020.bigint.d.ts";
        map["esnext.weakref"] = "lib.es2021.weakref.d.ts";
        map["esnext.object"] = "lib.es2024.object.d.ts";
        map["esnext.regexp"] = "lib.es2024.regexp.d.ts";
        map["esnext.string"] = "lib.es2024.string.d.ts";
        map["esnext.float16"] = "lib.es2025.float16.d.ts";
        map["esnext.iterator"] = "lib.es2025.iterator.d.ts";
        map["esnext.promise"] = "lib.es2025.promise.d.ts";
        return map.ToFrozenDictionary(StringComparer.Ordinal);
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
