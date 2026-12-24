namespace TypeScriptCS.Semantic;

/// <summary>
/// Transparent marker for the compiler intrinsic <c>NoInfer&lt;T&gt;</c>.
/// </summary>
/// <remarks>
/// Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
/// internal/checker/checker.go isNoInferType/getNoInferType/isNoInferTargetType and
/// internal/checker/inference.go inferFromTypes. Upstream represents NoInfer as a substitution
/// type with an unknown constraint. This implementation keeps a dedicated transparent wrapper so
/// normal materialization, substitution, relations, constraints, and display all see the inner
/// type, while inference can still recognize and skip the wrapper before materialization.
/// </remarks>
internal sealed class NoInferType(TsType inner) : TsType
{
    public TsType Inner { get; } = inner;

    public override string DisplayName => Inner.DisplayName;

    public override bool IsAny => Inner.IsAny;

    public override bool IsNever => Inner.IsNever;

    public override bool IsObjectLike => Inner.IsObjectLike;

    /// <summary>
    /// Applies the upstream conservative preservation rule for NoInfer targets: retain the
    /// marker for types that may contain type variables or non-empty objects, and erase it for
    /// concrete primitives, literals, and empty anonymous objects.
    /// </summary>
    internal static TsType Create(TsType inner) =>
        ShouldPreserve(inner) ? new NoInferType(inner) : inner;

    internal TsType Substitute(TypeRelations.TypeSubstituter substituter)
    {
        // Provenance: internal/checker/checker.go instantiateType substitution branch:
        // instantiate the base type and reapply getNoInferType so a marker that no longer wraps
        // an object/instantiable type is erased.
        var substituted = substituter.Apply(Inner);
        return ReferenceEquals(substituted, Inner) ? this : Create(substituted);
    }

    private static bool ShouldPreserve(TsType type) => type switch
    {
        NoInferType => false,
        UnionType union => union.Types.Any(ShouldPreserve),
        IntersectionType intersection => intersection.Types.Any(ShouldPreserve),
        ObjectType obj => !IsEmptyAnonymousObject(obj),
        ArrayType or TupleType or FunctionType or ConstructorType or MappedType or
            NamedObjectReference or ModuleNamespaceType => true,
        TemplateLiteralType templateLiteral => !IsPatternLiteralType(templateLiteral),
        PrimitiveType or LiteralType or EnumType or ErrorType or OpaqueType => false,
        _ => true,
    };

    private static bool IsEmptyAnonymousObject(ObjectType obj) =>
        obj.Name is null &&
        obj.IndexValueType is null &&
        obj.ArrayElementType is null &&
        !obj.IsArrayDerived &&
        obj.Properties.Count == 0 &&
        obj.IndexSignatures.Count == 0 &&
        obj.CallSignatures.Count == 0 &&
        obj.ConstructSignatures.Count == 0;

    private static bool IsPatternLiteralType(TemplateLiteralType templateLiteral) =>
        templateLiteral.Types.All(IsPatternLiteralPlaceholderType);

    private static bool IsPatternLiteralPlaceholderType(TsType type) => type switch
    {
        IntersectionType intersection => IsPatternLiteralIntersection(intersection),
        PrimitiveType { DisplayName: "null" or "undefined" } => true,
        PrimitiveType primitive => primitive.DisplayName is "any" or "string" or "number" or "bigint",
        LiteralType => true,
        TemplateLiteralType templateLiteral => IsPatternLiteralType(templateLiteral),
        _ => false,
    };

    private static bool IsPatternLiteralIntersection(IntersectionType intersection)
    {
        var seenPlaceholder = false;
        foreach (var member in intersection.Types)
        {
            if (member is PrimitiveType { DisplayName: "null" or "undefined" } ||
                member is LiteralType ||
                IsPatternLiteralPlaceholderType(member))
            {
                seenPlaceholder = true;
            }
            else if (!member.IsObjectLike)
            {
                return false;
            }
        }

        return seenPlaceholder;
    }
}

