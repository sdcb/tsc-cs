using System.Collections.Immutable;
using System.Text.RegularExpressions;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.StringUtil;

namespace TypeScriptCS.Semantic;

/// <summary>
/// A reference to a generic type alias whose arguments are not yet fully evaluated. Keeping the
/// reference lazy lets recursive aliases such as DeepPartial materialize only when their type
/// arguments become concrete, matching the pinned evaluator's deferred instantiation behavior.
/// </summary>
internal sealed class TypeAliasReference(TypeAliasSymbol alias, IReadOnlyList<TsType> arguments) : DeferredType
{
    public TypeAliasSymbol Alias { get; } = alias;

    public IReadOnlyList<TsType> Arguments { get; } = arguments;

    public override string DisplayName => Arguments.Count == 0
        ? Alias.Name
        : $"{Alias.Name}<{string.Join(", ", Arguments.Select(static argument => argument.DisplayName))}>";

    internal override TsType Materialize()
    {
        // Route lazy alias materialization through the resolver so an in-progress instantiation
        // participates in the same active-frame/deferred-cycle tracking as direct references.
        var instantiated = Alias.Resolver.InstantiateTypeAlias(Alias, Arguments);
        if (instantiated is TypeAliasReference reference &&
            ReferenceEquals(reference.Alias, Alias) &&
            reference.Arguments.Count == Arguments.Count)
        {
            var sameArguments = true;
            for (var i = 0; i < Arguments.Count; i++)
            {
                if (!ReferenceEquals(reference.Arguments[i], Arguments[i]))
                {
                    sameArguments = false;
                    break;
                }
            }

            if (sameArguments)
            {
                return this;
            }
        }

        return instantiated;
    }

    internal override TsType Substitute(TypeRelations.TypeSubstituter substituter)
    {
        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
        // internal/checker/checker.go instantiateTypeAlias maps alias typeArguments through
        // the active mapper before reusing the alias symbol.
        var substituted = substituter.ApplyAll(Arguments);
        var changed = false;
        for (var i = 0; i < substituted.Length; i++)
        {
            changed |= !ReferenceEquals(substituted[i], Arguments[i]);
        }

        return changed ? new TypeAliasReference(Alias, substituted) : this;
    }
}

/// <summary>
/// A lazy edge back to an in-progress structural type-alias instantiation. Recursive object,
/// union, tuple, array, and function aliases such as <c>type Node&lt;T&gt; = { next: Node&lt;T&gt; } | null</c>
/// are legal in TypeScript; only computational aliases (mapped and conditional types) treat a
/// self-instantiation as excessive. The slot is filled as soon as the outer instantiation finishes
/// and materializes to that result, so recursive relations still see the real structure.
/// </summary>
internal sealed class RecursiveAliasInstantiation(string displayName) : DeferredType
{
    private TsType? _target;

    // Array wrappers have no alias display name of their own; expanding the target here
    // would recurse from ArrayType.DisplayName back through the slot. Keep the alias name
    // for that structural cycle while other targets can still expose their resolved shape.
    public override string DisplayName => _target is ArrayType ? displayName : _target?.DisplayName ?? displayName;

    public void Resolve(TsType target)
    {
        if (!ReferenceEquals(target, this))
        {
            _target = target;
        }
    }

    internal override TsType Materialize() => _target ?? this;

    internal override TsType Substitute(TypeRelations.TypeSubstituter substituter)
    {
        if (_target is null)
        {
            return this;
        }

        var substituted = substituter.Apply(_target);
        return ReferenceEquals(substituted, _target) ? this : substituted;
    }
}

internal sealed class InferTypePlaceholder(string name, TsType? constraint = null) : TsType
{
    public string Name { get; } = name;

    // Multiple `infer U` declarations in one conditional type share a symbol; their
    // explicit and inferred constraints are merged after the placeholder is created.
    public TsType? Constraint { get; internal set; } = constraint;

    public object Identity { get; } = new();

    public override string DisplayName => Name;
}

internal sealed class KeyOfType(TsType target, TypeResolver? resolver = null) : DeferredType
{
    public TsType Target { get; } = target;

    internal TypeResolver? Resolver { get; } = resolver;

    public override string DisplayName => $"keyof {Target.DisplayName}";

    internal override TsType Materialize() => TypeOperations.ResolveKeyOf(this) ?? this;

    internal override TsType Substitute(TypeRelations.TypeSubstituter substituter)
    {
        var target = substituter.Apply(Target);
        return ReferenceEquals(target, Target) ? this : new KeyOfType(target, Resolver);
    }
}

internal sealed class IndexedAccessType(
    TsType objectType,
    TsType indexType,
    bool preserveConditionalWrapperDiagnostic = false) : DeferredType
{
    public TsType ObjectType { get; } = objectType;

    public TsType IndexType { get; } = indexType;

    // Provenance: pinned typescript-go internal/checker/checker.go
    // getSimplifiedIndexedAccessType + relater.go reportErrorResults retain the normalized
    // conditional as the outer assertion diagnostic, while an ordinary parameter read reports
    // the conditional's default constraint directly. Keep that checker-origin distinction on
    // assertion-produced indexed accesses instead of changing the relation rule globally.
    internal bool PreserveConditionalWrapperDiagnostic { get; } = preserveConditionalWrapperDiagnostic;

    public override string DisplayName => $"{ObjectType.DisplayName}[{IndexType.DisplayName}]";

    internal override TsType Materialize() => TypeOperations.ResolveIndexedAccess(this) ?? this;

    internal override TsType Substitute(TypeRelations.TypeSubstituter substituter)
    {
        var objectType = substituter.Apply(ObjectType);
        var indexType = substituter.Apply(IndexType);
        return ReferenceEquals(objectType, ObjectType) && ReferenceEquals(indexType, IndexType)
            ? this
            : new IndexedAccessType(objectType, indexType, PreserveConditionalWrapperDiagnostic);
    }
}

internal sealed class ConditionalType(
    TsType checkType,
    TsType extendsType,
    TsType? trueType,
    TsType? falseType,
    object? checkParameterIdentity = null,
    Func<TsType>? trueTypeResolver = null,
    Func<TsType>? falseTypeResolver = null,
    string? displayText = null,
    string? trueDisplayText = null,
    string? falseDisplayText = null,
    TypeParameterType? checkParameter = null,
    bool preserveConditionalWrapperDiagnostic = false) : DeferredType
{
    private TsType? _trueType = trueType;
    private TsType? _falseType = falseType;
    private TsType? _defaultConstraint;
    private readonly Func<TsType>? _trueTypeResolver = trueTypeResolver;
    private readonly Func<TsType>? _falseTypeResolver = falseTypeResolver;

    public TsType CheckType { get; } = checkType;

    public TsType ExtendsType { get; } = extendsType;

    public TsType TrueType => _trueType ??= _trueTypeResolver?.Invoke() ?? PrimitiveType.Any;

    public TsType FalseType => _falseType ??= _falseTypeResolver?.Invoke() ?? PrimitiveType.Any;

    internal TsType? ResolvedTrueType => _trueType;

    internal TsType? ResolvedFalseType => _falseType;

    internal bool HasLazyTrueType => _trueType is null && _trueTypeResolver is not null;

    internal bool HasLazyFalseType => _falseType is null && _falseTypeResolver is not null;

    internal TsType GetDefaultConstraint() =>
        _defaultConstraint ??= TypeOperations.GetDefaultConditionalConstraint(this);

    public object? CheckParameterIdentity { get; } = checkParameterIdentity;

    /// <summary>
    /// Original checked type parameter retained as a reference-identity mapper source for
    /// distributive instantiation after the check type has been substituted.
    /// </summary>
    public TypeParameterType? CheckParameter { get; } = checkParameter;

    internal TypeAliasSymbol? DistributiveAlias { get; set; }

    internal IReadOnlyList<TsType>? DistributiveArguments { get; set; }

    internal int DistributiveArgumentIndex { get; set; } = -1;

    public string? DisplayText { get; } = displayText;

    public string? TrueDisplayText { get; } = trueDisplayText;

    public string? FalseDisplayText { get; } = falseDisplayText;

    public string? AliasDisplayName { get; internal set; }

    internal bool PreserveConditionalWrapperDiagnostic { get; } = preserveConditionalWrapperDiagnostic;

    public override string DisplayName => AliasDisplayName ?? DisplayText ??
        $"{CheckType.DisplayName} extends {ExtendsType.DisplayName} ? {TrueDisplayText ?? TrueType.DisplayName} : {FalseDisplayText ?? FalseType.DisplayName}";

    internal override TsType Materialize() => TypeOperations.ResolveConditional(this) ?? this;

    internal override TsType Substitute(TypeRelations.TypeSubstituter substituter)
    {
        var checkType = substituter.Apply(CheckType);
        var extendsType = substituter.Apply(ExtendsType);
        var resolvedTrueType = _trueType is null ? null : substituter.Apply(_trueType);
        var resolvedFalseType = _falseType is null ? null : substituter.Apply(_falseType);
        Func<TsType>? trueTypeResolver = _trueType is null && _trueTypeResolver is not null
            ? () => substituter.Apply(_trueTypeResolver())
            : null;
        Func<TsType>? falseTypeResolver = _falseType is null && _falseTypeResolver is not null
            ? () => substituter.Apply(_falseTypeResolver())
            : null;
        IReadOnlyList<TsType>? distributiveArguments = null;
        var distributiveArgumentsChanged = false;
        if (DistributiveAlias is not null &&
            DistributiveArguments is { Count: > 0 } originalArguments &&
            DistributiveArgumentIndex >= 0 &&
            DistributiveArgumentIndex < originalArguments.Count)
        {
            var substitutedArguments = new TsType[originalArguments.Count];
            for (var i = 0; i < substitutedArguments.Length; i++)
            {
                substitutedArguments[i] = substituter.Apply(originalArguments[i]);
                distributiveArgumentsChanged |= !ReferenceEquals(substitutedArguments[i], originalArguments[i]);
            }
            distributiveArguments = substitutedArguments;
            var distributedCheck = TypeRelations.MaterializeFresh(substitutedArguments[DistributiveArgumentIndex]);
            if (distributiveArgumentsChanged && distributedCheck is UnionType distributedUnion)
            {
                if (distributedUnion.Types.Count == 0)
                {
                    return PrimitiveType.Never;
                }

                var branches = new List<TsType>(distributedUnion.Types.Count);
                foreach (var member in distributedUnion.Types)
                {
                    var branchArguments = substitutedArguments.ToArray();
                    branchArguments[DistributiveArgumentIndex] = member;
                    branches.Add(DistributiveAlias.Instantiate(branchArguments));
                }

                return new DistributedConditionalType(branches);
            }
        }

        if (ReferenceEquals(checkType, CheckType) && ReferenceEquals(extendsType, ExtendsType) &&
            ReferenceEquals(resolvedTrueType, _trueType) && ReferenceEquals(resolvedFalseType, _falseType) &&
            trueTypeResolver is null && falseTypeResolver is null && !distributiveArgumentsChanged)
        {
            return this;
        }

        var substitutedConditional = new ConditionalType(
            checkType,
            extendsType,
            resolvedTrueType,
            resolvedFalseType,
            CheckParameterIdentity,
            trueTypeResolver,
            falseTypeResolver,
            displayText: DisplayText,
            trueDisplayText: TrueDisplayText,
            falseDisplayText: FalseDisplayText,
            checkParameter: CheckParameter,
            preserveConditionalWrapperDiagnostic: PreserveConditionalWrapperDiagnostic);
        substitutedConditional.DistributiveAlias = DistributiveAlias;
        substitutedConditional.DistributiveArguments = distributiveArguments ?? DistributiveArguments;
        substitutedConditional.DistributiveArgumentIndex = DistributiveArgumentIndex;
        substitutedConditional.AliasDisplayName = AliasDisplayName;
        return TypeOperations.ResolveConditional(substitutedConditional) ?? substitutedConditional;
    }

    internal ConditionalType WithPreservedConditionalWrapperDiagnostic()
    {
        var preserved = new ConditionalType(
            CheckType,
            ExtendsType,
            _trueType,
            _falseType,
            CheckParameterIdentity,
            _trueTypeResolver,
            _falseTypeResolver,
            DisplayText,
            TrueDisplayText,
            FalseDisplayText,
            CheckParameter,
            preserveConditionalWrapperDiagnostic: true)
        {
            DistributiveAlias = DistributiveAlias,
            DistributiveArguments = DistributiveArguments,
            DistributiveArgumentIndex = DistributiveArgumentIndex,
            AliasDisplayName = AliasDisplayName,
        };
        preserved._defaultConstraint = _defaultConstraint;
        return preserved;
    }
}

internal sealed class MappedType(
    TypeParameterType parameter,
    TsType constraint,
    TsType? nameType,
    TsType? valueType,
    bool isOptional,
    bool isReadonly,
    bool removeOptional,
    bool removeReadonly,
    TsType? homomorphicSource,
    TsType? homomorphicConstraint,
    TypeParameterType? homomorphicSourceParameter,
    string displayText,
    TypeParameterType? rebindableSourceParameter = null,
    TsType? rebindableNameType = null,
    TsType? rebindableValueType = null,
    TypeParameterType? homomorphicSourceVariable = null,
    TypeResolver? diagnosticResolver = null) : DeferredType
{
    public TypeParameterType Parameter { get; } = parameter;

    public TsType Constraint { get; } = constraint;

    public TsType? NameType { get; } = nameType;

    public TsType? ValueType { get; } = valueType;

    public bool IsOptional { get; } = isOptional;

    public bool IsReadonly { get; } = isReadonly;

    public bool RemoveOptional { get; } = removeOptional;

    public bool RemoveReadonly { get; } = removeReadonly;

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/checker.go instantiateMappedType keeps the mapped declarative type
    // variable (T in `{ [K in keyof T]: ... }`) separate from the mapper-bound source type.
    // Keeping that parameter lets each union/intersection constituent bind T before resolving
    // the template, just as the upstream mapper prepends typeVariable -> constituent.
    public TsType? HomomorphicSource { get; } = homomorphicSource;

    public TsType? HomomorphicConstraint { get; } = homomorphicConstraint;

    public TypeParameterType? HomomorphicSourceParameter { get; } = homomorphicSourceParameter;

    /// <summary>
    /// Retains a template for concrete homomorphic sources so array/tuple variable
    /// elements can be remapped by prepending a fresh source binding, matching
    /// instantiateMappedTupleType's mapper override without losing the direct template
    /// shape used by mapped-to-mapped relations.
    /// </summary>
    public TypeParameterType? RebindableSourceParameter { get; } = rebindableSourceParameter;

    public TsType? RebindableNameType { get; } = rebindableNameType;

    public TsType? RebindableValueType { get; } = rebindableValueType;

    /// <summary>
    /// The declared homomorphic source variable before concrete substitution (T in
    /// <c>{ [P in keyof T]: ... }</c>). Retaining the target variable lets tuple rest mapping
    /// observe the upstream mapper composition order when the rest element is T itself.
    /// </summary>
    public TypeParameterType? HomomorphicSourceVariable { get; } = homomorphicSourceVariable;

    internal TypeResolver? DiagnosticResolver { get; } = diagnosticResolver;

    // Provenance: pinned typescript-go internal/checker/checker.go getHomomorphicTypeVariable.
    // Distribution, array/tuple remapping, and primitive preservation apply only when the
    // keyof operand is an actual type parameter. A concrete `[K in keyof Concrete]` is an
    // ordinary mapped object over Concrete's key set.
    public bool IsHomomorphic => HomomorphicSource is not null;

    // Provenance: pinned typescript-go internal/checker/checker.go getTypeOfMappedSymbol.
    // A mapped alias whose template indexes its own instantiation must publish its members
    // lazily; resolving a member through that instantiation is the circular-property case
    // reported when the member symbol is requested.
    internal bool IsSelfIndexedRecursiveAlias { get; set; }

    private HashSet<string>? _recordedCircularProperties;

    internal bool HasRecordedCircularProperty(string propertyName) =>
        _recordedCircularProperties?.Contains(propertyName) == true;

    internal bool TryRecordCircularProperty(string propertyName) =>
        (_recordedCircularProperties ??= new HashSet<string>(StringComparer.Ordinal)).Add(propertyName);

    public string DisplayText { get; } = displayText;

    private string? _aliasDisplayName;

    public string? AliasDisplayName
    {
        get => _aliasDisplayName;
        set
        {
            _aliasDisplayName = value;
            if (_materialized is ObjectType materializedObject)
            {
                materializedObject.AliasDisplayName = value;
            }
        }
    }

    public override string DisplayName => AliasDisplayName ?? FormatDisplayName();

    private string FormatDisplayName()
    {
        var readonlyPrefix = IsReadonly ? (RemoveReadonly ? "-readonly " : "readonly ") : string.Empty;
        var optionalSuffix = IsOptional ? (RemoveOptional ? "-?" : "?") : string.Empty;
        var remap = NameType is null ? string.Empty : $" as {NameType.DisplayName}";
        var value = ValueType?.DisplayName ?? PrimitiveType.Any.DisplayName;
        return $"{{ {readonlyPrefix}[{Parameter.Name} in {Constraint.DisplayName}{remap}]{optionalSuffix}: {value}; }}";
    }

    private TsType? _materialized;

    internal override TsType Materialize()
    {
        if (_materialized is not null)
        {
            return _materialized;
        }

        var resolved = TypeOperations.ResolveMapped(this);
        if (resolved is not null)
        {
            _materialized = resolved;
            return resolved;
        }

        return this;
    }

    internal override TsType Substitute(TypeRelations.TypeSubstituter substituter)
    {
        var constraint = substituter.Apply(Constraint);
        var nameType = NameType is null ? null : substituter.Apply(NameType);
        var valueType = ValueType is null ? null : substituter.Apply(ValueType);
        var homomorphicSource = HomomorphicSource is null ? null : substituter.Apply(HomomorphicSource);
        var homomorphicConstraint = HomomorphicConstraint is null ? null : substituter.Apply(HomomorphicConstraint);
        var homomorphicSourceParameter = HomomorphicSourceParameter;
        var homomorphicSourceVariable = HomomorphicSourceVariable ?? HomomorphicSourceParameter;
        var rebindableSourceParameter = RebindableSourceParameter;
        var rebindableNameType = RebindableNameType is null ? null : substituter.Apply(RebindableNameType);
        var rebindableValueType = RebindableValueType is null ? null : substituter.Apply(RebindableValueType);

        // When a generic homomorphic mapped type is substituted with a distributable union or
        // intersection source, retain a source parameter placeholder in the template.
        // ResolveHomomorphic then binds that placeholder once per constituent, matching the
        // upstream composite type mapper in instantiateMappedType. Single concrete sources keep
        // the direct template shape so mapped-to-mapped relations see the real source type.
        if (HomomorphicSourceParameter is not null && HomomorphicSource is not null && homomorphicSource is not null)
        {
            if (HomomorphicSource is TypeParameterType && homomorphicSource is not TypeParameterType)
            {
                if (homomorphicSource is UnionType)
                {
                    var freshParameter = new TypeParameterType(
                        HomomorphicSourceParameter.Name,
                        identity: new object());
                    nameType = NameType is null
                        ? null
                        : substituter.ApplyWithOverride(NameType, HomomorphicSourceParameter.Identity, freshParameter);
                    valueType = ValueType is null
                        ? null
                        : substituter.ApplyWithOverride(ValueType, HomomorphicSourceParameter.Identity, freshParameter);
                    homomorphicSourceParameter = freshParameter;
                }
                else
                {
                    homomorphicSourceParameter = null;
                    rebindableSourceParameter = new TypeParameterType(
                        HomomorphicSourceParameter.Name,
                        identity: new object());
                    rebindableNameType = NameType is null
                        ? null
                        : substituter.ApplyWithOverride(NameType, HomomorphicSourceParameter.Identity, rebindableSourceParameter);
                    rebindableValueType = ValueType is null
                        ? null
                        : substituter.ApplyWithOverride(ValueType, HomomorphicSourceParameter.Identity, rebindableSourceParameter);
                }
            }
            else if (homomorphicSource is TypeParameterType sourceParameter)
            {
                homomorphicSourceParameter = sourceParameter;
            }
        }
        if (ReferenceEquals(constraint, Constraint) && ReferenceEquals(nameType, NameType) &&
            ReferenceEquals(valueType, ValueType) && ReferenceEquals(homomorphicSource, HomomorphicSource) &&
            ReferenceEquals(homomorphicConstraint, HomomorphicConstraint) &&
            ReferenceEquals(homomorphicSourceParameter, HomomorphicSourceParameter) &&
            ReferenceEquals(rebindableSourceParameter, RebindableSourceParameter) &&
            ReferenceEquals(rebindableNameType, RebindableNameType) &&
            ReferenceEquals(rebindableValueType, RebindableValueType) &&
            ReferenceEquals(homomorphicSourceVariable, HomomorphicSourceVariable))
        {
            return this;
        }

        var next = new MappedType(
            Parameter,
            constraint,
            nameType,
            valueType,
            IsOptional,
            IsReadonly,
            RemoveOptional,
            RemoveReadonly,
            homomorphicSource,
            homomorphicConstraint,
            homomorphicSourceParameter,
            DisplayText,
            rebindableSourceParameter,
            rebindableNameType,
            rebindableValueType,
            homomorphicSourceVariable,
            DiagnosticResolver)
        {
            AliasDisplayName = AliasDisplayName,
            IsSelfIndexedRecursiveAlias = IsSelfIndexedRecursiveAlias,
        };
        return next;
    }
}

/// <summary>
/// Symbolic result of indexing a mapped type whose concrete key set is still deferred. The
/// original key and the checker's apparent-key projection are retained separately so relations
/// can report the same two-level diagnostics as the pinned checker.
/// </summary>
internal sealed class MappedIndexedAccessType(
    MappedType mapped,
    string indexDisplay,
    string apparentIndexDisplay,
    string? reducedIndexDisplay,
    string? templateTargetDisplay,
    bool usesKeyOfFallback) : DeferredType
{
    public MappedType Mapped { get; } = mapped;

    public string IndexDisplay { get; } = indexDisplay;

    public string ApparentIndexDisplay { get; } = apparentIndexDisplay;

    public string? ReducedIndexDisplay { get; } = reducedIndexDisplay;

    public string? TemplateTargetDisplay { get; } = templateTargetDisplay;

    public bool UsesKeyOfFallback { get; } = usesKeyOfFallback;

    public override string DisplayName => $"{Mapped.DisplayName}[{IndexDisplay}]";

    public string ApparentDisplayName => $"{Mapped.DisplayName}[{ApparentIndexDisplay}]";

    public string? ReducedDisplayName => ReducedIndexDisplay is null
        ? null
        : $"{Mapped.DisplayName}[{ReducedIndexDisplay}]";

    internal override TsType Materialize() => this;

    internal override TsType Substitute(TypeRelations.TypeSubstituter substituter)
    {
        var substituted = substituter.Apply(Mapped);
        if (ReferenceEquals(substituted, Mapped) || substituted is not MappedType mappedType)
        {
            return this;
        }

        return new MappedIndexedAccessType(
            mappedType,
            IndexDisplay,
            ApparentIndexDisplay,
            ReducedIndexDisplay,
            TemplateTargetDisplay,
            UsesKeyOfFallback);
    }
}

/// <summary>
/// Lazily derives the contextual object view of an intersection constraint containing mapped
/// members. Keeping the derivation deferred lets substitutions (for example binding an outer
/// generic function parameter) rebuild the contextual properties from the current types.
/// </summary>
internal sealed class MappedIntersectionContextType(TsType source) : DeferredType
{
    public TsType Source { get; } = source;

    public override string DisplayName => Source.DisplayName;

    internal override TsType Materialize()
    {
        if (TypeOperations.TryCreateMappedIntersectionContext(Source, out var context))
        {
            return context;
        }

        return Source is DeferredType ? TypeRelations.Materialize(Source) : Source;
    }

    internal override TsType Substitute(TypeRelations.TypeSubstituter substituter)
    {
        var substituted = substituter.Apply(Source);
        return ReferenceEquals(substituted, Source) ? this : new MappedIntersectionContextType(substituted);
    }
}

internal static class TypeOperations
{
    private sealed record MappedPropertyContext(ObjectType Source, TsProperty Property, MappedType Mapped);

    [ThreadStatic]
    private static List<MappedType>? t_activeMapped;

    [ThreadStatic]
    private static List<MappedPropertyContext>? t_mappedPropertyContexts;

    [ThreadStatic]
    private static HashSet<(MappedType Mapped, string PropertyName)>? t_activeSelfIndexedMappedProperties;

    [ThreadStatic]
    private static int t_unreportedCircularMappedPropertySerial;

    public static TsType? ResolveKeyOf(KeyOfType keyOf)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go getIndexTypeEx keeps
        // NoInfer around the resolved key type (keyof NoInfer<T> -> NoInfer<keyof T>).
        if (keyOf.Target is NoInferType noInfer)
        {
            var innerKeyOf = new KeyOfType(noInfer.Inner, keyOf.Resolver);
            return NoInferType.Create(ResolveKeyOf(innerKeyOf) ?? innerKeyOf);
        }

        var target = TypeRelations.Materialize(keyOf.Target);
        if (target is ObjectType { MappedIntersectionSource: { } mappedIntersectionTarget })
        {
            target = mappedIntersectionTarget;
        }

        if (target is DeferredType or TypeParameterType or InferTypePlaceholder)
        {
            return null;
        }

        if (target is PrimitiveType { DisplayName: "unknown" or "object" })
        {
            return PrimitiveType.Never;
        }

        if (target.IsAny || target is PrimitiveType { DisplayName: "never" })
        {
            return new UnionType([PrimitiveType.String, PrimitiveType.Number, PrimitiveType.Symbol]);
        }

        if (target is ObjectType obj)
        {
            if (obj.MappedKeyOfConstraint is { } mappedKeys)
            {
                return mappedKeys;
            }

            if (ReferenceEquals(obj.Properties, ProvisionalTypeList<TsProperty>.Instance))
            {
                return null;
            }

            var keys = new List<TsType>();
            var addImplicitNumericKey = false;
            var hasNumericIndexKey = false;
            foreach (var property in obj.Properties)
            {
                if (IsNonPublicMember(property))
                {
                    continue;
                }

                keys.Add(property.IsSymbolKey ? PrimitiveType.Symbol : StringLiteral(property.Name));
            }

            foreach (var signature in obj.IndexSignatures)
            {
                keys.Add(signature.KeyType);
                hasNumericIndexKey |= signature.KeyType is PrimitiveType { DisplayName: "number" };
                if (!obj.IsMaterializedMappedType &&
                    signature.KeyType is PrimitiveType { DisplayName: "string" })
                {
                    addImplicitNumericKey = true;
                }
            }

            if (addImplicitNumericKey && !hasNumericIndexKey)
            {
                keys.Add(PrimitiveType.Number);
            }

            return keys.Count == 0 ? PrimitiveType.Never : new UnionType(keys);
        }

        if (target is ArrayType array)
        {
            if (keyOf.Resolver?.ResolveArrayKeyOf(array) is { } arrayKeys)
            {
                return arrayKeys;
            }

            return new UnionType([PrimitiveType.Number, StringLiteral("length")]);
        }

        if (target is TupleType tuple)
        {
            var keys = new List<TsType>();
            var elementTypes = tuple.ElementTypes;
            var elementType = elementTypes.Count switch
            {
                0 => PrimitiveType.Never,
                1 => elementTypes[0],
                _ => new UnionType(elementTypes),
            };
            var apparentArray = new ArrayType(elementType, tuple.IsReadonly);
            if (keyOf.Resolver?.ResolveArrayKeyOf(apparentArray) is { } apparentKeys)
            {
                if (apparentKeys is UnionType apparentUnion)
                {
                    keys.AddRange(apparentUnion.Types);
                }
                else
                {
                    keys.Add(apparentKeys);
                }
            }
            else
            {
                keys.Add(StringLiteral("length"));
            }

            // Provenance: pinned typescript-go internal/checker/checker.go
            // forEachMappedTypePropertyKeyTypeAndIndexSignatureKeyType and
            // getLiteralTypeFromProperties observe a tuple's apparent Array members in addition
            // to fixed numeric slots. Elements in the variable/rest tail have no fixed key.
            for (var i = 0; i < tuple.ElementTypes.Count; i++)
            {
                if (tuple.IsRestElement(i))
                {
                    break;
                }

                keys.Add(StringLiteral(i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            keys.Add(PrimitiveType.Number);
            return new UnionType(keys);
        }

        if (target is UnionType union)
        {
            if (union.Types.Count == 0)
            {
                return PrimitiveType.Never;
            }

            var memberKeys = new List<TsType>(union.Types.Count);
            foreach (var member in union.Types)
            {
                var memberKeyOf = ResolveKeyOf(new KeyOfType(member, keyOf.Resolver));
                if (memberKeyOf is null)
                {
                    return null;
                }

                memberKeys.Add(memberKeyOf);
            }

            // Provenance: pinned typescript-go internal/checker/checker.go getIndexTypeEx.
            // `keyof (A | B)` is the intersection of the members' key types. Primitive
            // literal unions all resolve to the same apparent-string key set, so keep the
            // first instance instead of needlessly rebuilding an intersection.
            if (memberKeys.All(memberKeysOfMember => KeySetsEquivalent(memberKeysOfMember, memberKeys[0])))
            {
                return memberKeys[0];
            }

            IReadOnlyList<TsType>? sharedNames = null;
            foreach (var memberKeyOf in memberKeys)
            {
                var names = KeyNames(memberKeyOf).ToHashSet(StringComparer.Ordinal);
                if (sharedNames is null)
                {
                    sharedNames = names.Select(name => (TsType)StringLiteral(name)).ToArray();
                }
                else
                {
                    sharedNames = sharedNames.Where(name => name is LiteralType literal && names.Contains(Unquote(literal.Value))).ToArray();
                }
            }

            if (sharedNames is { Count: > 0 })
            {
                return new UnionType(sharedNames);
            }

            if (memberKeys.All(IsLiteralOnlyKeySet))
            {
                return PrimitiveType.Never;
            }

            return IntersectionType.CreateNormalized(memberKeys);
        }

        if (target is IntersectionType intersection)
        {
            var keys = new List<TsType>();
            foreach (var member in intersection.Types)
            {
                if (ResolveKeyOf(new KeyOfType(member, keyOf.Resolver)) is not { } memberKeys)
                {
                    return null;
                }

                keys.AddRange(memberKeys is UnionType u ? u.Types : [memberKeys]);
            }

            return keys.Count == 0 ? PrimitiveType.Never : new UnionType(keys);
        }

        if (target is LiteralType literal)
        {
            return ResolveKeyOf(new KeyOfType(literal.BaseType, keyOf.Resolver));
        }

        if (target is TemplateLiteralType)
        {
            return ResolveKeyOf(new KeyOfType(PrimitiveType.String, keyOf.Resolver));
        }

        if (target is PrimitiveType { DisplayName: "string" })
        {
            return new UnionType([PrimitiveType.Number, StringLiteral("length")]);
        }

        if (target is PrimitiveType { DisplayName: "number" or "boolean" or "symbol" or "bigint" })
        {
            return StringLiteral("toString");
        }

        return null;
    }

    private static bool KeySetsEquivalent(TsType left, TsType right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is UnionType leftUnion && right is UnionType rightUnion)
        {
            return leftUnion.Types.Count == rightUnion.Types.Count &&
                leftUnion.Types.All(leftMember => rightUnion.Types.Any(rightMember => KeyTypesEquivalent(leftMember, rightMember)));
        }

        return KeyTypesEquivalent(left, right);
    }

    private static bool KeyTypesEquivalent(TsType left, TsType right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        return (left, right) switch
        {
            (PrimitiveType leftPrimitive, PrimitiveType rightPrimitive) =>
                leftPrimitive.DisplayName == rightPrimitive.DisplayName,
            (LiteralType leftLiteral, LiteralType rightLiteral) =>
                leftLiteral.Value == rightLiteral.Value &&
                leftLiteral.BaseType.DisplayName == rightLiteral.BaseType.DisplayName,
            _ => false,
        };
    }

    private static bool IsLiteralOnlyKeySet(TsType type) => type switch
    {
        LiteralType => true,
        UnionType union => union.Types.All(static member => member is LiteralType),
        _ => false,
    };

    internal static TsType? SimplifyIndexedAccessOverGenericMappedType(TsType rawObjectType, TsType indexType)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // substituteIndexedMappedType / getSimplifiedIndexedAccessType. For a generic mapped
        // object without a renaming as-clause, `{ [P in K]: E }[X]` simplifies to E with
        // P -> X even when X is itself deferred (for example keyof T). Return only unresolved
        // conditional templates so unrelated generic mapped indexed accesses retain their
        // existing relation behavior.
        var obj = TypeRelations.Materialize(rawObjectType);
        if (obj is not MappedType mapped ||
            mapped.NameType is not null && !IsMappedParameter(mapped.NameType, mapped.Parameter))
        {
            return null;
        }

        var valueType = mapped.ValueType ?? PrimitiveType.Any;
        var substituted = TypeRelations.Substitute(
            valueType,
            TypeMapper.Simple(mapped.Parameter, indexType));
        var simplified = Checker.MaterializeNestedDeferredTypes(substituted);
        if (simplified is not ConditionalType conditional)
        {
            return null;
        }

        var checkType = TypeRelations.Materialize(conditional.CheckType);
        return checkType is TypeParameterType or InferTypePlaceholder or KeyOfType or IndexedAccessType ||
            IsStructuredConditionalCheckDeferred(checkType)
                ? simplified
                : null;
    }

    public static TsType? ResolveIndexedAccess(IndexedAccessType access)
    {
        var obj = TypeRelations.Materialize(access.ObjectType);
        if (obj is ObjectType { MappedIntersectionSource: { } mappedIntersectionObject })
        {
            obj = mappedIntersectionObject;
        }

        var index = TypeRelations.Materialize(access.IndexType);
        if (index is DeferredType || ContainsUnresolved(index))
        {
            return null;
        }

        // Projecting a known property name (for example Eq<A>['equals']) is valid even
        // while A is still an unresolved type parameter; only the resulting property type
        // needs to remain lazy until A is substituted.
        if (obj is not DeferredType && obj is ObjectType knownObject && TryGetLiteralKey(index, out var knownKeyName))
        {
            var knownProperty = knownObject.GetProperty(knownKeyName);
            if (knownProperty is not null)
            {
                return knownProperty.IsOptional
                    ? new UnionType([knownProperty.Type, PrimitiveType.Undefined])
                    : knownProperty.Type;
            }
        }

        if (obj is IntersectionType precheckedIntersection)
        {
            var results = new List<TsType>();
            foreach (var member in precheckedIntersection.Types)
            {
                if (!IndexedAccessTargetProvidesKey(member, index, 0))
                {
                    continue;
                }

                var resolved = ResolveIndexedAccess(new IndexedAccessType(member, index));
                if (resolved is not null)
                {
                    results.Add(TypeRelations.Materialize(resolved));
                }
            }

            if (results.Count > 0)
            {
                if (results.Any(static item => item.IsAny))
                {
                    return PrimitiveType.Any;
                }

                return results.Count == 1 ? results[0] : new IntersectionType(results);
            }
        }

        // Projecting an array or tuple element does not require resolving every member of
        // that element first; concrete DOM types can contain recursive polymorphic `this`
        // members that otherwise leave `T[] [number]` deferred and eventually widen to any.
        if (obj is DeferredType ||
            obj is not ArrayType and not TupleType && ContainsUnresolved(obj))
        {
            return null;
        }

        if (obj.IsAny || obj is ErrorType)
        {
            return PrimitiveType.Any;
        }

        if (index is UnionType indexUnion)
        {
            var results = new List<TsType>();
            foreach (var item in indexUnion.Types)
            {
                var resolved = ResolveIndexedAccess(new IndexedAccessType(obj, item));
                if (resolved is null)
                {
                    return null;
                }

                results.Add(resolved);
            }

            return new UnionType(results);
        }

        if (obj is UnionType objectUnion)
        {
            var results = new List<TsType>();
            foreach (var item in objectUnion.Types)
            {
                var resolved = ResolveIndexedAccess(new IndexedAccessType(item, index));
                if (resolved is null)
                {
                    return null;
                }

                results.Add(resolved);
            }

            return new UnionType(results);
        }

        if (obj is IntersectionType objectIntersection)
        {
            var results = new List<TsType>();
            foreach (var member in objectIntersection.Types)
            {
                if (!IndexedAccessTargetProvidesKey(member, index, 0))
                {
                    continue;
                }

                var resolved = ResolveIndexedAccess(new IndexedAccessType(member, index));
                if (resolved is not null)
                {
                    results.Add(TypeRelations.Materialize(resolved));
                }
            }

            if (results.Count == 0)
            {
                return null;
            }

            if (results.Any(static item => item.IsAny))
            {
                return PrimitiveType.Any;
            }

            return results.Count == 1 ? results[0] : new IntersectionType(results);
        }

        if (index is PrimitiveType { DisplayName: "never" })
        {
            return PrimitiveType.Never;
        }

        if (obj is ObjectType objType)
        {
            if (TryGetLiteralKey(index, out var keyName))
            {
                var property = objType.GetProperty(keyName);
                if (property is not null)
                {
                    return property.IsOptional ? new UnionType([property.Type, PrimitiveType.Undefined]) : property.Type;
                }
            }

            if (index is LiteralType literal)
            {
                return objType.GetIndexValueType(literal.BaseType) ?? PrimitiveType.Undefined;
            }

            if (index is PrimitiveType primitive && primitive.DisplayName is "string" or "number" or "symbol")
            {
                return objType.GetIndexValueType(primitive) ?? PrimitiveType.Undefined;
            }

            return objType.GetIndexValueType(index);
        }

        if (obj is ArrayType array)
        {
            if (TryGetLiteralKey(index, out var keyName) && keyName == "length")
            {
                return PrimitiveType.Number;
            }

            if (index is PrimitiveType { DisplayName: "number" or "string" } || index is LiteralType { BaseType.DisplayName: "number" })
            {
                return array.ElementType;
            }

            return null;
        }

        if (obj is TupleType tuple)
        {
            if (TryGetLiteralKey(index, out var keyName))
            {
                if (keyName == "length")
                {
                    return PrimitiveType.Number;
                }

                if (index is LiteralType { BaseType.DisplayName: "number" } &&
                    System.Numerics.BigInteger.TryParse(
                        keyName,
                        System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var largePosition) &&
                    largePosition >= 0 &&
                    largePosition >= tuple.ElementTypes.Count)
                {
                    var largeRestIndex = FindTupleRestIndex(tuple);
                    return largeRestIndex >= 0
                        ? ProjectTupleRestElement(tuple.ElementTypes[largeRestIndex])
                        : PrimitiveType.Undefined;
                }

                if (int.TryParse(
                        keyName,
                        System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var position) &&
                    position >= 0 &&
                    position.ToString(System.Globalization.CultureInfo.InvariantCulture) == keyName)
                {
                    if (position < tuple.ElementTypes.Count)
                    {
                        var element = tuple.ElementTypes[position];
                        return tuple.IsRestElement(position)
                            ? ProjectTupleRestElement(element)
                            : element;
                    }

                    var restIndex = FindTupleRestIndex(tuple);
                    if (restIndex >= 0)
                    {
                        return ProjectTupleRestElement(tuple.ElementTypes[restIndex]);
                    }

                    return PrimitiveType.Undefined;
                }
            }

            if (index is PrimitiveType { DisplayName: "number" } ||
                index is LiteralType { BaseType.DisplayName: "number" })
            {
                var elements = new List<TsType>(tuple.ElementTypes.Count + 1);
                for (var i = 0; i < tuple.ElementTypes.Count; i++)
                {
                    var element = tuple.ElementTypes[i];
                    elements.Add(tuple.IsRestElement(i)
                        ? ProjectTupleRestElement(element)
                        : element);
                    if (tuple.IsOptionalElement(i))
                    {
                        elements.Add(PrimitiveType.Undefined);
                    }
                }

                return elements.Count switch
                {
                    // Provenance: pinned typescript-go checker getIndexedAccessTypeOrUndefined
                    // maps `[][number]` to never (the union of an empty tuple's elements).
                    0 => PrimitiveType.Never,
                    1 => elements[0],
                    _ => new UnionType(elements),
                };
            }

            return null;
        }

        if (obj is PrimitiveType { DisplayName: "string" })
        {
            if (TryGetLiteralKey(index, out var keyName) && keyName == "length")
            {
                return PrimitiveType.Number;
            }

            return index is LiteralType { BaseType.DisplayName: "number" } || index is PrimitiveType { DisplayName: "number" }
                ? PrimitiveType.String
                : null;
        }

        return null;
    }

    private static bool IndexedAccessTargetProvidesKey(TsType rawTarget, TsType rawIndex, int depth)
    {
        if (depth > 16 || !TryGetLiteralKey(rawIndex, out var keyName))
        {
            return true;
        }

        var target = TypeRelations.Materialize(rawTarget);
        if (target is DeferredType or TypeParameterType or InferTypePlaceholder)
        {
            return true;
        }

        switch (target)
        {
            case ObjectType obj:
                return obj.GetProperty(keyName) is not null ||
                    obj.GetIndexValueType(PrimitiveType.String) is not null ||
                    int.TryParse(keyName, out _) && obj.GetIndexValueType(PrimitiveType.Number) is not null;
            case UnionType union:
                return union.Types.All(member => IndexedAccessTargetProvidesKey(member, rawIndex, depth + 1));
            case IntersectionType intersection:
                return intersection.Types.Any(member => IndexedAccessTargetProvidesKey(member, rawIndex, depth + 1));
            case ArrayType:
                return keyName == "length" || int.TryParse(keyName, out _);
            case TupleType tuple:
                return keyName == "length" ||
                    int.TryParse(keyName, out var position) && position >= 0 && position < tuple.ElementTypes.Count;
            default:
                return true;
        }
    }

    internal static TsType MaterializeInferenceOperand(TsType rawType)
    {
        if (rawType is not IntersectionType intersection)
        {
            return TypeRelations.MaterializeFresh(rawType);
        }

        return MaterializeInferenceIntersection(intersection, new HashSet<TsType>(ReferenceEqualityComparer.Instance), 0);
    }

    private static TsType MaterializeInferenceIntersection(
        TsType rawType,
        HashSet<TsType> active,
        int depth)
    {
        if (depth > 16)
        {
            return rawType;
        }

        var type = TypeRelations.MaterializeFresh(rawType);
        if (type is not IntersectionType intersection || !active.Add(intersection))
        {
            return type;
        }

        try
        {
            var members = new TsType[intersection.Types.Count];
            var changed = false;
            for (var i = 0; i < members.Length; i++)
            {
                members[i] = MaterializeInferenceIntersection(intersection.Types[i], active, depth + 1);
                changed |= !ReferenceEquals(members[i], intersection.Types[i]);
            }

            return changed ? IntersectionType.CreateNormalized(members) : intersection;
        }
        finally
        {
            active.Remove(intersection);
        }
    }

    public static TsType? ResolveConditional(ConditionalType conditional)
    {
        var checkType = TypeRelations.Materialize(conditional.CheckType);
        var extendsType = TypeRelations.Materialize(conditional.ExtendsType);
        // Provenance: pinned typescript-go internal/checker/checker.go getConditionalType /
        // isDeferredType. An `any` or `unknown` check only needs the extends operand's top-level
        // generic shape. A concrete object/intersection that contains polymorphic `this` members
        // (for example DOM element interfaces) is already instantiated and must not be deferred
        // merely because ContainsUnresolved walks its members.
        var extendsTypeUnresolved = checkType is PrimitiveType { DisplayName: "any" or "unknown" }
            ? IsGenericConditionalExtendsOperand(extendsType)
            : IsGenericConditionalOperand(extendsType);
        var checkTypeStructurallyUnresolved = IsStructuredConditionalCheckDeferred(checkType);
        // EvaluateConditionalBranch defers naked type parameters and symbolic unions, but
        // reading conditional.TrueType/FalseType forces their lazy resolvers with the
        // un-narrowed environment. Reject those operands first so the diagnostic-only
        // narrowing pass is not undone by a speculative branch instantiation. An intersection
        // narrowed from a type parameter against an unresolved extends type (which currently
        // surfaces as any for intrinsic string operations) must stay deferred as well.
        if ((checkType is DeferredType && checkType is not TemplateLiteralType) ||
            (extendsType is DeferredType && extendsType is not TemplateLiteralType) ||
            extendsTypeUnresolved ||
            checkTypeStructurallyUnresolved ||
            checkType is TypeParameterType or InferTypePlaceholder ||
            checkType is UnionType checkUnion &&
            checkUnion.Types.Any(static member =>
                member is TypeParameterType or InferTypePlaceholder or DeferredType) ||
            checkType is IntersectionType checkIntersection &&
            extendsType is PrimitiveType { IsAny: true } &&
            checkIntersection.Types.Any(static member =>
                member is TypeParameterType or InferTypePlaceholder))
        {
            return null;
        }

        if (conditional.CheckParameterIdentity is not null && checkType is UnionType distributed)
        {
            if (distributed.Types.Count == 0)
            {
                return PrimitiveType.Never;
            }

            // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
            // internal/checker/checker.go getConditionalTypeInstantiation prepends
            // checkType -> member to newMapper for each distributed union constituent.
            var checkParameter = conditional.CheckParameter;
            var results = new List<TsType>();
            foreach (var member in distributed.Types)
            {
                var branchMapper = checkParameter is not null &&
                    ReferenceEquals(checkParameter.Identity, conditional.CheckParameterIdentity)
                    ? TypeMapper.Simple(checkParameter, member)
                    : null;
                var identityMapping = branchMapper is null
                    ? new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance)
                    {
                        [conditional.CheckParameterIdentity] = member,
                    }
                    : null;
                var substitutedExtends = branchMapper is not null
                    ? TypeRelations.Substitute(extendsType, branchMapper)
                    : TypeRelations.Substitute(extendsType, identityMapping!);
                var substitutedTrue = branchMapper is not null
                    ? TypeRelations.Substitute(conditional.TrueType, branchMapper)
                    : TypeRelations.Substitute(conditional.TrueType, identityMapping!);
                var substitutedFalse = branchMapper is not null
                    ? TypeRelations.Substitute(conditional.FalseType, branchMapper)
                    : TypeRelations.Substitute(conditional.FalseType, identityMapping!);
                var result = EvaluateConditionalBranch(
                    member,
                    substitutedExtends,
                    substitutedTrue,
                    substitutedFalse);
                if (result is null)
                {
                    return null;
                }

                results.Add(result);
            }

            return new UnionType(results);
        }

        if (conditional.CheckParameterIdentity is not null && checkType is PrimitiveType { DisplayName: "never" })
        {
            return PrimitiveType.Never;
        }

        return EvaluateConditionalBranch(
            checkType,
            extendsType,
            conditional.TrueType,
            conditional.FalseType);
    }

    private static readonly HashSet<object> s_conditionalCheckBoundTypeParameters =
        new(ReferenceEqualityComparer.Instance) { TypeResolver.ThisTypeIdentity };

    private static bool IsStructuredConditionalCheckDeferred(TsType type)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go isDeferredType.
        // A tuple/object/array/intersection check type remains deferred while its structure
        // still contains a free type parameter. Polymorphic `this` is an enclosing receiver,
        // not a free parameter for this decision, so reuse the bounded unresolved walk with
        // only that identity bound.
        if (type is not (ArrayType or TupleType or ObjectType or IntersectionType or UnionType or
            FunctionType or ConstructorType or TemplateLiteralType or NoInferType))
        {
            return false;
        }

        var cached = type.ConditionalCheckUnresolvedCache;
        if (cached != 0)
        {
            return cached == 2;
        }

        var path = t_containsUnresolvedPath ??= new List<TsType>(32);
        var baseIndex = path.Count;
        var outerSawProvisional = t_containsUnresolvedSawProvisional;
        var outerHitDepthLimit = t_containsUnresolvedHitDepthLimit;
        t_containsUnresolvedSawProvisional = false;
        t_containsUnresolvedHitDepthLimit = false;
        bool result;
        bool sawProvisional;
        bool hitDepthLimit;
        try
        {
            result = ContainsUnresolved(
                type,
                path,
                baseIndex,
                s_conditionalCheckBoundTypeParameters,
                depth: 0,
                includeDeferredOperands: true);
            sawProvisional = t_containsUnresolvedSawProvisional;
            hitDepthLimit = t_containsUnresolvedHitDepthLimit;
        }
        finally
        {
            t_containsUnresolvedSawProvisional = outerSawProvisional;
            t_containsUnresolvedHitDepthLimit = outerHitDepthLimit;
            if (path.Count > baseIndex)
            {
                path.RemoveRange(baseIndex, path.Count - baseIndex);
            }
        }

        if (!sawProvisional && !hitDepthLimit)
        {
            type.ConditionalCheckUnresolvedCache = result ? (sbyte)2 : (sbyte)1;
        }

        return result;
    }

    internal static TsType GetDefaultConditionalConstraint(ConditionalType conditional)
    {
        var trueType = conditional.TrueType;
        if (TryGetImpliedTrueBranchConstraint(conditional.CheckType, conditional.ExtendsType) is { } narrowed)
        {
            var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance)
            {
                [narrowed.Identity] = narrowed,
            };
            trueType = TypeRelations.Substitute(trueType, mapping);
        }

        var trueConstraint = TypeRelations.Materialize(trueType);
        var falseConstraint = TypeRelations.Materialize(conditional.FalseType);
        // Provenance: pinned typescript-go internal/checker/checker.go
        // getDefaultConstraintOfConditionalType elides an any branch instead of letting the
        // conditional's constraint become viral any.
        if (trueConstraint.IsAny)
        {
            return falseConstraint;
        }

        if (falseConstraint.IsAny)
        {
            return trueConstraint;
        }

        return new UnionType([trueConstraint, falseConstraint]);
    }

    private static TypeParameterType? TryGetImpliedTrueBranchConstraint(TsType rawCheckType, TsType rawExtendsType)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go getImpliedConstraint /
        // getSubstitutionType. Unwrap matching unary tuple checks so the true branch narrows
        // the checked type parameter to the extends element while preserving its identity.
        // Optional tuples do not narrow, while a rest tuple unwraps an array carrier on both
        // sides (for example [...T[]] extends [...string[]] implies T extends string).
        var checkType = TypeRelations.Materialize(rawCheckType);
        var extendsType = TypeRelations.Materialize(rawExtendsType);
        while (checkType is TupleType { ElementTypes.Count: 1 } checkTuple &&
               extendsType is TupleType { ElementTypes.Count: 1 } extendsTuple &&
               !checkTuple.IsOptionalElement(0) &&
               !extendsTuple.IsOptionalElement(0) &&
               checkTuple.IsRestElement(0) == extendsTuple.IsRestElement(0))
        {
            var nextCheck = TypeRelations.Materialize(checkTuple.ElementTypes[0]);
            var nextExtends = TypeRelations.Materialize(extendsTuple.ElementTypes[0]);
            if (checkTuple.IsRestElement(0) &&
                nextCheck is ArrayType checkArray &&
                nextExtends is ArrayType extendsArray)
            {
                nextCheck = TypeRelations.Materialize(checkArray.ElementType);
                nextExtends = TypeRelations.Materialize(extendsArray.ElementType);
            }

            checkType = nextCheck;
            extendsType = nextExtends;
        }

        if (checkType is not TypeParameterType parameter ||
            TypeMapper.IsThisTypeParameter(parameter) ||
            ReferenceEquals(extendsType, parameter) ||
            extendsType is PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" })
        {
            return null;
        }

        return parameter.Narrow(extendsType);
    }

    private static bool IsGenericConditionalExtendsOperand(TsType type)
    {
        switch (type)
        {
            case TemplateLiteralType templateLiteral:
                return ContainsUnresolved(templateLiteral);
            case TypeParameterType:
            case InferTypePlaceholder:
            case DeferredType:
                return true;
            case NoInferType noInfer:
                return IsGenericConditionalExtendsOperand(noInfer.Inner);
            case UnionType union:
                return union.Types.Any(IsGenericConditionalExtendsOperand);
            case IntersectionType intersection:
                return intersection.Types.Any(IsGenericConditionalExtendsOperand);
            default:
                return false;
        }
    }

    private static bool IsGenericConditionalOperand(TsType type)
    {
        switch (type)
        {
            case TemplateLiteralType templateLiteral:
                return ContainsUnresolved(templateLiteral);
            case TypeParameterType:
            case InferTypePlaceholder:
            case DeferredType:
                return true;
        }

        return IsStructuredConditionalCheckDeferred(type);
    }

    private static TsType? EvaluateConditionalBranch(
        TsType checkType,
        TsType extendsType,
        TsType trueType,
        TsType falseType)
    {
        // A concrete object type may contain self-referential members (for example `this` in
        // a fluent interface) while still having enough structure to decide this conditional.
        // Only defer when the check type itself is still a naked type parameter or contains
        // one at the top level in a union.
        if (checkType is TypeParameterType or InferTypePlaceholder or DeferredType ||
            checkType is UnionType checkUnion && checkUnion.Types.Any(static member =>
                member is TypeParameterType or InferTypePlaceholder or DeferredType))
        {
            return null;
        }

        if (checkType is PrimitiveType { IsAny: true })
        {
            if (extendsType is PrimitiveType { DisplayName: "any" or "unknown" })
            {
                return TypeRelations.Materialize(trueType);
            }

            return new UnionType([TypeRelations.Materialize(trueType), TypeRelations.Materialize(falseType)]);
        }

        var bindings = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        var inferSources = new Dictionary<object, InferTypePlaceholder>(ReferenceEqualityComparer.Instance);
        var inferred = InferFromPattern(checkType, extendsType, bindings, inferSources);
        if (inferred)
        {
            // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
            // internal/checker/checker.go getConditionalType composes the inference mapper
            // with the conditional mapper before instantiating inferred branches.
            var inferenceMapper = CreateInferenceMapper(inferSources, bindings);
            var substitutedExtends = TypeRelations.Substitute(extendsType, inferenceMapper);
            if (TypeRelations.IsAssignableTo(checkType, substitutedExtends))
            {
                return TypeRelations.Materialize(TypeRelations.Substitute(trueType, inferenceMapper));
            }
        }

        if (TypeRelations.IsAssignableTo(checkType, extendsType))
        {
            return TypeRelations.Materialize(trueType);
        }

        return TypeRelations.Materialize(falseType);
    }

    public static TsType? ResolveMapped(MappedType mapped)
    {
        var active = t_activeMapped ??= [];
        if (active.Any(item => ReferenceEquals(item, mapped)))
        {
            return HandleMappedMaterializationCycle();
        }

        active.Add(mapped);
        try
        {
            return ResolveMappedCore(mapped);
        }
        finally
        {
            active.RemoveAt(active.Count - 1);
        }
    }

    private static TsType? ResolveMappedCore(MappedType mapped)
    {
        if (mapped.IsSelfIndexedRecursiveAlias)
        {
            return ResolveSelfIndexedMappedObject(mapped);
        }

        if (mapped.IsHomomorphic)
        {
            var homomorphicSource = mapped.HomomorphicSource ??
                (mapped.Constraint as KeyOfType)?.Target;
            if (homomorphicSource is null)
            {
                return mapped;
            }

            var source = TypeRelations.Materialize(homomorphicSource);
            if (NeedsDeferredHomomorphicSource(source))
            {
                return null;
            }

            return ResolveHomomorphic(mapped, source);
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // getConstraintTypeFromMappedType resolves nested infer conditionals before key
        // iteration; normalize the rebuilt intersection as well so union distributions collapse.
        var resolvedConstraint = Checker.MaterializeNestedDeferredTypes(mapped.Constraint);
        if (resolvedConstraint is IntersectionType materializedIntersection)
        {
            resolvedConstraint = IntersectionType.CreateNormalized(materializedIntersection.Types);
        }
        if (resolvedConstraint is TypeParameterType mappedConstraintParameter)
        {
            return ResolveUnresolvedMapped(mapped, mappedConstraintParameter);
        }

        if (resolvedConstraint is DeferredType || ContainsUnresolved(resolvedConstraint))
        {
            return null;
        }

        var keyTypes = resolvedConstraint is UnionType union ? union.Types.ToArray() : [resolvedConstraint];
        return ResolveMappedObjectMembers(
            mapped,
            keyTypes,
            mapped.NameType is null ? resolvedConstraint : null,
            useProjectedSource: true);
    }

    private static ObjectType ResolveSelfIndexedMappedObject(MappedType mapped)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // resolveMappedTypeMembers publishes the member table before resolving templates, and
        // getTypeOfMappedSymbol resolves each member lazily. Keep that ordering for a mapped
        // alias whose template indexes itself, so only a requested property enters its
        // own template and observes the circular mapped-property resolution.
        var source = mapped.HomomorphicSource is not null
            ? TypeRelations.Materialize(mapped.HomomorphicSource)
            : mapped.Constraint is KeyOfType keyOf
                ? TypeRelations.Materialize(keyOf.Target)
                : null;
        var keyOfConstraint = mapped.NameType is null
            ? source is not null
                ? ResolveKeyOf(new KeyOfType(source, mapped.DiagnosticResolver)) ?? PrimitiveType.Never
                : TypeRelations.Materialize(mapped.Constraint)
            : ResolveSelfIndexedMappedRemappedKeys(mapped, source);
        return new ObjectType(
            null,
            aliasDisplayName: mapped.AliasDisplayName,
            propertyLookup: propertyName => ResolveSelfIndexedMappedProperty(mapped, propertyName))
        {
            AliasDisplayName = mapped.AliasDisplayName,
            IsMaterializedMappedType = true,
            MappedKeyOfConstraint = keyOfConstraint,
            SourceMappedType = mapped,
        };
    }

    private static TsType ResolveSelfIndexedMappedRemappedKeys(MappedType mapped, TsType? source)
    {
        var keys = new List<TsType>();
        if (source is ObjectType obj)
        {
            foreach (var property in obj.Properties)
            {
                AddMappedNameTypeForKeyOf(mapped, StringLiteral(property.Name), keys);
            }

            foreach (var signature in obj.IndexSignatures)
            {
                AddMappedNameTypeForKeyOf(mapped, signature.KeyType, keys);
            }
        }
        else if (source is not null &&
                 ResolveKeyOf(new KeyOfType(source, mapped.DiagnosticResolver)) is { } sourceKeys)
        {
            var keyTypes = sourceKeys is UnionType union ? union.Types : [sourceKeys];
            foreach (var key in keyTypes)
            {
                AddMappedNameTypeForKeyOf(mapped, key, keys);
            }
        }

        return keys.Count == 0
            ? PrimitiveType.Never
            : keys.Count == 1
                ? keys[0]
                : new UnionType(keys);
    }

    private static TsProperty? ResolveSelfIndexedMappedProperty(MappedType mapped, string propertyName)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go getTypeOfMappedSymbol.
        // pushTypeResolution tracks the active mapped property symbol. Propagate an unreported
        // error so an earlier precheck cannot cache and swallow the access-site TS2615.
        var unreportedBefore = t_unreportedCircularMappedPropertySerial;
        var active = t_activeSelfIndexedMappedProperties ??= [];
        var activeKey = (mapped, propertyName);
        if (!active.Add(activeKey))
        {
            return ReportCircularSelfIndexedMappedProperty(mapped, propertyName);
        }

        try
        {
            if (!TryResolveMappedProperty(mapped, propertyName, out var property))
            {
                return null;
            }

            return t_unreportedCircularMappedPropertySerial != unreportedBefore
                ? property with { IsUnreportedCircularMappedProperty = true }
                : property;
        }
        finally
        {
            active.Remove(activeKey);
        }
    }

    private static TsProperty ReportCircularSelfIndexedMappedProperty(MappedType mapped, string propertyName)
    {
        var diagnosticContext = SemanticDiagnosticContext.Current;
        var reported = mapped.HasRecordedCircularProperty(propertyName);
        if (!reported &&
            diagnosticContext?.CurrentMemberRequest is { } request &&
            (request.PropertyName is null ||
             string.Equals(request.PropertyName, propertyName, StringComparison.Ordinal)))
        {
            reported = mapped.TryRecordCircularProperty(propertyName);
            if (reported)
            {
                diagnosticContext.ReportError(
                    request.Span,
                    2615,
                    DiagnosticMessages.Format(2615, propertyName, FormatCircularMappedType(mapped)));
            }
        }

        if (!reported)
        {
            t_unreportedCircularMappedPropertySerial++;
        }

        return new TsProperty(
            propertyName,
            ErrorType.Instance,
            IsOptional: mapped.IsOptional && !mapped.RemoveOptional,
            IsReadonly: mapped.IsReadonly && !mapped.RemoveReadonly,
            IsUnreportedCircularMappedProperty: !reported);
    }

    private static ObjectType ResolveMappedObjectMembers(
        MappedType mapped,
        IReadOnlyList<TsType> keyTypes,
        TsType? mappedKeyOfConstraint,
        bool useProjectedSource)
    {
        var properties = new List<TsProperty>();
        var propertyIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
        var indexSignatures = new List<IndexSignatureType>();
        var indexKeys = new HashSet<string>(StringComparer.Ordinal);
        List<TsType>? keyOfMembers = mappedKeyOfConstraint is null ? [] : null;
        // `Pick<T, K>` with `K extends keyof T` and similar aliases stay homomorphic even after
        // K is instantiated to a concrete union (for example Exclude<keyof T, "path">). The
        // mapped syntax no longer contains keyof directly, so recover the source object from the
        // `T[P]` value shape and preserve its property modifiers on the projected keys.
        var projectedSource = useProjectedSource ? GetProjectedMappedSource(mapped) : null;
        foreach (var keyType in keyTypes)
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // resolveMappedTypeMembers. Evaluate NameType for each iteration key and
            // add finite properties and normalized index signatures to the same member
            // table; a primitive constituent must not replace earlier finite properties.
            var nameType = mapped.NameType is null
                ? keyType
                : TypeRelations.Materialize(TypeRelations.Substitute(
                    mapped.NameType,
                    TypeMapper.Simple(mapped.Parameter, keyType)));
            if (nameType.IsNever)
            {
                continue;
            }

            var nameTypeCandidates = EnumerateMappedPropertyNameTypes(nameType);
            foreach (var nameTypeCandidate in nameTypeCandidates)
            {
                keyOfMembers?.Add(NormalizeMappedPropertyNameForKeyOf(nameTypeCandidate));
                var normalizedIndexKey = NormalizeMappedIndexKey(nameTypeCandidate);
                if (normalizedIndexKey is null || UnquoteLiteralKey(nameTypeCandidate) is not null)
                {
                    continue;
                }

                AddMappedIndexSignature(
                    mapped,
                    keyType,
                    normalizedIndexKey,
                    indexSignatures,
                    indexKeys);
            }

            var isOptional = mapped.IsOptional && !mapped.RemoveOptional;
            var isReadonly = mapped.IsReadonly;
            TsProperty? sourceProperty = null;
            if (projectedSource is not null && TryGetLiteralKey(keyType, out var keyName))
            {
                sourceProperty = FindProjectedProperty(projectedSource, keyName);
                if (sourceProperty is not null)
                {
                    if (!mapped.RemoveOptional)
                    {
                        isOptional |= sourceProperty.IsOptional;
                    }

                    if (!mapped.RemoveReadonly)
                    {
                        isReadonly |= sourceProperty.IsReadonly;
                    }
                }
            }

            var mappedProperties = ResolveMappedProperties(
                mapped,
                keyType,
                isOptional: isOptional,
                isReadonly: isReadonly,
                sourcePropertyType: sourceProperty?.Type);
            foreach (var property in mappedProperties)
            {
                AddMappedProperty(
                    properties,
                    propertyIndexes,
                    ApplyMappedPropertyModifiers(
                        property,
                        mapped,
                        sourceIsOptional: sourceProperty?.IsOptional == true,
                        sourceIsReadonly: sourceProperty?.IsReadonly == true));
            }
        }

        var stringIndex = indexSignatures
            .FirstOrDefault(static signature => signature.KeyType.DisplayName == "string")
            ?.ValueType;
        var keyOfConstraint = mappedKeyOfConstraint ??
            (keyOfMembers is { Count: > 0 }
                ? new UnionType(keyOfMembers)
                : PrimitiveType.Never);
        return new ObjectType(
            null,
            () => properties,
            indexValueType: stringIndex,
            aliasDisplayName: indexSignatures.Count > 0 ? mapped.AliasDisplayName : null,
            indexSignatures: indexSignatures.Count > 0 ? indexSignatures : null)
        {
            AliasDisplayName = mapped.AliasDisplayName,
            IsMaterializedMappedType = true,
            MappedKeyOfConstraint = keyOfConstraint,
        };
    }

    private static TsType NormalizeMappedPropertyNameForKeyOf(TsType rawNameType)
    {
        var nameType = TypeRelations.Materialize(rawNameType);
        // Provenance: pinned typescript-go internal/checker/checker.go
        // getIndexTypeForMappedType turns a mapped string index key into string | number.
        return nameType is PrimitiveType { DisplayName: "string" }
            ? new UnionType([PrimitiveType.String, PrimitiveType.Number])
            : nameType;
    }

    private static bool NeedsDeferredHomomorphicSource(TsType rawSource)
    {
        var source = TypeRelations.Materialize(rawSource);
        return source switch
        {
            TypeParameterType or InferTypePlaceholder => true,
            DeferredType and not TemplateLiteralType => true,
            UnionType union => union.Types.Any(NeedsDeferredHomomorphicSource),
            IntersectionType intersection => intersection.Types.Any(NeedsDeferredHomomorphicSource),
            ArrayType array => NeedsDeferredHomomorphicSource(array.ElementType),
            // Upstream instantiateMappedType maps tuple structure eagerly even when fixed or
            // variadic elements still reference type parameters. In particular, a variadic
            // element equal to the mapped source variable re-enters tuple mapping and reaches
            // the instantiation depth limit rather than falling back to a mapped relation.
            TupleType => false,
            _ => false,
        };
    }

    private static TsType ResolveUnresolvedMapped(MappedType mapped, TypeParameterType constraint)
    {
        var fallback = ResolveUnresolvedMappedFallback(mapped, constraint);
        return new ObjectType(
            null,
            indexValueType: fallback,
            aliasDisplayName: mapped.AliasDisplayName)
        {
            IndexValueResolver = keyType => ResolveUnresolvedMappedKey(mapped, constraint, keyType),
            IsUnresolvedMappedProxy = true,
            UnresolvedMappedKeyConstraint = constraint.Constraint,
            SourceMappedType = mapped,
        };
    }

    private static TsType ResolveUnresolvedMappedFallback(MappedType mapped, TypeParameterType constraint)
    {
        if (mapped.NameType is null)
        {
            return SubstituteMappedParameter(mapped, constraint);
        }

        if (mapped.NameType is ConditionalType)
        {
            // Conditional key filters cannot be evaluated until the key parameter is concrete.
            return PrimitiveType.Any;
        }

        if (TryDescribeMappedKeyRemap(mapped, constraint, out var outerIndex, out var apparentIndex, out var reducedIndex,
                out var templateTargetDisplay))
        {
            var genericTemplateKey = mapped.NameType is TemplateLiteralType templateKey &&
                templateKey.Types.Any(static type => type is TypeParameterType or InferTypePlaceholder);
            var outer = mapped.NameType is PrimitiveType { DisplayName: "string" }
                ? $"keyof {mapped.DisplayName}"
                : outerIndex;
            return new MappedIndexedAccessType(
                mapped,
                outer,
                apparentIndex,
                reducedIndex,
                templateTargetDisplay,
                usesKeyOfFallback: outer != outerIndex || genericTemplateKey);
        }

        return PrimitiveType.Any;
    }

    private static TsType ResolveUnresolvedMappedKey(MappedType mapped, TypeParameterType constraint, TsType keyType)
    {
        if (mapped.NameType is null)
        {
            return SubstituteMappedParameter(mapped, keyType);
        }

        if (mapped.NameType is ConditionalType)
        {
            return PrimitiveType.Any;
        }

        if (TryDescribeMappedKeyRemap(mapped, constraint, out var outerIndex, out var apparentIndex, out var reducedIndex,
                out var templateTargetDisplay))
        {
            return new MappedIndexedAccessType(
                mapped,
                outerIndex,
                apparentIndex,
                reducedIndex,
                templateTargetDisplay,
                usesKeyOfFallback: false);
        }

        return PrimitiveType.Any;
    }

    private static bool TryDescribeMappedKeyRemap(
        MappedType mapped,
        TypeParameterType constraint,
        out string outerIndex,
        out string apparentIndex,
        out string? reducedIndex,
        out string? templateTargetDisplay)
    {
        outerIndex = string.Empty;
        apparentIndex = string.Empty;
        reducedIndex = null;
        templateTargetDisplay = null;
        var rawName = ExtractRawMappedName(mapped);
        if (rawName is null)
        {
            return false;
        }

        var parameterName = mapped.Parameter.Name;
        if (rawName.StartsWith('`') && rawName.EndsWith('`'))
        {
            outerIndex = SubstituteTemplateParameter(rawName, parameterName, constraint.DisplayName);
            apparentIndex = SubstituteTemplateParameter(rawName, parameterName, "string");
            templateTargetDisplay = apparentIndex;
            return true;
        }

        var intrinsicName = rawName switch
        {
            _ when rawName.StartsWith("Uppercase<", StringComparison.Ordinal) && rawName.EndsWith('>') => "Uppercase",
            _ when rawName.StartsWith("Lowercase<", StringComparison.Ordinal) && rawName.EndsWith('>') => "Lowercase",
            _ when rawName.StartsWith("Capitalize<", StringComparison.Ordinal) && rawName.EndsWith('>') => "Capitalize",
            _ when rawName.StartsWith("Uncapitalize<", StringComparison.Ordinal) && rawName.EndsWith('>') => "Uncapitalize",
            _ => null,
        };
        if (intrinsicName is null)
        {
            return false;
        }

        var replacement = constraint.DisplayName;
        var intrinsicArgument = rawName[(intrinsicName.Length + 1)..^1];
        outerIndex = $"{intrinsicName}<{SubstituteTemplateParameter(intrinsicArgument, parameterName, replacement)}>";
        apparentIndex = $"{intrinsicName}<{SubstituteTemplateParameter(intrinsicArgument, parameterName, "string")}>";
        reducedIndex = constraint.Constraint is PrimitiveType { DisplayName: "string" } ? "string" : null;
        return true;
    }

    private static string? ExtractRawMappedName(MappedType mapped)
    {
        var text = mapped.DisplayText;
        var start = text.IndexOf(" in ", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var match = Regex.Match(
            text[start..],
            @"\bas\s+(?<name>[^\]]+?)\s*\]",
            RegexOptions.CultureInvariant | RegexOptions.Singleline);
        return match.Success ? match.Groups["name"].Value.Trim() : null;
    }

    private static string SubstituteTemplateParameter(string expression, string parameterName, string replacement) =>
        Regex.Replace(
            expression,
            $@"\b{Regex.Escape(parameterName)}\b",
            _ => replacement,
            RegexOptions.CultureInvariant);

    private static TsType? GetProjectedMappedSource(MappedType mapped)
    {
        TsType? rawSource = mapped.ValueType switch
        {
            IntersectionAwareIndexedAccess intersectionIndexed when IsMappedParameter(intersectionIndexed.IndexType, mapped.Parameter) =>
                intersectionIndexed.ObjectType,
            IndexedAccessType indexed when IsMappedParameter(indexed.IndexType, mapped.Parameter) =>
                indexed.ObjectType,
            _ => null,
        };
        if (rawSource is null)
        {
            return null;
        }

        var source = TypeRelations.Materialize(rawSource);
        return source is ObjectType or IntersectionType ? source : null;
    }

    private static TsProperty? FindProjectedProperty(TsType source, string name)
    {
        source = TypeRelations.Materialize(source);
        if (source is ObjectType obj)
        {
            return obj.GetProperty(name);
        }

        if (source is IntersectionType intersection)
        {
            foreach (var member in intersection.Types)
            {
                if (FindProjectedProperty(member, name) is { } property)
                {
                    return property;
                }
            }
        }

        return null;
    }

    private static bool IsMappedParameter(TsType type, TypeParameterType parameter) =>
        type is TypeParameterType candidate && ReferenceEquals(candidate.Identity, parameter.Identity);

    private static TsType HandleMappedMaterializationCycle()
    {
        var contexts = t_mappedPropertyContexts;
        if (contexts is { Count: > 0 })
        {
            var context = contexts[^1];
            var property = context.Property;
            var diagnosticContext = SemanticDiagnosticContext.Current;
            if (diagnosticContext is not null &&
                property.NameSpan is { } nameSpan &&
                property.TypeSpan is { } typeSpan &&
                diagnosticContext.TryRecordMappedCycle(nameSpan.Start, typeSpan.Start))
            {
                var displayName = property.DeclarationName ?? property.Name;
                diagnosticContext.ReportError(nameSpan, 2502, DiagnosticMessages.Format(2502, displayName));
                diagnosticContext.ReportError(
                    typeSpan,
                    2615,
                    DiagnosticMessages.Format(2615, displayName, FormatCircularMappedType(context.Mapped)));
            }
        }

        return ErrorType.Instance;
    }

    internal static MappedType? ActiveMapped =>
        t_activeMapped is { Count: > 0 } active ? active[^1] : null;

    internal static string FormatMappedType(MappedType mapped)
    {
        var constraint = mapped.Constraint.DisplayName;
        var value = mapped.ValueType?.DisplayName ?? "any";
        return $"{{ [{mapped.Parameter.Name} in {constraint}]: {value}; }}";
    }

    internal static string FormatCircularMappedType(MappedType mapped) =>
        mapped.IsSelfIndexedRecursiveAlias && mapped.AliasDisplayName is not null
            ? mapped.AliasDisplayName
            : FormatMappedType(mapped);

    private static void PushMappedPropertyContext(ObjectType source, TsProperty property, MappedType mapped) =>
        (t_mappedPropertyContexts ??= []).Add(new MappedPropertyContext(source, property, mapped));

    private static void PopMappedPropertyContext()
    {
        if (t_mappedPropertyContexts is { Count: > 0 } contexts)
        {
            contexts.RemoveAt(contexts.Count - 1);
        }
    }

    private static TsType ResolveIndexMapped(MappedType mapped, TsType indexKey, string? aliasDisplayName)
    {
        var indexSignatures = CreateMappedIndexSignatures(mapped, indexKey);
        var value = indexSignatures[0].ValueType;
        var obj = new ObjectType(null, indexValueType: value, indexSignatures: indexSignatures)
        {
            AliasDisplayName = mapped.AliasDisplayName ?? aliasDisplayName,
            IsMaterializedMappedType = true,
        };
        return obj;
    }

    private static TsType? NormalizeMappedIndexKey(TsType rawNameType)
    {
        var nameType = TypeRelations.Materialize(rawNameType);
        if (nameType is PrimitiveType { IsAny: true } ||
            nameType is PrimitiveType { DisplayName: "string" })
        {
            return PrimitiveType.String;
        }

        if (nameType is PrimitiveType { DisplayName: "number" or "symbol" })
        {
            return nameType;
        }

        return null;
    }

    private static void AddMappedIndexSignature(
        MappedType mapped,
        TsType keyType,
        TsType indexKey,
        List<IndexSignatureType> indexSignatures,
        HashSet<string> indexKeys)
    {
        var value = SubstituteMappedParameter(mapped, keyType);
        var isReadonly = mapped.IsReadonly && !mapped.RemoveReadonly;
        var key = indexKey.DisplayName;
        if (!indexKeys.Add(key))
        {
            for (var i = 0; i < indexSignatures.Count; i++)
            {
                if (indexSignatures[i].KeyType.DisplayName != key)
                {
                    continue;
                }

                var existing = indexSignatures[i];
                indexSignatures[i] = existing with
                {
                    ValueType = CombineMappedPropertyTypes(existing.ValueType, value),
                    IsReadonly = existing.IsReadonly || isReadonly,
                };
                return;
            }
        }

        indexSignatures.Add(new IndexSignatureType(indexKey, value, isReadonly));
    }

    private static List<IndexSignatureType> CreateMappedIndexSignatures(MappedType mapped, TsType indexKey)
    {
        var value = SubstituteMappedParameter(mapped, indexKey);
        var isReadonly = mapped.IsReadonly && !mapped.RemoveReadonly;
        // Keep the mapped key constraint exact. A string index signature already serves numeric
        // indexing through MatchesIndexKey, while keyof Record<string, V> must stay `string`
        // (homomorphic mapping over an ordinary string index expands its key set separately).
        return [new IndexSignatureType(indexKey, value, isReadonly)];
    }

    private static TsType ResolveHomomorphicArrayAny(MappedType mapped, TsType constraint)
    {
        var element = SubstituteMappedParameter(mapped, PrimitiveType.Number);
        var isReadonly = mapped.IsReadonly && !mapped.RemoveReadonly;
        return new ArrayType(element, isReadonly);
    }

    private static TsType ResolveHomomorphic(
        MappedType mapped,
        TsType source,
        bool useDirectSourcePropertiesOverride = false,
        bool isConstituent = false)
    {
        source = TypeRelations.Materialize(source);

        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
        // internal/checker/checker.go instantiateMappedType / instantiateConstituent /
        // mapTypeWithAlias. Union constituents are mapped independently, while primitive
        // constituents are preserved unchanged (for example a string-literal union stays a
        // string-literal union instead of becoming an object keyed by those strings).
        if (source is UnionType union)
        {
            if (union.Types.Count == 0)
            {
                return PrimitiveType.Never;
            }

            var mappedMembers = new TsType[union.Types.Count];
            var changed = false;
            for (var i = 0; i < union.Types.Count; i++)
            {
                var rawMember = union.Types[i];
                var member = TypeRelations.Materialize(rawMember);
                var mappedMember = ResolveHomomorphic(mapped, member, isConstituent: true);
                mappedMembers[i] = mappedMember;
                changed |= !ReferenceEquals(mappedMember, rawMember);
            }

            if (!changed)
            {
                return union;
            }

            var mappedUnion = UnionType.CreateFromResolvedTypes(mappedMembers);
            if (mappedUnion.Types.Count == 0)
            {
                return PrimitiveType.Never;
            }

            if (mappedUnion.Types.Count == 1)
            {
                return mappedUnion.Types[0];
            }

            if (!isConstituent && mappedUnion.AliasDisplayName is null && mapped.AliasDisplayName is not null)
            {
                mappedUnion.AliasDisplayName = mapped.AliasDisplayName;
            }

            return mappedUnion;
        }

        // Provenance: internal/checker/checker.go instantiateMappedType / instantiateConstituent.
        // Only intersections made entirely of arrays/tuples map each constituent separately.
        // An intersection of ordinary object types is mapped as one anonymous object over the
        // combined property set, preserving a single object result for interface heritage.
        if (source is IntersectionType intersection)
        {
            if (mapped.NameType is null &&
                intersection.Types.All(static rawMember =>
                    TypeRelations.Materialize(rawMember) is ArrayType or TupleType))
            {
                var mappedMembers = new List<TsType>(intersection.Types.Count);
                var directAccessOverride = useDirectSourcePropertiesOverride || IsDirectMappedAccess(mapped, intersection);
                foreach (var rawMember in intersection.Types)
                {
                    var member = TypeRelations.Materialize(rawMember);
                    var boundMember = BindHomomorphicSource(mapped, member, preserveAliasDisplayName: false);
                    mappedMembers.Add(ResolveHomomorphic(boundMember, member, directAccessOverride, isConstituent: true));
                }

                var mappedIntersection = new IntersectionType(mappedMembers);
                if (!isConstituent && mappedIntersection.AliasDisplayName is null && mapped.AliasDisplayName is not null)
                {
                    mappedIntersection.AliasDisplayName = mapped.AliasDisplayName;
                }

                return mappedIntersection;
            }

            return ResolveHomomorphicIntersectionObject(mapped, intersection, isConstituent);
        }

        var bound = BindHomomorphicSource(mapped, source, preserveAliasDisplayName: !isConstituent);

        if (source is ArrayType array && bound.NameType is null)
        {
            var element = SubstituteMappedParameter(bound, PrimitiveType.Number);
            if (bound.RemoveOptional)
            {
                element = RemoveMappedOptionalUndefined(element);
            }

            var isReadonly = bound.RemoveReadonly ? false : bound.IsReadonly || array.IsReadonly;
            return new ArrayType(element, isReadonly);
        }

        if (source is TupleType tuple && bound.NameType is null)
        {
            var elements = new List<TsType>(tuple.ElementTypes.Count);
            var optionalElements = new List<bool>(tuple.ElementTypes.Count);
            var declaredElementTypes = new List<TsType>(tuple.ElementTypes.Count);
            var hasOptional = false;
            var firstVariableIndex = tuple.ElementTypes.Count;
            for (var i = 0; i < tuple.ElementTypes.Count; i++)
            {
                if (tuple.IsRestElement(i))
                {
                    firstVariableIndex = i;
                    break;
                }
            }

            for (var i = 0; i < tuple.ElementTypes.Count; i++)
            {
                TsType declared;
                var isOptional = false;
                if (i < firstVariableIndex)
                {
                    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
                    // internal/checker/checker.go instantiateMappedTupleType. Fixed tuple
                    // elements use sequential string property keys and preserve or modify
                    // their optional element flags independently of the mapped modifier.
                    var key = StringLiteral(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    declared = SubstituteMappedParameter(bound, key);
                    if (bound.RemoveOptional && tuple.IsOptionalElement(i))
                    {
                        declared = RemoveMappedOptionalUndefined(declared);
                    }

                    isOptional = bound.RemoveOptional ? false : bound.IsOptional || tuple.IsOptionalElement(i);
                }
                else if (tuple.IsRestElement(i))
                {
                    // Rest and variadic elements are mapped as a whole carrier. For an
                    // array carrier this maps the element type while retaining the rest
                    // position; for a variadic tuple parameter the result remains deferred.
                    var restElement = tuple.ElementTypes[i];
                    declared = IsRecursiveHomomorphicTupleRest(bound, restElement)
                        ? ResolveRecursiveHomomorphicTupleElement(bound, source)
                        : ResolveHomomorphicTupleVariableElement(bound, restElement);
                }
                else
                {
                    // Elements after a variable part have no stable tuple index. Follow
                    // upstream instantiateMappedTupleType by mapping them through an array
                    // carrier so the template is instantiated with the number key type.
                    var carrier = new ArrayType(tuple.ElementTypes[i]);
                    var mappedCarrier = ResolveHomomorphicTupleVariableElement(mapped, carrier);
                    declared = mappedCarrier is ArrayType mappedArray
                        ? mappedArray.ElementType
                        : mappedCarrier;
                    isOptional = bound.RemoveOptional ? false : bound.IsOptional || tuple.IsOptionalElement(i);
                }

                if (declared is ErrorType)
                {
                    return ErrorType.Instance;
                }

                elements.Add(isOptional
                    ? new UnionType([declared, PrimitiveType.Undefined])
                    : declared);
                optionalElements.Add(isOptional);
                declaredElementTypes.Add(declared);
                hasOptional |= isOptional;
            }

            var isReadonly = bound.RemoveReadonly ? false : bound.IsReadonly || tuple.IsReadonly;
            return new TupleType(
                elements,
                isReadonly,
                hasOptional ? optionalElements : null,
                hasOptional ? declaredElementTypes : null,
                tuple.RestElements);
        }

        if (source is ArrayType or TupleType)
        {
            var keyConstraint = ResolveKeyOf(new KeyOfType(source, bound.DiagnosticResolver));
            return keyConstraint is null
                ? source
                : ResolveHomomorphicKeyObject(bound, keyConstraint);
        }

        if (source is ObjectType obj)
        {
            var properties = new List<TsProperty>();
            var propertyIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
            var useDirectSourceProperties = useDirectSourcePropertiesOverride || IsDirectMappedAccess(bound, obj);
            List<TsType>? keyOfMembers = bound.NameType is null ? null : [];
            foreach (var property in obj.Properties)
            {
                if (IsNonPublicMember(property))
                {
                    continue;
                }

                var keyType = StringLiteral(property.Name);
                if (keyOfMembers is not null)
                {
                    AddMappedNameTypeForKeyOf(bound, keyType, keyOfMembers);
                }

                PushMappedPropertyContext(obj, property, bound);
                IReadOnlyList<TsProperty> mappedProperties;
                try
                {
                    mappedProperties = ResolveMappedProperties(
                        bound,
                        keyType,
                        isOptional: bound.RemoveOptional ? false : bound.IsOptional || property.IsOptional,
                        isReadonly: bound.RemoveReadonly ? false : bound.IsReadonly || property.IsReadonly,
                        sourcePropertyType: useDirectSourceProperties ? property.Type : null);
                }
                finally
                {
                    PopMappedPropertyContext();
                }

                foreach (var mappedProperty in mappedProperties)
                {
                    AddMappedProperty(
                        properties,
                        propertyIndexes,
                        ApplyMappedPropertyModifiers(
                            mappedProperty,
                            bound,
                            sourceIsOptional: property.IsOptional,
                            sourceIsReadonly: property.IsReadonly));
                }
            }

            var indexSignatures = new List<IndexSignatureType>();
            var hasSourceNumericIndex = obj.IndexSignatures.Any(static signature =>
                signature.KeyType is PrimitiveType { DisplayName: "number" });
            foreach (var signature in obj.IndexSignatures)
            {
                var key = signature.KeyType is PrimitiveType primitive ? primitive : PrimitiveType.String;
                if (keyOfMembers is not null)
                {
                    AddMappedNameTypeForKeyOf(bound, key, keyOfMembers);
                }

                var value = bound.IsOptional && !bound.RemoveOptional
                    ? new UnionType([SubstituteMappedParameter(bound, key), PrimitiveType.Undefined])
                    : SubstituteMappedParameter(bound, key);
                var isReadonly = bound.RemoveReadonly ? false : bound.IsReadonly || signature.IsReadonly;
                indexSignatures.Add(new IndexSignatureType(key, value, isReadonly));
                if (!obj.IsMaterializedMappedType && !hasSourceNumericIndex &&
                    key is PrimitiveType { DisplayName: "string" })
                {
                    var numericKey = PrimitiveType.Number;
                    var numericValue = bound.IsOptional && !bound.RemoveOptional
                        ? new UnionType([SubstituteMappedParameter(bound, numericKey), PrimitiveType.Undefined])
                        : SubstituteMappedParameter(bound, numericKey);
                    indexSignatures.Add(new IndexSignatureType(numericKey, numericValue, isReadonly));
                }
            }

            var stringIndex = indexSignatures.FirstOrDefault(static signature => signature.KeyType.DisplayName == "string")?.ValueType;
            var keyOfConstraint = bound.NameType is null
                ? ResolveKeyOf(new KeyOfType(source, bound.DiagnosticResolver)) ?? PrimitiveType.Never
                : keyOfMembers is { Count: > 0 }
                    ? new UnionType(keyOfMembers)
                    : PrimitiveType.Never;
            return new ObjectType(
                null,
                () => properties,
                indexValueType: stringIndex ?? obj.IndexValueType,
                indexSignatures: indexSignatures.Count > 0 ? indexSignatures : null)
            {
                AliasDisplayName = bound.AliasDisplayName,
                IsMaterializedMappedType = true,
                MappedKeyOfConstraint = keyOfConstraint,
            };
        }

        if (source.IsAny)
        {
            var constraint = mapped.HomomorphicConstraint is null
                ? null
                : TypeRelations.Materialize(mapped.HomomorphicConstraint);
            if (bound.NameType is null)
            {
                if (constraint is not null && IsArrayOrTupleTypeConstraint(constraint))
                {
                    return ResolveHomomorphicArrayAny(bound, constraint);
                }

                return ResolveHomomorphicKeyObject(
                    bound,
                    PrimitiveType.String,
                    ResolveKeyOf(new KeyOfType(source, bound.DiagnosticResolver)) ??
                        new UnionType([PrimitiveType.String, PrimitiveType.Number, PrimitiveType.Symbol]));
            }

            return ResolveHomomorphicKeyObject(bound, PrimitiveType.String);
        }

        if (source is PrimitiveType { DisplayName: "unknown" })
        {
            // Provenance: getIndexTypeEx maps unknown to never, so a homomorphic mapped
            // type over unknown is the empty object rather than an any-indexed object.
            return new ObjectType(null) { AliasDisplayName = bound.AliasDisplayName };
        }

        if (source is TypeParameterType or InferTypePlaceholder or DeferredType or NoInferType)
        {
            // A mapped type instantiated over an open variadic tuple element remains
            // deferred until that element is substituted with a concrete array/tuple.
            return mapped.HomomorphicSourceParameter is null && mapped.IsHomomorphic
                ? mapped
                : source;
        }

        // Provenance: instantiateConstituent returns primitive/non-mappable constituents
        // unchanged, preserving string/number/boolean literal unions and nullish members.
        return source;
    }

    private static bool IsArrayOrTupleTypeConstraint(TsType? rawConstraint)
    {
        if (rawConstraint is null)
        {
            return false;
        }

        var constraint = TypeRelations.Materialize(rawConstraint);
        if (constraint is UnionType union)
        {
            return union.Types.Count > 0 &&
                union.Types.All(static member => TypeRelations.Materialize(member) is ArrayType or TupleType);
        }

        return constraint is ArrayType or TupleType;
    }

    private static void AddMappedNameTypeForKeyOf(
        MappedType mapped,
        TsType keyType,
        List<TsType> keyOfMembers)
    {
        var nameType = mapped.NameType is null
            ? keyType
            : TypeRelations.Materialize(TypeRelations.Substitute(
                mapped.NameType,
                TypeMapper.Simple(mapped.Parameter, keyType)));
        foreach (var candidate in EnumerateMappedPropertyNameTypes(nameType))
        {
            keyOfMembers.Add(NormalizeMappedPropertyNameForKeyOf(candidate));
        }
    }

    private static TsType ResolveHomomorphicKeyObject(
        MappedType mapped,
        TsType keyConstraint,
        TsType? keyOfConstraint = null)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // instantiateMappedType routes remapped arrays/tuples and non-array any sources
        // through instantiateAnonymousType, then resolves the finite key union through
        // resolveMappedTypeMembers. Map members directly with the bound key set instead of
        // manufacturing and re-entering another MappedType.
        var keyTypes = keyConstraint is UnionType union ? union.Types.ToArray() : [keyConstraint];
        return ResolveMappedObjectMembers(
            mapped,
            keyTypes,
            keyOfConstraint,
            useProjectedSource: false);
    }

    private static TsType ResolveHomomorphicTupleVariableElement(MappedType mapped, TsType element)
    {
        var boundElement = BindHomomorphicSource(mapped, element, preserveAliasDisplayName: false);
        return ResolveHomomorphic(boundElement, element, isConstituent: true);
    }

    private const int MaxRecursiveMappedTupleDepth = 100;

    [ThreadStatic]
    private static int t_recursiveMappedTupleDepth;

    private static bool IsRecursiveHomomorphicTupleRest(MappedType mapped, TsType element) =>
        element is TypeParameterType parameter &&
        mapped.HomomorphicSourceVariable is { } sourceVariable &&
        ReferenceEquals(parameter.Identity, sourceVariable.Identity);

    private static TsType ResolveRecursiveHomomorphicTupleElement(MappedType mapped, TsType source)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // instantiateMappedTupleType and mapper.go prependTypeMapping. Its merged mapper applies
        // the new typeVariable -> element mapping first and the enclosing mapping second, so a
        // variadic rest element identical to the mapped source variable maps back to the tuple.
        // The resulting recursive mapped tuple instantiation stops at the upstream depth limit.
        if (t_recursiveMappedTupleDepth >= MaxRecursiveMappedTupleDepth)
        {
            mapped.DiagnosticResolver?.ReportExcessiveInstantiation();
            return ErrorType.Instance;
        }

        t_recursiveMappedTupleDepth++;
        try
        {
            return ResolveHomomorphic(mapped, source, isConstituent: true);
        }
        finally
        {
            t_recursiveMappedTupleDepth--;
        }
    }

    private static TsType RemoveMappedOptionalUndefined(TsType type)
    {
        var materialized = TypeRelations.Materialize(type);
        if (materialized is PrimitiveType { DisplayName: "undefined" })
        {
            return PrimitiveType.Never;
        }

        if (materialized is not UnionType union ||
            !union.Types.Any(static member => member is PrimitiveType { DisplayName: "undefined" }))
        {
            return materialized;
        }

        var remaining = union.Types
            .Where(static member => member is not PrimitiveType { DisplayName: "undefined" })
            .ToArray();
        return remaining.Length switch
        {
            0 => PrimitiveType.Never,
            1 => remaining[0],
            _ => UnionType.CreateFromResolvedTypes(remaining),
        };
    }

    private static TsProperty ApplyMappedPropertyModifiers(
        TsProperty property,
        MappedType mapped,
        bool sourceIsOptional,
        bool sourceIsReadonly)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // resolveMappedTypeMembers / getTypeOfMappedSymbol. Removing `?` from an
        // optional source property marks the mapped property as strip-optional and
        // removes an implicit undefined constituent when the member type is read.
        var type = mapped.RemoveOptional && sourceIsOptional
            ? RemoveMappedOptionalUndefined(property.Type)
            : property.Type;
        return property with
        {
            Type = type,
            IsOptional = mapped.IsOptional && !mapped.RemoveOptional ||
                (!mapped.RemoveOptional && sourceIsOptional),
            IsReadonly = mapped.RemoveReadonly ? false : mapped.IsReadonly || sourceIsReadonly,
        };
    }

    private static TsType ResolveHomomorphicIntersectionObject(
        MappedType mapped,
        IntersectionType intersection,
        bool isConstituent)
    {
        var bound = BindHomomorphicSource(mapped, intersection, preserveAliasDisplayName: !isConstituent);
        var propertyOrder = new List<string>();
        var propertyShapes = new Dictionary<string, (bool IsOptional, bool IsReadonly, ObjectType? Owner, TsProperty? Property)>(
            StringComparer.Ordinal);
        var indexKeys = new List<TsType>();
        var seenIndexKeys = new HashSet<string>(StringComparer.Ordinal);
        var indexReadonly = new Dictionary<string, bool>(StringComparer.Ordinal);
        CollectIntersectionMappedShape(
            intersection,
            propertyOrder,
            propertyShapes,
            indexKeys,
            seenIndexKeys,
            indexReadonly,
            new HashSet<TsType>(ReferenceEqualityComparer.Instance));

        var properties = new List<TsProperty>(propertyOrder.Count);
        var propertyIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var name in propertyOrder)
        {
            var shape = propertyShapes[name];
            if (shape.Owner is not null && shape.Property is not null)
            {
                PushMappedPropertyContext(shape.Owner, shape.Property, bound);
            }

            IReadOnlyList<TsProperty> mappedProperties;
            try
            {
                mappedProperties = ResolveMappedProperties(
                    bound,
                    StringLiteral(name),
                    isOptional: bound.RemoveOptional ? false : bound.IsOptional || shape.IsOptional,
                    isReadonly: bound.RemoveReadonly ? false : bound.IsReadonly || shape.IsReadonly);
            }
            finally
            {
                if (shape.Owner is not null && shape.Property is not null)
                {
                    PopMappedPropertyContext();
                }
            }

            foreach (var mappedProperty in mappedProperties)
            {
                AddMappedProperty(
                    properties,
                    propertyIndexes,
                    ApplyMappedPropertyModifiers(
                        mappedProperty,
                        bound,
                        sourceIsOptional: shape.IsOptional,
                        sourceIsReadonly: shape.IsReadonly));
            }
        }

        var indexSignatures = new List<IndexSignatureType>(indexKeys.Count);
        foreach (var indexKey in indexKeys)
        {
            var value = bound.IsOptional && !bound.RemoveOptional
                ? new UnionType([SubstituteMappedParameter(bound, indexKey), PrimitiveType.Undefined])
                : SubstituteMappedParameter(bound, indexKey);
            var isReadonly = bound.RemoveReadonly
                ? false
                : bound.IsReadonly || indexReadonly.GetValueOrDefault(indexKey.DisplayName);
            indexSignatures.Add(new IndexSignatureType(indexKey, value, isReadonly));
        }

        var stringIndex = indexSignatures
            .FirstOrDefault(static signature => signature.KeyType.DisplayName == "string")
            ?.ValueType;
        return new ObjectType(
            null,
            () => properties,
            indexValueType: stringIndex,
            indexSignatures: indexSignatures.Count > 0 ? indexSignatures : null)
        {
            AliasDisplayName = bound.AliasDisplayName,
            IsMaterializedMappedType = true,
        };
    }

    private static void CollectIntersectionMappedShape(
        TsType rawMember,
        List<string> propertyOrder,
        Dictionary<string, (bool IsOptional, bool IsReadonly, ObjectType? Owner, TsProperty? Property)> propertyShapes,
        List<TsType> indexKeys,
        HashSet<string> seenIndexKeys,
        Dictionary<string, bool> indexReadonly,
        HashSet<TsType> active)
    {
        var member = TypeRelations.Materialize(rawMember);
        if (!active.Add(member))
        {
            return;
        }

        try
        {
            if (member is IntersectionType nested)
            {
                foreach (var rawNested in nested.Types)
                {
                    CollectIntersectionMappedShape(
                        rawNested,
                        propertyOrder,
                        propertyShapes,
                        indexKeys,
                        seenIndexKeys,
                        indexReadonly,
                        active);
                }

                return;
            }

            if (member is not ObjectType obj)
            {
                return;
            }

            foreach (var property in obj.Properties)
            {
                if (IsNonPublicMember(property))
                {
                    continue;
                }

                if (propertyShapes.TryGetValue(property.Name, out var existing))
                {
                    propertyShapes[property.Name] = (
                        existing.IsOptional && property.IsOptional,
                        existing.IsReadonly || property.IsReadonly,
                        existing.Owner,
                        existing.Property);
                }
                else
                {
                    propertyOrder.Add(property.Name);
                    propertyShapes[property.Name] = (property.IsOptional, property.IsReadonly, obj, property);
                }
            }

            foreach (var signature in obj.IndexSignatures)
            {
                var key = signature.KeyType is PrimitiveType primitive ? primitive : PrimitiveType.String;
                var keyName = key.DisplayName;
                if (seenIndexKeys.Add(keyName))
                {
                    indexKeys.Add(key);
                    indexReadonly[keyName] = signature.IsReadonly;
                }
                else if (signature.IsReadonly)
                {
                    indexReadonly[keyName] = true;
                }
            }
        }
        finally
        {
            active.Remove(member);
        }
    }

    private static MappedType BindHomomorphicSource(
        MappedType mapped,
        TsType source,
        bool preserveAliasDisplayName = true)
    {
        if (mapped.HomomorphicSourceParameter is not { } parameter)
        {
            if (mapped.RebindableSourceParameter is { } rebindableParameter &&
                mapped.RebindableValueType is { } rebindableValueType &&
                !ReferenceEquals(mapped.HomomorphicSource, source))
            {
                var templateMapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance)
                {
                    [rebindableParameter.Identity] = source,
                };
                var reboundNameType = mapped.RebindableNameType is null
                    ? null
                    : TypeRelations.Substitute(mapped.RebindableNameType, templateMapping);
                var reboundValueType = TypeRelations.Substitute(rebindableValueType, templateMapping);
                return new MappedType(
                    mapped.Parameter,
                    mapped.Constraint,
                    reboundNameType,
                    reboundValueType,
                    mapped.IsOptional,
                    mapped.IsReadonly,
                    mapped.RemoveOptional,
                    mapped.RemoveReadonly,
                    source,
                    mapped.HomomorphicConstraint,
                    homomorphicSourceParameter: null,
                    mapped.DisplayText,
                    homomorphicSourceVariable: mapped.HomomorphicSourceVariable,
                    diagnosticResolver: mapped.DiagnosticResolver)
                {
                    AliasDisplayName = preserveAliasDisplayName ? mapped.AliasDisplayName : null,
                    IsSelfIndexedRecursiveAlias = mapped.IsSelfIndexedRecursiveAlias,
                };
            }

            return mapped;
        }

        var mapper = TypeMapper.Simple(parameter, source);
        var nameType = mapped.NameType is null
            ? null
            : TypeRelations.Substitute(mapped.NameType, mapper);
        var valueType = mapped.ValueType is null
            ? null
            : TypeRelations.Substitute(mapped.ValueType, mapper);
        return new MappedType(
            mapped.Parameter,
            mapped.Constraint,
            nameType,
            valueType,
            mapped.IsOptional,
            mapped.IsReadonly,
            mapped.RemoveOptional,
            mapped.RemoveReadonly,
            source,
            mapped.HomomorphicConstraint,
            homomorphicSourceParameter: null,
            mapped.DisplayText,
            homomorphicSourceVariable: mapped.HomomorphicSourceVariable,
            diagnosticResolver: mapped.DiagnosticResolver)
        {
            AliasDisplayName = preserveAliasDisplayName ? mapped.AliasDisplayName : null,
            IsSelfIndexedRecursiveAlias = mapped.IsSelfIndexedRecursiveAlias,
        };
    }

    // Provenance: pinned typescript-go internal/checker/utilities.go
    // getDeclarationModifierFlagsFromSymbolEx and checker.go getLiteralTypeFromProperty.
    // Private accessibility wins for synthetic union/intersection members, then public,
    // otherwise protected; non-public class members never enter keyof or mapped keys.
    private static bool IsNonPublicMember(TsProperty property) =>
        property.CheckFlags.HasAny(CheckFlags.ContainsPrivate) ||
        !property.CheckFlags.HasAny(CheckFlags.ContainsPublic) &&
        property.CheckFlags.HasAny(CheckFlags.ContainsProtected);

    private static bool IsDirectMappedAccess(MappedType mapped, TsType source)
    {
        TsType? accessSource = mapped.ValueType switch
        {
            IntersectionAwareIndexedAccess intersectionIndexed when IsMappedParameter(intersectionIndexed.IndexType, mapped.Parameter) =>
                intersectionIndexed.ObjectType,
            IndexedAccessType indexed when IsMappedParameter(indexed.IndexType, mapped.Parameter) =>
                indexed.ObjectType,
            _ => null,
        };
        if (accessSource is null)
        {
            return false;
        }

        var materializedSource = TypeRelations.Materialize(source);
        var materializedAccessSource = TypeRelations.Materialize(accessSource);
        if (ReferenceEquals(materializedAccessSource, materializedSource))
        {
            return true;
        }

        return materializedAccessSource is IntersectionType intersection &&
            materializedSource is not IntersectionType &&
            intersection.Types.Any(member => ReferenceEquals(TypeRelations.Materialize(member), materializedSource));
    }

    private static TsProperty? ResolveMappedProperty(
        MappedType mapped,
        TsType keyType,
        bool isOptional,
        bool isReadonly,
        TsType? sourcePropertyType = null) =>
        ResolveMappedProperties(mapped, keyType, isOptional, isReadonly, sourcePropertyType).FirstOrDefault();

    private static IReadOnlyList<TsProperty> ResolveMappedProperties(
        MappedType mapped,
        TsType keyType,
        bool isOptional,
        bool isReadonly,
        TsType? sourcePropertyType = null)
    {
        var templateMapper = TypeMapper.Simple(mapped.Parameter, keyType);
        var nameType = keyType;
        if (mapped.NameType is not null)
        {
            nameType = TypeRelations.Materialize(TypeRelations.Substitute(mapped.NameType, templateMapper));
            if (nameType.IsNever)
            {
                return [];
            }
        }

        var nameTypes = EnumerateMappedPropertyNameTypes(nameType);
        if (nameTypes.Count == 0)
        {
            return [];
        }

        // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
        // internal/checker/checker.go resolveMappedTypeMembers / addMemberForKeyType.
        // A remapped union creates one property per name constituent while every resulting
        // property uses the original iteration key in its value template.
        var value = ResolveMappedPropertyValue(mapped, keyType, sourcePropertyType, templateMapper);
        var properties = new List<TsProperty>(nameTypes.Count);
        foreach (var nameTypeCandidate in nameTypes)
        {
            var name = UnquoteLiteralKey(nameTypeCandidate);
            if (name is not null)
            {
                properties.Add(new TsProperty(name, value, isOptional, isReadonly));
            }
        }

        return properties;
    }

    private static TsType ResolveMappedPropertyValue(
        MappedType mapped,
        TsType keyType,
        TsType? sourcePropertyType,
        TypeMapper? templateMapper = null)
    {
        var value = sourcePropertyType is not null
            ? sourcePropertyType is ArrayType or TupleType
                ? Checker.MaterializeNestedDeferredTypes(sourcePropertyType)
                : sourcePropertyType
            : mapped.ValueType is null
                ? PrimitiveType.Any
                : SubstituteMappedParameter(mapped, keyType, templateMapper);
        return value;
    }

    private static IReadOnlyList<TsType> EnumerateMappedPropertyNameTypes(TsType rawNameType)
    {
        var result = new List<TsType>();
        var active = new HashSet<TsType>(ReferenceEqualityComparer.Instance);
        Collect(rawNameType, result, active);
        return result;

        static void Collect(TsType rawType, List<TsType> output, HashSet<TsType> active)
        {
            var type = TypeRelations.Materialize(rawType);
            if (type.IsNever || !active.Add(type))
            {
                return;
            }

            try
            {
                if (type is UnionType union)
                {
                    foreach (var member in union.Types)
                    {
                        Collect(member, output, active);
                    }
                }
                else
                {
                    output.Add(type);
                }
            }
            finally
            {
                active.Remove(type);
            }
        }
    }

    private static void AddMappedProperty(
        List<TsProperty> properties,
        Dictionary<string, int> propertyIndexes,
        TsProperty property)
    {
        if (propertyIndexes.TryGetValue(property.Name, out var existingIndex))
        {
            var existing = properties[existingIndex];
            properties[existingIndex] = existing with
            {
                Type = CombineMappedPropertyTypes(existing.Type, property.Type),
            };
            return;
        }

        propertyIndexes[property.Name] = properties.Count;
        properties.Add(property);
    }

    private static TsType CombineMappedPropertyTypes(TsType left, TsType right)
    {
        var members = new List<TsType>();
        AddMembers(left);
        AddMembers(right);
        members.Sort(CompareMappedUnionMembers);
        return UnionType.CreateFromResolvedTypes(members.ToArray());

        void AddMembers(TsType rawType)
        {
            var type = TypeRelations.Materialize(rawType);
            if (type is UnionType union)
            {
                foreach (var member in union.Types)
                {
                    AddMembers(member);
                }
            }
            else if (!type.IsNever)
            {
                members.Add(type);
            }
        }
    }

    private static int CompareMappedUnionMembers(TsType left, TsType right)
    {
        var leftRank = MappedUnionRank(left);
        var rightRank = MappedUnionRank(right);
        if (leftRank != rightRank)
        {
            return leftRank.CompareTo(rightRank);
        }

        if (left is LiteralType { BaseType.DisplayName: "number" } leftNumber &&
            right is LiteralType { BaseType.DisplayName: "number" } rightNumber &&
            double.TryParse(leftNumber.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var leftValue) &&
            double.TryParse(rightNumber.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rightValue))
        {
            var numericComparison = leftValue.CompareTo(rightValue);
            if (numericComparison != 0)
            {
                return numericComparison;
            }
        }

        return string.CompareOrdinal(left.DisplayName, right.DisplayName);
    }

    private static double MappedUnionRank(TsType rawType) => TypeRelations.Materialize(rawType) switch
    {
        PrimitiveType { DisplayName: "any" or "unknown" } => -2,
        PrimitiveType { DisplayName: "void" } => -1,
        PrimitiveType { DisplayName: "string" } => 0,
        PrimitiveType { DisplayName: "number" } => 1,
        PrimitiveType { DisplayName: "bigint" } => 2,
        PrimitiveType { DisplayName: "boolean" } => 3,
        PrimitiveType { DisplayName: "symbol" } => 4,
        LiteralType { BaseType.DisplayName: "string" } => 0.1,
        LiteralType { BaseType.DisplayName: "number" } => 1.1,
        LiteralType { BaseType.DisplayName: "bigint" } => 2.1,
        LiteralType { BaseType.DisplayName: "boolean" } => 3.1,
        PrimitiveType { DisplayName: "object" } => 6,
        PrimitiveType { DisplayName: "null" } => 30,
        PrimitiveType { DisplayName: "undefined" } => 31,
        _ => 14,
    };

    /// <summary>
    /// Resolves one named property from a mapped type without requiring the entire mapped
    /// object to materialize. The pinned checker instantiates mapped members lazily from
    /// symbol links; this bounded entry point mirrors that behavior for property lookup.
    /// </summary>
    internal static bool TryResolveMappedProperty(
        MappedType mapped,
        string propertyName,
        out TsProperty property)
    {
        TsProperty? sourceProperty = null;
        var matchingKeys = new List<TsType>();
        if (mapped.Constraint is KeyOfType keyOf)
        {
            var source = TypeRelations.Materialize(keyOf.Target);
            if (source is not ObjectType sourceObject)
            {
                property = null!;
                return false;
            }

            foreach (var sourceCandidate in sourceObject.Properties)
            {
                var keyType = StringLiteral(sourceCandidate.Name);
                if (!MappedKeyProducesName(mapped, keyType, propertyName))
                {
                    continue;
                }

                matchingKeys.Add(keyType);
                sourceProperty ??= sourceCandidate;
            }

            if (matchingKeys.Count == 0 &&
                mapped.NameType is null &&
                sourceObject.GetIndexValueType(PrimitiveType.String) is not null)
            {
                matchingKeys.Add(StringLiteral(propertyName));
            }
        }
        else
        {
            var constraint = TypeRelations.Materialize(mapped.Constraint);
            var keyTypes = constraint is UnionType union ? union.Types : [constraint];
            foreach (var key in keyTypes)
            {
                if (key is PrimitiveType { IsAny: true } && mapped.NameType is null ||
                    key is PrimitiveType { DisplayName: "string" } && mapped.NameType is null)
                {
                    matchingKeys.Add(StringLiteral(propertyName));
                }
                else if (TryGetLiteralKey(key, out _) &&
                         MappedKeyProducesName(mapped, key, propertyName))
                {
                    matchingKeys.Add(key);
                }
            }
        }

        if (matchingKeys.Count == 0)
        {
            property = null!;
            return false;
        }

        var isOptional = mapped.IsOptional && !mapped.RemoveOptional ||
            !mapped.RemoveOptional && sourceProperty?.IsOptional == true;
        var isReadonly = mapped.RemoveReadonly ? false : mapped.IsReadonly || sourceProperty?.IsReadonly == true;
        var values = matchingKeys
            .Select(keyType => ResolveMappedPropertyValue(mapped, keyType, sourcePropertyType: null))
            .ToArray();
        var resolvedType = values.Length == 1
            ? values[0]
            : UnionType.CreateFromResolvedTypes(values);
        var resolved = new TsProperty(propertyName, resolvedType, isOptional, isReadonly);

        // Optional mapped properties already include undefined in their resolved type on
        // this bootstrap path; preserve the optional modifier as well for callers such as
        // destructuring that inspect both.
        property = ApplyMappedPropertyModifiers(
            resolved,
            mapped,
            sourceIsOptional: sourceProperty?.IsOptional == true,
            sourceIsReadonly: sourceProperty?.IsReadonly == true);
        return true;
    }

    private static bool MappedKeyProducesName(MappedType mapped, TsType keyType, string propertyName)
    {
        TsType nameType = keyType;
        if (mapped.NameType is not null)
        {
            var mapper = TypeMapper.Simple(mapped.Parameter, keyType);
            nameType = TypeRelations.Materialize(TypeRelations.Substitute(mapped.NameType, mapper));
        }

        foreach (var candidate in EnumerateMappedPropertyNameTypes(nameType))
        {
            if (string.Equals(UnquoteLiteralKey(candidate), propertyName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Projects an intersection constraint containing mapped constituents into the contextual
    /// object view used when checking an argument literal. Concrete mapped members contribute
    /// their materialized properties; unresolved members answer keys lazily from the mapped
    /// template once their key constraint accepts the candidate property name.
    /// Provenance: pinned typescript-go internal/checker/checker.go
    /// getTypeOfPropertyOfContextualTypeEx, getIndexedMappedTypeSubstitutedTypeOfContextualType,
    /// and isExcludedMappedPropertyName.
    /// </summary>
    internal static bool IsMappedIntersectionConstraint(TsType rawConstraint)
    {
        var constraint = TypeRelations.Materialize(rawConstraint);
        return constraint is IntersectionType intersection &&
            TryCollectMappedIntersectionConstituents(intersection, out _, out var mappedConstraint) &&
            mappedConstraint is not null;
    }

    internal static bool TryCreateMappedIntersectionContext(TsType rawConstraint, out ObjectType context)
    {
        context = null!;
        var constraint = TypeRelations.Materialize(rawConstraint);
        if (constraint is not IntersectionType intersection ||
            !TryCollectMappedIntersectionConstituents(intersection, out var constituents, out var mappedConstraint) ||
            mappedConstraint is null)
        {
            return false;
        }

        context = CreateMappedIntersectionContext(constituents);
        return true;
    }

    internal static bool TryCreateMappedIntersectionObjectView(
        IntersectionType intersection,
        string aliasDisplayName,
        out ObjectType view)
    {
        view = null!;
        if (intersection.Types.Count < 2 ||
            !TryCollectMappedIntersectionConstituents(intersection, out var constituents, out var mappedConstraint) ||
            mappedConstraint is null)
        {
            return false;
        }

        var context = CreateMappedIntersectionContext(constituents);
        intersection.AliasDisplayName ??= aliasDisplayName;
        view = new ObjectType(
            null,
            () => context.Properties,
            aliasDisplayName: aliasDisplayName)
        {
            MappedIntersectionSource = intersection,
        };
        view.IndexValueType = new IntersectionAwareIndexedAccess(view, mappedConstraint);
        return true;
    }

    private static bool TryCollectMappedIntersectionConstituents(
        IntersectionType intersection,
        out List<TsType> constituents,
        out TsType? mappedConstraint)
    {
        var collected = new List<TsType>(intersection.Types.Count);
        mappedConstraint = null;
        var hasMapped = false;
        if (intersection.Types.Any(static member =>
                member is ConditionalType or MappedType { NameType: not null }))
        {
            constituents = null!;
            return false;
        }

        foreach (var rawMember in intersection.Types)
        {
            var member = TypeRelations.Materialize(rawMember);
            if (member is MappedType mapped)
            {
                if (mapped.NameType is not null)
                {
                    constituents = null!;
                    return false;
                }

                hasMapped = true;
                mappedConstraint ??= mapped.Constraint;
                collected.Add(mapped);
                continue;
            }

            if (member is ObjectType objectType)
            {
                collected.Add(objectType);
                continue;
            }

            constituents = null!;
            return false;
        }

        if (!hasMapped)
        {
            constituents = null!;
            return false;
        }

        constituents = collected;
        return true;
    }

    private static ObjectType CreateMappedIntersectionContext(IReadOnlyList<TsType> constituents)
    {
        var propertyOrder = new List<string>();
        var propertiesByName = new Dictionary<string, TsProperty>(StringComparer.Ordinal);
        foreach (var constituent in constituents)
        {
            if (constituent is not ObjectType objectConstituent)
            {
                continue;
            }

            foreach (var property in objectConstituent.Properties)
            {
                if (propertiesByName.TryGetValue(property.Name, out var existing))
                {
                    propertiesByName[property.Name] = property with
                    {
                        Type = IntersectionType.CreateNormalized([existing.Type, property.Type]),
                        IsOptional = existing.IsOptional && property.IsOptional,
                        IsReadonly = existing.IsReadonly || property.IsReadonly,
                    };
                }
                else
                {
                    propertyOrder.Add(property.Name);
                    propertiesByName[property.Name] = property;
                }
            }
        }

        var properties = propertyOrder.Select(name => propertiesByName[name]).ToArray();
        return new ObjectType(null, () => properties)
        {
            IndexValueResolver = keyType => ResolveMappedIntersectionContextIndex(constituents, keyType),
        };
    }

    private static TsType? ResolveMappedIntersectionContextIndex(IReadOnlyList<TsType> constituents, TsType rawKeyType)
    {
        var keyType = TypeRelations.Materialize(rawKeyType);
        if (!TryGetLiteralKey(keyType, out _) &&
            keyType is not PrimitiveType { DisplayName: "string" or "number" or "symbol" })
        {
            return null;
        }

        var contributions = new List<TsType>();
        foreach (var constituent in constituents)
        {
            switch (constituent)
            {
                case MappedType mapped:
                    if (TryGetContextualMappedPropertyType(mapped, keyType, out var mappedType))
                    {
                        contributions.Add(mappedType);
                    }

                    break;
                case ObjectType obj:
                    if (TryGetObjectContextProperty(obj, keyType, out var objectType))
                    {
                        contributions.Add(objectType);
                    }

                    break;
            }
        }

        if (contributions.Count == 0)
        {
            return null;
        }

        return contributions.Count == 1
            ? contributions[0]
            : IntersectionType.CreateNormalized(contributions);
    }

    private static bool TryGetObjectContextProperty(ObjectType obj, TsType keyType, out TsType propertyType)
    {
        if (TryGetLiteralKey(keyType, out var keyName))
        {
            var property = obj.GetProperty(keyName);
            if (property is not null)
            {
                propertyType = property.IsOptional && TypeRelations.StrictNullChecks
                    ? new UnionType([property.Type, PrimitiveType.Undefined])
                    : property.Type;
                return true;
            }
        }

        var indexKey = keyType is LiteralType literal ? literal.BaseType : keyType;
        propertyType = obj.GetIndexValueType(indexKey) ?? obj.IndexValueType!;
        return propertyType is not null;
    }

    private static bool TryGetContextualMappedPropertyType(MappedType mapped, TsType keyType, out TsType propertyType)
    {
        propertyType = null!;
        if (mapped.NameType is not null ||
            !TryGetLiteralKey(keyType, out _) &&
            keyType is not PrimitiveType { DisplayName: "string" or "number" or "symbol" })
        {
            return false;
        }

        var constraint = TypeRelations.Materialize(mapped.Constraint);
        if (IsExcludedMappedPropertyName(constraint, keyType, 0))
        {
            return false;
        }

        var baseConstraint = GetMappedContextualBaseConstraint(constraint, 0);
        if (baseConstraint is not null && !TypeRelations.IsAssignableTo(keyType, baseConstraint))
        {
            return false;
        }

        var template = mapped.ValueType is null
            ? PrimitiveType.Any
            : TypeRelations.Substitute(mapped.ValueType, TypeMapper.Simple(mapped.Parameter, keyType));
        var materialized = Checker.MaterializeNestedDeferredTypes(template);
        if (mapped.IsOptional && !mapped.RemoveOptional &&
            !(materialized is UnionType existing &&
              existing.Types.Any(static member => member is PrimitiveType { DisplayName: "undefined" })))
        {
            materialized = new UnionType([materialized, PrimitiveType.Undefined]);
        }

        propertyType = materialized;
        return true;
    }

    internal static TsType? GetMappedIntersectionIndexedAccessConstraint(IntersectionAwareIndexedAccess access)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go
        // getConstraintOfIndexedAccess / substituteIndexedMappedType; generic mapped
        // constituents contribute their instantiated templates to a read-position access.
        var obj = TypeRelations.Materialize(access.ObjectType);
        if (obj is ObjectType { MappedIntersectionSource: { } sourceIntersection })
        {
            obj = sourceIntersection;
        }

        if (obj is not IntersectionType intersection)
        {
            return null;
        }

        var index = TypeRelations.Materialize(access.IndexType);
        var parts = new List<TsType>();
        foreach (var rawMember in intersection.Types)
        {
            var member = TypeRelations.Materialize(rawMember);
            switch (member)
            {
                case MappedType mapped:
                {
                    var mappedConstraint = TypeRelations.Materialize(mapped.Constraint);
                    var hasConcreteLiteralKeys = mappedConstraint is LiteralType ||
                        mappedConstraint is UnionType mappedKeyUnion &&
                        mappedKeyUnion.Types.All(static key => key is LiteralType);
                    if (hasConcreteLiteralKeys &&
                        !TypeRelations.IsAssignableTo(index, mappedConstraint))
                    {
                        break;
                    }

                    TsType template = mapped.ValueType is null
                        ? PrimitiveType.Any
                        : SubstituteMappedParameter(mapped, index);
                    if (mapped.IsOptional && !mapped.RemoveOptional &&
                        !(template is UnionType existing &&
                          existing.Types.Any(static type => type is PrimitiveType { DisplayName: "undefined" })))
                    {
                        template = new UnionType([template, PrimitiveType.Undefined]);
                    }

                    parts.Add(template);
                    break;
                }
                case ObjectType objectType when objectType.GetIndexValueType(index) is { } objectValue:
                    parts.Add(objectValue);
                    break;
            }
        }

        return parts.Count switch
        {
            0 => null,
            1 => parts[0],
            _ => IntersectionType.CreateNormalized(parts),
        };
    }

    private static bool IsExcludedMappedPropertyName(TsType rawConstraint, TsType keyType, int depth)
    {
        if (depth > 8)
        {
            return false;
        }

        var constraint = TypeRelations.Materialize(rawConstraint);
        if (constraint is ConditionalType conditional &&
            TypeRelations.Materialize(conditional.TrueType) is PrimitiveType { IsNever: true })
        {
            var checkType = TypeRelations.Materialize(conditional.CheckType);
            var falseType = TypeRelations.Materialize(conditional.FalseType);
            var sameCheckedBranch = ReferenceEquals(checkType, falseType) ||
                checkType is KeyOfType checkKeyOf &&
                falseType is KeyOfType falseKeyOf &&
                (ReferenceEquals(checkKeyOf.Target, falseKeyOf.Target) ||
                 TypeRelations.AreEqual(checkKeyOf.Target, falseKeyOf.Target));
            if (sameCheckedBranch && TypeRelations.IsAssignableTo(keyType, conditional.ExtendsType))
            {
                return true;
            }
        }

        if (constraint is IntersectionType intersection)
        {
            return intersection.Types.Any(member => IsExcludedMappedPropertyName(member, keyType, depth + 1));
        }

        return false;
    }

    private static TsType? GetMappedContextualBaseConstraint(TsType rawConstraint, int depth)
    {
        if (depth > 8)
        {
            return rawConstraint;
        }

        var constraint = TypeRelations.Materialize(rawConstraint);
        switch (constraint)
        {
            case KeyOfType keyOf:
                return ResolveKeyOf(keyOf) ?? new UnionType([PrimitiveType.String, PrimitiveType.Number, PrimitiveType.Symbol]);
            case ConditionalType conditional:
            {
                // Provenance: pinned typescript-go internal/checker/checker.go
                // getDefaultConstraintOfConditionalType unions the non-any branch constraints.
                var trueConstraint = TypeRelations.Materialize(conditional.TrueType);
                var falseConstraint = TypeRelations.Materialize(conditional.FalseType);
                if (trueConstraint is PrimitiveType { IsAny: true })
                {
                    return GetMappedContextualBaseConstraint(falseConstraint, depth + 1);
                }

                if (falseConstraint is PrimitiveType { IsAny: true })
                {
                    return GetMappedContextualBaseConstraint(trueConstraint, depth + 1);
                }

                var trueBase = GetMappedContextualBaseConstraint(trueConstraint, depth + 1);
                var falseBase = GetMappedContextualBaseConstraint(falseConstraint, depth + 1);
                return trueBase is null
                    ? falseBase
                    : falseBase is null ? trueBase : new UnionType([trueBase, falseBase]);
            }
            case IntersectionType intersection:
            {
                var bases = intersection.Types
                    .Select(member => GetMappedContextualBaseConstraint(member, depth + 1))
                    .Where(static member => member is not null)
                    .Select(static member => member!)
                    .ToArray();
                return bases.Length == 0 ? null : IntersectionType.CreateNormalized(bases);
            }
            case TypeParameterType { ActualConstraint: { } actualConstraint } parameter when
                !ReferenceEquals(actualConstraint, parameter):
                return GetMappedContextualBaseConstraint(actualConstraint, depth + 1);
            default:
                return constraint;
        }
    }

    private static TsType SubstituteMappedParameter(MappedType mapped, TsType keyType, TypeMapper? templateMapper = null)
    {
        var mapper = templateMapper ?? TypeMapper.Simple(mapped.Parameter, keyType);
        var value = mapped.ValueType is null
            ? TypeRelations.Materialize(mapped.Constraint is KeyOfType keyOf ? keyOf.Target : PrimitiveType.Any)
            : TypeRelations.Substitute(mapped.ValueType, mapper);
        var materialized = Checker.MaterializeNestedDeferredTypes(value);
        if (mapped.IsOptional && !mapped.RemoveOptional && materialized is not UnionType union || mapped.IsOptional && !mapped.RemoveOptional && materialized is UnionType u2 && !u2.Types.Any(static t => t is PrimitiveType { DisplayName: "undefined" }))
        {
            return new UnionType([materialized, PrimitiveType.Undefined]);
        }

        return materialized;
    }

    private static TypeMapper CreateInferenceMapper(
        Dictionary<object, InferTypePlaceholder> sources,
        IReadOnlyDictionary<object, TsType> bindings)
    {
        if (sources.Count == 0)
        {
            return TypeMapper.Unknown;
        }

        var sourceTypes = new List<TsType>(sources.Count);
        var targets = new List<TsType>(sources.Count);
        foreach (var source in sources.Values)
        {
            if (bindings.TryGetValue(source.Identity, out var target))
            {
                sourceTypes.Add(source);
                targets.Add(target);
            }
        }

        return sourceTypes.Count == 0
            ? TypeMapper.Unknown
            : TypeMapper.Create(sourceTypes, targets);
    }

    /// <summary>
    /// Infers the placeholder types for a template literal conditional pattern from a source
    /// string literal or template literal type. Mirrors the pinned checker's
    /// inferFromLiteralPartsToTemplateLiteral algorithm.
    /// </summary>
    internal static IReadOnlyList<TsType>? InferTemplateLiteral(TsType rawSource, TemplateLiteralType target)
    {
        var source = TypeRelations.Materialize(rawSource);
        if (source is LiteralType { BaseType.DisplayName: "string" } stringLiteral)
        {
            return InferFromLiteralPartsToTemplateLiteral(
                [TemplateLiteralFormatting.GetStringLiteralValue(stringLiteral)],
                null,
                target);
        }

        if (source is TemplateLiteralType sourceTemplate)
        {
            if (TemplateLiteralTypes.TextsEqual(sourceTemplate.Texts, target.Texts))
            {
                var inferred = new TsType[sourceTemplate.Types.Count];
                for (var i = 0; i < inferred.Length; i++)
                {
                    var sourceType = sourceTemplate.Types[i];
                    var targetType = target.Types[i];
                    inferred[i] = TypeRelations.IsAssignableTo(
                        GetBaseConstraintOrType(sourceType),
                        GetBaseConstraintOrType(targetType))
                        ? sourceType
                        : GetStringLikeTypeForType(sourceType);
                }

                return inferred;
            }

            return InferFromLiteralPartsToTemplateLiteral(sourceTemplate.Texts, sourceTemplate.Types, target);
        }

        return null;
    }

    /// <summary>
    /// Converts a template-literal capture to the literal kind required by an explicit infer
    /// constraint (for example <c>infer N extends number</c> over <c>"123"</c>).
    /// </summary>
    internal static TsType? ConvertTemplateLiteralInference(TsType match, TsType constraint)
    {
        if (TypeRelations.IsAssignableTo(match, constraint))
        {
            return match;
        }

        if (match is not LiteralType { BaseType.DisplayName: "string" } stringLiteral)
        {
            return null;
        }

        var value = TemplateLiteralFormatting.GetStringLiteralValue(stringLiteral);
        if (TemplateLiteralTypes.IsValidNumberString(value))
        {
            var numberLiteral = new LiteralType(
                new ExpressionSyntaxValue(TemplateLiteralFormatting.FormatNumberLiteral(value)),
                PrimitiveType.Number);
            if (TypeRelations.IsAssignableTo(numberLiteral, constraint))
            {
                return numberLiteral;
            }
        }

        if (TemplateLiteralTypes.IsValidBigIntString(value))
        {
            var bigintLiteral = TemplateLiteralFormatting.CreateBigIntLiteralType(
                TemplateLiteralFormatting.FormatBigIntValue(value));
            if (TypeRelations.IsAssignableTo(bigintLiteral, constraint))
            {
                return bigintLiteral;
            }
        }

        if (value is "true" or "false")
        {
            var booleanLiteral = TemplateLiteralFormatting.CreateBooleanLiteral(value == "true");
            if (TypeRelations.IsAssignableTo(booleanLiteral, constraint))
            {
                return booleanLiteral;
            }
        }

        if (value == "null" && TypeRelations.IsAssignableTo(PrimitiveType.Null, constraint))
        {
            return PrimitiveType.Null;
        }

        if (value == "undefined" && TypeRelations.IsAssignableTo(PrimitiveType.Undefined, constraint))
        {
            return PrimitiveType.Undefined;
        }

        return null;
    }

    private static TsType GetBaseConstraintOrType(TsType rawType, int depth = 0)
    {
        var type = TypeRelations.Materialize(rawType);
        if (depth < 16)
        {
            if (type is TypeParameterType { ActualConstraint: { } typeConstraint })
            {
                return GetBaseConstraintOrType(typeConstraint, depth + 1);
            }

            if (type is InferTypePlaceholder { Constraint: { } inferConstraint })
            {
                return GetBaseConstraintOrType(inferConstraint, depth + 1);
            }
        }

        return type;
    }

    private static TsType GetStringLikeTypeForType(TsType type)
    {
        var flags = TypeFlagsClassifier.GetFlags(type);
        if ((flags & (TypeFlags.Any | TypeFlags.StringLike)) != 0)
        {
            return type;
        }

        return TemplateLiteralTypes.Create(["", ""], [type]);
    }

    private static IReadOnlyList<TsType>? InferFromLiteralPartsToTemplateLiteral(
        IReadOnlyList<string> sourceTexts,
        IReadOnlyList<TsType>? sourceTypes,
        TemplateLiteralType target)
    {
        var lastSourceIndex = sourceTexts.Count - 1;
        if (lastSourceIndex < 0)
        {
            return null;
        }

        var sourceStartText = sourceTexts[0];
        var sourceEndText = sourceTexts[lastSourceIndex];
        var targetTexts = target.Texts;
        var lastTargetIndex = targetTexts.Count - 1;
        var targetStartText = targetTexts[0];
        var targetEndText = targetTexts[lastTargetIndex];
        if ((lastSourceIndex == 0 &&
             sourceStartText.Length < targetStartText.Length + targetEndText.Length) ||
            !sourceStartText.StartsWith(targetStartText, StringComparison.Ordinal) ||
            !sourceEndText.EndsWith(targetEndText, StringComparison.Ordinal))
        {
            return null;
        }

        var remainingEndText = sourceEndText[..(sourceEndText.Length - targetEndText.Length)];
        var seg = 0;
        var pos = targetStartText.Length;
        var matches = new List<TsType>();

        string GetSourceText(int index) => index < lastSourceIndex ? sourceTexts[index] : remainingEndText;

        void AddMatch(int s, int p)
        {
            TsType matchType;
            if (s == seg)
            {
                matchType = TemplateLiteralFormatting.CreateStringLiteral(GetSourceText(s)[pos..p]);
            }
            else
            {
                var matchTexts = new string[s - seg + 1];
                matchTexts[0] = sourceTexts[seg][pos..];
                for (var i = seg + 1; i < s; i++)
                {
                    matchTexts[i - seg] = sourceTexts[i];
                }

                matchTexts[^1] = GetSourceText(s)[..p];
                var placeholderTypes = new TsType[s - seg];
                if (sourceTypes is not null)
                {
                    for (var i = 0; i < placeholderTypes.Length; i++)
                    {
                        placeholderTypes[i] = sourceTypes[seg + i];
                    }
                }

                matchType = TemplateLiteralTypes.Create(matchTexts, placeholderTypes);
            }

            matches.Add(matchType);
            seg = s;
            pos = p;
        }

        for (var i = 1; i < lastTargetIndex; i++)
        {
            var delimiter = targetTexts[i];
            if (delimiter.Length > 0)
            {
                var s = seg;
                var p = pos;
                while (true)
                {
                    var source = GetSourceText(s);
                    var found = source.IndexOf(delimiter, p, StringComparison.Ordinal);
                    if (found >= 0)
                    {
                        p = found;
                        break;
                    }

                    s++;
                    if (s >= sourceTexts.Count)
                    {
                        return null;
                    }

                    p = 0;
                }

                AddMatch(s, p);
                pos += delimiter.Length;
            }
            else
            {
                var source = GetSourceText(seg);
                if (pos < source.Length)
                {
                    var size = char.IsHighSurrogate(source[pos]) &&
                        pos + 1 < source.Length &&
                        char.IsLowSurrogate(source[pos + 1])
                        ? 2
                        : 1;
                    AddMatch(seg, pos + size);
                }
                else if (seg < lastSourceIndex)
                {
                    AddMatch(seg + 1, 0);
                }
                else
                {
                    return null;
                }
            }
        }

        var finalSourceText = GetSourceText(lastSourceIndex);
        AddMatch(lastSourceIndex, finalSourceText.Length);
        return matches;
    }

    private static bool InferFromPattern(
        TsType checkType,
        TsType pattern,
        Dictionary<object, TsType> bindings,
        Dictionary<object, InferTypePlaceholder>? sources = null)
    {
        pattern = TypeRelations.Materialize(pattern);
        if (pattern is InferTypePlaceholder infer)
        {
            if (infer.Constraint is not null && !TypeRelations.IsAssignableTo(checkType, infer.Constraint))
            {
                return false;
            }

            bindings[infer.Identity] = checkType;
            sources?.TryAdd(infer.Identity, infer);
            return true;
        }

        if (pattern is ArrayType patternArray)
        {
            if (checkType is ArrayType checkArray)
            {
                return InferFromPattern(checkArray.ElementType, patternArray.ElementType, bindings, sources);
            }

            if (checkType is TupleType checkTuple)
            {
                var elementType = checkTuple.ElementTypes.Count == 0 ? (TsType)PrimitiveType.Never : new UnionType(checkTuple.ElementTypes);
                return InferFromPattern(elementType, patternArray.ElementType, bindings, sources);
            }

            return false;
        }

        if (pattern is TupleType patternTuple)
        {
            if (checkType is not TupleType checkTuple)
            {
                return false;
            }

            var restIndex = FindTupleRestIndex(patternTuple);
            var fixedCount = restIndex < 0 ? patternTuple.ElementTypes.Count : restIndex;
            if (restIndex < 0 && checkTuple.ElementTypes.Count != patternTuple.ElementTypes.Count ||
                checkTuple.ElementTypes.Count < fixedCount)
            {
                return false;
            }

            for (var i = 0; i < fixedCount; i++)
            {
                if (!InferFromPattern(checkTuple.ElementTypes[i], patternTuple.ElementTypes[i], bindings, sources))
                {
                    return false;
                }
            }

            if (restIndex >= 0)
            {
                var remaining = new TsType[checkTuple.ElementTypes.Count - fixedCount];
                for (var i = 0; i < remaining.Length; i++)
                {
                    remaining[i] = checkTuple.ElementTypes[fixedCount + i];
                }

                var restValue = new TupleType(remaining, checkTuple.IsReadonly);
                if (!InferFromPattern(restValue, patternTuple.ElementTypes[restIndex], bindings, sources))
                {
                    return false;
                }
            }

            return true;
        }

        if (pattern is TemplateLiteralType patternTemplate)
        {
            var matches = InferTemplateLiteral(checkType, patternTemplate);
            if (matches is null)
            {
                return false;
            }

            for (var i = 0; i < Math.Min(matches.Count, patternTemplate.Types.Count); i++)
            {
                var match = matches[i];
                if (patternTemplate.Types[i] is InferTypePlaceholder { Constraint: { } constraint } &&
                    !TypeRelations.IsAssignableTo(match, constraint) &&
                    ConvertTemplateLiteralInference(match, constraint) is { } converted)
                {
                    match = converted;
                }

                if (!InferFromPattern(match, patternTemplate.Types[i], bindings, sources))
                {
                    return false;
                }
            }

            return true;
        }

        if (pattern is IntersectionType patternIntersection)
        {
            foreach (var member in patternIntersection.Types)
            {
                if (!InferFromPattern(checkType, member, bindings, sources))
                {
                    return false;
                }
            }

            return true;
        }

        if (pattern is FunctionType patternFunction && checkType is FunctionType checkFunction)
        {
            if (patternFunction.TypePredicate is { } patternPredicate &&
                checkFunction.TypePredicate is { } checkPredicate &&
                !InferFromPattern(checkPredicate.AssertedType, patternPredicate.AssertedType, bindings, sources))
            {
                return false;
            }

            if (!InferFromPattern(checkFunction.ReturnType, patternFunction.ReturnType, bindings, sources))
            {
                return false;
            }

            for (var i = 0; i < Math.Min(patternFunction.Parameters.Count, checkFunction.Parameters.Count); i++)
            {
                if (!InferFromPattern(checkFunction.Parameters[i].Type, patternFunction.Parameters[i].Type, bindings, sources))
                {
                    return false;
                }
            }

            return true;
        }

        if (pattern is ObjectType patternObject && checkType is ObjectType checkObject)
        {
            foreach (var patternProperty in patternObject.Properties)
            {
                var checkProperty = checkObject.GetProperty(patternProperty.Name);
                if (checkProperty is not null && !InferFromPattern(checkProperty.Type, patternProperty.Type, bindings, sources))
                {
                    return false;
                }
            }

            return true;
        }

        return true;
    }

    internal static int FindTupleRestIndex(TupleType tuple)
    {
        if (tuple.RestElements is null)
        {
            return -1;
        }

        for (var i = 0; i < tuple.RestElements.Count && i < tuple.ElementTypes.Count; i++)
        {
            if (tuple.RestElements[i])
            {
                return i;
            }
        }

        return -1;
    }

    private static TsType ProjectTupleRestElement(TsType rawRestType)
    {
        var restType = TypeRelations.Materialize(rawRestType);
        if (restType is TypeParameterType parameter &&
            (parameter.ActualConstraint ?? parameter.Constraint) is { } constraint)
        {
            var projectedConstraint = ProjectTupleRestElement(constraint);
            if (!ReferenceEquals(projectedConstraint, constraint))
            {
                return projectedConstraint;
            }
        }

        if (restType is ArrayType array)
        {
            return array.ElementType;
        }

        if (restType is ObjectType { ArrayElementType: { } arrayElementType })
        {
            return arrayElementType;
        }

        if (restType is UnionType union)
        {
            var members = union.Types.Select(ProjectTupleRestElement).ToArray();
            return members.Length switch
            {
                0 => PrimitiveType.Never,
                1 => members[0],
                _ => new UnionType(members),
            };
        }

        if (restType is IntersectionType intersection)
        {
            var members = intersection.Types.Select(ProjectTupleRestElement).ToArray();
            return members.Length switch
            {
                0 => PrimitiveType.Unknown,
                1 => members[0],
                _ => new IntersectionType(members),
            };
        }

        if (restType is TupleType tuple)
        {
            var elements = new List<TsType>(tuple.ElementTypes.Count + 1);
            for (var i = 0; i < tuple.ElementTypes.Count; i++)
            {
                var element = tuple.ElementTypes[i];
                elements.Add(tuple.IsRestElement(i)
                    ? ProjectTupleRestElement(element)
                    : element);
                if (tuple.IsOptionalElement(i))
                {
                    elements.Add(PrimitiveType.Undefined);
                }
            }

            return elements.Count switch
            {
                0 => PrimitiveType.Undefined,
                1 => elements[0],
                _ => new UnionType(elements),
            };
        }

        return restType;
    }

    [ThreadStatic]
    private static List<TsType>? t_containsUnresolvedPath;

    [ThreadStatic]
    private static bool t_containsUnresolvedSawProvisional;

    [ThreadStatic]
    private static bool t_containsUnresolvedHitDepthLimit;

    public static bool ContainsUnresolved(TsType type)
    {
        // Scalar types dominate daily queries and need neither path storage nor recursion.
        switch (type)
        {
            case TypeParameterType:
                return true;
            case InferTypePlaceholder:
                return true;
            case NoInferType noInfer:
                return ContainsUnresolved(noInfer.Inner);
            case TemplateLiteralType:
            case ConditionalType:
                break;
            case DeferredType:
            case PrimitiveType:
            case LiteralType:
            case EnumType:
            case OpaqueType:
            case ErrorType:
                return false;
        }

        var path = t_containsUnresolvedPath ??= new List<TsType>(32);
        var baseIndex = path.Count;
        var cached = type.ContainsUnresolvedCache;
        if (cached != 0)
        {
            return cached == 2;
        }

        var outerSawProvisional = t_containsUnresolvedSawProvisional;
        var outerHitDepthLimit = t_containsUnresolvedHitDepthLimit;
        t_containsUnresolvedSawProvisional = false;
        t_containsUnresolvedHitDepthLimit = false;
        try
        {
            var result = ContainsUnresolved(
                type,
                path,
                baseIndex,
                boundTypeParameterIdentities: null,
                depth: 0,
                includeDeferredOperands: false);
            if (!t_containsUnresolvedSawProvisional && !t_containsUnresolvedHitDepthLimit)
            {
                type.ContainsUnresolvedCache = result ? (sbyte)2 : (sbyte)1;
            }

            return result;
        }
        finally
        {
            t_containsUnresolvedSawProvisional = outerSawProvisional;
            t_containsUnresolvedHitDepthLimit = outerHitDepthLimit;
            if (path.Count > baseIndex)
            {
                path.RemoveRange(baseIndex, path.Count - baseIndex);
            }
        }
    }

    private static bool ContainsUnresolved(
        TsType type,
        List<TsType> active,
        int baseIndex,
        HashSet<object>? boundTypeParameterIdentities,
        int depth,
        bool includeDeferredOperands)
    {
        if (depth > 512)
        {
            // A capped traversal cannot prove that the remaining graph is resolved. Treat
            // it conservatively and let the public entry skip memoization for this query.
            t_containsUnresolvedHitDepthLimit = true;
            return true;
        }

        switch (type)
        {
            case TypeParameterType parameter:
                return boundTypeParameterIdentities is null || !boundTypeParameterIdentities.Contains(parameter.Identity);
            case InferTypePlaceholder:
                return true;
            case NoInferType noInfer:
                return ContainsUnresolved(
                    noInfer.Inner,
                    active,
                    baseIndex,
                    boundTypeParameterIdentities,
                    depth + 1,
                    includeDeferredOperands);
            case TemplateLiteralType:
            case ConditionalType:
                break;
            case DeferredType when includeDeferredOperands:
                var materializedDeferred = TypeRelations.Materialize(type);
                return ReferenceEquals(materializedDeferred, type) ||
                    ContainsUnresolved(
                        materializedDeferred,
                        active,
                        baseIndex,
                        boundTypeParameterIdentities,
                        depth + 1,
                        includeDeferredOperands);
            case DeferredType:
            case PrimitiveType:
            case LiteralType:
            case EnumType:
            case OpaqueType:
            case ErrorType:
                return false;
        }

        for (var i = baseIndex; i < active.Count; i++)
        {
            if (ReferenceEquals(active[i], type))
            {
                return false;
            }
        }

        active.Add(type);
        try
        {
            switch (type)
            {
                case ArrayType array:
                    return ContainsUnresolved(
                        array.ElementType,
                        active,
                        baseIndex,
                        boundTypeParameterIdentities,
                        depth + 1,
                        includeDeferredOperands);
                case TupleType tuple:
                    for (var i = 0; i < tuple.ElementTypes.Count; i++)
                    {
                        if (ContainsUnresolved(
                                tuple.ElementTypes[i],
                                active,
                                baseIndex,
                                boundTypeParameterIdentities,
                                depth + 1,
                                includeDeferredOperands))
                        {
                            return true;
                        }
                    }

                    return false;
                case UnionType union:
                    for (var i = 0; i < union.Types.Count; i++)
                    {
                        if (ContainsUnresolved(
                                union.Types[i],
                                active,
                                baseIndex,
                                boundTypeParameterIdentities,
                                depth + 1,
                                includeDeferredOperands))
                        {
                            return true;
                        }
                    }

                    return false;
                case IntersectionType intersection:
                    for (var i = 0; i < intersection.Types.Count; i++)
                    {
                        if (ContainsUnresolved(
                                intersection.Types[i],
                                active,
                                baseIndex,
                                boundTypeParameterIdentities,
                                depth + 1,
                                includeDeferredOperands))
                        {
                            return true;
                        }
                    }

                    return false;
                case TemplateLiteralType templateLiteral:
                    for (var i = 0; i < templateLiteral.Types.Count; i++)
                    {
                        if (ContainsUnresolved(
                                templateLiteral.Types[i],
                                active,
                                baseIndex,
                                boundTypeParameterIdentities,
                                depth + 1,
                                includeDeferredOperands))
                        {
                            return true;
                        }
                    }

                    return false;
                case ConditionalType conditional:
                    // A conditional stays deferred when an operand still references a free type
                    // parameter (for example the mapped key K in Exclude<keyof T, K>).
                    // Do not treat that deferred wrapper as resolved merely because it is nested
                    // inside a union key constraint.
                    if (ContainsUnresolved(
                            conditional.CheckType,
                            active,
                            baseIndex,
                            boundTypeParameterIdentities,
                            depth + 1,
                            includeDeferredOperands) ||
                        ContainsUnresolved(
                            conditional.ExtendsType,
                            active,
                            baseIndex,
                            boundTypeParameterIdentities,
                            depth + 1,
                            includeDeferredOperands))
                    {
                        return true;
                    }

                    if (conditional.ResolvedTrueType is { } trueType &&
                        ContainsUnresolved(
                            trueType,
                            active,
                            baseIndex,
                            boundTypeParameterIdentities,
                            depth + 1,
                            includeDeferredOperands))
                    {
                        return true;
                    }

                    return conditional.ResolvedFalseType is { } falseType &&
                        ContainsUnresolved(
                            falseType,
                            active,
                            baseIndex,
                            boundTypeParameterIdentities,
                            depth + 1,
                            includeDeferredOperands);
                case FunctionType function:
                    return ContainsUnresolvedFunction(
                        function,
                        active,
                        baseIndex,
                        boundTypeParameterIdentities,
                        depth,
                        includeDeferredOperands);
                case ConstructorType constructor:
                    return ContainsUnresolvedConstructor(
                        constructor,
                        active,
                        baseIndex,
                        boundTypeParameterIdentities,
                        depth,
                        includeDeferredOperands);
                case ObjectType obj:
                    if (obj.MappedIntersectionSource is { } mappedIntersectionSource)
                    {
                        return ContainsUnresolved(
                            mappedIntersectionSource,
                            active,
                            baseIndex,
                            boundTypeParameterIdentities,
                            depth + 1,
                            includeDeferredOperands);
                    }

                    var properties = obj.Properties;
                    if (ReferenceEquals(properties, ProvisionalTypeList<TsProperty>.Instance))
                    {
                        t_containsUnresolvedSawProvisional = true;
                        return false;
                    }

                    for (var i = 0; i < properties.Count; i++)
                    {
                        if (ContainsUnresolved(
                                properties[i].Type,
                                active,
                                baseIndex,
                                boundTypeParameterIdentities,
                                depth + 1,
                                includeDeferredOperands))
                        {
                            return true;
                        }
                    }

                    return false;
                default:
                    return false;
            }
        }
        finally
        {
            active.RemoveAt(active.Count - 1);
        }
    }

    private static bool ContainsUnresolvedFunction(
        FunctionType function,
        List<TsType> active,
        int baseIndex,
        HashSet<object>? boundTypeParameterIdentities,
        int depth,
        bool includeDeferredOperands)
    {
        var innerBound = AddBoundTypeParameters(boundTypeParameterIdentities, function.TypeParameters);
        if (ContainsUnresolved(
                function.ReturnType,
                active,
                baseIndex,
                innerBound,
                depth + 1,
                includeDeferredOperands))
        {
            return true;
        }

        for (var i = 0; i < function.Parameters.Count; i++)
        {
            if (ContainsUnresolved(
                    function.Parameters[i].Type,
                    active,
                    baseIndex,
                    innerBound,
                    depth + 1,
                    includeDeferredOperands))
            {
                return true;
            }
        }

        return function.TypePredicate is { } predicate &&
            ContainsUnresolved(
                predicate.AssertedType,
                active,
                baseIndex,
                innerBound,
                depth + 1,
                includeDeferredOperands);
    }

    private static bool ContainsUnresolvedConstructor(
        ConstructorType constructor,
        List<TsType> active,
        int baseIndex,
        HashSet<object>? boundTypeParameterIdentities,
        int depth,
        bool includeDeferredOperands)
    {
        var innerBound = AddBoundTypeParameters(boundTypeParameterIdentities, constructor.TypeParameters);
        if (ContainsUnresolved(
                constructor.InstanceType,
                active,
                baseIndex,
                innerBound,
                depth + 1,
                includeDeferredOperands))
        {
            return true;
        }

        for (var i = 0; i < constructor.Parameters.Count; i++)
        {
            if (ContainsUnresolved(
                    constructor.Parameters[i].Type,
                    active,
                    baseIndex,
                    innerBound,
                    depth + 1,
                    includeDeferredOperands))
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<object>? AddBoundTypeParameters(
        HashSet<object>? boundTypeParameterIdentities,
        IReadOnlyList<TypeParameterType> typeParameters)
    {
        if (typeParameters.Count == 0)
        {
            return boundTypeParameterIdentities;
        }

        var expanded = boundTypeParameterIdentities is null
            ? new HashSet<object>(ReferenceEqualityComparer.Instance)
            : new HashSet<object>(boundTypeParameterIdentities, ReferenceEqualityComparer.Instance);
        foreach (var typeParameter in typeParameters)
        {
            expanded.Add(typeParameter.Identity);
        }

        return expanded;
    }

    public static LiteralType StringLiteral(string value) =>
        new(new ExpressionSyntaxValue(JsStringCodec.Quote(value)), PrimitiveType.String);

    public static bool TryGetLiteralKey(TsType type, out string name)
    {
        if (type is LiteralType literal)
        {
            name = Unquote(literal.Value);
            return true;
        }

        name = string.Empty;
        return false;
    }

    public static string? UnquoteLiteralKey(TsType type) => type switch
    {
        LiteralType literal => Unquote(literal.Value),
        _ => null,
    };

    private static IEnumerable<string> KeyNames(TsType keyOf)
    {
        if (keyOf is UnionType union)
        {
            foreach (var member in union.Types)
            {
                if (TryGetLiteralKey(member, out var name))
                {
                    yield return name;
                }
            }

            yield break;
        }

        if (TryGetLiteralKey(keyOf, out var single))
        {
            yield return single;
        }
    }

    public static string Unquote(string value)
    {
        if (value.Length < 2 || value[^1] != value[0] || value[0] is not ('\'' or '"' or '`'))
        {
            return value;
        }

        var bytes = JsStringCodec.FromUtf16String(value);
        var decoded = value[0] == '`'
            ? JsStringLiteralDecoder.DecodeTemplate(bytes)
            : JsStringLiteralDecoder.DecodeQuoted(bytes);
        return decoded.IsValid ? decoded.Value : value[1..^1];
    }
}
