using System.Collections;
using System.Collections.Generic;

namespace TypeScriptCS.Semantic;

// Provenance: ported from microsoft/typescript-go internal/checker/mapper.go at the
// repository's pinned commit 89d5d5b2849a0db0957065889ca58536fa6d2e4a.
// The upstream isThisTypeParameter predicate comes from internal/checker/utilities.go.
// Behaviour follows the pinned Go implementation: mapping is by reference identity,
// first matching source wins, and deferred targets are evaluated only when mapped.

/// <summary>
/// Mirrors upstream <c>TypeMapperKind</c>. The pinned Go enum only assigns distinct
/// kinds to Unknown, Simple, Array and Merged; ArrayToSingle, Deferred, Composite,
/// Function and Inference mapper classes inherit <see cref="Unknown"/> from
/// <c>TypeMapperBase.Kind</c>.
/// </summary>
public enum TypeMapperKind
{
    Unknown = 0,
    Simple = 1,
    Array = 2,
    Merged = 3,
}

/// <summary>
/// Public abstraction over the pinned <c>checker.TypeMapper</c> model.
/// </summary>
public abstract class TypeMapper
{
    /// <summary>Maps a single type, returning the original instance when unmatched.</summary>
    public abstract TsType Map(TsType type);

    /// <summary>Reports the upstream mapper kind.</summary>
    public abstract TypeMapperKind Kind { get; }

    /// <summary>
    /// True only when this mapper consists of a single mapping whose source is the
    /// checker's synthetic <c>this</c> type parameter. Composite/merged wrappers do not
    /// propagate this bit, matching <c>TypeMapperBase.MapsThisOnly</c>.
    /// </summary>
    public virtual bool MapsThisOnly => false;

    /// <summary>Identity mapper equivalent to the defaults of Go's <c>TypeMapperBase</c>.</summary>
    public static TypeMapper Unknown { get; } = UnknownTypeMapper.Instance;

    internal static bool IsThisTypeParameter(TsType? type) =>
        type is TypeParameterType parameter && ReferenceEquals(parameter.Identity, TypeResolver.ThisTypeIdentity);

    /// <summary>Mirrors <c>newTypeMapper</c>: one source becomes Simple, otherwise Array.</summary>
    public static TypeMapper Create(IReadOnlyList<TsType> sources, IReadOnlyList<TsType> targets)
    {
        ValidateSourceTargetCounts(sources, targets);
        return sources.Count == 1
            ? new SimpleTypeMapper(sources[0], targets[0])
            : new ArrayTypeMapper(sources, targets);
    }

    /// <summary>Mirrors <c>newSimpleTypeMapper</c>.</summary>
    public static TypeMapper Simple(TsType source, TsType target) => new SimpleTypeMapper(source, target);

    /// <summary>Mirrors <c>newArrayTypeMapper</c>.</summary>
    public static TypeMapper Array(IReadOnlyList<TsType> sources, IReadOnlyList<TsType> targets) =>
        new ArrayTypeMapper(sources, targets);

    /// <summary>Mirrors <c>newArrayToSingleTypeMapper</c>.</summary>
    public static TypeMapper ArrayToSingle(IReadOnlyList<TsType> sources, TsType target) =>
        new ArrayToSingleTypeMapper(sources, target);

    /// <summary>Mirrors <c>newDeferredTypeMapper</c> using explicit lazy target delegates.</summary>
    public static TypeMapper Deferred(IReadOnlyList<TsType> sources, IReadOnlyList<Func<TsType>> targets) =>
        new DeferredTypeMapper(sources, targets);

    /// <summary>Mirrors <c>newFunctionTypeMapper</c>.</summary>
    public static TypeMapper Function(Func<TsType, TsType> map) => new FunctionTypeMapper(map);

    /// <summary>Mirrors <c>newMergedTypeMapper</c>.</summary>
    public static TypeMapper Merged(TypeMapper first, TypeMapper second) => new MergedTypeMapper(first, second);

    /// <summary>Mirrors <c>newCompositeTypeMapper</c>.</summary>
    public static TypeMapper Composite(
        TypeMapper first,
        TypeMapper second,
        Func<TsType, TypeMapper, TsType>? instantiate = null) =>
        new CompositeTypeMapper(first, second, instantiate);

    /// <summary>
    /// Mirrors <c>(*Checker).combineTypeMappers</c>: a nil first mapper is skipped;
    /// otherwise the result is a Composite mapper.
    /// </summary>
    public static TypeMapper Combine(
        TypeMapper? first,
        TypeMapper second,
        Func<TsType, TypeMapper, TsType>? instantiate = null)
    {
        ArgumentNullException.ThrowIfNull(second);
        return first is null ? second : new CompositeTypeMapper(first, second, instantiate);
    }

    /// <summary>
    /// Mirrors <c>(*Checker).mapTypeWithCompositeMapper</c>. When the first mapper
    /// changes the type, the change is structurally instantiated through the second
    /// mapper; otherwise only the second mapper is applied directly.
    /// </summary>
    public static TsType MapWithComposite(
        TsType type,
        TypeMapper? first,
        TypeMapper second,
        Func<TsType, TypeMapper, TsType>? instantiate = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(second);
        if (first is null)
        {
            return second.Map(type);
        }

        var firstResult = first.Map(type);
        if (!ReferenceEquals(firstResult, type))
        {
            return (instantiate ?? InstantiateWithMapper)(firstResult, second);
        }

        return second.Map(type);
    }

    /// <summary>
    /// Mirrors <c>mergeTypeMappers</c>: a nil first mapper is skipped; otherwise
    /// returns a Merged mapper that applies first and then second.
    /// </summary>
    public static TypeMapper Merge(TypeMapper? first, TypeMapper second)
    {
        ArgumentNullException.ThrowIfNull(second);
        return first is null ? second : new MergedTypeMapper(first, second);
    }

    /// <summary>Mirrors <c>prependTypeMapping</c>.</summary>
    public static TypeMapper Prepend(TsType source, TsType target, TypeMapper? mapper)
    {
        var single = new SimpleTypeMapper(source, target);
        return mapper is null ? single : new MergedTypeMapper(single, mapper);
    }

    /// <summary>Mirrors <c>appendTypeMapping</c>.</summary>
    public static TypeMapper Append(TypeMapper? mapper, TsType source, TsType target)
    {
        var single = new SimpleTypeMapper(source, target);
        return mapper is null ? single : new MergedTypeMapper(mapper, single);
    }

    /// <summary>
    /// Mirrors <c>(*Checker).newBackreferenceMapper</c> after the caller has sliced the
    /// forward inferences starting at the relevant index. The pinned Go code maps every
    /// remaining inference type parameter to <c>c.unknownType</c> through an
    /// <c>ArrayToSingleTypeMapper</c>; pass those explicit sources here. <paramref name="target"/>
    /// defaults to <see cref="PrimitiveType.Unknown"/>.
    /// </summary>
    public static TypeMapper Backreference(IReadOnlyList<TsType> forwardTypeParameters, TsType? target = null) =>
        new ArrayToSingleTypeMapper(forwardTypeParameters, target ?? PrimitiveType.Unknown);

    /// <summary>
    /// Mirrors <c>(*Checker).newInferenceTypeMapper</c> with explicit inference sources and
    /// delegates instead of a checker-owned InferenceContext. <paramref name="fixInference"/> is
    /// invoked once per matching inference before its first result when <paramref name="fixing"/> is
    /// true; the caller performs the upstream infer-from-intra-expression-sites and cache-clear work.
    /// </summary>
    public static TypeMapper Inference(
        IReadOnlyList<TypeParameterType> typeParameters,
        Func<int, TsType> getInferredType,
        bool fixing = false,
        Action<int>? fixInference = null) =>
        new InferenceTypeMapper(typeParameters, getInferredType, fixing, fixInference);

    /// <summary>
    /// C# adaptation of <c>(*Checker).instantiateType(t, mapper)</c> for Composite mappers.
    /// A bare type parameter goes directly through <c>mapper.Map(type)</c>. For structured types,
    /// local substitution is keyed by <see cref="TypeParameterType.Identity"/> and implemented
    /// by <see cref="TypeRelations.Substitute(TsType, IReadOnlyDictionary{object, TsType})"/>.
    /// This method enumerates the mapper's source type parameters and resolves each one through
    /// the mapper only if the type being instantiated actually reaches that identity.
    /// Function mappers cannot expose a source list; pass an explicit instantiate delegate when
    /// composing one behind a Composite mapper.
    /// </summary>
    internal static TsType InstantiateWithMapper(TsType type, TypeMapper mapper)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(mapper);

        // Upstream instantiateTypeWorker maps a bare type parameter directly through
        // m.Map(t). Checking the identity mapping as a fallback preserves C# checker semantics
        // for type-parameter clones that retain their Identity but are not the mapper's canonical
        // source instance; structural substitution below already uses the same identity bridge.
        if (type is TypeParameterType or InferTypePlaceholder)
        {
            var mapped = mapper.Map(type);
            if (!ReferenceEquals(mapped, type) || !CanCreateIdentityMapping(mapper) || ContainsExactSource(mapper, type))
            {
                return mapped;
            }

            var identity = type is TypeParameterType parameter ? parameter.Identity : ((InferTypePlaceholder)type).Identity;
            var identityMapping = CreateIdentityMapping(mapper);
            return identityMapping is not null && identityMapping.ContainsKey(identity)
                ? new TypeRelations.TypeSubstituter(identityMapping).Apply(type)
                : mapped;
        }

        var mapping = CreateIdentityMapping(mapper);
        return mapping is null
            ? type
            : new TypeRelations.TypeSubstituter(mapping).Apply(type);
    }

    /// <summary>
    /// Builds the identity lookup consumed by the existing structural substituter while keeping
    /// leaf replacement and lazy target evaluation in <paramref name="mapper"/>. This preserves
    /// the checker's identity-based parameter lookup without replacing its stable relation and
    /// checker architecture.
    /// </summary>
    internal static IReadOnlyDictionary<object, TsType>? CreateIdentityMapping(TypeMapper mapper)
    {
        ArgumentNullException.ThrowIfNull(mapper);
        if (mapper is UnknownTypeMapper)
        {
            return null;
        }

        if (mapper is SimpleTypeMapper simple)
        {
            return GetIdentity(simple.Source) is null
                ? null
                : new SingleSourceMapping(simple.Source, mapper);
        }

        var sources = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        var visited = new HashSet<TypeMapper>(ReferenceEqualityComparer.Instance);
        CollectSourceTypes(mapper, sources, visited);
        return sources.Count == 0
            ? null
            : new MapperBackedMapping(sources, mapper);
    }

    private static bool CanCreateIdentityMapping(TypeMapper mapper) => mapper switch
    {
        UnknownTypeMapper or SimpleTypeMapper or ArrayTypeMapper or ArrayToSingleTypeMapper or
            DeferredTypeMapper or InferenceTypeMapper => true,
        MergedTypeMapper merged => CanCreateIdentityMapping(merged.First) && CanCreateIdentityMapping(merged.Second),
        CompositeTypeMapper composite => CanCreateIdentityMapping(composite.First) && CanCreateIdentityMapping(composite.Second),
        _ => false,
    };

    private static bool ContainsExactSource(TypeMapper mapper, TsType type) => mapper switch
    {
        SimpleTypeMapper simple => ReferenceEquals(simple.Source, type),
        ArrayTypeMapper array => ContainsReference(array.Sources, type),
        ArrayToSingleTypeMapper arrayToSingle => ContainsReference(arrayToSingle.Sources, type),
        DeferredTypeMapper deferred => ContainsReference(deferred.Sources, type),
        InferenceTypeMapper inference => inference.TypeParameters.Any(parameter => ReferenceEquals(parameter, type)),
        MergedTypeMapper merged => ContainsExactSource(merged.First, type) || ContainsExactSource(merged.Second, type),
        CompositeTypeMapper composite => ContainsExactSource(composite.First, type) || ContainsExactSource(composite.Second, type),
        _ => false,
    };

    private static bool ContainsReference(IReadOnlyList<TsType> sources, TsType type)
    {
        for (var i = 0; i < sources.Count; i++)
        {
            if (ReferenceEquals(sources[i], type))
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectSourceTypes(
        TypeMapper mapper,
        Dictionary<object, TsType> sources,
        HashSet<TypeMapper> visited)
    {
        if (!visited.Add(mapper))
        {
            return;
        }

        switch (mapper)
        {
            case UnknownTypeMapper:
                return;
            case SimpleTypeMapper simple:
                AddSource(sources, simple.Source);
                return;
            case ArrayTypeMapper array:
                AddSources(sources, array.Sources);
                return;
            case ArrayToSingleTypeMapper arrayToSingle:
                AddSources(sources, arrayToSingle.Sources);
                return;
            case DeferredTypeMapper deferred:
                AddSources(sources, deferred.Sources);
                return;
            case InferenceTypeMapper inference:
                foreach (var typeParameter in inference.TypeParameters)
                {
                    AddSource(sources, typeParameter);
                }

                return;
            case MergedTypeMapper merged:
                CollectSourceTypes(merged.First, sources, visited);
                CollectSourceTypes(merged.Second, sources, visited);
                return;
            case CompositeTypeMapper composite:
                CollectSourceTypes(composite.First, sources, visited);
                CollectSourceTypes(composite.Second, sources, visited);
                return;
            case FunctionTypeMapper:
                throw new InvalidOperationException(
                    "Cannot derive a structural instantiation for FunctionTypeMapper because its source types are opaque. " +
                    "Pass an explicit instantiate delegate when using it as the second mapper of a Composite mapper.");
            default:
                throw new InvalidOperationException(
                    $"Cannot derive a structural instantiation for mapper '{mapper.GetType().Name}'. " +
                    "Pass an explicit instantiate delegate to the Composite mapper.");
        }
    }

    private static void AddSources(Dictionary<object, TsType> sources, IReadOnlyList<TsType> candidates)
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            AddSource(sources, candidates[i]);
        }
    }

    private static void AddSource(Dictionary<object, TsType> sources, TsType source)
    {
        // TypeRelations.Substitute looks up parameters by Identity. Non-parameter sources cannot
        // occur at the leaves that upstream instantiateType passes to TypeMapper.Map.
        var identity = GetIdentity(source);
        if (identity is not null)
        {
            sources.TryAdd(identity, source);
        }
    }

    private static object? GetIdentity(TsType source) => source switch
    {
        TypeParameterType parameter => parameter.Identity,
        InferTypePlaceholder infer => infer.Identity,
        _ => null,
    };

    internal static void ValidateSourceTargetCounts(IReadOnlyList<TsType> sources, IReadOnlyList<TsType> targets)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(targets);
        if (sources.Count != targets.Count)
        {
            throw new ArgumentException(
                $"Mapper source count ({sources.Count}) must match target count ({targets.Count}).",
                nameof(targets));
        }

        for (var i = 0; i < sources.Count; i++)
        {
            ArgumentNullException.ThrowIfNull(sources[i], nameof(sources));
            ArgumentNullException.ThrowIfNull(targets[i], nameof(targets));
        }
    }

    private sealed class MapperBackedMapping(
        IReadOnlyDictionary<object, TsType> sources,
        TypeMapper mapper) : IReadOnlyDictionary<object, TsType>
    {
        public TsType this[object key] =>
            TryGetValue(key, out var value) ? value : throw new KeyNotFoundException();

        public IEnumerable<object> Keys => sources.Keys;

        public IEnumerable<TsType> Values => sources.Keys.Select(Resolve);

        public int Count => sources.Count;

        public bool ContainsKey(object key) => sources.ContainsKey(key);

        public bool TryGetValue(object key, out TsType value)
        {
            if (sources.TryGetValue(key, out var source))
            {
                // Deliberately uncached: upstream invokes a deferred target for every mapped
                // occurrence of its source during a single structural instantiation.
                value = mapper.Map(source);
                return true;
            }

            value = null!;
            return false;
        }

        public IEnumerator<KeyValuePair<object, TsType>> GetEnumerator()
        {
            foreach (var key in sources.Keys)
            {
                yield return new KeyValuePair<object, TsType>(key, Resolve(key));
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private TsType Resolve(object key) => mapper.Map(sources[key]);
    }

    /// <summary>
    /// Allocation-light identity lookup for the dominant one-parameter mapper shape used by
    /// mapped-type templates and distributive conditional branches.
    /// </summary>
    private sealed class SingleSourceMapping(TsType source, TypeMapper mapper) : IReadOnlyDictionary<object, TsType>
    {
        private readonly object _identity = GetIdentity(source) ?? throw new ArgumentException(
            "Single-source mappings require an instantiable type parameter or infer placeholder.",
            nameof(source));

        public TsType this[object key] =>
            TryGetValue(key, out var value) ? value : throw new KeyNotFoundException();

        public IEnumerable<object> Keys
        {
            get
            {
                yield return _identity;
            }
        }

        public IEnumerable<TsType> Values
        {
            get
            {
                yield return mapper.Map(source);
            }
        }

        public int Count => 1;

        public bool ContainsKey(object key) => ReferenceEquals(key, _identity);

        public bool TryGetValue(object key, out TsType value)
        {
            if (ReferenceEquals(key, _identity))
            {
                value = mapper.Map(source);
                return true;
            }

            value = null!;
            return false;
        }

        public IEnumerator<KeyValuePair<object, TsType>> GetEnumerator()
        {
            yield return new KeyValuePair<object, TsType>(_identity, mapper.Map(source));
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

/// <summary>
/// Identity mapper matching <c>TypeMapperBase</c>'s default Map/Kind/MapsThisOnly values.
/// </summary>
public sealed class UnknownTypeMapper : TypeMapper
{
    public static UnknownTypeMapper Instance { get; } = new();

    private UnknownTypeMapper()
    {
    }

    public override TsType Map(TsType type) => type;

    public override TypeMapperKind Kind => TypeMapperKind.Unknown;
}

/// <summary>Mirrors <c>SimpleTypeMapper</c> from mapper.go.</summary>
public sealed class SimpleTypeMapper : TypeMapper
{
    private readonly TsType _source;
    private readonly TsType _target;

    public SimpleTypeMapper(TsType source, TsType target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        _source = source;
        _target = target;
    }

    internal TsType Source => _source;

    public override TsType Map(TsType type) => ReferenceEquals(type, _source) ? _target : type;

    public override TypeMapperKind Kind => TypeMapperKind.Simple;

    public override bool MapsThisOnly => IsThisTypeParameter(_source);
}

/// <summary>Mirrors <c>ArrayTypeMapper</c> from mapper.go.</summary>
public sealed class ArrayTypeMapper : TypeMapper
{
    private readonly TsType[] _sources;
    private readonly TsType[] _targets;

    public ArrayTypeMapper(IReadOnlyList<TsType> sources, IReadOnlyList<TsType> targets)
    {
        ValidateSourceTargetCounts(sources, targets);
        _sources = sources.ToArray();
        _targets = targets.ToArray();
    }

    internal IReadOnlyList<TsType> Sources => _sources;

    public override TsType Map(TsType type)
    {
        for (var i = 0; i < _sources.Length; i++)
        {
            if (ReferenceEquals(type, _sources[i]))
            {
                return _targets[i];
            }
        }

        return type;
    }

    public override TypeMapperKind Kind => TypeMapperKind.Array;

    public override bool MapsThisOnly => _sources.Length == 1 && IsThisTypeParameter(_sources[0]);
}

/// <summary>Mirrors <c>ArrayToSingleTypeMapper</c> from mapper.go.</summary>
public sealed class ArrayToSingleTypeMapper : TypeMapper
{
    private readonly TsType[] _sources;
    private readonly TsType _target;

    public ArrayToSingleTypeMapper(IReadOnlyList<TsType> sources, TsType target)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(target);
        _sources = new TsType[sources.Count];
        for (var i = 0; i < _sources.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(sources[i], nameof(sources));
            _sources[i] = sources[i];
        }

        _target = target;
    }

    internal IReadOnlyList<TsType> Sources => _sources;

    public override TsType Map(TsType type)
    {
        for (var i = 0; i < _sources.Length; i++)
        {
            if (ReferenceEquals(type, _sources[i]))
            {
                return _target;
            }
        }

        return type;
    }

    public override TypeMapperKind Kind => TypeMapperKind.Unknown;

    public override bool MapsThisOnly => _sources.Length == 1 && IsThisTypeParameter(_sources[0]);
}

/// <summary>
/// Mirrors <c>DeferredTypeMapper</c> from mapper.go. Targets are explicit delegates so the
/// mapper stays self-contained and does not depend on a checker-owned inference context.
/// </summary>
public sealed class DeferredTypeMapper : TypeMapper
{
    private readonly TsType[] _sources;
    private readonly Func<TsType>[] _targets;

    public DeferredTypeMapper(IReadOnlyList<TsType> sources, IReadOnlyList<Func<TsType>> targets)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(targets);
        if (sources.Count != targets.Count)
        {
            throw new ArgumentException(
                $"Mapper source count ({sources.Count}) must match target delegate count ({targets.Count}).",
                nameof(targets));
        }

        _sources = new TsType[sources.Count];
        _targets = new Func<TsType>[targets.Count];
        for (var i = 0; i < sources.Count; i++)
        {
            ArgumentNullException.ThrowIfNull(sources[i], nameof(sources));
            ArgumentNullException.ThrowIfNull(targets[i], nameof(targets));
            _sources[i] = sources[i];
            _targets[i] = targets[i];
        }
    }

    internal IReadOnlyList<TsType> Sources => _sources;

    public override TsType Map(TsType type)
    {
        for (var i = 0; i < _sources.Length; i++)
        {
            if (ReferenceEquals(type, _sources[i]))
            {
                return _targets[i]();
            }
        }

        return type;
    }

    public override TypeMapperKind Kind => TypeMapperKind.Unknown;

    public override bool MapsThisOnly => _sources.Length == 1 && IsThisTypeParameter(_sources[0]);
}

/// <summary>Mirrors <c>FunctionTypeMapper</c> from mapper.go.</summary>
public sealed class FunctionTypeMapper : TypeMapper
{
    private readonly Func<TsType, TsType> _map;

    public FunctionTypeMapper(Func<TsType, TsType> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        _map = map;
    }

    public override TsType Map(TsType type) => _map(type);

    public override TypeMapperKind Kind => TypeMapperKind.Unknown;
}

/// <summary>Mirrors <c>MergedTypeMapper</c> from mapper.go.</summary>
public sealed class MergedTypeMapper : TypeMapper
{
    private readonly TypeMapper _first;
    private readonly TypeMapper _second;

    public MergedTypeMapper(TypeMapper first, TypeMapper second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        _first = first;
        _second = second;
    }

    internal TypeMapper First => _first;

    internal TypeMapper Second => _second;

    public override TsType Map(TsType type) => _second.Map(_first.Map(type));

    public override TypeMapperKind Kind => TypeMapperKind.Merged;
}

/// <summary>
/// Mirrors <c>CompositeTypeMapper</c> from mapper.go. The upstream mapper calls
/// <c>c.instantiateType(t1, m2)</c> after the first mapper changes a type. The optional
/// <paramref name="instantiate"/> delegate supplies that checker service explicitly; when omitted,
/// <see cref="TypeMapper.InstantiateWithMapper"/> performs the structural substitution through
/// <see cref="TypeRelations.Substitute(TsType, IReadOnlyDictionary{object, TsType})"/>.
/// </summary>
public sealed class CompositeTypeMapper : TypeMapper
{
    private readonly TypeMapper _first;
    private readonly TypeMapper _second;
    private readonly Func<TsType, TypeMapper, TsType> _instantiate;

    public CompositeTypeMapper(
        TypeMapper first,
        TypeMapper second,
        Func<TsType, TypeMapper, TsType>? instantiate = null)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        _first = first;
        _second = second;
        _instantiate = instantiate ?? InstantiateWithMapper;
    }

    internal TypeMapper First => _first;

    internal TypeMapper Second => _second;

    public override TsType Map(TsType type)
    {
        var firstResult = _first.Map(type);
        return ReferenceEquals(firstResult, type)
            ? _second.Map(type)
            : _instantiate(firstResult, _second);
    }

    public override TypeMapperKind Kind => TypeMapperKind.Unknown;
}

/// <summary>
/// Mirrors <c>InferenceTypeMapper</c> from mapper.go. Instead of reading a checker-owned
/// InferenceContext, this class accepts the type parameters explicitly and delegates result
/// lookup (and optional first-use fixing work) to callers.
/// </summary>
public sealed class InferenceTypeMapper : TypeMapper
{
    private readonly TypeParameterType[] _typeParameters;
    private readonly Func<int, TsType> _getInferredType;
    private readonly bool _fixing;
    private readonly Action<int>? _fixInference;
    private readonly bool[] _fixed;

    public InferenceTypeMapper(
        IReadOnlyList<TypeParameterType> typeParameters,
        Func<int, TsType> getInferredType,
        bool fixing = false,
        Action<int>? fixInference = null)
    {
        ArgumentNullException.ThrowIfNull(typeParameters);
        ArgumentNullException.ThrowIfNull(getInferredType);
        _typeParameters = new TypeParameterType[typeParameters.Count];
        for (var i = 0; i < _typeParameters.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(typeParameters[i], nameof(typeParameters));
            _typeParameters[i] = typeParameters[i];
        }

        _getInferredType = getInferredType;
        _fixing = fixing;
        _fixInference = fixInference;
        _fixed = new bool[_typeParameters.Length];
    }

    internal IReadOnlyList<TypeParameterType> TypeParameters => _typeParameters;

    public override TsType Map(TsType type)
    {
        for (var i = 0; i < _typeParameters.Length; i++)
        {
            if (!ReferenceEquals(type, _typeParameters[i]))
            {
                continue;
            }

            if (_fixing && !_fixed[i])
            {
                _fixInference?.Invoke(i);
                _fixed[i] = true;
            }

            return _getInferredType(i);
        }

        return type;
    }

    public override TypeMapperKind Kind => TypeMapperKind.Unknown;
}

