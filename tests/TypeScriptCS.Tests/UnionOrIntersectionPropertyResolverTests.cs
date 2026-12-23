using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class UnionOrIntersectionPropertyResolverTests
{
    private static int s_objectCounter;

    [Fact]
    public void UnionWithUniformPropertyCreatesSyntheticProperty()
    {
        var left = Object(Prop("x", PrimitiveType.String));
        var right = Object(Prop("x", PrimitiveType.String));
        var resolver = new UnionOrIntersectionPropertyResolver();
        var union = Union(left, right);

        var result = resolver.GetPropertyOfUnionOrIntersectionType(union, "x");

        Assert.NotNull(result);
        Assert.True(result!.IsUnion);
        Assert.Equal("x", result.Property.Name);
        Assert.Same(PrimitiveType.String, result.Property.Type);
        Assert.Equal(new[] { PrimitiveType.String, PrimitiveType.String }, result.Constituents);
        Assert.True(result.Property.CheckFlags.IsSyntheticProperty());
        Assert.False(result.Property.CheckFlags.IsSyntheticMethod());
        Assert.True(result.Property.CheckFlags.HasAny(CheckFlags.ContainsPublic));
        Assert.False(result.Property.CheckFlags.HasAny(CheckFlags.HasNonUniformType));
        Assert.False(result.Property.CheckFlags.HasAny(CheckFlags.HasLiteralType));
        Assert.False(result.Property.CheckFlags.HasAny(CheckFlags.HasNeverType));
        Assert.False(result.Property.CheckFlags.HasAny(CheckFlags.Partial));
        Assert.False(result.Property.IsReadonly);
        Assert.False(result.Property.IsOptional);
    }

    [Fact]
    public void UnionWithNonUniformPropertyCombinesTypesAndSetsHasNonUniformType()
    {
        var resolver = new UnionOrIntersectionPropertyResolver();
        var union = Union(
            Object(Prop("x", PrimitiveType.String)),
            Object(Prop("x", PrimitiveType.Number)));

        var result = resolver.GetPropertyOfUnionOrIntersectionType(union, "x");

        Assert.NotNull(result);
        var combined = Assert.IsType<UnionType>(result!.Property.Type);
        Assert.Equal(2, combined.Types.Count);
        Assert.Contains(PrimitiveType.String, combined.Types);
        Assert.Contains(PrimitiveType.Number, combined.Types);
        Assert.True(result.Property.CheckFlags.HasAny(CheckFlags.HasNonUniformType));
        Assert.True(result.Property.CheckFlags.IsSyntheticProperty());
        Assert.False(result.Property.CheckFlags.HasAny(CheckFlags.HasLiteralType));
        Assert.False(result.Property.CheckFlags.HasAny(CheckFlags.HasNeverType));
    }

    [Fact]
    public void UnionPropertySetsHasLiteralTypeForLiteralsAndBoolean()
    {
        var resolver = new UnionOrIntersectionPropertyResolver();
        var firstLiteral = new LiteralType(new ExpressionSyntaxValue("a"), PrimitiveType.String);
        var secondLiteral = new LiteralType(new ExpressionSyntaxValue("a"), PrimitiveType.String);
        var sameLiteralUnion = Union(Object(Prop("x", firstLiteral)), Object(Prop("x", secondLiteral)));

        var sameLiteralResult = resolver.GetPropertyOfUnionOrIntersectionType(sameLiteralUnion, "x");
        Assert.NotNull(sameLiteralResult);
        Assert.True(sameLiteralResult!.Property.CheckFlags.HasAny(CheckFlags.HasLiteralType));
        Assert.False(sameLiteralResult.Property.CheckFlags.HasAny(CheckFlags.HasNonUniformType));
        Assert.Same(firstLiteral, sameLiteralResult.Property.Type);

        var differingLiteralUnion = Union(
            Object(Prop("x", new LiteralType(new ExpressionSyntaxValue("a"), PrimitiveType.String))),
            Object(Prop("x", new LiteralType(new ExpressionSyntaxValue("b"), PrimitiveType.String))));
        var differingLiteralResult = resolver.GetPropertyOfUnionOrIntersectionType(differingLiteralUnion, "x");
        Assert.NotNull(differingLiteralResult);
        Assert.True(differingLiteralResult!.Property.CheckFlags.HasAny(CheckFlags.HasLiteralType));
        Assert.True(differingLiteralResult.Property.CheckFlags.HasAny(CheckFlags.HasNonUniformType));

        var booleanResult = resolver.GetPropertyOfUnionOrIntersectionType(
            Union(Object(Prop("enabled", PrimitiveType.Boolean)), Object(Prop("enabled", PrimitiveType.Boolean))),
            "enabled");
        Assert.NotNull(booleanResult);
        Assert.True(booleanResult!.Property.CheckFlags.HasAny(CheckFlags.HasLiteralType));
        Assert.Same(PrimitiveType.Boolean, booleanResult.Property.Type);
    }

    [Fact]
    public void UnionPropertySetsHasNeverTypeForNeverConstituent()
    {
        var resolver = new UnionOrIntersectionPropertyResolver();
        var union = Union(
            Object(Prop("x", PrimitiveType.Never)),
            Object(Prop("x", PrimitiveType.String)));

        var result = resolver.GetPropertyOfUnionOrIntersectionType(union, "x");

        Assert.NotNull(result);
        Assert.True(result!.Property.CheckFlags.HasAny(CheckFlags.HasNeverType));
        Assert.True(result.Property.CheckFlags.HasAny(CheckFlags.HasNonUniformType));
        Assert.False(result.Property.CheckFlags.HasAny(CheckFlags.HasLiteralType));
        Assert.Same(PrimitiveType.String, result.Property.Type);
    }

    [Fact]
    public void UnionAggregatesReadonlyAndOptionalAcrossConstituents()
    {
        var resolver = new UnionOrIntersectionPropertyResolver();
        var union = Union(
            Object(Prop("x", PrimitiveType.String, isOptional: false, isReadonly: true)),
            Object(Prop("x", PrimitiveType.Number, isOptional: true, isReadonly: false)));

        var result = resolver.GetPropertyOfUnionOrIntersectionType(union, "x");

        Assert.NotNull(result);
        Assert.True(result!.Property.CheckFlags.IsReadonly());
        Assert.True(result.Property.IsReadonly);
        Assert.True(result.Property.IsOptional);

        var neither = resolver.GetPropertyOfUnionOrIntersectionType(
            Union(Object(Prop("x", PrimitiveType.String)), Object(Prop("x", PrimitiveType.String))),
            "x");
        Assert.NotNull(neither);
        Assert.False(neither!.Property.CheckFlags.IsReadonly());
        Assert.False(neither.Property.IsReadonly);
        Assert.False(neither.Property.IsOptional);
    }

    [Fact]
    public void IntersectionCombinesPropertiesAndClearsReadonlyUnlessAllConstituentsAreReadonly()
    {
        var resolver = new UnionOrIntersectionPropertyResolver();
        var mixed = resolver.GetPropertyOfUnionOrIntersectionType(
            Intersection(
                Object(Prop("x", PrimitiveType.String, isOptional: true, isReadonly: true)),
                Object(Prop("x", PrimitiveType.Number, isOptional: false, isReadonly: false))),
            "x");

        Assert.NotNull(mixed);
        Assert.False(mixed!.IsUnion);
        var combined = Assert.IsType<IntersectionType>(mixed.Property.Type);
        Assert.Equal(2, combined.Types.Count);
        Assert.Contains(PrimitiveType.String, combined.Types);
        Assert.Contains(PrimitiveType.Number, combined.Types);
        Assert.False(mixed.Property.CheckFlags.IsReadonly());
        Assert.False(mixed.Property.IsReadonly);
        Assert.False(mixed.Property.IsOptional);
        Assert.True(mixed.Property.CheckFlags.HasAny(CheckFlags.HasNonUniformType));
        Assert.True(mixed.Property.CheckFlags.HasAny(CheckFlags.ContainsPublic));
        Assert.True(mixed.Property.CheckFlags.IsSyntheticProperty());

        var allReadonly = resolver.GetPropertyOfUnionOrIntersectionType(
            Intersection(
                Object(Prop("x", PrimitiveType.String, isOptional: true, isReadonly: true)),
                Object(Prop("x", PrimitiveType.Number, isOptional: true, isReadonly: true))),
            "x");

        Assert.NotNull(allReadonly);
        Assert.True(allReadonly!.Property.CheckFlags.IsReadonly());
        Assert.True(allReadonly.Property.IsReadonly);
        Assert.True(allReadonly.Property.IsOptional);
    }

    [Fact]
    public void ReadPartialPropertyIsHiddenFromNormalLookupAndRetainedRaw()
    {
        var resolver = new UnionOrIntersectionPropertyResolver();
        var union = Union(
            Object(Prop("x", PrimitiveType.String)),
            Object(Prop("y", PrimitiveType.Number)));

        var raw = resolver.GetUnionOrIntersectionProperty(union, "x");

        Assert.NotNull(raw);
        Assert.True(raw!.Property.CheckFlags.IsReadPartial());
        Assert.True(raw.Property.CheckFlags.IsSyntheticProperty());
        Assert.Same(PrimitiveType.String, raw.Property.Type);
        Assert.Equal(new[] { PrimitiveType.String }, raw.Constituents);
        Assert.Null(resolver.GetPropertyOfUnionOrIntersectionType(union, "x"));
    }

    [Fact]
    public void UnionWritePartialUsesApplicableIndexSignatureAndReadonlyIndexPropagatesReadonly()
    {
        var resolver = new UnionOrIntersectionPropertyResolver();
        var explicitObject = Object(Prop("x", PrimitiveType.Number));
        var mutableIndexObject = new ObjectType(
            null,
            indexSignatures: [new IndexSignatureType(PrimitiveType.String, PrimitiveType.String)]);
        var result = resolver.GetPropertyOfUnionOrIntersectionType(Union(explicitObject, mutableIndexObject), "x");

        Assert.NotNull(result);
        Assert.True(result!.Property.CheckFlags.IsWritePartial());
        Assert.False(result.Property.CheckFlags.IsReadPartial());
        Assert.False(result.Property.CheckFlags.IsReadonly());
        var combined = Assert.IsType<UnionType>(result.Property.Type);
        Assert.Contains(PrimitiveType.Number, combined.Types);
        Assert.Contains(PrimitiveType.String, combined.Types);
        Assert.Equal(new[] { PrimitiveType.Number, PrimitiveType.String }, result.Constituents);

        var readonlyIndexObject = new ObjectType(
            null,
            indexSignatures: [new IndexSignatureType(PrimitiveType.String, PrimitiveType.String, IsReadonly: true)]);
        var readonlyResult = resolver.GetPropertyOfUnionOrIntersectionType(
            Union(Object(Prop("x", PrimitiveType.Number)), readonlyIndexObject),
            "x");

        Assert.NotNull(readonlyResult);
        Assert.True(readonlyResult!.Property.CheckFlags.IsWritePartial());
        Assert.True(readonlyResult.Property.CheckFlags.IsReadonly());
        Assert.True(readonlyResult.Property.IsReadonly);
        Assert.False(readonlyResult.Property.CheckFlags.IsReadPartial());
    }

    [Fact]
    public void UnionWritePartialHandlesObjectLiteralWithoutSpreadAndTupleRestFallback()
    {
        var objectLiteral = Object();
        var literalResolver = new UnionOrIntersectionPropertyResolver(
            isObjectLiteralWithoutSpread: type => ReferenceEquals(type, objectLiteral));
        var objectLiteralResult = literalResolver.GetPropertyOfUnionOrIntersectionType(
            Union(Object(Prop("x", PrimitiveType.String)), objectLiteral),
            "x");

        Assert.NotNull(objectLiteralResult);
        Assert.True(objectLiteralResult!.Property.CheckFlags.IsWritePartial());
        Assert.False(objectLiteralResult.Property.CheckFlags.IsReadPartial());
        var objectLiteralCombined = Assert.IsType<UnionType>(objectLiteralResult.Property.Type);
        Assert.Contains(PrimitiveType.String, objectLiteralCombined.Types);
        Assert.Contains(PrimitiveType.Undefined, objectLiteralCombined.Types);
        Assert.Equal(new[] { PrimitiveType.String, PrimitiveType.Undefined }, objectLiteralResult.Constituents);

        var tupleResolver = new UnionOrIntersectionPropertyResolver();
        var readonlyTuple = new TupleType([PrimitiveType.String], isReadonly: true);
        var tupleResult = tupleResolver.GetPropertyOfUnionOrIntersectionType(
            Union(Object(Prop("5", PrimitiveType.Number)), readonlyTuple),
            "5");

        Assert.NotNull(tupleResult);
        Assert.True(tupleResult!.Property.CheckFlags.IsWritePartial());
        Assert.True(tupleResult.Property.CheckFlags.IsReadonly());
        Assert.False(tupleResult.Property.CheckFlags.IsReadPartial());
        var tupleCombined = Assert.IsType<UnionType>(tupleResult.Property.Type);
        Assert.Contains(PrimitiveType.Number, tupleCombined.Types);
        Assert.Contains(PrimitiveType.Undefined, tupleCombined.Types);
        Assert.Equal(new[] { PrimitiveType.Number, PrimitiveType.Undefined }, tupleResult.Constituents);
    }

    [Fact]
    public void AccessibilityAndStaticFlagsPropagateAndPartialPrivateOrProtectedUnionPropertiesAreHidden()
    {
        var resolver = new UnionOrIntersectionPropertyResolver();
        var privateUnion = Union(
            Object(Prop("x", PrimitiveType.String, checkFlags: CheckFlags.ContainsPrivate)),
            Object(Prop("x", PrimitiveType.Number, checkFlags: CheckFlags.ContainsPrivate)));

        Assert.Null(resolver.GetUnionOrIntersectionProperty(privateUnion, "x"));
        Assert.Null(resolver.GetPropertyOfUnionOrIntersectionType(privateUnion, "x"));

        var protectedA = Prop(
            "x",
            PrimitiveType.String,
            checkFlags: CheckFlags.ContainsProtected,
            declarationName: "x",
            nameSpan: new TextSpan(0, 1),
            typeSpan: new TextSpan(2, 1));
        var protectedB = Prop(
            "x",
            PrimitiveType.Number,
            checkFlags: CheckFlags.ContainsProtected,
            declarationName: "x",
            nameSpan: new TextSpan(0, 1),
            typeSpan: new TextSpan(2, 1));
        var protectedResult = resolver.GetPropertyOfUnionOrIntersectionType(
            Union(Object(protectedA), Object(protectedB)),
            "x");

        Assert.NotNull(protectedResult);
        Assert.True(protectedResult!.Property.CheckFlags.IsSyntheticProperty());
        Assert.True(protectedResult.Property.CheckFlags.HasAny(CheckFlags.ContainsProtected));
        Assert.False(protectedResult.Property.CheckFlags.HasAny(CheckFlags.ContainsPublic));
        Assert.False(protectedResult.Property.CheckFlags.HasAny(CheckFlags.ContainsPrivate));

        var privateIntersection = resolver.GetPropertyOfUnionOrIntersectionType(
            Intersection(
                Object(Prop("x", PrimitiveType.String, checkFlags: CheckFlags.ContainsPrivate | CheckFlags.ContainsStatic)),
                Object(Prop("x", PrimitiveType.Number, checkFlags: CheckFlags.ContainsPublic | CheckFlags.ContainsStatic))),
            "x");

        Assert.NotNull(privateIntersection);
        Assert.True(privateIntersection!.Property.CheckFlags.HasAny(CheckFlags.ContainsPrivate));
        Assert.True(privateIntersection.Property.CheckFlags.HasAny(CheckFlags.ContainsPublic));
        Assert.True(privateIntersection.Property.CheckFlags.HasAny(CheckFlags.ContainsStatic));
        Assert.False(privateIntersection.Property.CheckFlags.HasAny(CheckFlags.ContainsProtected));

        var partialPrivate = Union(
            Object(Prop("x", PrimitiveType.String, checkFlags: CheckFlags.ContainsPrivate)),
            Object(Prop("y", PrimitiveType.Number)));
        Assert.Null(resolver.GetUnionOrIntersectionProperty(partialPrivate, "x"));
    }

    [Fact]
    public void SyntheticMethodIsUsedOnlyWhenAllConstituentsAreMethods()
    {
        var resolver = new UnionOrIntersectionPropertyResolver();
        var methodA = Prop("m", PrimitiveType.String, checkFlags: CheckFlags.SyntheticMethod);
        var methodB = Prop("m", PrimitiveType.Number, checkFlags: CheckFlags.SyntheticMethod);
        var allMethods = resolver.GetPropertyOfUnionOrIntersectionType(
            Union(Object(methodA), Object(methodB)),
            "m");

        Assert.NotNull(allMethods);
        Assert.True(allMethods!.Property.CheckFlags.IsSyntheticMethod());
        Assert.False(allMethods.Property.CheckFlags.IsSyntheticProperty());
        Assert.True(allMethods.Property.CheckFlags.IsSynthetic());

        var mixed = resolver.GetPropertyOfUnionOrIntersectionType(
            Union(Object(methodA), Object(Prop("m", PrimitiveType.Number, checkFlags: CheckFlags.SyntheticProperty))),
            "m");

        Assert.NotNull(mixed);
        Assert.True(mixed!.Property.CheckFlags.IsSyntheticProperty());
        Assert.False(mixed.Property.CheckFlags.IsSyntheticMethod());

        var plainMethodA = Prop("m", PrimitiveType.String);
        var plainMethodB = Prop("m", PrimitiveType.Number);
        var plainProperty = Prop("m", PrimitiveType.Boolean);
        var customResolver = new UnionOrIntersectionPropertyResolver(
            isMethod: prop => ReferenceEquals(prop, plainMethodA) || ReferenceEquals(prop, plainMethodB));
        var customAllMethods = customResolver.GetPropertyOfUnionOrIntersectionType(
            Union(Object(plainMethodA), Object(plainMethodB)),
            "m");
        var customMixed = customResolver.GetPropertyOfUnionOrIntersectionType(
            Union(Object(plainMethodA), Object(plainProperty)),
            "m");

        Assert.NotNull(customAllMethods);
        Assert.True(customAllMethods!.Property.CheckFlags.IsSyntheticMethod());
        Assert.False(customAllMethods.Property.CheckFlags.IsSyntheticProperty());
        Assert.NotNull(customMixed);
        Assert.True(customMixed!.Property.CheckFlags.IsSyntheticProperty());
        Assert.False(customMixed.Property.CheckFlags.IsSyntheticMethod());
    }

    [Fact]
    public void MoreThanTwoConstituentsDeferTypeNormalization()
    {
        var resolver = new UnionOrIntersectionPropertyResolver();
        var union = Union(
            Object(Prop("x", PrimitiveType.String)),
            Object(Prop("x", PrimitiveType.Number)),
            Object(Prop("x", PrimitiveType.Boolean)));
        var unionResult = resolver.GetPropertyOfUnionOrIntersectionType(union, "x");

        Assert.NotNull(unionResult);
        Assert.True(unionResult!.IsDeferredType);
        Assert.True(unionResult.Property.CheckFlags.IsDeferredType());
        Assert.True(unionResult.Property.CheckFlags.IsSyntheticProperty());
        var deferredUnion = Assert.IsType<UnionOrIntersectionPropertyDeferredType>(unionResult.Property.Type);
        Assert.True(deferredUnion.IsUnion);
        Assert.Same(union, deferredUnion.ContainingType);
        Assert.Equal(new[] { PrimitiveType.String, PrimitiveType.Number, PrimitiveType.Boolean }, unionResult.Constituents);
        Assert.Equal(unionResult.Constituents, deferredUnion.Constituents);
        var resolvedUnion = Assert.IsType<UnionType>(unionResult.ResolveType());
        Assert.Equal(3, resolvedUnion.Types.Count);
        Assert.Contains(PrimitiveType.String, resolvedUnion.Types);
        Assert.Contains(PrimitiveType.Number, resolvedUnion.Types);
        Assert.Contains(PrimitiveType.Boolean, resolvedUnion.Types);

        var intersection = Intersection(
            Object(Prop("x", PrimitiveType.String)),
            Object(Prop("x", PrimitiveType.Number)),
            Object(Prop("x", PrimitiveType.Boolean)));
        var intersectionResult = resolver.GetPropertyOfUnionOrIntersectionType(intersection, "x");

        Assert.NotNull(intersectionResult);
        Assert.True(intersectionResult!.IsDeferredType);
        Assert.False(intersectionResult.IsUnion);
        var deferredIntersection = Assert.IsType<UnionOrIntersectionPropertyDeferredType>(intersectionResult.Property.Type);
        Assert.False(deferredIntersection.IsUnion);
        var resolvedIntersection = Assert.IsType<IntersectionType>(intersectionResult.ResolveType());
        Assert.Equal(3, resolvedIntersection.Types.Count);

        var repeatedUnion = Union(
            Object(Prop("x", PrimitiveType.String)),
            Object(Prop("x", PrimitiveType.String)),
            Object(Prop("x", PrimitiveType.Number)));
        var repeatedResult = resolver.GetPropertyOfUnionOrIntersectionType(repeatedUnion, "x");

        Assert.NotNull(repeatedResult);
        Assert.True(repeatedResult!.IsDeferredType);
        Assert.Equal(3, repeatedResult.Constituents.Count);
        var resolvedRepeated = Assert.IsType<UnionType>(repeatedResult.ResolveType());
        Assert.Equal(2, resolvedRepeated.Types.Count);
    }

    [Fact]
    public void ErrorAndNeverApparentConstituentsAreSkippedWithoutMarkingPropertyPartial()
    {
        var sourceProp = Prop("x", PrimitiveType.String);
        var resolver = new UnionOrIntersectionPropertyResolver(
            getApparentType: type => type is PrimitiveType { DisplayName: "null" }
                ? ErrorType.Instance
                : type is PrimitiveType { DisplayName: "undefined" }
                    ? PrimitiveType.Never
                    : type);
        var union = Union(PrimitiveType.Null, Object(sourceProp), PrimitiveType.Undefined);

        var result = resolver.GetPropertyOfUnionOrIntersectionType(union, "x");

        Assert.NotNull(result);
        Assert.Same(sourceProp, result!.Property);
        Assert.Equal(CheckFlags.None, result.Property.CheckFlags);
        Assert.False(result.IsDeferredType);
        Assert.Equal(new[] { PrimitiveType.String }, result.Constituents);
    }

    [Fact]
    public void CachePropagatesNonPartialSkipAugmentResultsButDoesNotCachePartialOrMissingProperties()
    {
        var lookupCount = 0;
        var union = Union(
            Object(Prop("x", PrimitiveType.String)),
            Object(Prop("x", PrimitiveType.Number)));
        var resolver = new UnionOrIntersectionPropertyResolver(
            lookupConstituentProperty: (type, name, skip) =>
            {
                lookupCount++;
                return type is ObjectType obj ? obj.Properties.FirstOrDefault(property => property.Name == name) : null;
            });

        var skipped = resolver.GetUnionOrIntersectionProperty(union, "x", skipObjectFunctionPropertyAugment: true);
        Assert.NotNull(skipped);
        Assert.Equal(2, lookupCount);
        var augmented = resolver.GetUnionOrIntersectionProperty(union, "x", skipObjectFunctionPropertyAugment: false);
        Assert.Same(skipped, augmented);
        Assert.Equal(2, lookupCount);

        var partialUnion = Union(
            Object(Prop("x", PrimitiveType.String)),
            Object(Prop("y", PrimitiveType.Number)));
        var partialResolver = new UnionOrIntersectionPropertyResolver(
            lookupConstituentProperty: (type, name, skip) =>
            {
                lookupCount++;
                return type is ObjectType obj ? obj.Properties.FirstOrDefault(property => property.Name == name) : null;
            });
        lookupCount = 0;
        var partialSkipped = partialResolver.GetUnionOrIntersectionProperty(
            partialUnion,
            "x",
            skipObjectFunctionPropertyAugment: true);
        Assert.NotNull(partialSkipped);
        Assert.True(partialSkipped!.Property.CheckFlags.IsReadPartial());
        Assert.Equal(2, lookupCount);
        var partialAugmented = partialResolver.GetUnionOrIntersectionProperty(
            partialUnion,
            "x",
            skipObjectFunctionPropertyAugment: false);
        Assert.NotNull(partialAugmented);
        Assert.NotSame(partialSkipped, partialAugmented);
        Assert.Equal(4, lookupCount);

        var missingUnion = Union(
            Object(Prop("a", PrimitiveType.String)),
            Object(Prop("b", PrimitiveType.Number)));
        var missingResolver = new UnionOrIntersectionPropertyResolver(
            lookupConstituentProperty: (type, name, skip) =>
            {
                lookupCount++;
                return type is ObjectType obj ? obj.Properties.FirstOrDefault(property => property.Name == name) : null;
            });
        lookupCount = 0;
        Assert.Null(missingResolver.GetUnionOrIntersectionProperty(missingUnion, "x"));
        Assert.Equal(2, lookupCount);
        Assert.Null(missingResolver.GetUnionOrIntersectionProperty(missingUnion, "x"));
        Assert.Equal(4, lookupCount);
    }

    [Fact]
    public void CheckerWiringDelegatesReceiveApparentTypeNameAndSkipFlag()
    {
        var propertyLookups = new List<(TsType Type, string Name, bool Skip)>();
        var indexLookups = new List<(TsType Type, string Name)>();
        var apparentMarker = new OpaqueType("apparent");
        var explicitProperty = Prop("x", PrimitiveType.String);
        var resolver = new UnionOrIntersectionPropertyResolver(
            lookupConstituentProperty: (type, name, skip) =>
            {
                propertyLookups.Add((type, name, skip));
                return propertyLookups.Count == 1 ? explicitProperty : null;
            },
            lookupApplicableIndex: (type, name) =>
            {
                indexLookups.Add((type, name));
                return new IndexSignatureType(PrimitiveType.String, PrimitiveType.Number, IsReadonly: true);
            },
            getApparentType: _ => apparentMarker);
        var union = Union(new OpaqueType("left"), new OpaqueType("right"));

        var result = resolver.GetUnionOrIntersectionProperty(union, "x", skipObjectFunctionPropertyAugment: true);

        Assert.NotNull(result);
        Assert.Equal(2, propertyLookups.Count);
        Assert.All(propertyLookups, entry =>
        {
            Assert.Same(apparentMarker, entry.Type);
            Assert.Equal("x", entry.Name);
            Assert.True(entry.Skip);
        });
        Assert.Single(indexLookups);
        Assert.Same(apparentMarker, indexLookups[0].Type);
        Assert.Equal("x", indexLookups[0].Name);
        Assert.True(result!.Property.CheckFlags.IsWritePartial());
        Assert.True(result.Property.CheckFlags.IsReadonly());
        Assert.False(result.Property.CheckFlags.IsReadPartial());
        Assert.Equal(new[] { PrimitiveType.String, PrimitiveType.Number }, result.Constituents);
    }

    [Fact]
    public void CompilerLevelUnionPropertyLookupRemainsDiagnosticFree()
    {
        const string source = """
            interface HasOptional { readonly value?: string; left: number; }
            interface HasRequired { value: number; right: boolean; }
            declare const input: HasOptional | HasRequired;
            const output: string | number | undefined = input.value;
            """;
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);

        var model = new Checker(file, diagnostics).Check();

        Assert.Empty(model.Diagnostics.Diagnostics);
    }

    private static ObjectType Object(params TsProperty[] properties) =>
        new("Object" + Interlocked.Increment(ref s_objectCounter), () => properties);

    private static TsProperty Prop(
        string name,
        TsType type,
        bool isOptional = false,
        bool isReadonly = false,
        CheckFlags checkFlags = CheckFlags.None,
        string? declarationName = null,
        TextSpan? nameSpan = null,
        TextSpan? typeSpan = null) =>
        new(name, type, isOptional, isReadonly, declarationName, nameSpan, typeSpan, checkFlags);

    private static UnionType Union(params TsType[] types) => new((IEnumerable<TsType>)types);

    private static IntersectionType Intersection(params TsType[] types) => new(types);
}
