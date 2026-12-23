namespace TypeScriptCS.Semantic;

/// <summary>
/// Projects the current C# type graph onto the pinned typescript-go <see cref="ObjectFlags"/> model.
/// </summary>
/// <remarks>
/// Provenance: classification rules follow <c>newObjectType</c>, <c>createTypeReference</c>,
/// <c>getUnionType</c>, and the intersection propagation checks in pinned typescript-go
/// 89d5d5b2849a0db0957065889ca58536fa6d2e4a (<c>internal/checker/checker.go</c> and
/// <c>types.go</c>). This is a derived view over the existing representation until object
/// flags are stored directly on <see cref="TsType"/>; it never mutates or forces evaluation
/// of unrelated deferred computations.
/// </remarks>
public static class ObjectFlagsClassifier
{
    public static ObjectFlags GetObjectFlags(TsType? type) =>
        Classify(type, new HashSet<TsType>(ReferenceEqualityComparer.Instance));

    public static bool IsClassOrInterface(TsType? type) =>
        GetObjectFlags(type).IsClassOrInterface();

    public static bool IsReference(TsType? type) =>
        GetObjectFlags(type).HasAny(ObjectFlags.Reference);

    public static bool IsTuple(TsType? type) =>
        GetObjectFlags(type).HasAny(ObjectFlags.Tuple);

    public static bool IsMapped(TsType? type) =>
        GetObjectFlags(type).HasAny(ObjectFlags.Mapped);

    private static ObjectFlags Classify(TsType? type, HashSet<TsType> active)
    {
        if (type is null || !active.Add(type))
        {
            return ObjectFlags.None;
        }

        try
        {
            switch (type)
            {
                case ArrayType:
                    return ObjectFlags.Reference;
                case TupleType:
                    return ObjectFlags.Reference | ObjectFlags.Tuple;
                case FunctionType or ConstructorType or ModuleNamespaceType:
                    return ObjectFlags.Anonymous;
                case MappedType:
                    return ObjectFlags.Mapped;
                case ObjectType objectType:
                    return ClassifyObject(objectType);
                case UnionType union:
                    return ClassifyUnion(union, active);
                case IntersectionType intersection:
                    return ClassifyIntersection(intersection, active);
                case NamedObjectReference named:
                    return Classify(named.Target, active);
                case DeferredTypeReference deferred:
                    return Classify(deferred.Target, active);
                case TypeAliasReference alias:
                    return ClassifyMaterialized(alias, active);
                case RecursiveAliasInstantiation recursive:
                    return ClassifyMaterialized(recursive, active);
                default:
                    return ObjectFlags.None;
            }
        }
        finally
        {
            active.Remove(type);
        }
    }

    private static ObjectFlags ClassifyObject(ObjectType type)
    {
        var isInstantiated = type.GenericArguments is { Count: > 0 };
        return type.GenericSymbol switch
        {
            ClassSymbol => ObjectFlags.Class | (isInstantiated ? ObjectFlags.Reference : ObjectFlags.None),
            InterfaceSymbol => ObjectFlags.Interface | (isInstantiated ? ObjectFlags.Reference : ObjectFlags.None),
            not null => ObjectFlags.Anonymous | (isInstantiated ? ObjectFlags.Instantiated : ObjectFlags.None),
            null => ObjectFlags.Anonymous | (isInstantiated ? ObjectFlags.Instantiated : ObjectFlags.None),
        };
    }

    private static ObjectFlags ClassifyUnion(UnionType union, HashSet<TsType> active)
    {
        if (union.Types.Count == 0)
        {
            return ObjectFlags.None;
        }

        var flags = ObjectFlags.None;
        var allPrimitive = true;
        foreach (var member in union.Types)
        {
            allPrimitive &= TypeFlagsClassifier.IsPrimitive(member);
            if (member is IntersectionType)
            {
                flags |= ObjectFlags.ContainsIntersections;
            }

            flags |= Classify(member, active) & ObjectFlags.PropagatingFlags;
        }

        if (allPrimitive)
        {
            flags |= ObjectFlags.PrimitiveUnion;
        }

        if (union.Types.All(IsNullOrUndefinedOrEmptyObject))
        {
            flags |= ObjectFlags.IsUnknownLikeUnionComputed | ObjectFlags.IsUnknownLikeUnion;
        }

        return flags;
    }

    private static ObjectFlags ClassifyIntersection(IntersectionType intersection, HashSet<TsType> active)
    {
        var flags = ObjectFlags.None;
        var containsTypeParameter = false;
        var containsOther = false;
        foreach (var member in intersection.Types)
        {
            var materialized = TypeRelations.Materialize(member);
            if (materialized is PrimitiveType { IsNever: true })
            {
                flags |= ObjectFlags.IsNeverIntersectionComputed | ObjectFlags.IsNeverIntersection;
            }

            if (materialized is TypeParameterType)
            {
                containsTypeParameter = true;
            }
            else
            {
                containsOther = true;
            }

            flags |= Classify(materialized, active) & ObjectFlags.PropagatingFlags;
        }

        if (containsTypeParameter && containsOther && intersection.Types.Count > 1)
        {
            flags |= ObjectFlags.IsConstrainedTypeVariable;
        }

        return flags;
    }

    private static ObjectFlags ClassifyMaterialized(TsType type, HashSet<TsType> active)
    {
        var materialized = type switch
        {
            TypeAliasReference alias => alias.Materialize(),
            RecursiveAliasInstantiation recursive => recursive.Materialize(),
            _ => type,
        };
        return ReferenceEquals(materialized, type)
            ? ObjectFlags.None
            : Classify(materialized, active);
    }

    private static bool IsNullOrUndefinedOrEmptyObject(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type is PrimitiveType { DisplayName: "null" or "undefined" } || IsEmptyObject(type);
    }

    private static bool IsEmptyObject(TsType type) =>
        type is ObjectType { Name: null, AliasDisplayName: null, IndexValueType: null, ArrayElementType: null, IsArrayDerived: false } obj &&
        obj.Properties.Count == 0 && obj.IndexSignatures.Count == 0 && obj.CallSignatures.Count == 0 && obj.ConstructSignatures.Count == 0;
}
