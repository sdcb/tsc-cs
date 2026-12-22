using System.Collections.Immutable;

namespace TypeScriptCS.Semantic;

public abstract class TsType
{
    public abstract string DisplayName { get; }

    public virtual bool IsAny => false;

    public virtual bool IsNever => false;

    public override string ToString() => DisplayName;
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

    public override string DisplayName => IsReadonly ? $"readonly {ElementType.DisplayName}[]" : $"{ElementType.DisplayName}[]";
}

public sealed class TupleType(IReadOnlyList<TsType> elementTypes) : TsType
{
    public IReadOnlyList<TsType> ElementTypes { get; } = elementTypes;

    public override string DisplayName => $"[{string.Join(", ", ElementTypes.Select(static type => type.DisplayName))}]";
}

public sealed class UnionType : TsType
{
    public UnionType(IEnumerable<TsType> types)
    {
        var flattened = new List<TsType>();
        foreach (var type in types)
        {
            if (type is UnionType union)
            {
                flattened.AddRange(union.Types);
            }
            else if (type is not PrimitiveType { IsNever: true })
            {
                flattened.Add(type);
            }
        }

        Types = flattened.DistinctBy(static type => type.DisplayName).ToImmutableArray();
    }

    public IReadOnlyList<TsType> Types { get; }

    public override string DisplayName => string.Join(" | ", Types.Select(static type => type.DisplayName));
}

public sealed class IntersectionType(IReadOnlyList<TsType> types) : TsType
{
    public IReadOnlyList<TsType> Types { get; } = types;

    public override string DisplayName => string.Join(" & ", Types.Select(static type => type.DisplayName));
}

public sealed record TsProperty(string Name, TsType Type, bool IsOptional, bool IsReadonly);

public sealed class ObjectType : TsType
{
    private readonly Func<IReadOnlyList<TsProperty>>? _propertyResolver;
    private IReadOnlyList<TsProperty>? _properties;
    private readonly IReadOnlyDictionary<string, TsType>? _typeArguments;

    public ObjectType(
        string? name,
        Func<IReadOnlyList<TsProperty>>? propertyResolver = null,
        IReadOnlyDictionary<string, TsType>? typeArguments = null,
        TsType? indexValueType = null)
    {
        Name = name;
        _propertyResolver = propertyResolver;
        _typeArguments = typeArguments;
        IndexValueType = indexValueType;
    }

    public string? Name { get; }

    public IReadOnlyDictionary<string, TsType>? TypeArguments => _typeArguments;

    public TsType? IndexValueType { get; }

    public IReadOnlyList<TsProperty> Properties => _properties ??= _propertyResolver?.Invoke() ?? [];

    public override string DisplayName
    {
        get
        {
            if (Name is not null)
            {
                return Name;
            }

            var properties = Properties;
            return properties.Count == 0
                ? IndexValueType is null ? "{}" : $"{{ [key: string]: {IndexValueType.DisplayName} }}"
                : $"{{ {string.Join("; ", properties.Select(static property => $"{property.Name}: {property.Type.DisplayName}"))}; }}";
        }
    }
}

public sealed class FunctionType(
    IReadOnlyList<ParameterType> parameters,
    TsType returnType,
    string? name = null,
    IReadOnlyList<string>? typeParameterNames = null) : TsType
{
    public IReadOnlyList<ParameterType> Parameters { get; } = parameters;

    public TsType ReturnType { get; } = returnType;

    public string? Name { get; } = name;

    public IReadOnlyList<string>? TypeParameterNames { get; } = typeParameterNames;

    public override string DisplayName
    {
        get
        {
            var parameters = string.Join(", ", Parameters.Select(static parameter =>
                $"{(parameter.IsRest ? "..." : string.Empty)}{parameter.Name}{(parameter.IsOptional ? "?" : string.Empty)}: {parameter.Type.DisplayName}"));
            var typeParameters = TypeParameterNames is { Count: > 0 }
                ? $"<{string.Join(", ", TypeParameterNames)}>"
                : string.Empty;
            return $"{typeParameters}({parameters}) => {ReturnType.DisplayName}";
        }
    }
}

public sealed record ParameterType(string Name, TsType Type, bool IsOptional, bool IsRest);

public sealed class ConstructorType(IReadOnlyList<ParameterType> parameters, TsType instanceType, string? name = null) : TsType
{
    public IReadOnlyList<ParameterType> Parameters { get; } = parameters;

    public TsType InstanceType { get; } = instanceType;

    public string? Name { get; } = name;

    public override string DisplayName => $"new {Name ?? "anonymous"}({string.Join(", ", Parameters.Select(static parameter => $"{parameter.Name}: {parameter.Type.DisplayName}"))}) => {InstanceType.DisplayName}";
}

public sealed class TypeParameterType(string name, TsType? constraint = null) : TsType
{
    public string Name { get; } = name;

    public TsType? Constraint { get; } = constraint;

    public override string DisplayName => Name;
}

public sealed class OpaqueType(string displayName) : TsType
{
    public override string DisplayName { get; } = displayName;
}

public static class TypeRelations
{
    private readonly record struct ComparisonPair(object SourceKey, object TargetKey);

    [ThreadStatic]
    private static HashSet<ComparisonPair>? t_active;

    public static bool IsAssignableTo(TsType source, TsType target)
    {
        var pooled = t_active ??= [];
        var active = pooled.Count == 0 ? pooled : [];
        try
        {
            return IsAssignableTo(source, target, active);
        }
        finally
        {
            if (ReferenceEquals(active, pooled))
            {
                active.Clear();
            }
        }
    }

    private static bool IsAssignableTo(TsType source, TsType target, HashSet<ComparisonPair> active)
    {
        if (source.IsAny || target.IsAny || source.IsNever || target is PrimitiveType { DisplayName: "unknown" })
        {
            return true;
        }

        if (source is PrimitiveType { DisplayName: "unknown" })
        {
            return target is PrimitiveType { DisplayName: "unknown" or "any" };
        }

        if (source is UnionType sourceUnion)
        {
            foreach (var type in sourceUnion.Types)
            {
                if (!IsAssignableTo(type, target, active))
                {
                    return false;
                }
            }

            return true;
        }

        if (target is UnionType targetUnion)
        {
            foreach (var type in targetUnion.Types)
            {
                if (IsAssignableTo(source, type, active))
                {
                    return true;
                }
            }

            return false;
        }

        if (source is LiteralType literal)
        {
            return target is LiteralType targetLiteral
                ? literal.Value == targetLiteral.Value && literal.BaseType == targetLiteral.BaseType
                : IsAssignableTo(literal.BaseType, target, active);
        }

        if (target is LiteralType)
        {
            return false;
        }

        if (source is TypeParameterType sourceParameter)
        {
            return sourceParameter.Constraint is not null && IsAssignableTo(sourceParameter.Constraint, target, active);
        }

        if (target is TypeParameterType targetParameter)
        {
            return source is TypeParameterType sourceTypeParameter && sourceTypeParameter.Name == targetParameter.Name ||
                   targetParameter.Constraint is not null && IsAssignableTo(source, targetParameter.Constraint, active);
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
            if (source is ArrayType sourceArray)
            {
                if (target is ArrayType targetArray)
                {
                    return IsAssignableTo(sourceArray.ElementType, targetArray.ElementType, active);
                }

                if (target is PrimitiveType { DisplayName: "object" })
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
                        if (!IsAssignableTo(element, targetArray.ElementType, active))
                        {
                            return false;
                        }
                    }

                    return true;
                }

                if (target is TupleType targetTuple && sourceTuple.ElementTypes.Count == targetTuple.ElementTypes.Count)
                {
                    for (var i = 0; i < sourceTuple.ElementTypes.Count; i++)
                    {
                        if (!IsAssignableTo(sourceTuple.ElementTypes[i], targetTuple.ElementTypes[i], active))
                        {
                            return false;
                        }
                    }

                    return true;
                }
            }

            if (source is ObjectType sourceObject && target is ObjectType targetObject)
            {
                return IsObjectAssignableTo(sourceObject, targetObject, active);
            }

            if (source is FunctionType sourceFunction && target is FunctionType targetFunction)
            {
                if (sourceFunction.Parameters.Count > targetFunction.Parameters.Count)
                {
                    return false;
                }

                for (var i = 0; i < sourceFunction.Parameters.Count; i++)
                {
                    if (!IsAssignableTo(targetFunction.Parameters[i].Type, sourceFunction.Parameters[i].Type, active))
                    {
                        return false;
                    }
                }

                return IsAssignableTo(sourceFunction.ReturnType, targetFunction.ReturnType, active);
            }

            if (source is ObjectType or FunctionType or ArrayType or TupleType && target is PrimitiveType { DisplayName: "object" })
            {
                return true;
            }

            if (source is IntersectionType sourceIntersection)
            {
                foreach (var type in sourceIntersection.Types)
                {
                    if (IsAssignableTo(type, target, active))
                    {
                        return true;
                    }
                }

                return false;
            }

            if (target is IntersectionType targetIntersection)
            {
                foreach (var type in targetIntersection.Types)
                {
                    if (!IsAssignableTo(source, type, active))
                    {
                        return false;
                    }
                }

                return true;
            }

            return ReferenceEquals(source, target) || source.GetType() == target.GetType() && source.DisplayName == target.DisplayName;
        }
        finally
        {
            active.Remove(comparison);
        }
    }

    private static object GetComparisonKey(TsType type) => type is ObjectType { Name: not null } named ? named.Name : type;

    private static bool IsObjectAssignableTo(ObjectType source, ObjectType target, HashSet<ComparisonPair> active)
    {
        if (target.IndexValueType is { } indexValueType)
        {
            foreach (var property in source.Properties)
            {
                if (!IsAssignableTo(property.Type, indexValueType, active))
                {
                    return false;
                }
            }
        }

        foreach (var targetProperty in target.Properties)
        {
            var sourceProperty = source.Properties.FirstOrDefault(property => property.Name == targetProperty.Name);
            if (sourceProperty is null)
            {
                if (!targetProperty.IsOptional)
                {
                    return false;
                }

                continue;
            }

            if (!IsAssignableTo(sourceProperty.Type, targetProperty.Type, active))
            {
                return false;
            }
        }

        return true;
    }

    public static bool AreEqual(TsType left, TsType right) => IsAssignableTo(left, right) && IsAssignableTo(right, left);
}
