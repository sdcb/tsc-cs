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

    public ObjectType(string? name, Func<IReadOnlyList<TsProperty>>? propertyResolver = null, IReadOnlyDictionary<string, TsType>? typeArguments = null)
    {
        Name = name;
        _propertyResolver = propertyResolver;
        _typeArguments = typeArguments;
    }

    public string? Name { get; }

    public IReadOnlyDictionary<string, TsType>? TypeArguments => _typeArguments;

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
                ? "{}"
                : $"{{ {string.Join("; ", properties.Select(static property => $"{property.Name}: {property.Type.DisplayName}"))}; }}";
        }
    }
}

public sealed class FunctionType(IReadOnlyList<ParameterType> parameters, TsType returnType, string? name = null) : TsType
{
    public IReadOnlyList<ParameterType> Parameters { get; } = parameters;

    public TsType ReturnType { get; } = returnType;

    public string? Name { get; } = name;

    public override string DisplayName
    {
        get
        {
            var signature = $"({string.Join(", ", Parameters.Select(static parameter => $"{parameter.Name}: {parameter.Type.DisplayName}"))}) => {ReturnType.DisplayName}";
            return Name is null ? signature : $"{Name}{signature[(signature.IndexOf(')') + 1)..]}";
        }
    }
}

public sealed record ParameterType(string Name, TsType Type, bool IsOptional, bool IsRest);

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
    public static bool IsAssignableTo(TsType source, TsType target)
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
            return sourceUnion.Types.All(type => IsAssignableTo(type, target));
        }

        if (target is UnionType targetUnion)
        {
            return targetUnion.Types.Any(type => IsAssignableTo(source, type));
        }

        if (source is LiteralType literal)
        {
            return target is LiteralType targetLiteral
                ? literal.Value == targetLiteral.Value && literal.BaseType == targetLiteral.BaseType
                : IsAssignableTo(literal.BaseType, target);
        }

        if (target is LiteralType)
        {
            return false;
        }

        if (source is TypeParameterType sourceParameter)
        {
            return sourceParameter.Constraint is null ? false : IsAssignableTo(sourceParameter.Constraint, target);
        }

        if (target is TypeParameterType targetParameter)
        {
            return source is TypeParameterType sourceTypeParameter && sourceTypeParameter.Name == targetParameter.Name ||
                   targetParameter.Constraint is not null && IsAssignableTo(source, targetParameter.Constraint);
        }

        if (source is ArrayType sourceArray)
        {
            if (target is ArrayType targetArray)
            {
                return IsAssignableTo(sourceArray.ElementType, targetArray.ElementType);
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
                return sourceTuple.ElementTypes.All(element => IsAssignableTo(element, targetArray.ElementType));
            }

            if (target is TupleType targetTuple && sourceTuple.ElementTypes.Count == targetTuple.ElementTypes.Count)
            {
                return sourceTuple.ElementTypes.Zip(targetTuple.ElementTypes).All(static pair => IsAssignableTo(pair.First, pair.Second));
            }
        }

        if (source is ObjectType sourceObject && target is ObjectType targetObject)
        {
            return IsObjectAssignableTo(sourceObject, targetObject);
        }

        if (source is FunctionType sourceFunction && target is FunctionType targetFunction)
        {
            return sourceFunction.Parameters.Count <= targetFunction.Parameters.Count &&
                   targetFunction.Parameters.Zip(sourceFunction.Parameters).All(static pair =>
                       IsAssignableTo(pair.First.Type, pair.Second.Type)) &&
                   IsAssignableTo(sourceFunction.ReturnType, targetFunction.ReturnType);
        }

        if (source is ObjectType or FunctionType or ArrayType or TupleType && target is PrimitiveType { DisplayName: "object" })
        {
            return true;
        }

        if (source is IntersectionType sourceIntersection)
        {
            return sourceIntersection.Types.Any(type => IsAssignableTo(type, target));
        }

        if (target is IntersectionType targetIntersection)
        {
            return targetIntersection.Types.All(type => IsAssignableTo(source, type));
        }

        return ReferenceEquals(source, target) || source.GetType() == target.GetType() && source.DisplayName == target.DisplayName;
    }

    private static bool IsObjectAssignableTo(ObjectType source, ObjectType target)
    {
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

            if (!IsAssignableTo(sourceProperty.Type, targetProperty.Type))
            {
                return false;
            }
        }

        return true;
    }

    public static bool AreEqual(TsType left, TsType right) => IsAssignableTo(left, right) && IsAssignableTo(right, left);
}
