using System.Reflection;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class TypeFlagsAlignmentTests
{
    [Fact]
    public void EnumLayoutMatchesPinnedUpstreamBitsAndComposites()
    {
        Assert.Equal(typeof(uint), Enum.GetUnderlyingType(typeof(TypeFlags)));
        Assert.NotNull(typeof(TypeFlags).GetCustomAttribute<FlagsAttribute>());

        var upstreamBits = new[]
        {
            TypeFlags.Any,
            TypeFlags.Unknown,
            TypeFlags.Undefined,
            TypeFlags.Null,
            TypeFlags.Void,
            TypeFlags.String,
            TypeFlags.Number,
            TypeFlags.BigInt,
            TypeFlags.Boolean,
            TypeFlags.ESSymbol,
            TypeFlags.StringLiteral,
            TypeFlags.NumberLiteral,
            TypeFlags.BigIntLiteral,
            TypeFlags.BooleanLiteral,
            TypeFlags.UniqueESSymbol,
            TypeFlags.EnumLiteral,
            TypeFlags.Enum,
            TypeFlags.NonPrimitive,
            TypeFlags.Never,
            TypeFlags.TypeParameter,
            TypeFlags.Object,
            TypeFlags.Index,
            TypeFlags.TemplateLiteral,
            TypeFlags.StringMapping,
            TypeFlags.Substitution,
            TypeFlags.IndexedAccess,
            TypeFlags.Conditional,
            TypeFlags.Union,
            TypeFlags.Intersection,
            TypeFlags.Reserved1,
            TypeFlags.Reserved2,
            TypeFlags.Reserved3,
        };

        Assert.Equal(0u, (uint)TypeFlags.None);
        for (var i = 0; i < upstreamBits.Length; i++)
        {
            var raw = (uint)upstreamBits[i];
            Assert.Equal(1u << i, raw);
            Assert.Equal(0u, raw & (raw - 1u));
        }

        Assert.Equal(32, upstreamBits.Select(static flag => (uint)flag).Distinct().Count());

        AssertComposite(TypeFlags.AnyOrUnknown, (1u << 0) | (1u << 1));
        AssertComposite(TypeFlags.Nullable, (1u << 2) | (1u << 3));
        AssertComposite(TypeFlags.Literal, (1u << 10) | (1u << 11) | (1u << 12) | (1u << 13));
        AssertComposite(TypeFlags.Unit, (1u << 16) | (1u << 10) | (1u << 11) | (1u << 12) | (1u << 13) | (1u << 14) | (1u << 2) | (1u << 3));
        AssertComposite(TypeFlags.Freshable, (1u << 16) | (1u << 10) | (1u << 11) | (1u << 12) | (1u << 13));
        AssertComposite(TypeFlags.StringOrNumberLiteral, (1u << 10) | (1u << 11));
        AssertComposite(TypeFlags.StringOrNumberLiteralOrUnique, (1u << 10) | (1u << 11) | (1u << 14));
        AssertComposite(TypeFlags.DefinitelyFalsy, (1u << 10) | (1u << 11) | (1u << 12) | (1u << 13) | (1u << 4) | (1u << 2) | (1u << 3));
        AssertComposite(TypeFlags.PossiblyFalsy, (1u << 10) | (1u << 11) | (1u << 12) | (1u << 13) | (1u << 4) | (1u << 2) | (1u << 3) | (1u << 5) | (1u << 6) | (1u << 7) | (1u << 8));
        AssertComposite(TypeFlags.Intrinsic, (1u << 0) | (1u << 1) | (1u << 5) | (1u << 6) | (1u << 7) | (1u << 9) | (1u << 4) | (1u << 2) | (1u << 3) | (1u << 18) | (1u << 17));
        AssertComposite(TypeFlags.StringLike, (1u << 5) | (1u << 10) | (1u << 22) | (1u << 23));
        AssertComposite(TypeFlags.NumberLike, (1u << 6) | (1u << 11) | (1u << 16));
        AssertComposite(TypeFlags.BigIntLike, (1u << 7) | (1u << 12));
        AssertComposite(TypeFlags.BooleanLike, (1u << 8) | (1u << 13));
        AssertComposite(TypeFlags.EnumLike, (1u << 16) | (1u << 15));
        AssertComposite(TypeFlags.ESSymbolLike, (1u << 9) | (1u << 14));
        AssertComposite(TypeFlags.VoidLike, (1u << 4) | (1u << 2));
        AssertComposite(TypeFlags.Primitive, (1u << 5) | (1u << 10) | (1u << 22) | (1u << 23) | (1u << 6) | (1u << 11) | (1u << 16) | (1u << 7) | (1u << 12) | (1u << 8) | (1u << 13) | (1u << 15) | (1u << 9) | (1u << 14) | (1u << 4) | (1u << 2) | (1u << 3));
        AssertComposite(TypeFlags.DefinitelyNonNullable, (1u << 5) | (1u << 10) | (1u << 22) | (1u << 23) | (1u << 6) | (1u << 11) | (1u << 16) | (1u << 7) | (1u << 12) | (1u << 8) | (1u << 13) | (1u << 15) | (1u << 9) | (1u << 14) | (1u << 20) | (1u << 17));
        AssertComposite(TypeFlags.DisjointDomains, (1u << 17) | (1u << 5) | (1u << 10) | (1u << 22) | (1u << 23) | (1u << 6) | (1u << 11) | (1u << 16) | (1u << 7) | (1u << 12) | (1u << 8) | (1u << 13) | (1u << 9) | (1u << 14) | (1u << 4) | (1u << 2) | (1u << 3));
        AssertComposite(TypeFlags.UnionOrIntersection, (1u << 27) | (1u << 28));
        AssertComposite(TypeFlags.StructuredType, (1u << 20) | (1u << 27) | (1u << 28));
        AssertComposite(TypeFlags.TypeVariable, (1u << 19) | (1u << 25));
        AssertComposite(TypeFlags.InstantiableNonPrimitive, (1u << 19) | (1u << 25) | (1u << 26) | (1u << 24));
        AssertComposite(TypeFlags.InstantiablePrimitive, (1u << 21) | (1u << 22) | (1u << 23));
        AssertComposite(TypeFlags.Instantiable, (1u << 19) | (1u << 25) | (1u << 26) | (1u << 24) | (1u << 21) | (1u << 22) | (1u << 23));
        AssertComposite(TypeFlags.StructuredOrInstantiable, (1u << 20) | (1u << 27) | (1u << 28) | (1u << 19) | (1u << 25) | (1u << 26) | (1u << 24) | (1u << 21) | (1u << 22) | (1u << 23));
        AssertComposite(TypeFlags.ObjectFlagsType, (1u << 0) | (1u << 2) | (1u << 3) | (1u << 18) | (1u << 20) | (1u << 27) | (1u << 28));
        AssertComposite(TypeFlags.Simplifiable, (1u << 25) | (1u << 26) | (1u << 21));
        AssertComposite(TypeFlags.Singleton, (1u << 0) | (1u << 1) | (1u << 5) | (1u << 6) | (1u << 8) | (1u << 7) | (1u << 9) | (1u << 4) | (1u << 2) | (1u << 3) | (1u << 18) | (1u << 17));
        AssertComposite(TypeFlags.Narrowable, (1u << 0) | (1u << 1) | (1u << 20) | (1u << 27) | (1u << 28) | (1u << 19) | (1u << 25) | (1u << 26) | (1u << 24) | (1u << 21) | (1u << 22) | (1u << 23) | (1u << 5) | (1u << 10) | (1u << 22) | (1u << 23) | (1u << 6) | (1u << 11) | (1u << 16) | (1u << 7) | (1u << 12) | (1u << 8) | (1u << 13) | (1u << 9) | (1u << 14) | (1u << 17));
        AssertComposite(TypeFlags.IncludesMask, (1u << 0) | (1u << 1) | (1u << 5) | (1u << 10) | (1u << 22) | (1u << 23) | (1u << 6) | (1u << 11) | (1u << 16) | (1u << 7) | (1u << 12) | (1u << 8) | (1u << 13) | (1u << 15) | (1u << 9) | (1u << 14) | (1u << 4) | (1u << 2) | (1u << 3) | (1u << 18) | (1u << 20) | (1u << 27) | (1u << 28) | (1u << 17) | (1u << 22) | (1u << 23));
        Assert.Equal(TypeFlags.TypeParameter, TypeFlags.IncludesMissingType);
        Assert.Equal(TypeFlags.Index, TypeFlags.IncludesNonWideningType);
        Assert.Equal(TypeFlags.IndexedAccess, TypeFlags.IncludesWildcard);
        Assert.Equal(TypeFlags.Conditional, TypeFlags.IncludesEmptyObject);
        Assert.Equal(TypeFlags.Substitution, TypeFlags.IncludesInstantiable);
        Assert.Equal(TypeFlags.Reserved1, TypeFlags.IncludesConstrainedTypeVariable);
        Assert.Equal(TypeFlags.Reserved2, TypeFlags.IncludesError);
        AssertComposite(TypeFlags.NotPrimitiveUnion, (1u << 0) | (1u << 1) | (1u << 4) | (1u << 18) | (1u << 20) | (1u << 28) | (1u << 24));
    }

    [Fact]
    public void PrimitiveTypesClassifyToExactUpstreamFlags()
    {
        Assert.Equal(TypeFlags.Any, TypeFlagsClassifier.GetFlags(PrimitiveType.Any));
        Assert.Equal(TypeFlags.Unknown, TypeFlagsClassifier.GetFlags(PrimitiveType.Unknown));
        Assert.Equal(TypeFlags.Undefined, TypeFlagsClassifier.GetFlags(PrimitiveType.Undefined));
        Assert.Equal(TypeFlags.Null, TypeFlagsClassifier.GetFlags(PrimitiveType.Null));
        Assert.Equal(TypeFlags.Void, TypeFlagsClassifier.GetFlags(PrimitiveType.Void));
        Assert.Equal(TypeFlags.String, TypeFlagsClassifier.GetFlags(PrimitiveType.String));
        Assert.Equal(TypeFlags.Number, TypeFlagsClassifier.GetFlags(PrimitiveType.Number));
        Assert.Equal(TypeFlags.BigInt, TypeFlagsClassifier.GetFlags(PrimitiveType.BigInt));
        Assert.Equal(TypeFlags.Boolean, TypeFlagsClassifier.GetFlags(PrimitiveType.Boolean));
        Assert.Equal(TypeFlags.ESSymbol, TypeFlagsClassifier.GetFlags(PrimitiveType.Symbol));
        Assert.Equal(TypeFlags.Never, TypeFlagsClassifier.GetFlags(PrimitiveType.Never));
        Assert.Equal(TypeFlags.NonPrimitive, TypeFlagsClassifier.GetFlags(PrimitiveType.Object));

        Assert.False(TypeFlagsClassifier.IsPrimitive(PrimitiveType.Any));
        Assert.False(TypeFlagsClassifier.IsPrimitive(PrimitiveType.Unknown));
        Assert.False(TypeFlagsClassifier.IsPrimitive(PrimitiveType.Never));
        Assert.False(TypeFlagsClassifier.IsPrimitive(PrimitiveType.Object));
        Assert.True(TypeFlagsClassifier.IsPrimitive(PrimitiveType.String));
        Assert.True(TypeFlagsClassifier.IsPrimitive(PrimitiveType.Null));
        Assert.False(TypeFlagsClassifier.IsObjectLike(PrimitiveType.Object));
        Assert.False(TypeFlagsClassifier.IsObject(PrimitiveType.Object));
        Assert.True(TypeFlagsClassifier.IsPrimitive(TypeFlags.String));
        Assert.True(TypeFlagsClassifier.IsPrimitive(TypeFlags.Number | TypeFlags.EnumLiteral));
        Assert.False(TypeFlagsClassifier.IsObject(TypeFlags.Any));
        Assert.True(TypeFlagsClassifier.IsObject(TypeFlags.Object));
    }

    [Fact]
    public void LiteralAndErrorTypesClassifyToUpstreamKinds()
    {
        Assert.Equal(TypeFlags.StringLiteral, TypeFlagsClassifier.GetFlags(Literal("\"x\"", PrimitiveType.String)));
        Assert.Equal(TypeFlags.NumberLiteral, TypeFlagsClassifier.GetFlags(Literal("1", PrimitiveType.Number)));
        Assert.Equal(TypeFlags.BigIntLiteral, TypeFlagsClassifier.GetFlags(Literal("1n", PrimitiveType.BigInt)));
        Assert.Equal(TypeFlags.BooleanLiteral, TypeFlagsClassifier.GetFlags(Literal("true", PrimitiveType.Boolean)));
        Assert.Equal(TypeFlags.UniqueESSymbol, TypeFlagsClassifier.GetFlags(Literal("s", PrimitiveType.Symbol)));
        Assert.Equal(TypeFlags.None, TypeFlagsClassifier.GetFlags(Literal("invalid", PrimitiveType.Any)));

        Assert.True(TypeFlagsClassifier.IsLiteral(Literal("\"x\"", PrimitiveType.String)));
        Assert.True(TypeFlagsClassifier.IsUnit(Literal("true", PrimitiveType.Boolean)));
        Assert.False(TypeFlagsClassifier.IsLiteral(PrimitiveType.Boolean));
        Assert.True(TypeFlagsClassifier.IsLiteral(TypeFlags.StringLiteral));
        Assert.True(TypeFlagsClassifier.IsUnit(TypeFlags.Null));

        Assert.Equal(TypeFlags.Any, TypeFlagsClassifier.GetFlags(ErrorType.Instance));
        Assert.Equal(TypeFlags.None, TypeFlagsClassifier.GetFlags(new OpaqueType("Opaque")));
    }

    [Fact]
    public void ObjectAndTypeParameterKindsClassifyToTheirCoreFlags()
    {
        var objects = new TsType[]
        {
            new ArrayType(PrimitiveType.Number),
            new ArrayType(PrimitiveType.Number, isReadonly: true),
            new TupleType([PrimitiveType.Number, PrimitiveType.String]),
            new ObjectType("Box"),
            new FunctionType([], PrimitiveType.Void),
            new ConstructorType([], new ObjectType("Instance")),
            CreateInternalType("ModuleNamespaceType", null, false, false),
        };

        foreach (var type in objects)
        {
            Assert.Equal(TypeFlags.Object, TypeFlagsClassifier.GetFlags(type));
            Assert.True(TypeFlagsClassifier.IsObject(type));
            Assert.True(TypeFlagsClassifier.IsObjectLike(type));
        }

        Assert.Equal(TypeFlags.TypeParameter, TypeFlagsClassifier.GetFlags(new TypeParameterType("T")));
        Assert.Equal(TypeFlags.TypeParameter, TypeFlagsClassifier.GetFlags(CreateInternalType("InferTypePlaceholder", "U", null)));
        Assert.True(TypeFlagsClassifier.IsObjectLike(TypeFlags.Object));
    }

    [Fact]
    public void EnumTypesReflectUpstreamComputedLiteralAndUnionForms()
    {
        var computed = new EnumType("Computed", [], hasUnknownValues: true, isNumeric: true);
        var singleLiteral = new EnumType("Single", [1], hasUnknownValues: false, isNumeric: true);
        var multipleLiterals = new EnumType("Multiple", [1, 2], hasUnknownValues: false, isNumeric: true);
        var mixed = new EnumType("Mixed", [1], hasUnknownValues: true, isNumeric: true);
        var nonNumeric = new EnumType("Strings", [1], hasUnknownValues: false, isNumeric: false);

        Assert.Equal(TypeFlags.Enum, TypeFlagsClassifier.GetFlags(computed));
        Assert.Equal(TypeFlags.NumberLiteral | TypeFlags.EnumLiteral, TypeFlagsClassifier.GetFlags(singleLiteral));
        Assert.Equal(TypeFlags.Union | TypeFlags.EnumLiteral, TypeFlagsClassifier.GetFlags(multipleLiterals));
        Assert.Equal(TypeFlags.Union | TypeFlags.EnumLiteral, TypeFlagsClassifier.GetFlags(mixed));
        Assert.Equal(TypeFlags.Enum, TypeFlagsClassifier.GetFlags(nonNumeric));
    }

    [Fact]
    public void UnionsAndIntersectionsNormalizeEmptyAndSingletonKinds()
    {
        Assert.Equal(TypeFlags.Never, TypeFlagsClassifier.GetFlags(new UnionType(Enumerable.Empty<TsType>())));
        Assert.Equal(TypeFlags.String, TypeFlagsClassifier.GetFlags(new UnionType(new[] { PrimitiveType.String })));
        Assert.Equal(TypeFlags.String, TypeFlagsClassifier.GetFlags(new UnionType(new[] { PrimitiveType.Never, PrimitiveType.String })));
        Assert.Equal(TypeFlags.Union, TypeFlagsClassifier.GetFlags(new UnionType(new[] { PrimitiveType.Number, PrimitiveType.String, PrimitiveType.Number })));

        var anyUnion = new UnionType(new[] { PrimitiveType.Any, PrimitiveType.String });
        Assert.IsType<UnionType>(anyUnion);
        Assert.Equal(TypeFlags.Any, TypeFlagsClassifier.GetFlags(anyUnion));

        var unknownUnion = new UnionType(new[] { PrimitiveType.Unknown, PrimitiveType.Number });
        Assert.Equal(TypeFlags.Unknown, TypeFlagsClassifier.GetFlags(unknownUnion));

        var multiUnion = new UnionType(new[] { PrimitiveType.String, PrimitiveType.Number });
        Assert.Equal(TypeFlags.Union, TypeFlagsClassifier.GetFlags(multiUnion));
        Assert.True(TypeFlagsClassifier.IsUnion(multiUnion));

        Assert.Equal(TypeFlags.Unknown, TypeFlagsClassifier.GetFlags(new IntersectionType(Array.Empty<TsType>())));
        Assert.Equal(TypeFlags.String, TypeFlagsClassifier.GetFlags(new IntersectionType(new[] { PrimitiveType.String })));
        Assert.Equal(TypeFlags.String, TypeFlagsClassifier.GetFlags(new IntersectionType(new TsType[] { PrimitiveType.String, new ObjectType(null) })));
        Assert.Equal(TypeFlags.String, TypeFlagsClassifier.GetFlags(new IntersectionType(new[] { PrimitiveType.Unknown, PrimitiveType.String })));
        Assert.Equal(TypeFlags.Unknown, TypeFlagsClassifier.GetFlags(new IntersectionType(new[] { PrimitiveType.Unknown })));
        Assert.Equal(TypeFlags.Any, TypeFlagsClassifier.GetFlags(new IntersectionType(new TsType[] { PrimitiveType.Any, new ObjectType("O") })));
        Assert.Equal(TypeFlags.Never, TypeFlagsClassifier.GetFlags(new IntersectionType(new[] { PrimitiveType.Never, PrimitiveType.String })));

        var multiIntersection = new IntersectionType(new[] { PrimitiveType.String, PrimitiveType.Number });
        Assert.Equal(TypeFlags.Intersection, TypeFlagsClassifier.GetFlags(multiIntersection));
        Assert.True(TypeFlagsClassifier.IsIntersection(multiIntersection));
        Assert.False(TypeFlagsClassifier.IsObjectLike(multiIntersection));
        Assert.False(TypeFlagsClassifier.IsObjectLike(TypeFlags.Intersection));

        var objectIntersection = new IntersectionType(new TsType[] { new ObjectType("O"), PrimitiveType.String });
        Assert.Equal(TypeFlags.Intersection, TypeFlagsClassifier.GetFlags(objectIntersection));
        Assert.True(TypeFlagsClassifier.IsObjectLike(objectIntersection));

        Assert.True(TypeFlagsClassifier.IsIntersection(TypeFlags.Intersection));
        Assert.False(TypeFlagsClassifier.IsUnion(TypeFlags.Intersection));
        Assert.True(TypeFlagsClassifier.IsUnion(TypeFlags.Union));
        Assert.False(TypeFlagsClassifier.IsObjectLike(null));
    }

    [Fact]
    public void DeferredComputationalTypesKeepTheirUpstreamKindsWithoutEvaluation()
    {
        var keyOf = ResolveType("keyof { a: string }");
        Assert.Equal("KeyOfType", keyOf.GetType().Name);
        Assert.Equal(TypeFlags.Index, TypeFlagsClassifier.GetFlags(keyOf));

        var indexed = ResolveType("{ a: string }[\"a\"]");
        Assert.Equal("IntersectionAwareIndexedAccess", indexed.GetType().Name);
        Assert.Equal(TypeFlags.IndexedAccess, TypeFlagsClassifier.GetFlags(indexed));

        var conditional = ResolveType("string extends string ? number : boolean");
        Assert.Equal("ConditionalType", conditional.GetType().Name);
        Assert.Equal(TypeFlags.Conditional, TypeFlagsClassifier.GetFlags(conditional));

        var inferenceConditional = ResolveType("string extends infer U ? U : never");
        Assert.Equal("InferenceConditionalType", inferenceConditional.GetType().Name);
        Assert.Equal(TypeFlags.Conditional, TypeFlagsClassifier.GetFlags(inferenceConditional));

        var mapped = ResolveType("{ [K in keyof { a: string }]: string }");
        Assert.Equal("MappedType", mapped.GetType().Name);
        Assert.Equal(TypeFlags.Object, TypeFlagsClassifier.GetFlags(mapped));

        var mappedIndexed = CreateInternalType("MappedIndexedAccessType", mapped, "a", "a", null, null, false);
        Assert.Equal(TypeFlags.IndexedAccess, TypeFlagsClassifier.GetFlags(mappedIndexed));
    }

    [Fact]
    public void DistributedConditionalsNormalizeByBranchCount()
    {
        var empty = ResolveType(
            "T extends string ? 1 : 2",
            new Dictionary<string, TsType>(StringComparer.Ordinal) { ["T"] = new UnionType(Enumerable.Empty<TsType>()) });
        Assert.Equal("DistributedConditionalType", empty.GetType().Name);
        Assert.Equal(TypeFlags.Never, TypeFlagsClassifier.GetFlags(empty));

        var single = ResolveType(
            "T extends string ? 1 : 2",
            new Dictionary<string, TsType>(StringComparer.Ordinal) { ["T"] = new UnionType(new[] { PrimitiveType.String }) });
        Assert.Equal("DistributedConditionalType", single.GetType().Name);
        Assert.Equal(TypeFlags.Conditional, TypeFlagsClassifier.GetFlags(single));

        var multiple = ResolveType(
            "T extends string ? 1 : 2",
            new Dictionary<string, TsType>(StringComparer.Ordinal)
            {
                ["T"] = new UnionType(new[] { PrimitiveType.String, PrimitiveType.Number }),
            });
        Assert.Equal("DistributedConditionalType", multiple.GetType().Name);
        Assert.Equal(TypeFlags.Union, TypeFlagsClassifier.GetFlags(multiple));
    }

    [Fact]
    public void TransparentRecursiveAndUnknownReferencesAreHandledCarefully()
    {
        var named = CreateInternalType("NamedObjectReference", new ObjectType("Node"));
        Assert.Equal(TypeFlags.Object, TypeFlagsClassifier.GetFlags(named));

        var deferredReference = CreateInternalType("DeferredTypeReference", PrimitiveType.Boolean);
        Assert.Equal(TypeFlags.Boolean, TypeFlagsClassifier.GetFlags(deferredReference));

        var unresolvedRecursive = CreateInternalType("RecursiveAliasInstantiation", "Node<T>");
        Assert.Equal(TypeFlags.None, TypeFlagsClassifier.GetFlags(unresolvedRecursive));
        unresolvedRecursive.GetType()
            .GetMethod("Resolve", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .Invoke(unresolvedRecursive, [PrimitiveType.Number]);
        Assert.Equal(TypeFlags.Number, TypeFlagsClassifier.GetFlags(unresolvedRecursive));

        var (alias, _) = CreateAlias("type Alias = string;\n", "Alias");
        var aliasReference = CreateInternalType("TypeAliasReference", alias, Array.Empty<TsType>());
        Assert.Equal(TypeFlags.String, TypeFlagsClassifier.GetFlags(aliasReference));

        var (loop, loopResolver) = CreateAlias("type Loop = Loop;\n", "Loop");
        loopResolver.LocalTypeLookup = name => name == "Loop" ? loop : null;
        var cyclicReference = CreateInternalType("TypeAliasReference", loop, Array.Empty<TsType>());
        Assert.Equal(TypeFlags.None, TypeFlagsClassifier.GetFlags(cyclicReference));

        Assert.Equal(TypeFlags.None, TypeFlagsClassifier.GetFlags(null));
        Assert.Equal(TypeFlags.None, TypeFlagsClassifier.GetFlags(new UnclassifiedType()));
        Assert.Equal(TypeFlags.None, TypeFlagsClassifier.GetTypeFlags(new OpaqueType("Unknown")));
    }

    private static void AssertComposite(TypeFlags flag, uint expectedRawValue) =>
        Assert.Equal(expectedRawValue, (uint)flag);

    private static LiteralType Literal(string value, PrimitiveType baseType) =>
        new(new ExpressionSyntaxValue(value), baseType);

    private static TsType ResolveType(
        string typeText,
        IReadOnlyDictionary<string, TsType>? environment = null)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString($"type Probe = {typeText};\n"), diagnostics);
        var declaration = Assert.IsType<TypeAliasDeclarationSyntax>(Assert.Single(file.Statements));
        var resolver = new TypeResolver(
            file.Source,
            diagnostics,
            new Dictionary<string, TypeSymbol>(StringComparer.Ordinal),
            new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        return resolver.ResolveType(declaration.Type, environment);
    }

    private static (TypeAliasSymbol Alias, TypeResolver Resolver) CreateAlias(string source, string aliasName)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);
        var declaration = Assert.Single(
            file.Statements.OfType<TypeAliasDeclarationSyntax>(),
            candidate => candidate.Name.Value == aliasName);
        var resolver = new TypeResolver(
            file.Source,
            diagnostics,
            new Dictionary<string, TypeSymbol>(StringComparer.Ordinal),
            new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        return (new TypeAliasSymbol(declaration, resolver), resolver);
    }

    private static TsType CreateInternalType(string typeName, params object?[] arguments)
    {
        var type = typeof(TsType).Assembly.GetType($"TypeScriptCS.Semantic.{typeName}", throwOnError: true)!;
        var constructor = Assert.Single(
            type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
            candidate => candidate.GetParameters().Length == arguments.Length);
        return (TsType)constructor.Invoke(arguments);
    }

    private sealed class UnclassifiedType : TsType
    {
        public override string DisplayName => "unclassified";
    }
}

