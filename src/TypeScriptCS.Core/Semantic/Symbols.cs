using TypeScriptCS.Syntax;
using TypeScriptCS.Text;
using TypeScriptCS.StringUtil;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace TypeScriptCS.Semantic;

public abstract class TsSymbol(string name, TextSpan span)
{
    public string Name { get; } = name;

    public TextSpan Span { get; } = span;

    /// <summary>
    /// Checker-owned metadata for specialized, transient, mapped, and synthetic symbols.
    /// Mirrors the <c>CheckFlags</c> field on upstream <c>ast.Symbol</c>.
    /// </summary>
    public CheckFlags CheckFlags { get; set; }

    /// <summary>
    /// Upstream declaration meaning flags projected from the current C# symbol hierarchy.
    /// This is a derived compatibility view until binder symbols carry a unified flags field.
    /// </summary>
    public SymbolFlags Flags => SymbolFlagsAdapter.GetFlags(this);
}

public abstract class TypeSymbol(string name, TextSpan span) : TsSymbol(name, span)
{
    public abstract TsType Type { get; }

    private const int InstantiationKeyCacheSize = 256;

    private sealed class InstantiationKeyCacheEntry
    {
        public int Count;
        public TsType? First;
        public TsType? Second;
        public TsType? Third;
        public TsType? Fourth;
        public TsType[]? Rest;
        public string Key = string.Empty;
    }

    [ThreadStatic]
    private static InstantiationKeyCacheEntry[]? t_instantiationKeyCache;

    internal static string BuildInstantiationKey(IReadOnlyList<TsType> arguments)
    {
        if (arguments.Count == 0)
        {
            return string.Empty;
        }

        var cache = t_instantiationKeyCache ??= new InstantiationKeyCacheEntry[InstantiationKeyCacheSize];
        uint hash = 2166136261;
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            var identityHash = argument.EnsureIdentityHashCode();
            hash = unchecked((hash ^ (uint)identityHash) * 16777619);
        }

        var slotIndex = (int)(hash & (InstantiationKeyCacheSize - 1));
        var slot = cache[slotIndex] ??= new InstantiationKeyCacheEntry();
        if (slot.Count == arguments.Count && MatchesCachedArguments(slot, arguments))
        {
            return slot.Key;
        }

        var builder = new System.Text.StringBuilder();
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            var part = InstantiationKeyPart(argument);
            builder.Append(part.Length);
            builder.Append(':');
            builder.Append(part);
            builder.Append(';');
        }

        var key = builder.ToString();
        StoreCachedArguments(slot, arguments, key);
        return key;
    }

    private static bool MatchesCachedArguments(InstantiationKeyCacheEntry slot, IReadOnlyList<TsType> arguments)
    {
        if ((arguments.Count > 0 && !ReferenceEquals(slot.First, arguments[0])) ||
            (arguments.Count > 1 && !ReferenceEquals(slot.Second, arguments[1])) ||
            (arguments.Count > 2 && !ReferenceEquals(slot.Third, arguments[2])) ||
            (arguments.Count > 3 && !ReferenceEquals(slot.Fourth, arguments[3])))
        {
            return false;
        }

        if (arguments.Count <= 4)
        {
            return true;
        }

        var rest = slot.Rest;
        if (rest is null || rest.Length != arguments.Count - 4)
        {
            return false;
        }

        for (var i = 4; i < arguments.Count; i++)
        {
            if (!ReferenceEquals(rest[i - 4], arguments[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static void StoreCachedArguments(
        InstantiationKeyCacheEntry slot,
        IReadOnlyList<TsType> arguments,
        string key)
    {
        slot.Count = arguments.Count;
        slot.First = arguments.Count > 0 ? arguments[0] : null;
        slot.Second = arguments.Count > 1 ? arguments[1] : null;
        slot.Third = arguments.Count > 2 ? arguments[2] : null;
        slot.Fourth = arguments.Count > 3 ? arguments[3] : null;
        if (arguments.Count > 4)
        {
            var rest = new TsType[arguments.Count - 4];
            for (var i = 4; i < arguments.Count; i++)
            {
                rest[i - 4] = arguments[i];
            }

            slot.Rest = rest;
        }
        else
        {
            slot.Rest = null;
        }

        slot.Key = key;
    }

    internal static string InstantiationKeyPart(TsType type)
    {
        if (type.InstantiationKeyCache is { } cached)
        {
            return cached;
        }

        var computed = InstantiationKeyPart(type, new HashSet<TsType>(ReferenceEqualityComparer.Instance), 0);
        if (type is not DeferredType and not ConditionalType and not InferenceConditionalType and not DistributedConditionalType)
        {
            type.InstantiationKeyCache = computed;
        }

        return computed;
    }

    private static string InstantiationKeyPart(TsType type, HashSet<TsType> active, int depth)
    {
        if (depth > 8 || !active.Add(type))
        {
            return type.GetType().Name + "@" + RuntimeHelpers.GetHashCode(type);
        }

        try
        {
            return type switch
            {
                PrimitiveType primitive => "primitive:" + primitive.DisplayName,
                LiteralType literal => "literal:" + literal.BaseType.DisplayName + ":" + literal.Value,
                TypeParameterType parameter when ReferenceEquals(parameter.Identity, TypeResolver.ThisTypeIdentity) =>
                    "tp:this@" + RuntimeHelpers.GetHashCode(parameter.Constraint ?? parameter.ActualConstraint ?? TypeResolver.ThisType),
                TypeParameterType parameter => "tp:" + parameter.Name + "@" + RuntimeHelpers.GetHashCode(parameter.Identity),
                InferTypePlaceholder infer => "infer@" + RuntimeHelpers.GetHashCode(infer.Identity),
                EnumType enumType => "enum:" + enumType.Name + "@" + RuntimeHelpers.GetHashCode(enumType),
                ArrayType array => (array.IsReadonly ? "roarray<" : "array<") +
                    InstantiationKeyPart(array.ElementType, active, depth + 1) + ">",
                TupleType tuple => "tuple:" + (tuple.AliasDisplayName ?? string.Empty) + ":" +
                    (tuple.IsReadonly ? "r" : string.Empty) + "[" +
                    string.Join(",", tuple.ElementTypes.Select(element => InstantiationKeyPart(element, active, depth + 1))) + "]" +
                    (tuple.OptionalElements is null
                        ? string.Empty
                        : "?" + string.Concat(tuple.OptionalElements.Select(optional => optional ? "1" : "0"))) +
                    (tuple.RestElements is null
                        ? string.Empty
                        : "!" + string.Concat(tuple.RestElements.Select(rest => rest ? "1" : "0"))) +
                    (tuple.DeclaredElementTypes is null
                        ? string.Empty
                        : "=" + string.Join(",", tuple.DeclaredElementTypes.Select(element => InstantiationKeyPart(element, active, depth + 1)))),
                UnionType union => "union:" + (union.AliasDisplayName ?? string.Empty) + ":[" +
                    string.Join(",", union.Types.Select(member => InstantiationKeyPart(member, active, depth + 1))) + "]",
                IntersectionType intersection => "inter:" + (intersection.AliasDisplayName ?? string.Empty) + ":[" +
                    string.Join(",", intersection.Types.Select(member => InstantiationKeyPart(member, active, depth + 1))) + "]",
                ObjectType obj when obj.GenericSymbol is { } symbol && obj.GenericArguments is { Count: > 0 } genericArguments =>
                    "iface:" + symbol.Name + "@" + RuntimeHelpers.GetHashCode(symbol) + "<" +
                    string.Join(",", genericArguments.Select(argument => InstantiationKeyPart(argument, active, depth + 1))) + ">",
                TypeAliasReference { Arguments.Count: > 0 } aliasReference =>
                    "alias:" + aliasReference.Alias.Name + "@" + RuntimeHelpers.GetHashCode(aliasReference.Alias) + "<" +
                    string.Join(",", aliasReference.Arguments.Select(argument => InstantiationKeyPart(argument, active, depth + 1))) + ">",
                TypeAliasReference aliasReference => "alias:" + aliasReference.Alias.Name + "@" + RuntimeHelpers.GetHashCode(aliasReference.Alias),
                ConditionalType or InferenceConditionalType => DeferredInstantiationKeyPart(type, active, depth),
                _ => type.GetType().Name + "@" + RuntimeHelpers.GetHashCode(type),
            };
        }
        finally
        {
            active.Remove(type);
        }
    }

    private static string DeferredInstantiationKeyPart(TsType type, HashSet<TsType> active, int depth)
    {
        var materialized = TypeRelations.Materialize(type);
        if (!ReferenceEquals(materialized, type) && materialized is not DeferredType)
        {
            return InstantiationKeyPart(materialized, active, depth + 1);
        }

        return type.GetType().Name + "@" + RuntimeHelpers.GetHashCode(type);
    }
}

public sealed class InterfaceSymbol : TypeSymbol
{
    [ThreadStatic]
    private static HashSet<InterfaceSymbol>? t_activeDefaultInstantiations;

    private readonly TypeResolver _resolver;
    private readonly InterfaceDeclarationSyntax _declaration;
    private List<(InterfaceDeclarationSyntax Declaration, TypeResolver Resolver)>? _mergedDeclarations;
    private Dictionary<string, ObjectType>? _instances;
    private ObjectType? _type;
    private IReadOnlyList<TypeParameterSyntax>? _effectiveTypeParameters;

    public InterfaceSymbol(InterfaceDeclarationSyntax declaration, TypeResolver resolver)
        : base(declaration.Name.Value, declaration.Name.Span)
    {
        _declaration = declaration;
        _resolver = resolver;
    }

    public InterfaceDeclarationSyntax Declaration => _declaration;

    internal TypeResolver Resolver => _resolver;

    // Cross-file global namespace merges combine type parameter declarations in the
    // same way the pinned Go binder merges the interface symbol's member table. Keep
    // an effective parameter list for cases where declarations contribute different
    // parameter names (for example `interface Box<T>` plus `interface Box<U>`).
    internal IReadOnlyList<TypeParameterSyntax> EffectiveTypeParameters =>
        _effectiveTypeParameters ?? _declaration.TypeParameters;

    internal void SetEffectiveTypeParameters(IReadOnlyList<TypeParameterSyntax> parameters)
    {
        _effectiveTypeParameters = parameters;
        _type = null;
        _instances?.Clear();
    }

    internal IEnumerable<(InterfaceDeclarationSyntax Declaration, TypeResolver Resolver)> AllDeclarations
    {
        get
        {
            yield return (_declaration, _resolver);
            if (_mergedDeclarations is null)
            {
                yield break;
            }

            foreach (var merged in _mergedDeclarations)
            {
                yield return merged;
            }
        }
    }

    internal void AddMergedDeclaration(InterfaceDeclarationSyntax declaration, TypeResolver resolver)
    {
        if (ReferenceEquals(declaration, _declaration))
        {
            return;
        }

        if (_mergedDeclarations is not null)
        {
            for (var i = 0; i < _mergedDeclarations.Count; i++)
            {
                if (ReferenceEquals(_mergedDeclarations[i].Declaration, declaration))
                {
                    return;
                }
            }
        }

        (_mergedDeclarations ??= []).Add((declaration, resolver));
        _type = null;
        _instances?.Clear();
    }

    public override TsType Type
    {
        get
        {
            if (_type is null)
            {
                _type = CreateObjectType(Name, _resolver.CreateTypeArgumentMap(EffectiveTypeParameters));
                _type.GenericSymbol = this;
            }

            return _type;
        }
    }

    public TsType Instantiate(IReadOnlyList<TsType> arguments)
    {
        var effectiveParameters = EffectiveTypeParameters;
        if (arguments.Count == 0)
        {
            if (effectiveParameters.Count > 0 &&
                effectiveParameters.All(static parameter =>
                    IsSafeDefaultType(parameter.Default)))
            {
                if (_instances is not null && _instances.TryGetValue(string.Empty, out var cachedDefault))
                {
                    return cachedDefault;
                }

                var activeDefaults = t_activeDefaultInstantiations ??=
                    new HashSet<InterfaceSymbol>(ReferenceEqualityComparer.Instance);
                if (!activeDefaults.Add(this))
                {
                    return Type;
                }

                try
                {
                    var defaultEnvironment = _resolver.CreateEnvironment(effectiveParameters, arguments, constraintOwner: this);
                    var defaultDisplayName = $"{Name}<{string.Join(", ", effectiveParameters.Select(parameter => defaultEnvironment.TryGetValue(parameter.Name.Value, out var argument) ? argument.DisplayName : parameter.Name.Value))}>";
                    var defaultInstance = CreateObjectType(defaultDisplayName, defaultEnvironment);
                    var defaultCanonicalArguments = CanonicalArguments(defaultEnvironment);
                    defaultInstance.GenericSymbol = this;
                    defaultInstance.GenericArguments = defaultCanonicalArguments;
                    var instances = _instances ??= new Dictionary<string, ObjectType>(StringComparer.Ordinal);
                    instances[string.Empty] = defaultInstance;
                    instances.TryAdd(BuildInstantiationKey(defaultCanonicalArguments), defaultInstance);
                    return defaultInstance;
                }
                finally
                {
                    activeDefaults.Remove(this);
                }
            }

            return Type;
        }

        IReadOnlyDictionary<string, TsType>? environment = null;
        TsType[] canonicalArguments;
        if (arguments.Count == effectiveParameters.Count)
        {
            canonicalArguments = arguments as TsType[] ?? arguments.ToArray();
            var key = BuildInstantiationKey(canonicalArguments);
            if (_instances is not null && _instances.TryGetValue(key, out var cached))
            {
                return cached;
            }

            ObjectType? provisional = null;
            try
            {
                environment = _resolver.CreateEnvironment(
                    effectiveParameters,
                    arguments,
                    initialEnvironment =>
                    {
                        var displayName = FormatArguments(Name, canonicalArguments);
                        provisional = CreateObjectType(displayName, initialEnvironment);
                        provisional.GenericSymbol = this;
                        provisional.GenericArguments = canonicalArguments;
                        (_instances ??= new Dictionary<string, ObjectType>(StringComparer.Ordinal))[key] = provisional;
                    },
                    this);
                return provisional!;
            }
            catch
            {
                if (provisional is not null &&
                    _instances is not null &&
                    _instances.TryGetValue(key, out var cachedProvisional) &&
                    ReferenceEquals(cachedProvisional, provisional))
                {
                    _instances.Remove(key);
                }

                throw;
            }
        }

        environment = _resolver.CreateEnvironment(effectiveParameters, arguments, constraintOwner: this);
        canonicalArguments = CanonicalArguments(environment);

        var fallbackKey = BuildInstantiationKey(canonicalArguments);
        if (_instances is not null && _instances.TryGetValue(fallbackKey, out var fallbackCached))
        {
            return fallbackCached;
        }

        var fallbackDisplayName = FormatArguments(Name, canonicalArguments);
        var fallbackInstance = CreateObjectType(fallbackDisplayName, environment);
        fallbackInstance.GenericSymbol = this;
        fallbackInstance.GenericArguments = canonicalArguments;
        (_instances ??= new Dictionary<string, ObjectType>(StringComparer.Ordinal))[fallbackKey] = fallbackInstance;
        return fallbackInstance;
    }

    private TsType[] CanonicalArguments(IReadOnlyDictionary<string, TsType> environment)
    {
        var parameters = EffectiveTypeParameters;
        var arguments = new TsType[parameters.Count];
        for (var i = 0; i < arguments.Length; i++)
        {
            arguments[i] = environment.TryGetValue(parameters[i].Name.Value, out var argument)
                ? argument
                : PrimitiveType.Unknown;
        }

        return arguments;
    }

    internal static string FormatArguments(string name, IReadOnlyList<TsType> arguments)
    {
        if (arguments.Count == 0)
        {
            return name + "<>";
        }

        var builder = new System.Text.StringBuilder(name.Length + arguments.Count * 12 + 2);
        builder.Append(name);
        builder.Append('<');
        for (var i = 0; i < arguments.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }

            builder.Append(arguments[i].DisplayName);
        }

        builder.Append('>');
        return builder.ToString();
    }

    internal IReadOnlyList<TsType?> GetInstantiationConstraints(ObjectType instance)
    {
        var effectiveParameters = EffectiveTypeParameters;
        if (effectiveParameters.Count == 0 ||
            instance.GenericArguments is not { Count: > 0 } arguments ||
            arguments.Count != effectiveParameters.Count)
        {
            return [];
        }

        if (instance.TypeArguments is not TypeParameterEnvironment parameterEnvironment)
        {
            var resolvedEnvironment = _resolver.CreateEnvironment(
                effectiveParameters,
                arguments,
                constraintOwner: this) as TypeParameterEnvironment;
            if (resolvedEnvironment is null)
            {
                return [];
            }

            parameterEnvironment = resolvedEnvironment;
        }

        return effectiveParameters
            .Select(parameter => parameterEnvironment.DeclaredConstraints.TryGetValue(parameter.Name.Value, out var constraint)
                ? constraint
                : null)
            .ToArray();
    }

    private static bool IsSafeDefaultType(TypeSyntax? type, int depth = 0)
    {
        if (type is null || depth > 3)
        {
            return false;
        }

        return type switch
        {
            KeywordTypeSyntax or LiteralTypeSyntax => true,
            TypeReferenceSyntax reference =>
                reference.TypeArguments.Count == 0 || reference.TypeArguments.All(argument => IsSafeDefaultType(argument, depth + 1)),
            ArrayTypeSyntax array => IsSafeDefaultType(array.ElementType, depth + 1),
            TupleTypeSyntax tuple => tuple.Elements.All(element => IsSafeDefaultType(element, depth + 1)),
            TypeOperatorSyntax { Type: var inner } => IsSafeDefaultType(inner, depth + 1),
            UnionTypeSyntax union => union.Types.All(member => IsSafeDefaultType(member, depth + 1)),
            IntersectionTypeSyntax intersection => intersection.Types.All(member => IsSafeDefaultType(member, depth + 1)),
            ParenthesizedTypeSyntax parenthesized => IsSafeDefaultType(parenthesized.Type, depth + 1),
            _ => false,
        };
    }

    private ObjectType CreateObjectType(string displayName, IReadOnlyDictionary<string, TsType> environment)
    {
        ResolvedObjectMembers? resolved = null;
        ResolvedObjectMembers GetMembers()
        {
            if (resolved is not null)
            {
                return resolved;
            }

            var members = _resolver.ResolveInterfaceMembers(_declaration, environment);
            if (members.IsProvisional)
            {
                return members;
            }

            if (_mergedDeclarations is not null)
            {
                foreach (var merged in _mergedDeclarations)
                {
                    var additional = merged.Resolver.ResolveInterfaceMembers(merged.Declaration, environment);
                    if (additional.IsProvisional)
                    {
                        return additional;
                    }

                    members = MergeObjectMembers(members, additional, merged.Resolver.PreferLibraryTypes);
                }
            }

            return resolved = members;
        }
        var arrayElementType = _resolver.ResolveInterfaceArrayElementType(_declaration, environment);
        return new ObjectType(
            displayName,
            () => GetMembers().Properties,
            environment,
            arrayElementType: arrayElementType,
            isArrayDerived: arrayElementType is not null,
            indexSignatureResolver: () => GetMembers().IndexSignatures,
            callSignatureResolver: () => GetMembers().CallSignatures,
            constructSignatureResolver: () => GetMembers().ConstructSignatures);
    }

    internal static ResolvedObjectMembers MergeObjectMembers(
        ResolvedObjectMembers primary,
        ResolvedObjectMembers additional,
        bool preferLibraryTypes,
        bool preferIncomingInherited = false)
    {
        var properties = new List<TsProperty>(primary.Properties);
        HashSet<string>? ownPropertyNames = null;
        if (primary.OwnPropertyNames is not null || additional.OwnPropertyNames is not null)
        {
            ownPropertyNames = new HashSet<string>(StringComparer.Ordinal);
            if (primary.OwnPropertyNames is not null)
            {
                ownPropertyNames.UnionWith(primary.OwnPropertyNames);
            }

            if (additional.OwnPropertyNames is not null)
            {
                ownPropertyNames.UnionWith(additional.OwnPropertyNames);
            }
        }

        foreach (var property in additional.Properties)
        {
            var existingIndex = properties.FindIndex(existing => existing.Name == property.Name);
            if (existingIndex < 0)
            {
                properties.Add(property);
                continue;
            }

            var existingProperty = properties[existingIndex];
            var existingIsOwn = primary.OwnPropertyNames?.Contains(property.Name) == true;
            var incomingIsOwn = additional.OwnPropertyNames?.Contains(property.Name) == true;
            if (incomingIsOwn && !existingIsOwn)
            {
                // An own member from a later merged interface declaration overrides a member
                // inherited from an earlier declaration's base interface (for example
                // NodeListOf<TNode>.[Symbol.iterator] overriding NodeList.[Symbol.iterator]).
                properties[existingIndex] = property;
                continue;
            }

            if (existingIsOwn && !incomingIsOwn)
            {
                // Provenance: pinned typescript-go internal/checker/checker.go
                // addInheritedMembers only imports a base member when the merged declared
                // member table has no entry for that name, regardless of declaration order.
                continue;
            }

            if (preferIncomingInherited && !existingIsOwn && !incomingIsOwn)
            {
                // A merged class+interface symbol resolves the class base types before the
                // interface base types, so a class-inherited property wins over an inherited
                // interface property even when the interface declaration appears first.
                properties[existingIndex] = property;
                continue;
            }

            var existingOverloads = TypeResolver.GetMethodOverloads(existingProperty.Type);
            var incomingOverloads = TypeResolver.GetMethodOverloads(property.Type);
            if (existingOverloads is not null &&
                incomingOverloads is not null &&
                (existingOverloads.Any(TypeResolver.HasTypePredicateSignature) ||
                 incomingOverloads.Any(TypeResolver.HasTypePredicateSignature) ||
                 TypeResolver.ShouldPreserveOverloadSet(existingOverloads, incomingOverloads)))
            {
                properties[existingIndex] = property with
                {
                    Type = new ObjectType(
                        property.Name,
                        callSignatures: TypeResolver.OrderMergedOverloads(
                            [.. existingOverloads, .. incomingOverloads]))
                    {
                        IsSyntheticOverloadHolder = true,
                    },
                };
            }
            else
            {
                // Provenance: pinned typescript-go internal/checker/checker.go
                // mergeSymbol keeps the first declaration's ValueDeclaration for a
                // redeclared property and reports the later declaration separately.
                // Keep the existing property type when two own declarations conflict.
                continue;
            }
        }

        return new ResolvedObjectMembers(
            properties,
            [.. primary.IndexSignatures, .. additional.IndexSignatures],
            [.. primary.CallSignatures, .. additional.CallSignatures],
            [.. primary.ConstructSignatures, .. additional.ConstructSignatures],
            OwnPropertyNames: ownPropertyNames);
    }
}

public sealed class TypeAliasSymbol : TypeSymbol
{
    private readonly TypeResolver _resolver;
    private readonly TypeAliasDeclarationSyntax _declaration;
    private readonly bool _allowsReentrantInstantiation;
    private readonly bool _suppressesSpeculativeConditionalRecursion;

    internal readonly record struct ResolutionFrame(TypeAliasSymbol Alias, int DeferredBoundaryDepth);

    [ThreadStatic]
    private static HashSet<(TypeAliasSymbol Symbol, string ArgumentsKey)>? t_activeInstantiations;

    [ThreadStatic]
    private static List<ResolutionFrame>? t_resolutionStack;

    [ThreadStatic]
    private static int t_deferredBoundaryDepth;

    public TypeAliasSymbol(TypeAliasDeclarationSyntax declaration, TypeResolver resolver)
        : base(declaration.Name.Value, declaration.Name.Span)
    {
        _declaration = declaration;
        _resolver = resolver;
        _allowsReentrantInstantiation =
            declaration.Type is ConditionalTypeSyntax &&
            !TypeSyntaxReferencesName(declaration.Type, declaration.Name.Value);
        _suppressesSpeculativeConditionalRecursion =
            declaration.Type is ConditionalTypeSyntax conditional &&
            ContainsInferType(conditional.ExtendsType);
    }

    private static bool ContainsInferType(TypeSyntax type) => type switch
    {
        InferTypeSyntax => true,
        ParenthesizedTypeSyntax parenthesized => ContainsInferType(parenthesized.Type),
        ArrayTypeSyntax array => ContainsInferType(array.ElementType),
        TypeOperatorSyntax typeOperator => ContainsInferType(typeOperator.Type),
        RestTypeSyntax rest => ContainsInferType(rest.Type),
        OptionalTypeSyntax optional => ContainsInferType(optional.Type),
        NamedTupleMemberSyntax named => ContainsInferType(named.Type),
        TupleTypeSyntax tuple => tuple.Elements.Any(ContainsInferType),
        TypeReferenceSyntax reference => reference.TypeArguments.Any(ContainsInferType),
        UnionTypeSyntax union => union.Types.Any(ContainsInferType),
        IntersectionTypeSyntax intersection => intersection.Types.Any(ContainsInferType),
        _ => false,
    };

    public TypeAliasDeclarationSyntax Declaration => _declaration;

    internal TypeResolver Resolver => _resolver;

    /// <summary>Checker-owned memoized type and instantiation state for this alias.</summary>
    public TypeAliasLinks Links { get; } = new();

    internal static IReadOnlyList<ResolutionFrame> ResolutionStack =>
        t_resolutionStack is null ? [] : t_resolutionStack;

    internal static void EnterDeferredBoundary() => t_deferredBoundaryDepth++;

    internal static void ExitDeferredBoundary()
    {
        if (t_deferredBoundaryDepth > 0)
        {
            t_deferredBoundaryDepth--;
        }
    }

    /// <summary>
    /// True when a deferred (lazily resolved) type position has been entered since
    /// <paramref name="alias"/> began resolving. In the pinned checker such positions do not
    /// resolve until the alias's declared type is complete, so a recursive reference back to the
    /// alias is legal rather than circular.
    /// </summary>
    internal static bool HasDeferredBoundarySince(TypeAliasSymbol alias)
    {
        var stack = t_resolutionStack;
        if (stack is null)
        {
            return false;
        }

        for (var i = stack.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(stack[i].Alias, alias))
            {
                return stack[i].DeferredBoundaryDepth < t_deferredBoundaryDepth;
            }
        }

        return false;
    }

    internal bool IsResolving => Links.IsResolving;

    internal bool IsCircular
    {
        get => Links.IsCircular;
        set => Links.IsCircular = value;
    }

    internal bool CircularityReported
    {
        get => Links.CircularityReported;
        set => Links.CircularityReported = value;
    }

    public override TsType Type
    {
        get
        {
            if (Links.DeclaredType is not null)
            {
                return Links.DeclaredType;
            }

            if (Links.IsResolving)
            {
                return new TypeAliasReference(this, []);
            }

            Links.IsResolving = true;
            var stack = t_resolutionStack ??= [];
            stack.Add(new ResolutionFrame(this, t_deferredBoundaryDepth));
            try
            {
                var environment = _resolver.CreateTypeArgumentMap(_declaration.TypeParameters);
                var resolved = _resolver.ResolveTypeAlias(_declaration, environment, this);
                if (_declaration.TypeParameters.Count == 0 && _declaration.Type is not ConditionalTypeSyntax)
                {
                    if (resolved is ObjectType { Name: null, AliasDisplayName: null } objectType)
                    {
                        objectType.AliasDisplayName = Name;
                    }
                    else if (resolved is MappedType { AliasDisplayName: null } mappedType)
                    {
                        mappedType.AliasDisplayName = Name;
                    }
                    else if (resolved is UnionType { AliasDisplayName: null } unionType)
                    {
                        unionType.AliasDisplayName = Name;
                    }
                    else if (resolved is IntersectionType { AliasDisplayName: null } intersectionType)
                    {
                        intersectionType.AliasDisplayName = Name;
                    }
                    else if (resolved is FunctionType { AliasDisplayName: null } functionType)
                    {
                        functionType.AliasDisplayName = Name;
                    }
                    else if (resolved is TupleType { AliasDisplayName: null } tupleType)
                    {
                        tupleType.AliasDisplayName = Name;
                    }
                }

                Links.DeclaredType = resolved;
                return resolved;
            }
            finally
            {
                stack.RemoveAt(stack.Count - 1);
                Links.IsResolving = false;
            }
        }
    }

    /// <summary>
    /// Resolves a block-local, non-generic alias against the type environment of
    /// its use site. Unlike top-level aliases, local aliases declared inside a
    /// generic function or class capture the enclosing type parameters.
    /// </summary>
    internal TsType InstantiateInEnvironment(IReadOnlyDictionary<string, TsType> environment)
    {
        if (Links.IsResolving)
        {
            return new TypeAliasReference(this, []);
        }

        Links.IsResolving = true;
        var stack = t_resolutionStack ??= [];
        stack.Add(new ResolutionFrame(this, t_deferredBoundaryDepth));
        try
        {
            return _resolver.ResolveTypeAlias(_declaration, environment, this);
        }
        finally
        {
            stack.RemoveAt(stack.Count - 1);
            Links.IsResolving = false;
        }
    }

    public TsType Instantiate(IReadOnlyDictionary<string, TsType>? environment)
    {
        if (environment is null || environment.Count == 0)
        {
            return Type;
        }

        return _resolver.ResolveTypeAlias(_declaration, environment, this);
    }

    public TsType Instantiate(IReadOnlyList<TsType> arguments)
    {
        if (_declaration.TypeParameters.Count == 0)
        {
            return Type;
        }

        if (Links.IsResolving)
        {
            return new TypeAliasReference(this, arguments);
        }

        var active = t_activeInstantiations ??= [];
        var argumentsKey = BuildInstantiationKey(arguments);
        // Re-entering a simple non-recursive conditional alias with different arguments is
        // safe (for example `output<this>` inspecting a concrete type that mentions `output<T>`).
        // Structural/mapped aliases and self-referential conditionals retain the deferred
        // reference path so recursive transformations such as Flatten cannot expand eagerly.
        var allowsReentrantInstantiation = _allowsReentrantInstantiation;
        var activeKey = (this, argumentsKey);
        if (!active.Contains(activeKey) &&
            (allowsReentrantInstantiation || Links.InstantiationDepth == 0) &&
            Links.Instantiations is not null &&
            Links.Instantiations.TryGetValue(argumentsKey, out var cached))
        {
            return cached;
        }

        if (active.Contains(activeKey))
        {
            if (Links.ActiveRecursiveInstantiations is not null &&
                Links.ActiveRecursiveInstantiations.TryGetValue(argumentsKey, out var recursive))
            {
                return recursive;
            }

            if (!_resolver.TryReportCircularMappedProperty())
            {
                _resolver.ReportExcessiveInstantiation(
                    suppressForSpeculativeConditionalBranch: arguments.Any(static argument => ContainsInferPlaceholder(argument)));
            }

            return ErrorType.Instance;
        }

        if (!allowsReentrantInstantiation && Links.InstantiationDepth > 0)
        {
            return new TypeAliasReference(this, arguments);
        }

        const int MaxConcurrentInstantiationDepth = 16;
        if (allowsReentrantInstantiation && Links.InstantiationDepth >= MaxConcurrentInstantiationDepth)
        {
            _resolver.ReportExcessiveInstantiation();
            return ErrorType.Instance;
        }

        active.Add(activeKey);
        Links.InstantiationDepth++;
        RecursiveAliasInstantiation? recursiveSlot = null;
        if (IsStructuralRecursiveAlias(_declaration.Type) ||
            _declaration.Type is TypeReferenceSyntax &&
            !TypeSyntaxReferencesName(_declaration.Type, Name) ||
            _suppressesSpeculativeConditionalRecursion)
        {
            var displayName = $"{Name}<{string.Join(", ", arguments.Select(static argument => argument.DisplayName))}>";
            recursiveSlot = new RecursiveAliasInstantiation(displayName);
            (Links.ActiveRecursiveInstantiations ??= new Dictionary<string, RecursiveAliasInstantiation>(StringComparer.Ordinal))[argumentsKey] = recursiveSlot;
        }

        var stack = t_resolutionStack ??= [];
        stack.Add(new ResolutionFrame(this, t_deferredBoundaryDepth));
        try
        {
            var environment = _resolver.CreateEnvironment(_declaration.TypeParameters, arguments);
            var result = _resolver.ResolveTypeAlias(_declaration, environment, this);
            if (result is ConditionalType conditional &&
                _declaration.Type is ConditionalTypeSyntax conditionalSyntax &&
                GetNakedTypeParameterName(conditionalSyntax.CheckType) is { } distributiveParameterName)
            {
                var distributiveArgumentIndex = -1;
                for (var i = 0; i < _declaration.TypeParameters.Count; i++)
                {
                    if (_declaration.TypeParameters[i].Name.Value == distributiveParameterName)
                    {
                        distributiveArgumentIndex = i;
                        break;
                    }
                }

                if (distributiveArgumentIndex >= 0 && distributiveArgumentIndex < _declaration.TypeParameters.Count)
                {
                    conditional.DistributiveAlias = this;
                    conditional.DistributiveArguments = _declaration.TypeParameters
                        .Select(parameter => environment.TryGetValue(parameter.Name.Value, out var argument)
                            ? argument
                            : PrimitiveType.Unknown)
                        .ToArray();
                    conditional.DistributiveArgumentIndex = distributiveArgumentIndex;
                }
            }

            if (result is MappedType { AliasDisplayName: null } instantiatedMapped &&
                _declaration.TypeParameters.Count > 0 &&
                _declaration.Type is not ConditionalTypeSyntax &&
                KeepsAliasDisplayName(_declaration.Type))
            {
                instantiatedMapped.AliasDisplayName = $"{Name}<{string.Join(", ", _declaration.TypeParameters.Select(parameter => environment.TryGetValue(parameter.Name.Value, out var argument) ? argument.DisplayName : parameter.Name.Value))}>";
            }

            if (result is DeferredType)
            {
                var materialized = TypeRelations.MaterializeFresh(result);
                if (materialized is not DeferredType)
                {
                    result = materialized;
                }
            }

            if (result is ObjectType { GenericSymbol: null } aliasObject && _declaration.TypeParameters.Count > 0)
            {
                aliasObject.GenericSymbol = this;
                aliasObject.GenericArguments = _declaration.TypeParameters
                    .Select(parameter => environment.TryGetValue(parameter.Name.Value, out var argument) ? argument : PrimitiveType.Unknown)
                    .ToArray();
            }

            if (_declaration.TypeParameters.Count > 0 && _declaration.Type is not ConditionalTypeSyntax)
            {
                string? aliasDisplayName = null;
                string GetAliasDisplayName() => aliasDisplayName ??=
                    $"{Name}<{string.Join(", ", _declaration.TypeParameters.Select(parameter => environment.TryGetValue(parameter.Name.Value, out var argument) ? argument.DisplayName : parameter.Name.Value))}>";

                if (result is ObjectType { Name: null, AliasDisplayName: null } objectType && KeepsAliasDisplayName(_declaration.Type))
                {
                    objectType.AliasDisplayName = GetAliasDisplayName();
                }
                else if (result is MappedType { AliasDisplayName: null } mappedType && KeepsAliasDisplayName(_declaration.Type))
                {
                    mappedType.AliasDisplayName = GetAliasDisplayName();
                }
                else if (result is UnionType { AliasDisplayName: null } unionType && KeepsAliasDisplayName(_declaration.Type))
                {
                    unionType.AliasDisplayName = GetAliasDisplayName();
                }
                else if (result is IntersectionType { AliasDisplayName: null } intersectionType && KeepsAliasDisplayName(_declaration.Type))
                {
                    intersectionType.AliasDisplayName = GetAliasDisplayName();
                }
                else if (result is FunctionType { AliasDisplayName: null } functionType && KeepsAliasDisplayName(_declaration.Type))
                {
                    functionType.AliasDisplayName = GetAliasDisplayName();
                }
                else if (result is TupleType { AliasDisplayName: null } tupleType && KeepsAliasDisplayName(_declaration.Type))
                {
                    tupleType.AliasDisplayName = GetAliasDisplayName();
                }
            }

            recursiveSlot?.Resolve(result);
            Links.Instantiations ??= new Dictionary<string, TsType>(StringComparer.Ordinal);
            Links.Instantiations[argumentsKey] = result;
            return result;
        }
        finally
        {
            if (recursiveSlot is not null)
            {
                Links.ActiveRecursiveInstantiations?.Remove(argumentsKey);
            }

            stack.RemoveAt(stack.Count - 1);
            Links.InstantiationDepth--;
            active.Remove(activeKey);
        }
    }

    private static bool ContainsInferPlaceholder(TsType type, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        return type switch
        {
            InferTypePlaceholder => true,
            TypeAliasReference reference => reference.Arguments.Any(argument =>
                ContainsInferPlaceholder(argument, depth + 1)),
            UnionType union => union.Types.Any(member =>
                ContainsInferPlaceholder(member, depth + 1)),
            IntersectionType intersection => intersection.Types.Any(member =>
                ContainsInferPlaceholder(member, depth + 1)),
            _ => false,
        };
    }

    private static bool KeepsAliasDisplayName(TypeSyntax type)
    {
        while (type is ParenthesizedTypeSyntax parenthesized)
        {
            type = parenthesized.Type;
        }

        return type is not KeyOfTypeSyntax &&
            !(type is TypeOperatorSyntax { OperatorToken: SyntaxKind.KeyOfKeyword });
    }

    private static bool IsStructuralRecursiveAlias(TypeSyntax type)
    {
        while (type is ParenthesizedTypeSyntax parenthesized)
        {
            type = parenthesized.Type;
        }

        return type is ObjectTypeSyntax or UnionTypeSyntax or IntersectionTypeSyntax or
            TupleTypeSyntax or ArrayTypeSyntax or FunctionTypeSyntax;
    }

    private static bool TypeSyntaxReferencesName(TypeSyntax type, string name) => type switch
    {
        TypeReferenceSyntax reference =>
            reference.TypeName is IdentifierNameSyntax identifier && identifier.Value == name ||
            reference.TypeArguments.Any(argument => TypeSyntaxReferencesName(argument, name)),
        ArrayTypeSyntax array => TypeSyntaxReferencesName(array.ElementType, name),
        TupleTypeSyntax tuple => tuple.Elements.Any(element => TypeSyntaxReferencesName(element, name)),
        UnionTypeSyntax union => union.Types.Any(member => TypeSyntaxReferencesName(member, name)),
        IntersectionTypeSyntax intersection => intersection.Types.Any(member => TypeSyntaxReferencesName(member, name)),
        ParenthesizedTypeSyntax parenthesized => TypeSyntaxReferencesName(parenthesized.Type, name),
        ObjectTypeSyntax obj => obj.Members.Any(member => TypeElementReferencesName(member, name)),
        ConditionalTypeSyntax conditional =>
            TypeSyntaxReferencesName(conditional.CheckType, name) ||
            TypeSyntaxReferencesName(conditional.ExtendsType, name) ||
            TypeSyntaxReferencesName(conditional.TrueType, name) ||
            TypeSyntaxReferencesName(conditional.FalseType, name),
        InferTypeSyntax infer => infer.Constraint is not null && TypeSyntaxReferencesName(infer.Constraint, name),
        MappedTypeSyntax mapped =>
            TypeSyntaxReferencesName(mapped.Constraint, name) ||
            (mapped.NameType is not null && TypeSyntaxReferencesName(mapped.NameType, name)) ||
            (mapped.Type is not null && TypeSyntaxReferencesName(mapped.Type, name)),
        IndexedAccessTypeSyntax indexed =>
            TypeSyntaxReferencesName(indexed.ObjectType, name) ||
            TypeSyntaxReferencesName(indexed.IndexType, name),
        KeyOfTypeSyntax keyOf => TypeSyntaxReferencesName(keyOf.Type, name),
        TypeOperatorSyntax typeOperator => TypeSyntaxReferencesName(typeOperator.Type, name),
        TypeQuerySyntax typeQuery => typeQuery.TypeArguments.Any(argument => TypeSyntaxReferencesName(argument, name)),
        TypePredicateSyntax predicate => predicate.Type is not null && TypeSyntaxReferencesName(predicate.Type, name),
        FunctionTypeSyntax function =>
            function.TypeParameters.Any(parameter => TypeParameterReferencesName(parameter, name)) ||
            function.Parameters.Any(parameter => parameter.Type is not null && TypeSyntaxReferencesName(parameter.Type, name)) ||
            (function.ReturnType is not null && TypeSyntaxReferencesName(function.ReturnType, name)),
        RestTypeSyntax rest => TypeSyntaxReferencesName(rest.Type, name),
        OptionalTypeSyntax optional => TypeSyntaxReferencesName(optional.Type, name),
        NamedTupleMemberSyntax namedTuple => TypeSyntaxReferencesName(namedTuple.Type, name),
        ImportTypeSyntax importType =>
            TypeSyntaxReferencesName(importType.Argument, name) ||
            (importType.Attributes is not null && TypeSyntaxReferencesName(importType.Attributes, name)) ||
            importType.TypeArguments.Any(argument => TypeSyntaxReferencesName(argument, name)),
        TemplateLiteralTypeSyntax template => template.Spans.Any(span => TypeSyntaxReferencesName(span.Type, name)),
        _ => false,
    };

    private static bool TypeElementReferencesName(TypeElementSyntax member, string name) => member switch
    {
        PropertySignatureSyntax property => property.Type is not null && TypeSyntaxReferencesName(property.Type, name),
        MethodSignatureSyntax method =>
            method.TypeParameters.Any(parameter => TypeParameterReferencesName(parameter, name)) ||
            method.Parameters.Any(parameter => parameter.Type is not null && TypeSyntaxReferencesName(parameter.Type, name)) ||
            (method.ReturnType is not null && TypeSyntaxReferencesName(method.ReturnType, name)),
        CallSignatureSyntax call =>
            call.TypeParameters.Any(parameter => TypeParameterReferencesName(parameter, name)) ||
            call.Parameters.Any(parameter => parameter.Type is not null && TypeSyntaxReferencesName(parameter.Type, name)) ||
            (call.ReturnType is not null && TypeSyntaxReferencesName(call.ReturnType, name)),
        ConstructSignatureSyntax construct =>
            construct.TypeParameters.Any(parameter => TypeParameterReferencesName(parameter, name)) ||
            construct.Parameters.Any(parameter => parameter.Type is not null && TypeSyntaxReferencesName(parameter.Type, name)) ||
            (construct.ReturnType is not null && TypeSyntaxReferencesName(construct.ReturnType, name)),
        IndexSignatureSyntax index =>
            TypeSyntaxReferencesName(index.KeyType, name) || TypeSyntaxReferencesName(index.ValueType, name),
        _ => false,
    };

    private static bool TypeParameterReferencesName(TypeParameterSyntax parameter, string name) =>
        (parameter.Constraint is not null && TypeSyntaxReferencesName(parameter.Constraint, name)) ||
        (parameter.Default is not null && TypeSyntaxReferencesName(parameter.Default, name));

    private static string? GetNakedTypeParameterName(TypeSyntax type)
    {
        while (type is ParenthesizedTypeSyntax parenthesized)
        {
            type = parenthesized.Type;
        }

        return type is TypeReferenceSyntax { TypeArguments.Count: 0 } reference
            ? reference.TypeName.Value
            : null;
    }
}

public sealed class ClassSymbol : TypeSymbol
{
    private readonly TypeResolver _resolver;
    private readonly ClassDeclarationSyntax _declaration;
    private List<(InterfaceDeclarationSyntax Declaration, TypeResolver Resolver, bool PrecedesClass)>? _mergedInterfaces;
    private Dictionary<string, ObjectType>? _instances;
    private ObjectType? _type;

    public ClassSymbol(
        string name,
        ClassDeclarationSyntax declaration,
        TypeResolver resolver,
        IReadOnlyList<string>? namespacePath = null)
        : base(name, declaration.Name?.Span ?? declaration.Span)
    {
        _declaration = declaration;
        _resolver = resolver;
        NamespacePath = namespacePath ?? [];
    }

    public ClassDeclarationSyntax Declaration => _declaration;

    internal IReadOnlyList<string> NamespacePath { get; }

    internal TypeResolver Resolver => _resolver;

    internal IEnumerable<InterfaceDeclarationSyntax> MergedInterfaceDeclarations =>
        _mergedInterfaces is null
            ? []
            : _mergedInterfaces.Select(static merged => merged.Declaration);

    internal IEnumerable<(InterfaceDeclarationSyntax Declaration, TypeResolver Resolver)> MergedInterfaces
    {
        get
        {
            if (_mergedInterfaces is null)
            {
                yield break;
            }

            foreach (var merged in _mergedInterfaces)
            {
                yield return (merged.Declaration, merged.Resolver);
            }
        }
    }

    internal IEnumerable<(InterfaceDeclarationSyntax Declaration, TypeResolver Resolver)> MergedInterfacesBeforeClass =>
        _mergedInterfaces is null
            ? []
            : _mergedInterfaces
                .Where(static merged => merged.PrecedesClass)
                .Select(static merged => (merged.Declaration, merged.Resolver));

    internal IEnumerable<(InterfaceDeclarationSyntax Declaration, TypeResolver Resolver)> MergedInterfacesAfterClass =>
        _mergedInterfaces is null
            ? []
            : _mergedInterfaces
                .Where(static merged => !merged.PrecedesClass)
                .Select(static merged => (merged.Declaration, merged.Resolver));

    internal void AddMergedInterface(InterfaceDeclarationSyntax declaration, TypeResolver resolver, bool precedesClass = false)
    {
        if (_mergedInterfaces is not null)
        {
            for (var i = 0; i < _mergedInterfaces.Count; i++)
            {
                if (ReferenceEquals(_mergedInterfaces[i].Declaration, declaration))
                {
                    return;
                }
            }
        }

        (_mergedInterfaces ??= []).Add((declaration, resolver, precedesClass));
        _type = null;
        _instances?.Clear();
    }

    public override TsType Type => _type ??= CreateObjectType(Name, _resolver.CreateTypeArgumentMap(_declaration.TypeParameters));

    public TsType Instantiate(IReadOnlyList<TsType> arguments)
    {
        arguments = _resolver.CompleteClassTypeArguments(this, arguments);
        if (arguments.Count == 0)
        {
            return Type;
        }

        var key = BuildInstantiationKey(arguments);
        if (_instances is not null && _instances.TryGetValue(key, out var cached))
        {
            return cached;
        }

        ObjectType? provisional = null;
        try
        {
            _ = _resolver.CreateEnvironment(
                _declaration.TypeParameters,
                arguments,
                initialEnvironment =>
                {
                    var displayName = InterfaceSymbol.FormatArguments(Name, arguments);
                    provisional = CreateObjectType(displayName, initialEnvironment);
                    (_instances ??= new Dictionary<string, ObjectType>(StringComparer.Ordinal))[key] = provisional;
                },
                this);
            return provisional!;
        }
        catch
        {
            if (provisional is not null &&
                _instances is not null &&
                _instances.TryGetValue(key, out var cachedProvisional) &&
                ReferenceEquals(cachedProvisional, provisional))
            {
                _instances.Remove(key);
            }

            throw;
        }
    }

    private ObjectType CreateObjectType(string displayName, IReadOnlyDictionary<string, TsType> environment)
    {
        ResolvedObjectMembers? resolved = null;
        ResolvedObjectMembers GetMembers()
        {
            if (resolved is not null)
            {
                return resolved;
            }

            var members = _resolver.ResolveClassMembers(_declaration, environment);
            if (members.IsProvisional)
            {
                return members;
            }

            if (_mergedInterfaces is not null)
            {
                ResolvedObjectMembers? precedingMembers = null;
                for (var i = 0; i < _mergedInterfaces.Count; i++)
                {
                    var merged = _mergedInterfaces[i];
                    if (!merged.PrecedesClass)
                    {
                        continue;
                    }

                    var additional = merged.Resolver.ResolveInterfaceMembers(merged.Declaration, environment);
                    if (additional.IsProvisional)
                    {
                        return additional;
                    }

                    precedingMembers = precedingMembers is null
                        ? additional
                        : InterfaceSymbol.MergeObjectMembers(precedingMembers, additional, merged.Resolver.PreferLibraryTypes);
                }

                if (precedingMembers is not null)
                {
                    // A class and its merged interfaces form one declared-member table. Merge
                    // those interfaces first when they precede the class so conflicting own
                    // properties keep the first declaration's type.
                    members = InterfaceSymbol.MergeObjectMembers(
                        precedingMembers,
                        members,
                        _resolver.PreferLibraryTypes,
                        preferIncomingInherited: true);
                }

                for (var i = 0; i < _mergedInterfaces.Count; i++)
                {
                    var merged = _mergedInterfaces[i];
                    if (merged.PrecedesClass)
                    {
                        continue;
                    }

                    var additional = merged.Resolver.ResolveInterfaceMembers(merged.Declaration, environment);
                    if (additional.IsProvisional)
                    {
                        return additional;
                    }

                    members = InterfaceSymbol.MergeObjectMembers(members, additional, merged.Resolver.PreferLibraryTypes);
                }
            }

            return resolved = members;
        }
        var arrayElementType = _resolver.ResolveClassArrayElementType(_declaration, environment);
        var objectType = new ObjectType(
            displayName,
            () => GetMembers().Properties,
            environment,
            arrayElementType: arrayElementType,
            isArrayDerived: arrayElementType is not null,
            callSignatureResolver: () => GetMembers().CallSignatures,
            constructSignatureResolver: () => GetMembers().ConstructSignatures,
            indexSignatureResolver: () => GetMembers().IndexSignatures);
        objectType.GenericSymbol = this;
        return objectType;
    }
}

public sealed class EnumSymbol : TypeSymbol
{
    private readonly EnumDeclarationSyntax _declaration;
    private List<EnumDeclarationSyntax>? _mergedDeclarations;
    private EnumType? _type;

    internal TsType? ExpandedMemberType { get; set; }

    public EnumSymbol(EnumDeclarationSyntax declaration)
        : base(declaration.Name.Value, declaration.Name.Span)
    {
        _declaration = declaration;
    }

    public EnumDeclarationSyntax Declaration => _declaration;

    internal IReadOnlyList<EnumDeclarationSyntax> AllDeclarations =>
        _mergedDeclarations is null
            ? [_declaration]
            : [_declaration, .. _mergedDeclarations];

    internal void AddMergedDeclaration(EnumDeclarationSyntax declaration)
    {
        if (ReferenceEquals(declaration, _declaration))
        {
            return;
        }

        if (_mergedDeclarations is not null)
        {
            for (var i = 0; i < _mergedDeclarations.Count; i++)
            {
                if (ReferenceEquals(_mergedDeclarations[i], declaration))
                {
                    return;
                }
            }
        }

        (_mergedDeclarations ??= []).Add(declaration);
        _type = null;
        ExpandedMemberType = null;
    }

    public override TsType Type => _type ??= BuildEnumType(AllDeclarations);

    private static EnumType BuildEnumType(IReadOnlyList<EnumDeclarationSyntax> declarations)
    {
        var members = new Dictionary<string, double>(StringComparer.Ordinal);
        var knownValues = new List<double>();
        var numericMemberNames = new Dictionary<double, string>();
        var hasUnknownValues = false;
        var hasStringValues = false;

        void RecordKnownNumericValue(double value, string memberName)
        {
            var alreadyKnown = false;
            for (var knownIndex = 0; knownIndex < knownValues.Count; knownIndex++)
            {
                if (Math.Abs(knownValues[knownIndex] - value) < double.Epsilon)
                {
                    alreadyKnown = true;
                    break;
                }
            }

            if (!alreadyKnown)
            {
                knownValues.Add(value);
            }

            numericMemberNames.TryAdd(value, memberName);
        }

        for (var declarationIndex = 0; declarationIndex < declarations.Count; declarationIndex++)
        {
            var declaration = declarations[declarationIndex];
            double? nextValue = 0;
            var declarationMembers = declaration.Members;
            for (var memberIndex = 0; memberIndex < declarationMembers.Count; memberIndex++)
            {
                var member = declarationMembers[memberIndex];
                var name = GetEnumMemberName(member.Name);
                if (member.Initializer is null)
                {
                    if (nextValue is { } next)
                    {
                        members[name] = next;
                        RecordKnownNumericValue(next, name);
                        nextValue = next + 1;
                    }
                    else
                    {
                        hasUnknownValues = true;
                    }

                    continue;
                }

                if (member.Initializer is LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral })
                {
                    hasStringValues = true;
                    nextValue = null;
                    continue;
                }

                if (TryEvaluateNumeric(member.Initializer, members, out var value))
                {
                    members[name] = value;
                    RecordKnownNumericValue(value, name);
                    nextValue = value + 1;
                }
                else
                {
                    hasUnknownValues = true;
                    nextValue = null;
                }
            }
        }

        return new EnumType(
            declarations[0].Name.Value,
            knownValues,
            hasUnknownValues,
            isNumeric: !hasStringValues,
            numericMemberNames: numericMemberNames.Count > 0 ? numericMemberNames : null);
    }

    private static string GetEnumMemberName(NameSyntax name)
    {
        if (name is LiteralNameSyntax { Kind: SyntaxKind.StringLiteral } literal)
        {
            var decoded = JsStringLiteralDecoder.DecodeQuoted(JsStringCodec.FromUtf16String(literal.Value));
            if (decoded.IsValid)
            {
                return decoded.Value;
            }
        }

        return name.Value;
    }

    private static bool TryEvaluateNumeric(ExpressionSyntax expression, IReadOnlyDictionary<string, double> members, out double value)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return TryEvaluateNumeric(parenthesized.Expression, members, out value);
            case LiteralExpressionSyntax literal when literal.Kind == SyntaxKind.NumericLiteralExpression && literal.Text is { } text:
                return TryParseEnumNumericLiteral(text, out value);
            case IdentifierExpressionSyntax identifier when members.TryGetValue(identifier.Value, out value):
                return true;
            case PrefixUnaryExpressionSyntax prefix when TryEvaluateNumeric(prefix.Operand, members, out var operand):
                switch (prefix.OperatorToken)
                {
                    case SyntaxKind.PlusToken:
                        value = operand;
                        return true;
                    case SyntaxKind.MinusToken:
                        value = -operand;
                        return true;
                    case SyntaxKind.TildeToken:
                        value = ~(long)operand;
                        return true;
                    default:
                        value = 0;
                        return false;
                }
            case BinaryExpressionSyntax binary when TryEvaluateNumeric(binary.Left, members, out var left) && TryEvaluateNumeric(binary.Right, members, out var right):
                switch (binary.OperatorToken)
                {
                    case SyntaxKind.PlusToken:
                        value = left + right;
                        return true;
                    case SyntaxKind.MinusToken:
                        value = left - right;
                        return true;
                    case SyntaxKind.AsteriskToken:
                        value = left * right;
                        return true;
                    case SyntaxKind.SlashToken:
                        value = left / right;
                        return true;
                    case SyntaxKind.PercentToken:
                        value = left % right;
                        return true;
                    case SyntaxKind.AsteriskAsteriskToken:
                        value = Math.Pow(left, right);
                        return true;
                    case SyntaxKind.LessThanLessThanToken:
                        value = (int)left << (int)right;
                        return true;
                    case SyntaxKind.GreaterThanGreaterThanToken:
                        value = (int)left >> (int)right;
                        return true;
                    case SyntaxKind.GreaterThanGreaterThanGreaterThanToken:
                        value = (uint)left >> (int)right;
                        return true;
                    case SyntaxKind.AmpersandToken:
                        value = (int)left & (int)right;
                        return true;
                    case SyntaxKind.BarToken:
                        value = (int)left | (int)right;
                        return true;
                    case SyntaxKind.CaretToken:
                        value = (int)left ^ (int)right;
                        return true;
                }

                break;
        }

        value = 0;
        return false;
    }

    private static bool TryParseEnumNumericLiteral(string text, out double value)
    {
        var normalized = text.Replace("_", string.Empty, StringComparison.Ordinal);
        if (normalized.Length > 2 && normalized[0] == '0' && normalized[1] is 'x' or 'X' or 'b' or 'B' or 'o' or 'O')
        {
            var radix = normalized[1] switch
            {
                'x' or 'X' => 16,
                'b' or 'B' => 2,
                _ => 8,
            };
            System.Numerics.BigInteger parsed = System.Numerics.BigInteger.Zero;
            for (var i = 2; i < normalized.Length; i++)
            {
                var digit = normalized[i] switch
                {
                    >= '0' and <= '9' => normalized[i] - '0',
                    >= 'a' and <= 'f' => normalized[i] - 'a' + 10,
                    >= 'A' and <= 'F' => normalized[i] - 'A' + 10,
                    _ => -1,
                };
                if (digit < 0 || digit >= radix)
                {
                    value = 0;
                    return false;
                }

                parsed = parsed * radix + digit;
            }

            value = (double)parsed;
            return true;
        }

        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}

internal sealed class LocalEnumMemberTypeSymbol(string name, TextSpan span, TsType type) : TypeSymbol(name, span)
{
    public override TsType Type { get; } = type;
}

public class ValueSymbol(string name, TextSpan span) : TsSymbol(name, span)
{
    private List<FunctionDeclarationSyntax>? _functionDeclarations;
    private List<EnumDeclarationSyntax>? _enumDeclarations;
    private List<ValueSymbol>? _mergedNamespaceValues;
    private List<TextSpan>? _additionalDeclarationSpans;
    private TsType? _widenedType;
    private TsType? _widenedTypeSource;

    /// <summary>Checker-owned caches and derived links, separated from declaration metadata.</summary>
    public ValueSymbolLinks Links { get; } = new();

    public TsType Type
    {
        get
        {
            var rawType = Links.ResolvedType;
            if (rawType is not (LiteralType or UnionType or ArrayType or TupleType or ObjectType))
            {
                return rawType;
            }

            if (ReferenceEquals(_widenedTypeSource, rawType))
            {
                return _widenedType!;
            }

            var widenedType = EnumLiteralWidening.WidenForValueSymbol(rawType, this);
            _widenedTypeSource = rawType;
            _widenedType = widenedType;
            return widenedType;
        }
        set
        {
            Links.ResolvedType = value;
            _widenedTypeSource = null;
            _widenedType = null;
        }
    }

    public SyntaxModifiers Modifiers { get; init; }

    public bool IsConst { get; init; }

    public SyntaxKind? DeclarationKind { get; init; }

    public bool IsFunction { get; set; }

    public VariableDeclarationSyntax? VariableDeclaration { get; init; }

    /// <summary>
    /// True for a simple parameter or catch binding with an explicit type annotation.
    /// Mirrors the explicit-annotation lookup used by assertion call-target flow in
    /// pinned typescript-go (getExplicitTypeOfSymbol).
    /// </summary>
    public bool HasExplicitTypeAnnotation { get; init; }

    public FunctionDeclarationSyntax? FunctionDeclaration { get; set; }

    public IReadOnlyList<FunctionDeclarationSyntax> FunctionDeclarations =>
        _functionDeclarations is not null
            ? _functionDeclarations
            : FunctionDeclaration is null ? [] : [FunctionDeclaration];

    internal void AddFunctionDeclaration(FunctionDeclarationSyntax declaration)
    {
        if (_functionDeclarations is null)
        {
            _functionDeclarations = [];
            if (FunctionDeclaration is not null)
            {
                _functionDeclarations.Add(FunctionDeclaration);
            }
        }

        _functionDeclarations.Add(declaration);
    }

    public ExpressionSyntax? ExportExpressionDeclaration { get; init; }

    public ClassDeclarationSyntax? ClassDeclaration { get; set; }

    public EnumDeclarationSyntax? EnumDeclaration { get; init; }

    public IReadOnlyList<EnumDeclarationSyntax> EnumDeclarations =>
        _enumDeclarations is not null
            ? _enumDeclarations
            : EnumDeclaration is null ? [] : [EnumDeclaration];

    internal void AddEnumDeclaration(EnumDeclarationSyntax declaration)
    {
        if (_enumDeclarations is null)
        {
            _enumDeclarations = [];
            if (EnumDeclaration is not null)
            {
                _enumDeclarations.Add(EnumDeclaration);
            }
        }

        if (!_enumDeclarations.Any(existing => ReferenceEquals(existing, declaration)))
        {
            _enumDeclarations.Add(declaration);
        }
    }

    public TypeSymbol? DeclarationTypeSymbol { get; set; }

    public bool IsTypeResolved
    {
        get => Links.IsTypeResolved;
        set => Links.IsTypeResolved = value;
    }

    internal Func<TsType>? DeferredTypeResolver
    {
        get => Links.DeferredTypeResolver;
        init
        {
            Links.DeferredTypeResolver = value;
            if (value is not null)
            {
                // Upstream newSymbolEx sets CheckFlagsDeferredType together with the
                // deferred symbol links used by getTypeOfSymbolWithDeferredType.
                CheckFlags |= CheckFlags.DeferredType;
            }
        }
    }

    /// <summary>
    /// A variable declared without a type annotation or initializer has an evolving any type.
    /// Top-level uses narrow from undefined; uses captured by nested functions report TS7005.
    /// </summary>
    internal bool IsEvolvingAny
    {
        get => Links.IsEvolvingAny;
        set => Links.IsEvolvingAny = value;
    }

    internal int ImplicitAnyDeclarationDepth
    {
        get => Links.ImplicitAnyDeclarationDepth;
        set => Links.ImplicitAnyDeclarationDepth = value;
    }

    internal bool ImplicitAnyDeclarationReported
    {
        get => Links.ImplicitAnyDeclarationReported;
        set => Links.ImplicitAnyDeclarationReported = value;
    }

    internal bool HasMergedNamespaces => _mergedNamespaceValues is { Count: > 0 };

    internal IReadOnlyList<ValueSymbol> MergedNamespaceValues =>
        _mergedNamespaceValues is null ? [] : _mergedNamespaceValues;

    internal IReadOnlyList<TextSpan> DeclarationSpans
    {
        get
        {
            if (_additionalDeclarationSpans is null || _additionalDeclarationSpans.Count == 0)
            {
                return [Span];
            }

            var spans = new List<TextSpan>(_additionalDeclarationSpans.Count + 1) { Span };
            spans.AddRange(_additionalDeclarationSpans);
            spans.Sort(static (left, right) => left.Start.CompareTo(right.Start));
            return spans;
        }
    }

    internal void AddDeclarationSpan(TextSpan span)
    {
        if (span == Span)
        {
            return;
        }

        _additionalDeclarationSpans ??= [];
        if (!_additionalDeclarationSpans.Contains(span))
        {
            _additionalDeclarationSpans.Add(span);
        }
    }

    internal void AddMergedValueDeclaration(ValueSymbol incoming, TextSpan? incomingSpan = null)
    {
        AddDeclarationSpan(incomingSpan ?? incoming.Span);
        foreach (var span in incoming.DeclarationSpans)
        {
            AddDeclarationSpan(span);
        }
    }

    internal void AbsorbMergedNamespacesFrom(ValueSymbol incoming)
    {
        foreach (var namespaceSymbol in incoming.MergedNamespaceValues)
        {
            AddMergedNamespaceValue(namespaceSymbol);
        }
    }

    internal void MergeFunctionDeclarationsFrom(ValueSymbol incoming)
    {
        if (!incoming.IsFunction && incoming.FunctionDeclarations.Count == 0)
        {
            return;
        }

        IsFunction = true;
        foreach (var declaration in incoming.FunctionDeclarations)
        {
            if (FunctionDeclaration is null)
            {
                FunctionDeclaration = declaration;
                continue;
            }

            if (!FunctionDeclarations.Any(existing => ReferenceEquals(existing, declaration)))
            {
                AddFunctionDeclaration(declaration);
            }
        }
    }

    internal static bool IsNamespaceValueSymbol(ValueSymbol symbol) =>
        symbol.IsTypeResolved &&
        symbol.FunctionDeclaration is null &&
        symbol.VariableDeclaration is null &&
        symbol.ClassDeclaration is null &&
        symbol.EnumDeclaration is null &&
        symbol.Type is ObjectType { Name: not null } objectType &&
        objectType.Name == symbol.Name;

    internal void AddMergedNamespaceValue(ValueSymbol namespaceSymbol)
    {
        if (ReferenceEquals(this, namespaceSymbol))
        {
            return;
        }

        _mergedNamespaceValues ??= [];
        if (!_mergedNamespaceValues.Any(existing => ReferenceEquals(existing, namespaceSymbol)))
        {
            _mergedNamespaceValues.Add(namespaceSymbol);
        }
    }

    internal TsType ApplyMergedNamespaces(TsType type)
    {
        if (_mergedNamespaceValues is null || _mergedNamespaceValues.Count == 0)
        {
            return type;
        }

        var combined = type;
        foreach (var namespaceSymbol in _mergedNamespaceValues)
        {
            var mergedType = TypeRelations.Materialize(namespaceSymbol.Type);
            if (mergedType is ModuleNamespaceType moduleNamespace)
            {
                mergedType = new ObjectType(
                    namespaceSymbol.Name,
                    () => moduleNamespace.Target.GetNamespaceRuntimeProperties());
            }

            if (mergedType is not ObjectType namespaceObject)
            {
                continue;
            }

            combined = combined switch
            {
                FunctionType function => new ObjectType(
                    namespaceObject.Name,
                    () => namespaceObject.Properties,
                    indexValueType: namespaceObject.IndexValueType,
                    constructSignatures: namespaceObject.ConstructSignatures,
                    callSignatures: [function],
                    indexSignatures: namespaceObject.IndexSignatures),
                ObjectType objectType => CombineWithObject(objectType, namespaceObject),
                IntersectionType intersection => new IntersectionType([.. intersection.Types, namespaceObject]),
                _ => new IntersectionType([combined, namespaceObject]),
            };
        }

        return combined;
    }

    private static ObjectType CombineWithObject(ObjectType left, ObjectType right) =>
        new(
            left.Name ?? right.Name,
            () =>
            {
                var properties = new List<TsProperty>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in left.Properties.Concat(right.Properties))
                {
                    if (seen.Add(property.Name))
                    {
                        properties.Add(property);
                    }
                }

                return properties;
            },
            typeArguments: left.TypeArguments ?? right.TypeArguments,
            indexValueType: left.IndexValueType ?? right.IndexValueType,
            constructSignatures: left.ConstructSignatures.Concat(right.ConstructSignatures).ToArray(),
            callSignatures: left.CallSignatures.Concat(right.CallSignatures).ToArray(),
            arrayElementType: left.ArrayElementType ?? right.ArrayElementType,
            isArrayDerived: left.IsArrayDerived || right.IsArrayDerived,
            aliasDisplayName: left.AliasDisplayName ?? right.AliasDisplayName,
            indexSignatures: left.IndexSignatures.Concat(right.IndexSignatures).ToArray())
        {
            IsClassConstructorValue = left.IsClassConstructorValue || right.IsClassConstructorValue,
        };
}
