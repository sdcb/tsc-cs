using System.Collections.Immutable;
using System.Globalization;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public abstract class TsType
{
    public abstract string DisplayName { get; }

    public virtual bool IsAny => false;

    public virtual bool IsNever => false;

    public virtual bool IsObjectLike => false;

    public override string ToString() => DisplayName;

    protected static object DistinctKey(TsType type) => type is TupleType ? type : type.DisplayName;
}

/// <summary>
/// A type that still carries an unevaluated type-level computation. The pinned checker defers
/// conditional, mapped, indexed-access and keyof types until their type variables are fixed; this
/// marker lets relations and the checker materialize them on demand.
/// </summary>
public abstract class DeferredType : TsType
{
    internal abstract TsType Materialize();

    internal abstract TsType Substitute(TypeRelations.TypeSubstituter substituter);
}

public sealed class PrimitiveType : TsType
{
    public static readonly PrimitiveType Any = new("any", isAny: true);
    public static readonly PrimitiveType Unknown = new("unknown");
    public static readonly PrimitiveType Number = new("number");
    public static readonly PrimitiveType String = new("string");
    public static readonly PrimitiveType Boolean = new("boolean");
    public static readonly PrimitiveType Void = new("void");
    public static readonly PrimitiveType Undefined = new("undefined");
    public static readonly PrimitiveType Null = new("null");
    public static readonly PrimitiveType Never = new("never", isNever: true);
    public static readonly PrimitiveType BigInt = new("bigint");
    public static readonly PrimitiveType Symbol = new("symbol");
    public static readonly PrimitiveType Object = new("object");

    private PrimitiveType(string name, bool isAny = false, bool isNever = false)
    {
        DisplayName = name;
        IsAny = isAny;
        IsNever = isNever;
    }

    public override string DisplayName { get; }

    public override bool IsAny { get; }

    public override bool IsNever { get; }
}

public sealed class ErrorType : TsType
{
    public static readonly ErrorType Instance = new();

    private ErrorType()
    {
    }

    public override string DisplayName => "error";

    public override bool IsAny => true;
}

public sealed class LiteralType(ExpressionSyntaxValue value, PrimitiveType baseType) : TsType
{
    public string Value { get; } = value.Value;

    public PrimitiveType BaseType { get; } = baseType;

    public override string DisplayName => Value;
}

public readonly record struct ExpressionSyntaxValue(string Value);

public sealed class ArrayType(TsType elementType, bool isReadonly = false) : TsType
{
    public TsType ElementType { get; } = elementType;

    public bool IsReadonly { get; } = isReadonly;

    public override bool IsObjectLike => true;

    public override string DisplayName => IsReadonly ? $"readonly {ElementType.DisplayName}[]" : $"{ElementType.DisplayName}[]";
}

public sealed class TupleType(
    IReadOnlyList<TsType> elementTypes,
    bool isReadonly = false,
    IReadOnlyList<bool>? optionalElements = null,
    IReadOnlyList<TsType>? declaredElementTypes = null) : TsType
{
    public IReadOnlyList<TsType> ElementTypes { get; } = elementTypes;

    public bool IsReadonly { get; } = isReadonly;

    /// <summary>Per-element optional markers from tuple syntax such as <c>[number?]</c>.</summary>
    public IReadOnlyList<bool>? OptionalElements { get; } = optionalElements;

    /// <summary>Element types before the implicit <c>| undefined</c> added to optional elements.</summary>
    public IReadOnlyList<TsType>? DeclaredElementTypes { get; } = declaredElementTypes;

    public bool IsOptionalElement(int index) =>
        OptionalElements is not null && index >= 0 && index < OptionalElements.Count && OptionalElements[index];

    public TupleType WithReadonly(bool isReadonly) =>
        new(ElementTypes, isReadonly, OptionalElements, DeclaredElementTypes);

    public override bool IsObjectLike => true;

    private string? _displayName;

    public override string DisplayName => _displayName ??=
        $"{(IsReadonly ? "readonly " : string.Empty)}[{string.Join(", ", ElementTypes.Select(static type => type.DisplayName))}]";
}

public sealed class UnionType : TsType
{
    public UnionType(IEnumerable<TsType> types)
    {
        var flattened = new List<TsType>();
        foreach (var type in types)
        {
            if (type is UnionType union && union.AliasDisplayName is null)
            {
                flattened.AddRange(union.Types);
            }
            else if (type is not PrimitiveType { IsNever: true })
            {
                flattened.Add(type);
            }
        }

        if (flattened.Any(static type => type.IsAny))
        {
            Types = ImmutableArray.Create<TsType>(PrimitiveType.Any);
            return;
        }

        if (flattened.Any(static type => type is PrimitiveType { DisplayName: "unknown" }))
        {
            Types = ImmutableArray.Create<TsType>(PrimitiveType.Unknown);
            return;
        }

        // Mirrors formatUnionTypes / CompareTypes in the pinned checker: intrinsic and object
        // constituents follow TypeFlags order (for example `object | U`), named objects sort by
        // name ahead of anonymous object literals, and null/undefined print last.
        Types = flattened
            .DistinctBy(DistinctKey)
            .OrderBy(static type => GetUnionRank(type))
            .ThenBy(static type => GetUnionSortName(type), StringComparer.Ordinal)
            .ToImmutableArray();
    }

    public IReadOnlyList<TsType> Types { get; }

    public string? AliasDisplayName { get; internal set; }

    public override string DisplayName => AliasDisplayName ?? string.Join(" | ", Types.Select(static type => type.DisplayName));

    private static double GetUnionRank(TsType type) => type switch
    {
        PrimitiveType { DisplayName: "any" or "unknown" } => -2,
        PrimitiveType { DisplayName: "void" } => -1,
        PrimitiveType { DisplayName: "string" } => 0,
        LiteralType { BaseType.DisplayName: "string" } => 0.1,
        PrimitiveType { DisplayName: "number" } => 1,
        LiteralType { BaseType.DisplayName: "number" } => 1.1,
        PrimitiveType { DisplayName: "bigint" } => 2,
        LiteralType { BaseType.DisplayName: "bigint" } => 2.1,
        PrimitiveType { DisplayName: "boolean" } => 3,
        LiteralType { BaseType.DisplayName: "boolean" } => 3.1,
        PrimitiveType { DisplayName: "symbol" } => 4,
        EnumType => 5,
        PrimitiveType { DisplayName: "object" } => 6,
        TypeParameterType => 7,
        ObjectType obj when (obj.Name ?? obj.AliasDisplayName) is not null => 8,
        ObjectType => 9,
        ArrayType => 10,
        TupleType => 11,
        FunctionType or ConstructorType => 12,
        IntersectionType => 13,
        UnionType { AliasDisplayName: not null } aliasedUnion => GetAliasedUnionRank(aliasedUnion),
        PrimitiveType { DisplayName: "null" } => 30,
        PrimitiveType { DisplayName: "undefined" } => 31,
        _ => 14,
    };

    private static double GetAliasedUnionRank(UnionType union)
    {
        var ranks = union.Types
            .Where(static type => type is not PrimitiveType { DisplayName: "null" or "undefined" })
            .Select(static type => GetUnionRank(type))
            .ToArray();
        return ranks.Length == 0 ? 7 : ranks.Min();
    }

    private static string GetUnionSortName(TsType type) => type switch
    {
        ObjectType { Name: not null } obj => obj.Name,
        ObjectType { AliasDisplayName: not null } obj => obj.AliasDisplayName,
        TypeParameterType parameter => parameter.Name,
        EnumType enumType => enumType.Name,
        _ => string.Empty,
    };
}

public sealed class IntersectionType : TsType
{
    public IntersectionType(IReadOnlyList<TsType> types)
    {
        var flattened = new List<TsType>();
        foreach (var type in types)
        {
            if (type is IntersectionType intersection && intersection.AliasDisplayName is null)
            {
                flattened.AddRange(intersection.Types);
            }
            else
            {
                flattened.Add(type);
            }
        }

        // `{}` is the empty object supertype; intersecting it with other constituents does not
        // change the result, matching removeRedundantSupertypes in the pinned checker.
        if (flattened.Count > 1)
        {
            var nonEmpty = flattened.Where(static type => !IsEmptyObjectType(type)).ToArray();
            if (nonEmpty.Length > 0)
            {
                flattened = nonEmpty.ToList();
            }
        }

        Types = flattened.DistinctBy(DistinctKey).ToArray();
    }

    public IReadOnlyList<TsType> Types { get; }

    public string? AliasDisplayName { get; internal set; }

    public override string DisplayName => AliasDisplayName ?? string.Join(" & ", Types.Select(static type => type.DisplayName));

    public override bool IsObjectLike => Types.Any(static type => type.IsObjectLike);

    private static bool IsEmptyObjectType(TsType type) =>
        type is ObjectType { Name: null, AliasDisplayName: null, IndexValueType: null, ArrayElementType: null, IsArrayDerived: false } obj &&
        obj.Properties.Count == 0 && obj.IndexSignatures.Count == 0 && obj.CallSignatures.Count == 0 && obj.ConstructSignatures.Count == 0;
}

public sealed record TsProperty(
    string Name,
    TsType Type,
    bool IsOptional,
    bool IsReadonly,
    string? DeclarationName = null,
    TextSpan? NameSpan = null,
    TextSpan? TypeSpan = null);

public sealed record IndexSignatureType(TsType KeyType, TsType ValueType);

public sealed class ObjectType : TsType
{
    private readonly Func<IReadOnlyList<TsProperty>>? _propertyResolver;
    private IReadOnlyList<TsProperty>? _properties;
    private readonly IReadOnlyDictionary<string, TsType>? _typeArguments;
    private IReadOnlyList<ConstructorType>? _constructSignatures;
    private IReadOnlyList<FunctionType>? _callSignatures;
    private IReadOnlyList<IndexSignatureType>? _indexSignatures;
    private readonly IReadOnlyList<IndexSignatureType>? _explicitIndexSignatures;
    private readonly Func<IReadOnlyList<IndexSignatureType>>? _indexSignatureResolver;
    private readonly Func<IReadOnlyList<FunctionType>>? _callSignatureResolver;
    private readonly Func<IReadOnlyList<ConstructorType>>? _constructSignatureResolver;

    public ObjectType(
        string? name,
        Func<IReadOnlyList<TsProperty>>? propertyResolver = null,
        IReadOnlyDictionary<string, TsType>? typeArguments = null,
        TsType? indexValueType = null,
        IReadOnlyList<ConstructorType>? constructSignatures = null,
        IReadOnlyList<FunctionType>? callSignatures = null,
        TsType? arrayElementType = null,
        bool isArrayDerived = false,
        string? aliasDisplayName = null,
        IReadOnlyList<IndexSignatureType>? indexSignatures = null,
        Func<IReadOnlyList<IndexSignatureType>>? indexSignatureResolver = null,
        Func<IReadOnlyList<FunctionType>>? callSignatureResolver = null,
        Func<IReadOnlyList<ConstructorType>>? constructSignatureResolver = null)
    {
        Name = name;
        _propertyResolver = propertyResolver;
        _typeArguments = typeArguments;
        IndexValueType = indexValueType;
        _constructSignatures = constructSignatures;
        _callSignatures = callSignatures;
        ArrayElementType = arrayElementType;
        IsArrayDerived = isArrayDerived;
        AliasDisplayName = aliasDisplayName;
        _explicitIndexSignatures = indexSignatures;
        _indexSignatureResolver = indexSignatureResolver;
        _callSignatureResolver = callSignatureResolver;
        _constructSignatureResolver = constructSignatureResolver;
    }

    public string? Name { get; }

    public string? AliasDisplayName { get; internal set; }

    public IReadOnlyDictionary<string, TsType>? TypeArguments => _typeArguments;

    public TsType? IndexValueType { get; }

    /// <summary>Element type when a class extends Array&lt;T&gt; or ReadonlyArray&lt;T&gt;.</summary>
    public TsType? ArrayElementType { get; }

    public bool IsArrayDerived { get; }

    public IReadOnlyList<ConstructorType> ConstructSignatures =>
        GetOrCache(ref _constructSignatures, _constructSignatureResolver);

    public IReadOnlyList<FunctionType> CallSignatures =>
        GetOrCache(ref _callSignatures, _callSignatureResolver);

    public IReadOnlyList<IndexSignatureType> IndexSignatures
    {
        get
        {
            if (_indexSignatures is not null)
            {
                return _indexSignatures;
            }

            if (_explicitIndexSignatures is not null)
            {
                return _indexSignatures = _explicitIndexSignatures;
            }

            if (_indexSignatureResolver is not null)
            {
                return GetOrCache(ref _indexSignatures, _indexSignatureResolver);
            }

            if (IndexValueType is { } indexValueType)
            {
                return _indexSignatures = [new IndexSignatureType(PrimitiveType.String, indexValueType)];
            }

            return _indexSignatures = [];
        }
    }

    public TsType? GetIndexValueType(TsType keyType)
    {
        foreach (var signature in IndexSignatures)
        {
            if (MatchesIndexKey(keyType, signature.KeyType))
            {
                return signature.ValueType;
            }
        }

        return IndexValueType;
    }

    private static bool MatchesIndexKey(TsType keyType, TsType indexKeyType)
    {
        var key = keyType switch
        {
            LiteralType { BaseType.DisplayName: "string" } => "string",
            LiteralType { BaseType.DisplayName: "number" } => "number",
            LiteralType { BaseType.DisplayName: "boolean" } => "boolean",
            PrimitiveType primitive => primitive.DisplayName,
            _ => null,
        };

        var index = indexKeyType switch
        {
            PrimitiveType primitive => primitive.DisplayName,
            _ => null,
        };

        if (key is null || index is null)
        {
            return false;
        }

        return key == index || key == "number" && index == "string";
    }

    public override bool IsObjectLike => true;

    public IReadOnlyList<TsProperty> Properties => GetOrCache(ref _properties, _propertyResolver);

    private static IReadOnlyList<T> GetOrCache<T>(ref IReadOnlyList<T>? cache, Func<IReadOnlyList<T>>? resolver)
    {
        if (cache is not null)
        {
            return cache;
        }

        var resolved = resolver?.Invoke() ?? [];
        if (ReferenceEquals(resolved, ProvisionalTypeList<T>.Instance))
        {
            return resolved;
        }

        return cache = resolved;
    }

    public override string DisplayName
    {
        get
        {
            if (AliasDisplayName is not null)
            {
                return AliasDisplayName;
            }

            if (Name is not null)
            {
                return Name;
            }

            var properties = Properties;
            if (properties.Count == 0)
            {
                if (IndexValueType is not null)
                {
                    return $"{{ [key: string]: {IndexValueType.DisplayName} }}";
                }

                var signatures = IndexSignatures;
                return signatures.Count == 0
                    ? "{}"
                    : $"{{ {string.Join("; ", signatures.Select(static signature => $"[key: {signature.KeyType.DisplayName}]: {signature.ValueType.DisplayName}"))}; }}";
            }

            return $"{{ {string.Join("; ", properties.Select(static property => FormatProperty(property)))}; }}";
        }
    }

    private static string FormatProperty(TsProperty property)
    {
        var typeName = property.Type.DisplayName;
        if (!property.IsOptional)
        {
            return $"{property.Name}: {typeName}";
        }

        if (TypeRelations.StrictNullChecks && !ContainsUndefined(property.Type, new HashSet<TsType>(ReferenceEqualityComparer.Instance)))
        {
            typeName += " | undefined";
        }

        return $"{property.Name}?: {typeName}";
    }

    private static bool ContainsUndefined(TsType rawType, HashSet<TsType> active)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is PrimitiveType { DisplayName: "undefined" or "any" or "unknown" })
        {
            return true;
        }

        if (!active.Add(type))
        {
            return false;
        }

        try
        {
            return type switch
            {
                UnionType union => union.Types.Any(member => ContainsUndefined(member, active)),
                _ => false,
            };
        }
        finally
        {
            active.Remove(type);
        }
    }
}

public sealed record TypePredicateInfo(string ParameterName, TsType AssertedType);

public sealed class FunctionType(
    IReadOnlyList<ParameterType> parameters,
    TsType returnType,
    string? name = null,
    IReadOnlyList<string>? typeParameterNames = null,
    IReadOnlyList<TypeParameterType>? typeParameters = null,
    TypePredicateInfo? typePredicate = null) : TsType
{
    public IReadOnlyList<ParameterType> Parameters { get; } = parameters;

    public TsType ReturnType { get; } = returnType;

    public string? Name { get; } = name;

    public IReadOnlyList<TypeParameterType> TypeParameters { get; } = typeParameters ??
        (typeParameterNames ?? []).Select(static parameterName => new TypeParameterType(parameterName)).ToArray();

    public IReadOnlyList<string>? TypeParameterNames { get; } = typeParameterNames ??
        (typeParameters is null ? null : typeParameters.Select(static parameter => parameter.Name).ToArray());

    public TypePredicateInfo? TypePredicate { get; } = typePredicate;

    public override bool IsObjectLike => true;

    public override string DisplayName
    {
        get
        {
            var parameters = string.Join(", ", Parameters.Select(static parameter =>
                $"{(parameter.IsRest ? "..." : string.Empty)}{parameter.Name}{(parameter.IsOptional ? "?" : string.Empty)}: {parameter.Type.DisplayName}"));
            var typeParameters = TypeParameters is { Count: > 0 }
                ? $"<{string.Join(", ", TypeParameters.Select(FormatTypeParameter))}>"
                : string.Empty;
            return $"{typeParameters}({parameters}) => {ReturnType.DisplayName}";
        }
    }

    private static string FormatTypeParameter(TypeParameterType parameter) =>
        parameter.Constraint is null ? parameter.Name : $"{parameter.Name} extends {parameter.Constraint.DisplayName}";
}

public sealed record ParameterType(string Name, TsType Type, bool IsOptional, bool IsRest);

public sealed class ConstructorType(
    IReadOnlyList<ParameterType> parameters,
    TsType instanceType,
    string? name = null,
    IReadOnlyList<TypeParameterType>? typeParameters = null) : TsType
{
    public IReadOnlyList<ParameterType> Parameters { get; } = parameters;

    public TsType InstanceType { get; } = instanceType;

    public string? Name { get; } = name;

    public IReadOnlyList<TypeParameterType> TypeParameters { get; } = typeParameters ?? [];

    public override bool IsObjectLike => true;

    public override string DisplayName => $"new {Name ?? "anonymous"}({string.Join(", ", Parameters.Select(static parameter => $"{parameter.Name}: {parameter.Type.DisplayName}"))}) => {InstanceType.DisplayName}";
}

public sealed class TypeParameterType(
    string name,
    TsType? constraint = null,
    object? identity = null,
    bool displayConstraint = false,
    TsType? declaredConstraint = null) : TsType
{
    public string Name { get; } = name;

    public TsType? Constraint { get; } = constraint;

    public object Identity { get; } = identity ?? new object();

    public bool DisplayConstraint { get; } = displayConstraint;

    public TsType? DeclaredConstraint { get; } = declaredConstraint ?? constraint;

    public override string DisplayName => DisplayConstraint && Constraint is not null ? Constraint.DisplayName : Name;

    public TypeParameterType WithDeclaredConstraint(TsType? constraint) =>
        new(Name, constraint, Identity, displayConstraint: false, declaredConstraint: constraint);

    public TypeParameterType WithConstraint(TsType? constraint) =>
        new(
            Name,
            constraint,
            Identity,
            DisplayConstraint && constraint is not null,
            DisplayConstraint ? DeclaredConstraint : constraint);

    public TypeParameterType Narrow(TsType constraint) =>
        new(Name, constraint, Identity, displayConstraint: true, declaredConstraint: DeclaredConstraint);
}

/// <summary>
/// A resolved enum type. TypeScript models a numeric enum with known values as a union of enum
/// literal types; retaining the known member values here gives the same overlap behaviour for
/// equality checks and assignability without manufacturing a separate type per member.
/// </summary>
public sealed class EnumType(
    string name,
    IReadOnlyList<double> knownNumericValues,
    bool hasUnknownValues,
    bool isNumeric = true) : TsType
{
    public string Name { get; } = name;

    public IReadOnlyList<double> KnownNumericValues { get; } = knownNumericValues;

    public bool HasUnknownValues { get; } = hasUnknownValues;

    public bool IsNumeric { get; } = isNumeric;

    public override string DisplayName => Name;

    public bool ContainsNumber(double value) =>
        HasUnknownValues || KnownNumericValues.Any(known => Math.Abs(known - value) < double.Epsilon);
}

public sealed class OpaqueType(string displayName) : TsType
{
    public override string DisplayName { get; } = displayName;
}

/// <summary>
/// Detailed relation failure following the formatter used by the pinned checker. Chain entries
/// include their leading indentation relative to the diagnostic message.
/// </summary>
public sealed record RelationFailure(string Message, IReadOnlyList<string> Chain, int? PreferredCode = null)
{
    public static RelationFailure Simple(string message, int? preferredCode = null) => new(message, [], preferredCode);

    public RelationFailure Nest(string message) => new(
        message,
        new[] { "  " + Message }.Concat(Chain.Select(static line => "  " + line)).ToArray(),
        PreferredCode);

    public string Format() => Chain.Count == 0 ? Message : Message + "\n" + string.Join("\n", Chain);
}

public static class TypeRelations
{
    private readonly record struct ComparisonPair(object SourceKey, object TargetKey);

    [ThreadStatic]
    private static bool t_exactOptionalPropertyTypes;

    [ThreadStatic]
    private static bool t_strictNullChecks;

    /// <summary>
    /// The checker sets this for the duration of a semantic check. Standalone relation tests use
    /// the TypeScript default (non-exact optional properties).
    /// </summary>
    internal static bool ExactOptionalPropertyTypes
    {
        get => t_exactOptionalPropertyTypes;
        set => t_exactOptionalPropertyTypes = value;
    }

    /// <summary>
    /// Set by the checker for the duration of a semantic check. Optional-property printing and
    /// null/undefined error reductions follow the pinned checker's strictNullChecks setting.
    /// </summary>
    internal static bool StrictNullChecks
    {
        get => t_strictNullChecks;
        set => t_strictNullChecks = value;
    }

    [ThreadStatic]
    private static HashSet<ComparisonPair>? t_active;

    public static bool IsAssignableTo(TsType source, TsType target) =>
        CheckAssignable(source, target, out _);

    public static bool TryCheckAssignable(TsType source, TsType target, out RelationFailure failure) =>
        CheckAssignable(source, target, out failure!);

    private static bool CheckAssignable(TsType source, TsType target, out RelationFailure? failure)
    {
        var pooled = t_active ??= [];
        var active = pooled.Count == 0 ? pooled : [];
        try
        {
            return IsAssignableTo(source, target, active, out failure);
        }
        finally
        {
            if (ReferenceEquals(active, pooled))
            {
                active.Clear();
            }
        }
    }

    private static bool IsAssignableTo(TsType rawSource, TsType rawTarget, HashSet<ComparisonPair> active, out RelationFailure? failure)
    {
        failure = null;
        var source = Materialize(rawSource);
        var target = Materialize(rawTarget);

        if (ReferenceEquals(source, target))
        {
            return true;
        }

        if (source.IsAny || target.IsAny || source.IsNever || target is PrimitiveType { DisplayName: "unknown" })
        {
            return true;
        }

        // With strictNullChecks disabled, null and undefined relate to every type except never.
        if (!StrictNullChecks && source is PrimitiveType { DisplayName: "null" or "undefined" } && !target.IsNever)
        {
            return true;
        }

        // See isTypeRelatedTo in the pinned relater: a definitely non-nullable source only needs
        // to relate to the single non-nullable constituent of a nullable union, and errors use
        // that constituent for display (for example string vs number | null | undefined).
        if (target is UnionType { Types.Count: >= 2 } nullableTarget && IsDefinitelyNonNullable(source))
        {
            var nonNullish = nullableTarget.Types
                .Where(static type => type is not PrimitiveType { DisplayName: "null" or "undefined" })
                .ToArray();
            if (nonNullish.Length == 1 && nonNullish.Length < nullableTarget.Types.Count)
            {
                target = nonNullish[0];
            }
        }

        if (source is InferTypePlaceholder || target is InferTypePlaceholder)
        {
            return true;
        }

        if (source is PrimitiveType { DisplayName: "unknown" })
        {
            if (target is PrimitiveType { DisplayName: "unknown" or "any" } ||
                target is UnionType targetUnknownUnion &&
                targetUnknownUnion.Types.Any(static type => type.IsAny || type is PrimitiveType { DisplayName: "unknown" }))
            {
                return true;
            }

            failure = Mismatch(source, target);
            return false;
        }

        if (source is PrimitiveType sourcePrimitive && target is PrimitiveType targetPrimitive &&
            sourcePrimitive.DisplayName == targetPrimitive.DisplayName)
        {
            return true;
        }

        if (source is PrimitiveType { DisplayName: "undefined" } && target is PrimitiveType { DisplayName: "void" })
        {
            return true;
        }

        if (source is UnionType sourceUnion)
        {
            RelationFailure? lastFailure = null;
            foreach (var type in sourceUnion.Types)
            {
                if (!IsAssignableTo(type, target, active, out var itemFailure))
                {
                    lastFailure = itemFailure ?? Mismatch(type, target);
                }
            }

            if (lastFailure is null)
            {
                return true;
            }

            if (sourceUnion.Types.Count <= 1)
            {
                failure = lastFailure;
                return false;
            }

            var unionMismatch = Mismatch(source, target);
            failure = new RelationFailure(
                unionMismatch.Message,
                new[] { "  " + lastFailure.Message }.Concat(lastFailure.Chain.Select(static line => "  " + line)).ToArray(),
                unionMismatch.PreferredCode);
            return false;
        }

        if (target is UnionType targetUnion)
        {
            if (source is TypeParameterType sourceParameterWithConstraint && sourceParameterWithConstraint.Constraint is not null &&
                IsAssignableTo(sourceParameterWithConstraint.Constraint, targetUnion, active, out _))
            {
                return true;
            }

            foreach (var type in targetUnion.Types)
            {
                if (IsAssignableTo(source, type, active, out _))
                {
                    return true;
                }
            }

            failure = Mismatch(source, target);
            return false;
        }

        // A deferred type with no remaining concrete computation is compatible only with itself
        // (or any/unknown above). Concrete instantiations materialize before reaching this point.
        if (source is DeferredType || target is DeferredType)
        {
            if (source is DeferredType && target is DeferredType && source.DisplayName == target.DisplayName)
            {
                return true;
            }

            // Unevaluated generic conditional and mapped types are intentionally opaque to the
            // bootstrap relater; their concrete instantiations are evaluated before checking.
            return true;
        }

        if (source is LiteralType literal)
        {
            if (target is LiteralType targetLiteral)
            {
                if (literal.Value == targetLiteral.Value && literal.BaseType == targetLiteral.BaseType)
                {
                    return true;
                }

                failure = Mismatch(source, target);
                return false;
            }

            if (target is EnumType targetEnum)
            {
                if (targetEnum.IsNumeric && literal.BaseType == PrimitiveType.Number && TryGetNumber(literal, out var value) && targetEnum.ContainsNumber(value))
                {
                    return true;
                }

                failure = Mismatch(source, target);
                return false;
            }

            if (IsAssignableTo(literal.BaseType, target, active, out _))
            {
                return true;
            }

            failure = Mismatch(source, target);
            return false;
        }

        if (target is LiteralType)
        {
            if (source is TypeParameterType { Constraint: not null } constrainedSource)
            {
                return IsAssignableTo(constrainedSource.Constraint, target, active, out failure);
            }

            if (source is EnumType sourceEnum && target is LiteralType { BaseType.DisplayName: "number" } numberLiteral &&
                TryParseNumber(numberLiteral.Value, out var literalValue) && !sourceEnum.HasUnknownValues &&
                sourceEnum.KnownNumericValues.Count > 0 && sourceEnum.KnownNumericValues.All(v => Math.Abs(v - literalValue) < double.Epsilon))
            {
                return true;
            }

            failure = Mismatch(source, target);
            return false;
        }

        if (source is EnumType sourceEnumType && target is EnumType targetEnumType)
        {
            if (ReferenceEquals(sourceEnumType, targetEnumType) || sourceEnumType.Name == targetEnumType.Name)
            {
                return true;
            }

            failure = Mismatch(source, target);
            return false;
        }

        if (source is EnumType numericEnum)
        {
            if (numericEnum.IsNumeric && target is PrimitiveType { DisplayName: "number" })
            {
                return true;
            }

            if (target is PrimitiveType { DisplayName: "object" })
            {
                failure = Mismatch(source, target);
                return false;
            }
        }

        if (target is EnumType enumTarget)
        {
            if (source is PrimitiveType { DisplayName: "number" } && enumTarget.IsNumeric)
            {
                return true;
            }

            if (source is PrimitiveType { DisplayName: "number" })
            {
                return true;
            }
        }

        if (source is PrimitiveType { DisplayName: "number" } && target is PrimitiveType { DisplayName: "number" } ||
            source is PrimitiveType { DisplayName: "string" } && target is PrimitiveType { DisplayName: "string" } ||
            source is PrimitiveType { DisplayName: "boolean" } && target is PrimitiveType { DisplayName: "boolean" } ||
            source is PrimitiveType { DisplayName: "bigint" } && target is PrimitiveType { DisplayName: "bigint" } ||
            source is PrimitiveType { DisplayName: "symbol" } && target is PrimitiveType { DisplayName: "symbol" } ||
            source is PrimitiveType { DisplayName: "void" } && target is PrimitiveType { DisplayName: "void" } ||
            source is PrimitiveType { DisplayName: "null" } && target is PrimitiveType { DisplayName: "null" } ||
            source is PrimitiveType { DisplayName: "undefined" } && target is PrimitiveType { DisplayName: "undefined" })
        {
            return true;
        }

        if (source is TypeParameterType sourceParameter)
        {
            if (target is TypeParameterType targetParameter && ReferenceEquals(sourceParameter.Identity, targetParameter.Identity))
            {
                return true;
            }

            if (target is UnionType unionTarget && unionTarget.Types.Any(item => item is TypeParameterType p && ReferenceEquals(p.Identity, sourceParameter.Identity)))
            {
                return true;
            }

            if (sourceParameter.Constraint is not null)
            {
                if (IsAssignableTo(sourceParameter.Constraint, target, active, out var constraintFailure))
                {
                    return true;
                }

                failure = constraintFailure ?? Mismatch(source, target);
                return false;
            }

            if (target is TypeParameterType differentTarget)
            {
                failure = new RelationFailure(
                    $"Type '{source.DisplayName}' is not assignable to type '{differentTarget.DisplayName}'.",
                    differentTarget.Constraint is null
                        ? [$"  '{differentTarget.DisplayName}' could be instantiated with an arbitrary type which could be unrelated to '{source.DisplayName}'."]
                        : []);
                return false;
            }

            failure = Mismatch(source, target);
            return false;
        }

        if (target is TypeParameterType nakedTarget)
        {
            if (source is UnionType sourceUnionWithParameter && sourceUnionWithParameter.Types.Any(item => item is TypeParameterType p && ReferenceEquals(p.Identity, nakedTarget.Identity)))
            {
                return true;
            }

            failure = new RelationFailure(
                $"Type '{source.DisplayName}' is not assignable to type '{nakedTarget.DisplayName}'.",
                nakedTarget.Constraint is null
                    ? [$"  '{nakedTarget.DisplayName}' could be instantiated with an arbitrary type which could be unrelated to '{source.DisplayName}'."]
                    : []);
            return false;
        }

        if (target is ObjectType { Properties.Count: 0, IndexSignatures.Count: 0, CallSignatures.Count: 0, ConstructSignatures.Count: 0 } &&
            source is not PrimitiveType { DisplayName: "null" or "undefined" or "unknown" or "void" })
        {
            return true;
        }

        if (target is PrimitiveType { DisplayName: "object" })
        {
            if (source.IsObjectLike)
            {
                return true;
            }

            failure = Mismatch(source, target);
            return false;
        }

        if (target is PrimitiveType)
        {
            failure = Mismatch(source, target);
            return false;
        }

        var comparison = new ComparisonPair(GetComparisonKey(source), GetComparisonKey(target));
        if (!active.Add(comparison))
        {
            // Recursive generic/object structures are checked coinductively: a pair already
            // being compared is assumed compatible unless a finite path finds a mismatch.
            return true;
        }

        try
        {
            if (source is IntersectionType sourceIntersection)
            {
                foreach (var type in sourceIntersection.Types)
                {
                    if (IsAssignableTo(type, target, active, out _))
                    {
                        return true;
                    }
                }

                failure = Mismatch(source, target);
                return false;
            }

            if (target is IntersectionType targetIntersection)
            {
                foreach (var type in targetIntersection.Types)
                {
                    if (!IsAssignableTo(source, type, active, out var itemFailure))
                    {
                        failure = WrapIntersectionFailure(source, target, itemFailure ?? Mismatch(source, target));
                        return false;
                    }
                }

                return true;
            }

            if (source is ArrayType sourceArray)
            {
                if (target is ArrayType targetArray)
                {
                    if (sourceArray.IsReadonly && !targetArray.IsReadonly)
                    {
                        failure = new RelationFailure(
                            $"Type '{source.DisplayName}' is not assignable to type '{target.DisplayName}'.",
                            [$"  The type '{source.DisplayName}' is 'readonly' and cannot be assigned to the mutable type '{target.DisplayName}'."],
                            4104);
                        return false;
                    }

                    if (IsAssignableTo(sourceArray.ElementType, targetArray.ElementType, active, out var elementFailure))
                    {
                        return true;
                    }

                    failure = ArrayFailure(source, target, elementFailure);
                    return false;
                }

                if (target is TupleType targetTuple)
                {
                    foreach (var element in targetTuple.ElementTypes)
                    {
                        if (!IsAssignableTo(sourceArray.ElementType, element, active, out var elementFailure))
                        {
                            failure = elementFailure is null
                                ? Mismatch(source, target)
                                : new RelationFailure(
                                    Mismatch(source, target).Message,
                                    new[] { "  " + elementFailure.Message }.Concat(elementFailure.Chain.Select(static line => "  " + line)).ToArray());
                            return false;
                        }
                    }

                    failure = new RelationFailure(
                        Mismatch(source, target).Message,
                        [$"  Target requires {targetTuple.ElementTypes.Count} element(s) but source may have fewer."]);
                    return false;
                }

                if (target is ObjectType targetArrayObject &&
                    IsArrayLikeTargetAssignableTo(sourceArray.ElementType, targetArrayObject, active))
                {
                    return true;
                }
            }

            if (source is TupleType sourceTuple)
            {
                if (target is ArrayType targetArray)
                {
                    foreach (var element in sourceTuple.ElementTypes)
                    {
                        if (!IsAssignableTo(element, targetArray.ElementType, active, out var elementFailure))
                        {
                            failure = ArrayFailure(source, target, elementFailure);
                            return false;
                        }
                    }

                    return true;
                }

                if (target is TupleType targetTuple)
                {
                    if (sourceTuple.ElementTypes.Count < targetTuple.ElementTypes.Count)
                    {
                        failure = new RelationFailure(
                            Mismatch(source, target).Message,
                            [$"  Target requires {targetTuple.ElementTypes.Count} element(s) but source may have fewer."]);
                        return false;
                    }

                    if (sourceTuple.ElementTypes.Count > targetTuple.ElementTypes.Count)
                    {
                        failure = new RelationFailure(
                            Mismatch(source, target).Message,
                            [$"  Source has {sourceTuple.ElementTypes.Count} element(s) but target allows only {targetTuple.ElementTypes.Count}."]);
                        return false;
                    }

                    for (var i = 0; i < sourceTuple.ElementTypes.Count; i++)
                    {
                        if (!IsAssignableTo(sourceTuple.ElementTypes[i], targetTuple.ElementTypes[i], active, out var elementFailure))
                        {
                            failure = elementFailure is null
                                ? Mismatch(source, target)
                                : new RelationFailure(
                                    Mismatch(source, target).Message,
                                    new[] { "  " + elementFailure.Message }.Concat(elementFailure.Chain.Select(static line => "  " + line)).ToArray());
                            return false;
                        }
                    }

                    return true;
                }

                if (target is ObjectType targetTupleObject)
                {
                    TsType tupleElementType = sourceTuple.ElementTypes.Count == 0
                        ? PrimitiveType.Never
                        : new UnionType(sourceTuple.ElementTypes);
                    if (IsArrayLikeTargetAssignableTo(tupleElementType, targetTupleObject, active))
                    {
                        return true;
                    }
                }
            }

            if (source is ObjectType sourceObject && target is ArrayType arrayTarget)
            {
                if (sourceObject.ArrayElementType is { } sourceElement)
                {
                    if (IsAssignableTo(sourceElement, arrayTarget.ElementType, active, out var elementFailure))
                    {
                        return true;
                    }

                    if (sourceObject.IsArrayDerived)
                    {
                        var innerDetail = elementFailure ?? Mismatch(sourceElement, arrayTarget.ElementType);
                        var innerArrayMessage = new ArrayType(sourceElement).DisplayName;
                        var targetArrayMessage = new ArrayType(arrayTarget.ElementType).DisplayName;
                        var derivedArrayFailure = new RelationFailure(
                            $"Type '{innerArrayMessage}' is not assignable to type '{targetArrayMessage}'.",
                            new[] { "  " + innerDetail.Message }.Concat(innerDetail.Chain.Select(static line => "  " + line)).ToArray());
                        var concatFailure = derivedArrayFailure.Nest("The types returned by 'concat(...)' are incompatible between these types.");
                        failure = concatFailure.Nest(Mismatch(source, target).Message);
                        return false;
                    }

                    var detail = elementFailure ?? Mismatch(sourceElement, arrayTarget.ElementType);
                    var innerArray = new RelationFailure(
                        $"Type '{new ArrayType(sourceElement).DisplayName}' is not assignable to type '{new ArrayType(arrayTarget.ElementType).DisplayName}'.",
                        new[] { "  " + detail.Message }.Concat(detail.Chain.Select(static line => "  " + line)).ToArray());
                    var concat = innerArray.Nest("The types returned by 'concat(...)' are incompatible between these types.");
                    failure = concat.Nest(Mismatch(source, target).Message);
                    return false;
                }

                if (!arrayTarget.IsReadonly && sourceObject.ConstructSignatures.Count == 0 && sourceObject.CallSignatures.Count == 0)
                {
                    failure = RelationFailure.Simple(
                        $"Type '{source.DisplayName}' is missing the following properties from type '{arrayTarget.DisplayName}': length, pop, push, concat, and 25 more.",
                        2740);
                    return false;
                }

                failure = Mismatch(source, target);
                return false;
            }

            if (source is ObjectType sourceObj && target is ObjectType targetObj)
            {
                if (sourceObj.IndexSignatures.Count > 0 && targetObj.IndexSignatures.Count > 0)
                {
                    foreach (var targetSignature in targetObj.IndexSignatures)
                    {
                        var sourceSignature = sourceObj.IndexSignatures.FirstOrDefault(signature =>
                            signature.KeyType.DisplayName == targetSignature.KeyType.DisplayName);
                        if (sourceSignature is not null &&
                            !IsAssignableTo(sourceSignature.ValueType, targetSignature.ValueType, active, out var indexFailure))
                        {
                            failure = indexFailure is null
                                ? Mismatch(source, target)
                                : new RelationFailure(
                                    Mismatch(source, target).Message,
                                    new[] { "  Index signature for type '" + targetSignature.KeyType.DisplayName + "' is missing in type '" + source.DisplayName + "'." }
                                        .Concat(indexFailure.Chain.Select(static line => "  " + line)).ToArray(),
                                    2322);
                            return false;
                        }
                    }
                }

                if (IsObjectAssignableTo(sourceObj, targetObj, active, out failure))
                {
                    return true;
                }

                return false;
            }

            if (source is FunctionType sourceFunction && target is FunctionType targetFunction)
            {
                return IsFunctionAssignableTo(sourceFunction, targetFunction, active, out failure);
            }

            if (source is FunctionType sourceCallableFunction &&
                target is ObjectType targetCallableObject &&
                targetCallableObject.CallSignatures.Count > 0)
            {
                RelationFailure? callableFailure = null;
                foreach (var callSignature in targetCallableObject.CallSignatures)
                {
                    if (IsFunctionAssignableTo(sourceCallableFunction, callSignature, active, out var signatureFailure))
                    {
                        return true;
                    }

                    callableFailure ??= signatureFailure;
                }

                failure = callableFailure ?? Mismatch(source, target);
                return false;
            }

            if (source is FunctionType or ConstructorType && target is PrimitiveType { DisplayName: "object" })
            {
                return true;
            }

            if (source is ObjectType sourceCallable && target is FunctionType && sourceCallable.CallSignatures.Count > 0)
            {
                return IsFunctionAssignableTo(sourceCallable.CallSignatures[0], (FunctionType)target, active, out failure);
            }

            if (ReferenceEquals(source, target) || source.GetType() == target.GetType() && source.DisplayName == target.DisplayName)
            {
                return true;
            }

            failure = Mismatch(source, target);
            return false;
        }
        finally
        {
            active.Remove(comparison);
        }
    }

    internal static TsType Materialize(TsType type)
    {
        var topLevel = t_materializeDepth == 0;
        if (topLevel)
        {
            t_materializeSteps = 0;
        }

        if (t_materializeDepth > 16 || ++t_materializeSteps > 512)
        {
            return type;
        }

        t_materializeDepth++;
        try
        {
            for (var i = 0; i < 32 && type is DeferredType deferred; i++)
            {
                var next = deferred.Materialize();
                if (ReferenceEquals(next, type))
                {
                    break;
                }

                type = next;
            }

            return type;
        }
        finally
        {
            t_materializeDepth--;
            if (t_materializeDepth == 0)
            {
                t_materializeSteps = 0;
            }
        }
    }

    /// <summary>
    /// Materializes a deferred type with a fresh recursion/step budget. Nested evaluators
    /// (conditional branch resolution, indexed-access over intersections) can legitimately run
    /// hundreds of intermediate materializations inside one outer request; without a fresh
    /// budget the safety limit would return an unresolved deferred type instead of evaluating it.
    /// </summary>
    internal static TsType MaterializeFresh(TsType type)
    {
        var depth = t_materializeDepth;
        var steps = t_materializeSteps;
        t_materializeDepth = 0;
        t_materializeSteps = 0;
        try
        {
            return Materialize(type);
        }
        finally
        {
            t_materializeDepth = depth;
            t_materializeSteps = steps;
        }
    }

    [ThreadStatic]
    private static int t_materializeDepth;

    [ThreadStatic]
    private static int t_materializeSteps;

    private static RelationFailure Mismatch(TsType source, TsType target) =>
        RelationFailure.Simple($"Type '{source.DisplayName}' is not assignable to type '{target.DisplayName}'.", 2322);

    private static bool IsDefinitelyNonNullable(TsType rawType)
    {
        var type = Materialize(rawType);
        return type switch
        {
            PrimitiveType { DisplayName: "string" or "number" or "bigint" or "boolean" or "symbol" or "object" } => true,
            LiteralType => true,
            EnumType => true,
            ArrayType or TupleType or ObjectType or FunctionType or ConstructorType => true,
            _ => false,
        };
    }

    private static RelationFailure WrapIntersectionFailure(TsType source, TsType target, RelationFailure itemFailure)
    {
        var outer = Mismatch(source, target);
        var chain = new List<string>();
        if (itemFailure.PreferredCode is 2739 or 2740 or 2741 || !itemFailure.Message.StartsWith("Type '", StringComparison.Ordinal))
        {
            chain.Add("  " + itemFailure.Message);
            chain.AddRange(itemFailure.Chain.Select(static line => "  " + line));
        }
        else if (itemFailure.Chain.Count > 0)
        {
            chain.AddRange(itemFailure.Chain);
        }
        else
        {
            chain.Add("  " + itemFailure.Message);
        }

        return new RelationFailure(outer.Message, chain, 2322);
    }

    private static RelationFailure ArrayFailure(TsType source, TsType target, RelationFailure? elementFailure)
    {
        var fail = Mismatch(source, target);
        if (elementFailure is null)
        {
            return fail;
        }

        if (elementFailure.PreferredCode == 2741 && elementFailure.Chain.Count == 0)
        {
            // The pinned relater reports a missing object property directly beneath the array
            // mismatch rather than wrapping it in an extra "Type 'A' is not assignable" line.
            return new RelationFailure(fail.Message, ["  " + elementFailure.Message]);
        }

        return new RelationFailure(
            fail.Message,
            new[] { "  " + elementFailure.Message }.Concat(elementFailure.Chain.Select(static line => "  " + line)).ToArray(),
            fail.PreferredCode);
    }

    private static bool IsObjectAssignableTo(ObjectType source, ObjectType target, HashSet<ComparisonPair> active, out RelationFailure? failure)
    {
        failure = null;
        if (TryRelateGenericInstantiations(source, target, active, out var genericFailure))
        {
            if (genericFailure is null)
            {
                return true;
            }

            failure = genericFailure;
            return false;
        }

        var missing = target.Properties
            .Where(targetProperty => !targetProperty.IsOptional && source.Properties.All(sourceProperty => sourceProperty.Name != targetProperty.Name))
            .ToArray();
        if (missing.Length > 0)
        {
            if (missing.Length == 1)
            {
                failure = RelationFailure.Simple(
                    $"Property '{missing[0].Name}' is missing in type '{source.DisplayName}' but required in type '{target.DisplayName}'.",
                    2741);
                return false;
            }

            var names = string.Join(", ", missing.Take(4).Select(static property => property.Name));
            failure = missing.Length > 5
                ? RelationFailure.Simple(
                    $"Type '{source.DisplayName}' is missing the following properties from type '{target.DisplayName}': {names}, and {missing.Length - 4} more.",
                    2740)
                : RelationFailure.Simple(
                    $"Type '{source.DisplayName}' is missing the following properties from type '{target.DisplayName}': {names}",
                    2739);
            return false;
        }

        var checkedIndexKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var targetSignature in target.IndexSignatures)
        {
            if (!checkedIndexKeys.Add(targetSignature.KeyType.DisplayName))
            {
                continue;
            }

            foreach (var property in source.Properties)
            {
                if (targetSignature.KeyType.DisplayName == "number" && !IsNumericPropertyName(property.Name))
                {
                    continue;
                }

                if (!IsAssignableTo(property.Type, targetSignature.ValueType, active, out var indexFailure))
                {
                    failure = indexFailure is null
                        ? Mismatch(source, target)
                        : new RelationFailure(
                            Mismatch(source, target).Message,
                            new[] { $"  Types of property '{property.Name}' are incompatible." }
                                .Concat(indexFailure.Chain.Select(static line => "  " + line)).ToArray(),
                            2322);
                    return false;
                }
            }

            var sourceSignature = source.IndexSignatures.FirstOrDefault(signature =>
                signature.KeyType.DisplayName == targetSignature.KeyType.DisplayName ||
                targetSignature.KeyType.DisplayName == "string" && signature.KeyType.DisplayName == "number");
            if (sourceSignature is not null &&
                !IsAssignableTo(sourceSignature.ValueType, targetSignature.ValueType, active, out var sourceIndexFailure))
            {
                failure = sourceIndexFailure is null
                    ? Mismatch(source, target)
                    : new RelationFailure(
                        Mismatch(source, target).Message,
                        new[] { $"  Index signature for type '{targetSignature.KeyType.DisplayName}' is incompatible." }
                            .Concat(sourceIndexFailure.Chain.Select(static line => "  " + line)).ToArray(),
                        2322);
                return false;
            }
        }

        foreach (var targetProperty in target.Properties)
        {
            var sourceProperty = source.Properties.FirstOrDefault(property => property.Name == targetProperty.Name);
            if (sourceProperty is null)
            {
                continue;
            }

            var targetPropertyType = targetProperty.IsOptional && !ExactOptionalPropertyTypes
                ? new UnionType([targetProperty.Type, PrimitiveType.Undefined])
                : targetProperty.Type;
            if (!IsAssignableTo(sourceProperty.Type, targetPropertyType, active, out var propertyFailure))
            {
                var outer = Mismatch(source, target);
                if (propertyFailure is not null &&
                    propertyFailure.Chain.Count > 0 &&
                    propertyFailure.Chain[0].StartsWith("  Types of property '", StringComparison.Ordinal))
                {
                    const string prefix = "  Types of property '";
                    var first = propertyFailure.Chain[0];
                    var nameStart = prefix.Length;
                    var nameEnd = first.IndexOf('\'', nameStart);
                    if (nameEnd > nameStart)
                    {
                        var nestedName = first[nameStart..nameEnd];
                        var collapsed = new List<string>
                        {
                            $"  The types of '{targetProperty.Name}.{nestedName}' are incompatible between these types.",
                        };
                        collapsed.AddRange(propertyFailure.Chain.Skip(1));
                        failure = new RelationFailure(outer.Message, collapsed, outer.PreferredCode);
                        return false;
                    }
                }

                var lines = new List<string> { $"  Types of property '{targetProperty.Name}' are incompatible." };
                if (propertyFailure is not null)
                {
                    lines.Add("    " + propertyFailure.Message);
                    lines.AddRange(propertyFailure.Chain.Select(static line => "    " + line));
                }

                failure = new RelationFailure(outer.Message, lines, outer.PreferredCode);
                return false;
            }
        }

        return true;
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

    private static bool TryRelateGenericInstantiations(
        ObjectType source,
        ObjectType target,
        HashSet<ComparisonPair> active,
        out RelationFailure? failure)
    {
        failure = null;
        if (source.TypeArguments is null || target.TypeArguments is null ||
            source.Name is null || target.Name is null || source.TypeArguments.Count != target.TypeArguments.Count)
        {
            return false;
        }

        var sourceBase = BaseGenericName(source.Name);
        var targetBase = BaseGenericName(target.Name);
        if (sourceBase != targetBase)
        {
            return false;
        }

        var sourceArguments = source.TypeArguments.Values.ToArray();
        var targetArguments = target.TypeArguments.Values.ToArray();
        for (var i = 0; i < sourceArguments.Length; i++)
        {
            if (!IsAssignableTo(sourceArguments[i], targetArguments[i], active, out var argumentFailure))
            {
                failure = argumentFailure is null
                    ? Mismatch(source, target)
                    : new RelationFailure(
                        Mismatch(source, target).Message,
                        new[] { "  Type argument " + (i + 1) + " is incompatible." }
                            .Concat(argumentFailure.Chain.Select(static line => "  " + line)).ToArray(),
                        2322);
                return false;
            }
        }

        return true;
    }

    private static bool IsArrayLikeTargetAssignableTo(
        TsType elementType,
        ObjectType target,
        HashSet<ComparisonPair> active)
    {
        var targetName = target.Name ?? target.AliasDisplayName;
        if (targetName is null)
        {
            return false;
        }

        var baseName = BaseGenericName(targetName);
        if (baseName is not ("Iterable" or "IterableIterator" or "ArrayLike" or "Array" or "ReadonlyArray"))
        {
            return false;
        }

        if (target.TypeArguments is { Count: > 0 } arguments)
        {
            foreach (var argument in arguments.Values)
            {
                if (!IsAssignableTo(elementType, argument, active, out _))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static string BaseGenericName(string name)
    {
        var angle = name.IndexOf('<');
        return angle >= 0 ? name[..angle] : name;
    }

    private static bool IsFunctionAssignableTo(
        FunctionType source,
        FunctionType target,
        HashSet<ComparisonPair> active,
        out RelationFailure? failure)
    {
        failure = null;
        var top = $"Type '{source.DisplayName}' is not assignable to type '{target.DisplayName}'.";
        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        var hasSourceParameters = source.TypeParameters.Count > 0;
        if (hasSourceParameters)
        {
            if (target.TypeParameters.Count > 0)
            {
                var targetIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
                var ambiguousTargetNames = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < target.TypeParameters.Count; i++)
                {
                    var targetName = target.TypeParameters[i].Name;
                    if (!targetIndexByName.TryAdd(targetName, i))
                    {
                        ambiguousTargetNames.Add(targetName);
                    }
                }

                var usedTargetIndices = new HashSet<int>();
                for (var i = 0; i < source.TypeParameters.Count; i++)
                {
                    var sourceName = source.TypeParameters[i].Name;
                    if (!ambiguousTargetNames.Contains(sourceName) &&
                        targetIndexByName.TryGetValue(sourceName, out var namedIndex) &&
                        usedTargetIndices.Add(namedIndex))
                    {
                        mapping[source.TypeParameters[i].Identity] = target.TypeParameters[namedIndex];
                    }
                }

                for (var i = 0; i < source.TypeParameters.Count; i++)
                {
                    var sourceParameter = source.TypeParameters[i];
                    if (mapping.ContainsKey(sourceParameter.Identity))
                    {
                        continue;
                    }

                    var fallbackIndex = -1;
                    if (i < target.TypeParameters.Count && !usedTargetIndices.Contains(i))
                    {
                        fallbackIndex = i;
                    }
                    else
                    {
                        for (var candidate = 0; candidate < target.TypeParameters.Count; candidate++)
                        {
                            if (usedTargetIndices.Add(candidate))
                            {
                                fallbackIndex = candidate;
                                break;
                            }
                        }
                    }

                    if (fallbackIndex >= 0)
                    {
                        usedTargetIndices.Add(fallbackIndex);
                        mapping[sourceParameter.Identity] = target.TypeParameters[fallbackIndex];
                    }
                    else
                    {
                        mapping[sourceParameter.Identity] = PrimitiveType.Any;
                    }
                }

                for (var i = 0; i < source.TypeParameters.Count; i++)
                {
                    var sourceParameter = source.TypeParameters[i];
                    if (sourceParameter.Constraint is null ||
                        mapping[sourceParameter.Identity] is not TypeParameterType targetParameter)
                    {
                        continue;
                    }

                    var mappedConstraint = Substitute(sourceParameter.Constraint, mapping);
                    if (mappedConstraint is PrimitiveType { DisplayName: "unknown" } or PrimitiveType { DisplayName: "any" })
                    {
                        continue;
                    }

                    if (!IsAssignableTo(targetParameter, mappedConstraint, active, out var constraintFailure))
                    {
                        var parameterIndex = FindParameterReferencing(source.Parameters, sourceParameter.Identity);
                        var detail = constraintFailure ?? new RelationFailure(
                            $"Type '{targetParameter.DisplayName}' is not assignable to type '{mappedConstraint.DisplayName}'.",
                            []);
                        if (parameterIndex >= 0 && parameterIndex < target.Parameters.Count)
                        {
                            detail = detail.Nest(
                                $"Types of parameters '{source.Parameters[parameterIndex].Name}' and '{target.Parameters[parameterIndex].Name}' are incompatible.");
                        }

                        failure = detail.Nest(top);
                        return false;
                    }
                }
            }
            else
            {
                InferFunctionTypeParameters(source, target, mapping);
                for (var i = 0; i < source.TypeParameters.Count; i++)
                {
                    var parameter = source.TypeParameters[i];
                    mapping.TryAdd(parameter.Identity, parameter.Constraint is null ? PrimitiveType.Any : Substitute(parameter.Constraint, mapping));
                }
            }
        }

        var substitutedSource = hasSourceParameters ? SubstituteFunction(source, mapping, eraseTypeParameters: true) : source;
        var targetHasRest = target.Parameters.LastOrDefault()?.IsRest == true;
        var sourceRequired = substitutedSource.Parameters.Count(static parameter => !parameter.IsOptional && !parameter.IsRest);
        if (!targetHasRest && sourceRequired > target.Parameters.Count)
        {
            failure = new RelationFailure(
                top,
                [$"  Target signature provides too few arguments. Expected {target.Parameters.Count} or more, but got {sourceRequired}."]);
            return false;
        }

        var count = Math.Min(substitutedSource.Parameters.Count, target.Parameters.Count);
        for (var i = 0; i < count; i++)
        {
            var sourceParameter = substitutedSource.Parameters[i];
            var targetParameter = target.Parameters[i];
            if (sourceParameter.Type is FunctionType sourceCallback && targetParameter.Type is FunctionType targetCallback)
            {
                if (!IsCallbackAssignableTo(sourceCallback, targetCallback, active, out var callbackFailure))
                {
                    var detail = callbackFailure ?? Mismatch(sourceCallback, targetCallback);
                    failure = detail
                        .Nest($"Types of parameters '{sourceParameter.Name}' and '{targetParameter.Name}' are incompatible.")
                        .Nest(top);
                    return false;
                }

                continue;
            }

            if (!IsAssignableTo(targetParameter.Type, sourceParameter.Type, active, out var parameterFailure))
            {
                var detail = parameterFailure ?? new RelationFailure(
                    $"Type '{targetParameter.Type.DisplayName}' is not assignable to type '{sourceParameter.Type.DisplayName}'.",
                    []);
                failure = detail
                    .Nest($"Types of parameters '{sourceParameter.Name}' and '{targetParameter.Name}' are incompatible.")
                    .Nest(top);
                return false;
            }
        }

        var targetReturn = Materialize(target.ReturnType);
        if (targetReturn is not PrimitiveType { DisplayName: "void" } &&
            !IsAssignableTo(substitutedSource.ReturnType, target.ReturnType, active, out var returnFailure))
        {
            failure = (returnFailure ?? new RelationFailure(
                    $"Type '{substitutedSource.ReturnType.DisplayName}' is not assignable to type '{target.ReturnType.DisplayName}'.",
                    []))
                .Nest(top);
            return false;
        }

        if (target.TypePredicate is { } targetPredicate)
        {
            if (source.TypePredicate is not { } sourcePredicate ||
                !IsAssignableTo(sourcePredicate.AssertedType, targetPredicate.AssertedType, active, out var predicateFailure))
            {
                failure = new RelationFailure(
                    top,
                    [$"  Type '{source.DisplayName}' is not assignable to type '{target.DisplayName}'."]);
                return false;
            }
        }

        return true;
    }

    private static bool IsCallbackAssignableTo(
        FunctionType source,
        FunctionType target,
        HashSet<ComparisonPair> active,
        out RelationFailure? failure)
    {
        failure = null;
        var count = Math.Min(source.Parameters.Count, target.Parameters.Count);
        for (var i = 0; i < count; i++)
        {
            var sourceParameter = source.Parameters[i];
            var targetParameter = target.Parameters[i];
            if (sourceParameter.Type is FunctionType nestedSource && targetParameter.Type is FunctionType nestedTarget)
            {
                if (!IsCallbackAssignableTo(nestedSource, nestedTarget, active, out var nestedFailure))
                {
                    failure = (nestedFailure ?? Mismatch(nestedSource, nestedTarget))
                        .Nest($"Types of parameters '{sourceParameter.Name}' and '{targetParameter.Name}' are incompatible.");
                    return false;
                }

                continue;
            }

            // The pinned checker relates callback parameters covariantly (bivariantly in the
            // non-strict callback mode) so Promise<T>-style callback positions stay covariant.
            if (!IsAssignableTo(sourceParameter.Type, targetParameter.Type, active, out var parameterFailure))
            {
                var detail = parameterFailure ?? Mismatch(sourceParameter.Type, targetParameter.Type);
                failure = detail.Nest($"Types of parameters '{sourceParameter.Name}' and '{targetParameter.Name}' are incompatible.");
                return false;
            }
        }

        var targetReturn = Materialize(target.ReturnType);
        if (targetReturn is not PrimitiveType { DisplayName: "void" } &&
            !IsAssignableTo(source.ReturnType, target.ReturnType, active, out var returnFailure))
        {
            failure = returnFailure ?? Mismatch(source.ReturnType, target.ReturnType);
            return false;
        }

        return true;
    }

    private static int FindParameterReferencing(IReadOnlyList<ParameterType> parameters, object identity)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            if (ContainsTypeParameter(parameters[i].Type, identity))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool ContainsTypeParameter(TsType type, object identity) => type switch
    {
        TypeParameterType parameter => ReferenceEquals(parameter.Identity, identity),
        ArrayType array => ContainsTypeParameter(array.ElementType, identity),
        TupleType tuple => tuple.ElementTypes.Any(element => ContainsTypeParameter(element, identity)),
        UnionType union => union.Types.Any(item => ContainsTypeParameter(item, identity)),
        IntersectionType intersection => intersection.Types.Any(item => ContainsTypeParameter(item, identity)),
        FunctionType function => function.ReturnType is var _ &&
            (ContainsTypeParameter(function.ReturnType, identity) || function.Parameters.Any(parameter => ContainsTypeParameter(parameter.Type, identity))),
        ConstructorType constructor => ContainsTypeParameter(constructor.InstanceType, identity) || constructor.Parameters.Any(parameter => ContainsTypeParameter(parameter.Type, identity)),
        ObjectType obj => obj.Properties.Any(property => ContainsTypeParameter(property.Type, identity)) ||
            obj.IndexValueType is not null && ContainsTypeParameter(obj.IndexValueType, identity),
        _ => false,
    };

    private static void InferFunctionTypeParameters(FunctionType source, FunctionType target, Dictionary<object, TsType> mapping)
    {
        var count = Math.Min(source.Parameters.Count, target.Parameters.Count);
        for (var i = 0; i < count; i++)
        {
            InferFromType(target.Parameters[i].Type, source.Parameters[i].Type, mapping);
        }

        if (source.TypeParameters.Count > 0 && source.ReturnType is TypeParameterType returnParameter &&
            target.ReturnType is not TypeParameterType)
        {
            mapping.TryAdd(returnParameter.Identity, target.ReturnType);
        }
    }

    private static void InferFromType(TsType source, TsType target, Dictionary<object, TsType> mapping)
    {
        if (target is TypeParameterType parameter)
        {
            if (!mapping.ContainsKey(parameter.Identity))
            {
                mapping[parameter.Identity] = source;
            }

            return;
        }

        if (source is ArrayType sourceArray && target is ArrayType targetArray)
        {
            InferFromType(sourceArray.ElementType, targetArray.ElementType, mapping);
        }
        else if (source is TupleType sourceTuple && target is TupleType targetTuple && sourceTuple.ElementTypes.Count == targetTuple.ElementTypes.Count)
        {
            for (var i = 0; i < sourceTuple.ElementTypes.Count; i++)
            {
                InferFromType(sourceTuple.ElementTypes[i], targetTuple.ElementTypes[i], mapping);
            }
        }
    }

    private static FunctionType SubstituteFunction(FunctionType function, IReadOnlyDictionary<object, TsType> mapping, bool eraseTypeParameters)
    {
        var parameters = function.Parameters
            .Select(parameter => parameter with { Type = Substitute(parameter.Type, mapping) })
            .ToArray();
        var returnType = Substitute(function.ReturnType, mapping);
        var typeParameters = eraseTypeParameters
            ? []
            : function.TypeParameters
                .Select(parameter => parameter.WithConstraint(parameter.Constraint is null ? null : Substitute(parameter.Constraint, mapping)))
                .ToArray();
        return new FunctionType(
            parameters,
            returnType,
            function.Name,
            typeParameterNames: typeParameters.Select(static parameter => parameter.Name).ToArray(),
            typeParameters: typeParameters,
            typePredicate: function.TypePredicate is null
                ? null
                : new TypePredicateInfo(function.TypePredicate.ParameterName, Substitute(function.TypePredicate.AssertedType, mapping)));
    }

    internal static TsType Substitute(TsType type, IReadOnlyDictionary<object, TsType> mapping)
    {
        if (mapping.Count == 0)
        {
            return type;
        }

        var substituter = new TypeSubstituter(mapping);
        return substituter.Apply(type);
    }

    internal static TsType SubstituteThis(TsType type, TsType receiver)
    {
        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance)
        {
            [TypeResolver.ThisTypeIdentity] = receiver,
        };
        return TypeSubstitutionHelpers.SubstituteIfAffected(type, mapping);
    }

    internal sealed class TypeSubstituter(IReadOnlyDictionary<object, TsType> mapping)
    {
        private readonly Dictionary<ObjectType, ObjectType> _objects = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<FunctionType, FunctionType> _functions = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<ConstructorType, ConstructorType> _constructors = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<DeferredType, TsType> _deferred = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<DeferredType> _activeDeferred = new(ReferenceEqualityComparer.Instance);

        public TsType Apply(TsType type)
        {
            switch (type)
            {
                case TypeParameterType parameter:
                    if (mapping.TryGetValue(parameter.Identity, out var replacement))
                    {
                        return replacement;
                    }

                    return parameter.Constraint is null
                        ? parameter
                        : parameter.WithConstraint(Apply(parameter.Constraint));
                case InferTypePlaceholder infer:
                    return mapping.TryGetValue(infer.Identity, out var inferReplacement) ? inferReplacement : infer;
                case ArrayType array:
                    return new ArrayType(Apply(array.ElementType), array.IsReadonly);
                case TupleType tuple:
                    return new TupleType(
                        tuple.ElementTypes.Select(Apply).ToArray(),
                        tuple.IsReadonly,
                        tuple.OptionalElements,
                        tuple.DeclaredElementTypes?.Select(Apply).ToArray());
                case UnionType union:
                    var substitutedUnion = new UnionType(union.Types.Select(Apply));
                    substitutedUnion.AliasDisplayName = union.AliasDisplayName;
                    return substitutedUnion;
                case IntersectionType intersection:
                    var substitutedIntersection = new IntersectionType(intersection.Types.Select(Apply).ToArray());
                    substitutedIntersection.AliasDisplayName = intersection.AliasDisplayName;
                    return substitutedIntersection;
                case DeferredType deferred:
                    if (_deferred.TryGetValue(deferred, out var substitutedDeferred))
                    {
                        return substitutedDeferred;
                    }

                    if (!_activeDeferred.Add(deferred))
                    {
                        // Recursive deferred types (for example an indexed access whose object
                        // recursively contains the same access) are coinductive under a finite
                        // substitution. Keep the original edge instead of recursing forever.
                        return deferred;
                    }

                    try
                    {
                        substitutedDeferred = deferred.Substitute(this);
                        _deferred[deferred] = substitutedDeferred;
                        return substitutedDeferred;
                    }
                    finally
                    {
                        _activeDeferred.Remove(deferred);
                    }
                case ObjectType obj:
                    return ApplyObject(obj);
                case FunctionType function:
                    return ApplyFunction(function);
                case ConstructorType constructor:
                    return ApplyConstructor(constructor);
                default:
                    return type;
            }
        }

        private ObjectType ApplyObject(ObjectType obj)
        {
            if (_objects.TryGetValue(obj, out var existing))
            {
                return existing;
            }

            ObjectType? result = null;
            var typeArguments = obj.TypeArguments?.ToDictionary(pair => pair.Key, pair => Apply(pair.Value));
            var displayName = obj.Name;
            if (displayName is not null && displayName.Contains('<') && typeArguments is { Count: > 0 })
            {
                displayName = $"{BaseGenericName(displayName)}<{string.Join(", ", typeArguments.Values.Select(static argument => argument.DisplayName))}>";
            }

            IReadOnlyList<TsProperty> ResolveProperties()
            {
                var properties = obj.Properties;
                return ReferenceEquals(properties, ProvisionalTypeList<TsProperty>.Instance)
                    ? properties
                    : properties.Select(property => property with { Type = Apply(property.Type) }).ToArray();
            }

            IReadOnlyList<ConstructorType> ResolveConstructSignatures()
            {
                var signatures = obj.ConstructSignatures;
                return ReferenceEquals(signatures, ProvisionalTypeList<ConstructorType>.Instance)
                    ? signatures
                    : signatures.Select(ApplyConstructor).ToArray();
            }

            IReadOnlyList<FunctionType> ResolveCallSignatures()
            {
                var signatures = obj.CallSignatures;
                return ReferenceEquals(signatures, ProvisionalTypeList<FunctionType>.Instance)
                    ? signatures
                    : signatures.Select(ApplyFunction).ToArray();
            }

            IReadOnlyList<IndexSignatureType> ResolveIndexSignatures()
            {
                var signatures = obj.IndexSignatures;
                return ReferenceEquals(signatures, ProvisionalTypeList<IndexSignatureType>.Instance)
                    ? signatures
                    : signatures.Select(signature => new IndexSignatureType(Apply(signature.KeyType), Apply(signature.ValueType))).ToArray();
            }

            result = new ObjectType(
                displayName,
                ResolveProperties,
                typeArguments,
                obj.IndexValueType is null ? null : Apply(obj.IndexValueType),
                arrayElementType: obj.ArrayElementType is null ? null : Apply(obj.ArrayElementType),
                isArrayDerived: obj.IsArrayDerived,
                aliasDisplayName: obj.AliasDisplayName,
                indexSignatureResolver: ResolveIndexSignatures,
                callSignatureResolver: ResolveCallSignatures,
                constructSignatureResolver: ResolveConstructSignatures);
            _objects[obj] = result;
            return result;
        }

        private FunctionType ApplyFunction(FunctionType function)
        {
            if (_functions.TryGetValue(function, out var existing))
            {
                return existing;
            }

            FunctionType? result = null;
            var typeParameters = function.TypeParameters
                .Select(parameter =>
                {
                    if (mapping.TryGetValue(parameter.Identity, out var replacement))
                    {
                        return replacement as TypeParameterType ?? parameter;
                    }

                    if (parameter.Constraint is null)
                    {
                        return parameter;
                    }

                    var substitutedConstraint = Apply(parameter.Constraint);
                    return ReferenceEquals(substitutedConstraint, parameter.Constraint)
                        ? parameter
                        : parameter.WithConstraint(substitutedConstraint);
                })
                .ToArray();
            result = new FunctionType(
                function.Parameters.Select(parameter => parameter with { Type = Apply(parameter.Type) }).ToArray(),
                Apply(function.ReturnType),
                function.Name,
                typeParameterNames: typeParameters.Select(static parameter => parameter.Name).ToArray(),
                typeParameters: typeParameters,
                typePredicate: function.TypePredicate is null
                    ? null
                    : new TypePredicateInfo(function.TypePredicate.ParameterName, Apply(function.TypePredicate.AssertedType)));
            _functions[function] = result;
            return result;
        }

        private ConstructorType ApplyConstructor(ConstructorType constructor)
        {
            if (_constructors.TryGetValue(constructor, out var existing))
            {
                return existing;
            }

            ConstructorType? result = null;
            result = new ConstructorType(
                constructor.Parameters.Select(parameter => parameter with { Type = Apply(parameter.Type) }).ToArray(),
                Apply(constructor.InstanceType),
                constructor.Name,
                constructor.TypeParameters.Select(parameter => parameter.WithConstraint(parameter.Constraint is null ? null : Apply(parameter.Constraint))).ToArray());
            _constructors[constructor] = result;
            return result;
        }
    }

    internal static FunctionType SubstituteFunctionErasingTypeParameters(FunctionType function, IReadOnlyDictionary<object, TsType> mapping) =>
        SubstituteFunction(function, mapping, eraseTypeParameters: true);

    public static bool AreEqual(TsType left, TsType right) => IsAssignableTo(left, right) && IsAssignableTo(right, left);

    /// <summary>
    /// Type identity used by interface inheritance checks. Bidirectional assignability is not
    /// sufficient here because any/unknown and optional members can be assignable in both
    /// directions without being identical. Recursive object and generic-method comparisons are
    /// coinductive and bounded so recursive interface graphs cannot cause runaway work.
    /// </summary>
    internal static bool AreIdentical(TsType left, TsType right)
    {
        var context = new IdentityComparisonContext();
        return AreIdenticalCore(left, right, context, depth: 0);
    }

    private sealed class IdentityComparisonContext
    {
        public const int MaxDepth = 64;
        public const int MaxSteps = 4096;

        public HashSet<ComparisonPair> Active { get; } = [];

        public Dictionary<ComparisonPair, bool> Memo { get; } = [];

        public int Steps { get; set; }
    }

    private static bool AreIdenticalCore(
        TsType rawLeft,
        TsType rawRight,
        IdentityComparisonContext context,
        int depth)
    {
        var left = Materialize(rawLeft);
        var right = Materialize(rawRight);
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (depth > IdentityComparisonContext.MaxDepth || context.Steps >= IdentityComparisonContext.MaxSteps)
        {
            // Relations in the pinned checker also stop conservatively at recursion limits.
            // Treating an over-budget edge as identical avoids manufacturing TS2320.
            return true;
        }

        context.Steps++;

        if (left is ErrorType or InferTypePlaceholder || right is ErrorType or InferTypePlaceholder)
        {
            return true;
        }

        if (left is DeferredType || right is DeferredType)
        {
            // Concrete instantiations materialize above. Remaining unevaluated conditional,
            // mapped, indexed-access, keyof, and alias types are opaque to this bootstrap
            // relation; preserving the previous conservative behavior avoids cascade errors.
            return true;
        }

        switch (left)
        {
            case PrimitiveType leftPrimitive:
                return right is PrimitiveType rightPrimitive && leftPrimitive.DisplayName == rightPrimitive.DisplayName;
            case LiteralType leftLiteral:
                return right is LiteralType rightLiteral &&
                    leftLiteral.Value == rightLiteral.Value &&
                    ReferenceEquals(leftLiteral.BaseType, rightLiteral.BaseType);
            case ArrayType leftArray:
                return right is ArrayType rightArray &&
                    leftArray.IsReadonly == rightArray.IsReadonly &&
                    AreIdenticalCore(leftArray.ElementType, rightArray.ElementType, context, depth + 1);
            case TupleType leftTuple:
                return right is TupleType rightTuple && TuplesIdentical(leftTuple, rightTuple, context, depth + 1);
            case TypeParameterType leftParameter:
                return right is TypeParameterType rightParameter &&
                    ReferenceEquals(leftParameter.Identity, rightParameter.Identity);
            case EnumType leftEnum:
                return right is EnumType rightEnum && EnumsIdentical(leftEnum, rightEnum);
            case OpaqueType leftOpaque:
                return right is OpaqueType rightOpaque && leftOpaque.DisplayName == rightOpaque.DisplayName;
            case UnionType leftUnion:
                return right is UnionType rightUnion && CompareTypeSets(leftUnion.Types, rightUnion.Types, context, depth + 1);
            case IntersectionType leftIntersection:
                return right is IntersectionType rightIntersection && CompareTypeSets(leftIntersection.Types, rightIntersection.Types, context, depth + 1);
            case ObjectType or FunctionType or ConstructorType when right is ObjectType or FunctionType or ConstructorType:
                return CompareStructuralIdentity(left, right, context, depth + 1);
            default:
                return left.GetType() == right.GetType() && left.DisplayName == right.DisplayName;
        }
    }

    private static bool TuplesIdentical(
        TupleType left,
        TupleType right,
        IdentityComparisonContext context,
        int depth)
    {
        if (left.IsReadonly != right.IsReadonly || left.ElementTypes.Count != right.ElementTypes.Count)
        {
            return false;
        }

        var leftOptional = left.OptionalElements;
        var rightOptional = right.OptionalElements;
        if ((leftOptional is null) != (rightOptional is null))
        {
            return false;
        }

        if (leftOptional is not null && rightOptional is not null)
        {
            if (leftOptional.Count != rightOptional.Count)
            {
                return false;
            }

            for (var i = 0; i < leftOptional.Count; i++)
            {
                if (leftOptional[i] != rightOptional[i])
                {
                    return false;
                }
            }
        }

        for (var i = 0; i < left.ElementTypes.Count; i++)
        {
            if (!AreIdenticalCore(left.ElementTypes[i], right.ElementTypes[i], context, depth + 1))
            {
                return false;
            }
        }

        return true;
    }

    private static bool EnumsIdentical(EnumType left, EnumType right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Name != right.Name || left.IsNumeric != right.IsNumeric ||
            left.HasUnknownValues != right.HasUnknownValues ||
            left.KnownNumericValues.Count != right.KnownNumericValues.Count)
        {
            return false;
        }

        for (var i = 0; i < left.KnownNumericValues.Count; i++)
        {
            if (Math.Abs(left.KnownNumericValues[i] - right.KnownNumericValues[i]) >= double.Epsilon)
            {
                return false;
            }
        }

        return true;
    }

    private static bool CompareTypeSets(
        IReadOnlyList<TsType> left,
        IReadOnlyList<TsType> right,
        IdentityComparisonContext context,
        int depth)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var matched = new bool[right.Count];
        for (var i = 0; i < left.Count; i++)
        {
            var found = false;
            for (var j = 0; j < right.Count; j++)
            {
                if (!matched[j] && AreIdenticalCore(left[i], right[j], context, depth + 1))
                {
                    matched[j] = true;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    private static bool CompareStructuralIdentity(
        TsType left,
        TsType right,
        IdentityComparisonContext context,
        int depth)
    {
        var pair = new ComparisonPair(GetIdentityComparisonKey(left), GetIdentityComparisonKey(right));
        if (context.Memo.TryGetValue(pair, out var cached))
        {
            return cached;
        }

        if (!context.Active.Add(pair))
        {
            return true;
        }

        try
        {
            var result = CompareStructuralIdentityCore(left, right, context, depth);
            context.Memo[pair] = result;
            return result;
        }
        finally
        {
            context.Active.Remove(pair);
        }
    }

    private static bool CompareStructuralIdentityCore(
        TsType left,
        TsType right,
        IdentityComparisonContext context,
        int depth)
    {
        var leftObject = left as ObjectType;
        var rightObject = right as ObjectType;
        if (leftObject?.Name is not null && rightObject?.Name is not null &&
            leftObject.TypeArguments is { Count: > 0 } leftArguments &&
            rightObject.TypeArguments is { Count: > 0 } rightArguments &&
            leftArguments.Count == rightArguments.Count &&
            BaseGenericName(leftObject.Name) == BaseGenericName(rightObject.Name))
        {
            // Same generic target: compare its arguments before expanding members. Besides
            // matching the checker's type-reference fast path, this prevents nested recursive
            // library interfaces (Promise/PromiseLike, Array-like helpers) from expanding into
            // large structural graphs merely to prove identical instantiations identical.
            var argumentsIdentical = true;
            foreach (var pair in leftArguments)
            {
                if (!rightArguments.TryGetValue(pair.Key, out var rightArgument) ||
                    !AreIdenticalCore(pair.Value, rightArgument, context, depth + 1))
                {
                    argumentsIdentical = false;
                    break;
                }
            }

            if (argumentsIdentical)
            {
                return true;
            }
        }

        var leftProperties = leftObject?.Properties ?? Array.Empty<TsProperty>();
        var rightProperties = rightObject?.Properties ?? Array.Empty<TsProperty>();
        var leftCalls = GetIdentityCallSignatures(left);
        var rightCalls = GetIdentityCallSignatures(right);
        var leftConstructs = GetIdentityConstructSignatures(left);
        var rightConstructs = GetIdentityConstructSignatures(right);
        var leftIndexes = leftObject?.IndexSignatures ?? Array.Empty<IndexSignatureType>();
        var rightIndexes = rightObject?.IndexSignatures ?? Array.Empty<IndexSignatureType>();

        if (IsProvisional(leftProperties) || IsProvisional(rightProperties) ||
            IsProvisional(leftCalls) || IsProvisional(rightCalls) ||
            IsProvisional(leftConstructs) || IsProvisional(rightConstructs) ||
            IsProvisional(leftIndexes) || IsProvisional(rightIndexes))
        {
            return true;
        }

        if (leftObject is not null && rightObject is not null)
        {
            if (leftObject.IsArrayDerived != rightObject.IsArrayDerived ||
                (leftObject.ArrayElementType is null) != (rightObject.ArrayElementType is null))
            {
                return false;
            }

            if (leftObject.ArrayElementType is { } leftElement && rightObject.ArrayElementType is { } rightElement &&
                !AreIdenticalCore(leftElement, rightElement, context, depth + 1))
            {
                return false;
            }
        }

        if (leftProperties.Count != rightProperties.Count)
        {
            return false;
        }

        var rightPropertiesByName = new Dictionary<string, TsProperty>(rightProperties.Count, StringComparer.Ordinal);
        foreach (var property in rightProperties)
        {
            if (!rightPropertiesByName.TryAdd(property.Name, property))
            {
                return false;
            }
        }

        foreach (var leftProperty in leftProperties)
        {
            if (!rightPropertiesByName.TryGetValue(leftProperty.Name, out var rightProperty) ||
                leftProperty.IsOptional != rightProperty.IsOptional ||
                leftProperty.IsReadonly != rightProperty.IsReadonly ||
                !AreIdenticalCore(leftProperty.Type, rightProperty.Type, context, depth + 1))
            {
                return false;
            }
        }

        if (leftCalls.Count != rightCalls.Count)
        {
            return false;
        }

        for (var i = 0; i < leftCalls.Count; i++)
        {
            if (!FunctionsIdentical(leftCalls[i], rightCalls[i], context, depth + 1))
            {
                return false;
            }
        }

        if (leftConstructs.Count != rightConstructs.Count)
        {
            return false;
        }

        for (var i = 0; i < leftConstructs.Count; i++)
        {
            if (!ConstructorsIdentical(leftConstructs[i], rightConstructs[i], context, depth + 1))
            {
                return false;
            }
        }

        if (leftIndexes.Count != rightIndexes.Count)
        {
            return false;
        }

        var matchedIndexes = new bool[rightIndexes.Count];
        foreach (var leftIndex in leftIndexes)
        {
            var found = false;
            for (var i = 0; i < rightIndexes.Count; i++)
            {
                if (!matchedIndexes[i] &&
                    AreIdenticalCore(leftIndex.KeyType, rightIndexes[i].KeyType, context, depth + 1) &&
                    AreIdenticalCore(leftIndex.ValueType, rightIndexes[i].ValueType, context, depth + 1))
                {
                    matchedIndexes[i] = true;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    private static bool FunctionsIdentical(
        FunctionType left,
        FunctionType right,
        IdentityComparisonContext context,
        int depth)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.TypeParameters.Count != right.TypeParameters.Count || left.Parameters.Count != right.Parameters.Count)
        {
            return false;
        }

        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < left.TypeParameters.Count; i++)
        {
            mapping[left.TypeParameters[i].Identity] = right.TypeParameters[i];
        }

        var substituter = mapping.Count == 0 ? null : new TypeSubstituter(mapping);
        TsType MapLeft(TsType type) => substituter is null ? type : substituter.Apply(type);

        for (var i = 0; i < left.TypeParameters.Count; i++)
        {
            var leftConstraint = MapLeft(left.TypeParameters[i].DeclaredConstraint ?? PrimitiveType.Unknown);
            var rightConstraint = right.TypeParameters[i].DeclaredConstraint ?? PrimitiveType.Unknown;
            if (!AreIdenticalCore(leftConstraint, rightConstraint, context, depth + 1))
            {
                return false;
            }
        }

        for (var i = 0; i < left.Parameters.Count; i++)
        {
            var leftParameter = left.Parameters[i];
            var rightParameter = right.Parameters[i];
            if (leftParameter.IsOptional != rightParameter.IsOptional ||
                leftParameter.IsRest != rightParameter.IsRest ||
                !AreIdenticalCore(MapLeft(leftParameter.Type), rightParameter.Type, context, depth + 1))
            {
                return false;
            }
        }

        var leftPredicate = left.TypePredicate;
        var rightPredicate = right.TypePredicate;
        if (leftPredicate is null || rightPredicate is null)
        {
            return leftPredicate is null && rightPredicate is null &&
                AreIdenticalCore(MapLeft(left.ReturnType), right.ReturnType, context, depth + 1);
        }

        if (FindPredicateParameterIndex(left) != FindPredicateParameterIndex(right))
        {
            return false;
        }

        if (FindPredicateParameterIndex(left) < 0 && leftPredicate.ParameterName != rightPredicate.ParameterName)
        {
            return false;
        }

        return AreIdenticalCore(MapLeft(leftPredicate.AssertedType), rightPredicate.AssertedType, context, depth + 1);
    }

    private static bool ConstructorsIdentical(
        ConstructorType left,
        ConstructorType right,
        IdentityComparisonContext context,
        int depth)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.TypeParameters.Count != right.TypeParameters.Count || left.Parameters.Count != right.Parameters.Count)
        {
            return false;
        }

        var mapping = new Dictionary<object, TsType>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < left.TypeParameters.Count; i++)
        {
            mapping[left.TypeParameters[i].Identity] = right.TypeParameters[i];
        }

        var substituter = mapping.Count == 0 ? null : new TypeSubstituter(mapping);
        TsType MapLeft(TsType type) => substituter is null ? type : substituter.Apply(type);

        for (var i = 0; i < left.TypeParameters.Count; i++)
        {
            var leftConstraint = MapLeft(left.TypeParameters[i].DeclaredConstraint ?? PrimitiveType.Unknown);
            var rightConstraint = right.TypeParameters[i].DeclaredConstraint ?? PrimitiveType.Unknown;
            if (!AreIdenticalCore(leftConstraint, rightConstraint, context, depth + 1))
            {
                return false;
            }
        }

        for (var i = 0; i < left.Parameters.Count; i++)
        {
            var leftParameter = left.Parameters[i];
            var rightParameter = right.Parameters[i];
            if (leftParameter.IsOptional != rightParameter.IsOptional ||
                leftParameter.IsRest != rightParameter.IsRest ||
                !AreIdenticalCore(MapLeft(leftParameter.Type), rightParameter.Type, context, depth + 1))
            {
                return false;
            }
        }

        return AreIdenticalCore(MapLeft(left.InstanceType), right.InstanceType, context, depth + 1);
    }

    private static int FindPredicateParameterIndex(FunctionType function)
    {
        if (function.TypePredicate is null)
        {
            return -1;
        }

        for (var i = 0; i < function.Parameters.Count; i++)
        {
            if (function.Parameters[i].Name == function.TypePredicate.ParameterName)
            {
                return i;
            }
        }

        return -1;
    }

    private static IReadOnlyList<FunctionType> GetIdentityCallSignatures(TsType type) => type switch
    {
        FunctionType function => [function],
        ObjectType obj => obj.CallSignatures,
        _ => Array.Empty<FunctionType>(),
    };

    private static IReadOnlyList<ConstructorType> GetIdentityConstructSignatures(TsType type) => type switch
    {
        ConstructorType constructor => [constructor],
        ObjectType obj => obj.ConstructSignatures,
        _ => Array.Empty<ConstructorType>(),
    };

    private static bool IsProvisional<T>(IReadOnlyList<T> types) =>
        ReferenceEquals(types, ProvisionalTypeList<T>.Instance);

    private static object GetIdentityComparisonKey(TsType type) => type switch
    {
        TypeParameterType parameter => parameter.Identity,
        InferTypePlaceholder infer => infer.Identity,
        _ => type,
    };

    public static bool AreComparable(TsType left, TsType right)
    {
        var source = Materialize(left);
        var target = Materialize(right);
        if (source.IsAny || target.IsAny || source is PrimitiveType { DisplayName: "unknown" } || target is PrimitiveType { DisplayName: "unknown" })
        {
            return true;
        }

        if (source is PrimitiveType { DisplayName: "null" or "undefined" } || target is PrimitiveType { DisplayName: "null" or "undefined" })
        {
            return true;
        }

        if (source is PrimitiveType { IsNever: true } || target is PrimitiveType { IsNever: true })
        {
            return true;
        }

        if (source is TypeParameterType sourceParameter && sourceParameter.Constraint is not null)
        {
            return AreComparable(sourceParameter.Constraint, target);
        }

        if (target is TypeParameterType targetParameter && targetParameter.Constraint is not null)
        {
            return AreComparable(source, targetParameter.Constraint);
        }

        if (source is UnionType sourceUnion)
        {
            return sourceUnion.Types.Any(item => AreComparable(item, target));
        }

        if (target is UnionType targetUnion)
        {
            return targetUnion.Types.Any(item => AreComparable(source, item));
        }

        if (source is EnumType sourceEnum && target is LiteralType targetLiteral && targetLiteral.BaseType == PrimitiveType.Number)
        {
            return TryGetNumber(targetLiteral, out var value) && sourceEnum.ContainsNumber(value);
        }

        if (target is EnumType targetEnum && source is LiteralType sourceLiteral && sourceLiteral.BaseType == PrimitiveType.Number)
        {
            return TryGetNumber(sourceLiteral, out var value) && targetEnum.ContainsNumber(value);
        }

        if (source is EnumType && target is PrimitiveType { DisplayName: "number" } ||
            target is EnumType && source is PrimitiveType { DisplayName: "number" })
        {
            return true;
        }

        if (IsAssignableTo(source, target) || IsAssignableTo(target, source))
        {
            return true;
        }

        return source is PrimitiveType && target is PrimitiveType && source.DisplayName == target.DisplayName;
    }

    private static bool TryGetNumber(LiteralType literal, out double value)
    {
        if (literal.BaseType != PrimitiveType.Number)
        {
            value = 0;
            return false;
        }

        return TryParseNumber(literal.Value, out value);
    }

    private static bool TryParseNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static object GetComparisonKey(TsType type) => type switch
    {
        ObjectType { Name: not null } named => named.Name,
        TypeParameterType parameter => parameter.Identity,
        LiteralType literal => $"{literal.BaseType.DisplayName}:{literal.Value}",
        EnumType enumType => enumType,
        _ => type,
    };
}
