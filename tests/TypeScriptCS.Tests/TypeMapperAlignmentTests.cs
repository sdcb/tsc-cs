using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class TypeMapperAlignmentTests
{
    [Fact]
    public void CreateSelectsSimpleForOneSourceAndArrayOtherwise()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");
        var v = new TypeParameterType("V");

        var simple = TypeMapper.Create([t], [u]);
        var simpleMapper = Assert.IsType<SimpleTypeMapper>(simple);
        Assert.Equal(TypeMapperKind.Simple, simpleMapper.Kind);
        Assert.Same(u, simpleMapper.Map(t));
        Assert.Same(v, simpleMapper.Map(v));

        var array = TypeMapper.Create([t, u], [v, t]);
        var arrayMapper = Assert.IsType<ArrayTypeMapper>(array);
        Assert.Equal(TypeMapperKind.Array, arrayMapper.Kind);
        Assert.Same(v, arrayMapper.Map(t));
        Assert.Same(t, arrayMapper.Map(u));
        Assert.Same(v, arrayMapper.Map(v));

        var empty = Assert.IsType<ArrayTypeMapper>(TypeMapper.Create([], []));
        Assert.Equal(TypeMapperKind.Array, empty.Kind);
        Assert.Same(t, empty.Map(t));

        Assert.Same(t, TypeMapper.Unknown.Map(t));
        Assert.Equal(TypeMapperKind.Unknown, TypeMapper.Unknown.Kind);
        Assert.False(TypeMapper.Unknown.MapsThisOnly);
    }

    [Fact]
    public void SimpleAndArrayMappersMatchByReferenceAndFirstArraySourceWins()
    {
        var t = new TypeParameterType("T");
        var sameIdentityDifferentInstance = new TypeParameterType("T", identity: t.Identity);
        var u = new TypeParameterType("U");
        var firstTarget = new TypeParameterType("First");
        var secondTarget = new TypeParameterType("Second");
        var thirdTarget = new TypeParameterType("Third");

        var simple = new SimpleTypeMapper(t, firstTarget);
        Assert.Same(sameIdentityDifferentInstance, simple.Map(sameIdentityDifferentInstance));

        var array = new ArrayTypeMapper(
            [t, u, t],
            [firstTarget, secondTarget, thirdTarget]);
        Assert.Same(firstTarget, array.Map(t));
        Assert.Same(secondTarget, array.Map(u));
        Assert.Same(sameIdentityDifferentInstance, array.Map(sameIdentityDifferentInstance));
    }

    [Fact]
    public void ArrayToSingleAndBackreferenceMapEveryListedSourceToTheTarget()
    {
        var first = new TypeParameterType("First");
        var second = new TypeParameterType("Second");
        var unrelated = new TypeParameterType("Other");
        var target = new ObjectType("Result", () => []);

        var arrayToSingle = new ArrayToSingleTypeMapper([first, second], target);
        Assert.Equal(TypeMapperKind.Unknown, arrayToSingle.Kind);
        Assert.False(arrayToSingle.MapsThisOnly);
        Assert.Same(target, arrayToSingle.Map(first));
        Assert.Same(target, arrayToSingle.Map(second));
        Assert.Same(unrelated, arrayToSingle.Map(unrelated));

        var backreference = TypeMapper.Backreference([first, second]);
        Assert.IsType<ArrayToSingleTypeMapper>(backreference);
        Assert.Equal(TypeMapperKind.Unknown, backreference.Kind);
        Assert.Same(PrimitiveType.Unknown, backreference.Map(first));
        Assert.Same(PrimitiveType.Unknown, backreference.Map(second));
        Assert.Same(unrelated, backreference.Map(unrelated));

        var explicitTarget = TypeMapper.Backreference([first], target);
        Assert.Same(target, explicitTarget.Map(first));

        var noSources = new ArrayToSingleTypeMapper([], target);
        Assert.Same(first, noSources.Map(first));
        Assert.False(noSources.MapsThisOnly);
    }

    [Fact]
    public void DeferredMapperEvaluatesTargetsLazilyFirstMatchOnlyAndOnEveryMapping()
    {
        var first = new TypeParameterType("First");
        var second = new TypeParameterType("Second");
        var unrelated = new TypeParameterType("Other");
        var firstTarget = new TypeParameterType("FirstTarget");
        var secondTarget = new TypeParameterType("SecondTarget");
        var thirdTarget = new TypeParameterType("ThirdTarget");
        var firstCalls = 0;
        var secondCalls = 0;
        var thirdCalls = 0;

        var mapper = new DeferredTypeMapper(
            [first, second, first],
            [
                () =>
                {
                    firstCalls++;
                    return firstTarget;
                },
                () =>
                {
                    secondCalls++;
                    return secondTarget;
                },
                () =>
                {
                    thirdCalls++;
                    return thirdTarget;
                },
            ]);

        Assert.Equal(TypeMapperKind.Unknown, mapper.Kind);
        Assert.Equal(0, firstCalls + secondCalls + thirdCalls);
        Assert.Same(unrelated, mapper.Map(unrelated));
        Assert.Equal(0, firstCalls + secondCalls + thirdCalls);

        Assert.Same(firstTarget, mapper.Map(first));
        Assert.Equal(1, firstCalls);
        Assert.Equal(0, secondCalls + thirdCalls);

        Assert.Same(firstTarget, mapper.Map(first));
        Assert.Equal(2, firstCalls);
        Assert.Equal(0, secondCalls + thirdCalls);

        Assert.Same(secondTarget, mapper.Map(second));
        Assert.Equal(1, secondCalls);
        Assert.Equal(0, thirdCalls);
    }

    [Fact]
    public void MergedAndMergeHelperApplyFirstThenSecond()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");
        var v = new TypeParameterType("V");
        var w = new TypeParameterType("W");

        var firstThenSecond = new MergedTypeMapper(
            new SimpleTypeMapper(t, u),
            new SimpleTypeMapper(u, v));
        Assert.Equal(TypeMapperKind.Merged, firstThenSecond.Kind);
        Assert.Same(v, firstThenSecond.Map(t));
        Assert.Same(w, firstThenSecond.Map(w));

        var firstWins = new MergedTypeMapper(
            new SimpleTypeMapper(t, v),
            new SimpleTypeMapper(t, u));
        Assert.Same(v, firstWins.Map(t));

        var secondMapper = new SimpleTypeMapper(t, v);
        Assert.Same(secondMapper, TypeMapper.Merge(null, secondMapper));
        var merged = TypeMapper.Merge(firstThenSecond, secondMapper);
        Assert.Equal(TypeMapperKind.Merged, merged.Kind);
        Assert.Same(v, merged.Map(t));
        Assert.Same(w, merged.Map(w));
    }

    [Fact]
    public void CompositeInstantiatesChangedStructuredTypesThroughSecondMapper()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");
        var v = new TypeParameterType("V");
        var x = new TypeParameterType("X");
        var y = new TypeParameterType("Y");

        var first = new SimpleTypeMapper(t, new ArrayType(u));
        var second = new SimpleTypeMapper(x, y);
        var composite = new CompositeTypeMapper(first, second);
        Assert.Equal(TypeMapperKind.Unknown, composite.Kind);

        var structured = Assert.IsType<ArrayType>(composite.Map(t));
        Assert.Same(u, structured.ElementType);

        var chainedFirst = new SimpleTypeMapper(t, new ArrayType(u));
        var chainedSecond = new SimpleTypeMapper(u, v);
        var chained = TypeMapper.Composite(chainedFirst, chainedSecond);
        var substituted = Assert.IsType<ArrayType>(chained.Map(t));
        Assert.Same(v, substituted.ElementType);

        var directSecond = TypeMapper.Composite(new SimpleTypeMapper(t, v), new SimpleTypeMapper(x, y));
        Assert.Same(y, directSecond.Map(x));

        var noSecondMatchAfterFirstChange = TypeMapper.Composite(
            new SimpleTypeMapper(t, u),
            new SimpleTypeMapper(t, v));
        Assert.Same(u, noSecondMatchAfterFirstChange.Map(t));
    }

    [Fact]
    public void CompositeAndMapWithCompositeDelegateStructuralInstantiationLazily()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");
        var v = new TypeParameterType("V");
        var w = new TypeParameterType("W");
        var calls = 0;

        var first = new SimpleTypeMapper(t, new ArrayType(u));
        var deferredForOther = new DeferredTypeMapper(
            [w],
            [
                () =>
                {
                    calls++;
                    return w;
                },
            ]);
        var unused = Assert.IsType<ArrayType>(TypeMapper.Composite(first, deferredForOther).Map(t));
        Assert.Same(u, unused.ElementType);
        Assert.Equal(0, calls);

        var deferredForU = new DeferredTypeMapper(
            [u],
            [
                () =>
                {
                    calls++;
                    return v;
                },
            ]);
        var mapped = Assert.IsType<ArrayType>(TypeMapper.Composite(first, deferredForU).Map(t));
        Assert.Same(v, mapped.ElementType);
        Assert.Equal(1, calls);

        var viaHelper = Assert.IsType<ArrayType>(TypeMapper.MapWithComposite(t, first, deferredForU));
        Assert.Same(v, viaHelper.ElementType);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void CompositeSupportsExplicitInstantiateDelegateForOpaqueMappers()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");
        var v = new TypeParameterType("V");
        var first = new SimpleTypeMapper(t, u);
        var functionSecond = new FunctionTypeMapper(type => ReferenceEquals(type, u) ? v : type);
        TypeMapper? observedMapper = null;
        TsType? observedType = null;

        var composite = TypeMapper.Composite(first, functionSecond, (type, mapper) =>
        {
            observedType = type;
            observedMapper = mapper;
            return mapper.Map(type);
        });

        Assert.Same(v, composite.Map(t));
        Assert.Same(u, observedType);
        Assert.Same(functionSecond, observedMapper);

        Assert.Same(v, TypeMapper.Composite(first, functionSecond).Map(t));

        var structuredFirst = new SimpleTypeMapper(t, new ArrayType(u));
        var opaqueStructuredDefault = TypeMapper.Composite(structuredFirst, functionSecond);
        Assert.Throws<InvalidOperationException>(() => opaqueStructuredDefault.Map(t));
    }

    [Fact]
    public void CombineAndMapWithCompositeSkipNilFirstMapper()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");
        var second = new SimpleTypeMapper(t, u);

        Assert.Same(second, TypeMapper.Combine(null, second));
        Assert.Same(u, TypeMapper.MapWithComposite(t, null, second));

        var x = new TypeParameterType("X");
        var first = new SimpleTypeMapper(x, t);
        var combined = TypeMapper.Combine(first, second);
        Assert.IsType<CompositeTypeMapper>(combined);
        Assert.Equal(TypeMapperKind.Unknown, combined.Kind);
        Assert.Same(u, combined.Map(x));
        Assert.Same(u, TypeMapper.MapWithComposite(x, first, second));
    }

    [Fact]
    public void PrependAndAppendMatchGoMergeOrder()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");
        var v = new TypeParameterType("V");
        var existing = new SimpleTypeMapper(u, v);

        var prepended = TypeMapper.Prepend(t, u, existing);
        Assert.Equal(TypeMapperKind.Merged, prepended.Kind);
        Assert.Same(v, prepended.Map(t));
        Assert.Same(v, prepended.Map(u));

        var appended = TypeMapper.Append(new SimpleTypeMapper(t, u), u, v);
        Assert.Equal(TypeMapperKind.Merged, appended.Kind);
        Assert.Same(v, appended.Map(t));

        var existingOnT = new SimpleTypeMapper(t, u);
        Assert.Same(v, TypeMapper.Prepend(t, v, existingOnT).Map(t));
        Assert.Same(u, TypeMapper.Append(existingOnT, t, v).Map(t));

        var nullPrepend = TypeMapper.Prepend(t, u, null);
        var nullAppend = TypeMapper.Append(null, t, u);
        Assert.Equal(TypeMapperKind.Simple, nullPrepend.Kind);
        Assert.Equal(TypeMapperKind.Simple, nullAppend.Kind);
        Assert.Same(u, nullPrepend.Map(t));
        Assert.Same(u, nullAppend.Map(t));
    }

    [Fact]
    public void FunctionMapperDelegatesAndInheritsUnknownKind()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");
        var v = new TypeParameterType("V");
        var mapper = TypeMapper.Function(type => ReferenceEquals(type, t) ? u : type);

        Assert.Equal(TypeMapperKind.Unknown, mapper.Kind);
        Assert.False(mapper.MapsThisOnly);
        Assert.Same(u, mapper.Map(t));
        Assert.Same(v, mapper.Map(v));
    }

    [Fact]
    public void InferenceMapperUsesExplicitSourcesAndFixesEachInferenceOnce()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");
        var resultT = new TypeParameterType("ResultT");
        var resultU = new TypeParameterType("ResultU");
        var unrelated = new TypeParameterType("Other");
        var fixes = new List<int>();
        var mapper = new InferenceTypeMapper(
            [t, u],
            index => index == 0 ? resultT : resultU,
            fixing: true,
            fixInference: fixes.Add);

        Assert.Equal(TypeMapperKind.Unknown, mapper.Kind);
        Assert.False(mapper.MapsThisOnly);
        Assert.Same(unrelated, mapper.Map(unrelated));
        Assert.Empty(fixes);

        Assert.Same(resultT, mapper.Map(t));
        Assert.Equal([0], fixes);
        Assert.Same(resultT, mapper.Map(t));
        Assert.Equal([0], fixes);

        Assert.Same(resultU, mapper.Map(u));
        Assert.Equal([0, 1], fixes);
        Assert.Same(resultU, mapper.Map(u));
        Assert.Equal([0, 1], fixes);

        var nonFixingFixes = 0;
        var nonFixing = TypeMapper.Inference(
            [t],
            _ => resultT,
            fixing: false,
            fixInference: _ => nonFixingFixes++);
        Assert.Same(resultT, nonFixing.Map(t));
        Assert.Equal(0, nonFixingFixes);
    }

    [Fact]
    public void MapsThisOnlyRequiresOneSyntheticThisSourceAndDoesNotPropagateThroughWrappers()
    {
        var thisType = ResolveThisType();
        var thisWithConstraint = thisType.WithConstraint(PrimitiveType.Object);
        var namedThis = new TypeParameterType("this");
        var other = new TypeParameterType("T");
        var target = PrimitiveType.String;
        var deferredTarget = new Func<TsType>(() => target);

        Assert.True(TypeMapper.Simple(thisType, target).MapsThisOnly);
        Assert.True(TypeMapper.Simple(thisWithConstraint, target).MapsThisOnly);
        Assert.False(TypeMapper.Simple(namedThis, target).MapsThisOnly);
        Assert.False(TypeMapper.Simple(other, target).MapsThisOnly);

        Assert.True(TypeMapper.Array([thisType], [target]).MapsThisOnly);
        Assert.False(TypeMapper.Array([thisType, other], [target, target]).MapsThisOnly);
        Assert.False(TypeMapper.Array([], []).MapsThisOnly);

        Assert.True(TypeMapper.ArrayToSingle([thisType], target).MapsThisOnly);
        Assert.False(TypeMapper.ArrayToSingle([thisType, other], target).MapsThisOnly);
        Assert.False(TypeMapper.ArrayToSingle([], target).MapsThisOnly);

        Assert.True(TypeMapper.Deferred([thisType], [deferredTarget]).MapsThisOnly);
        Assert.False(TypeMapper.Deferred([thisType, other], [deferredTarget, deferredTarget]).MapsThisOnly);

        Assert.True(TypeMapper.Backreference([thisType]).MapsThisOnly);
        Assert.False(TypeMapper.Backreference([thisType, other]).MapsThisOnly);

        var thisSimple = TypeMapper.Simple(thisType, target);
        Assert.False(TypeMapper.Merged(thisSimple, TypeMapper.Unknown).MapsThisOnly);
        Assert.False(TypeMapper.Composite(thisSimple, TypeMapper.Unknown).MapsThisOnly);
        Assert.False(TypeMapper.Function(type => type).MapsThisOnly);
        Assert.False(TypeMapper.Inference([thisType], _ => target).MapsThisOnly);
        Assert.False(TypeMapper.Unknown.MapsThisOnly);
    }

    [Fact]
    public void ConstructorsRejectMismatchedSourceAndTargetCounts()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");

        Assert.Throws<ArgumentException>(() => TypeMapper.Create([t, u], [t]));
        Assert.Throws<ArgumentException>(() => new ArrayTypeMapper([t, u], [t]));
        Assert.Throws<ArgumentException>(() => new DeferredTypeMapper([t, u], [() => t]));
    }

    [Fact]
    public void TypeRelationsSubstituteOverloadUsesMapperIdentityAndDefersUnrelatedSources()
    {
        var t = new TypeParameterType("T");
        var u = new TypeParameterType("U");

        var mapped = TypeRelations.Substitute(new ArrayType(t), TypeMapper.Simple(t, PrimitiveType.String));
        var mappedArray = Assert.IsType<ArrayType>(mapped);
        Assert.Same(PrimitiveType.String, mappedArray.ElementType);

        var calls = 0;
        var deferred = TypeMapper.Deferred([t], [() =>
        {
            calls++;
            return PrimitiveType.Number;
        }]);
        var unrelated = TypeRelations.Substitute(new ArrayType(u), deferred);
        Assert.IsType<ArrayType>(unrelated);
        Assert.Equal(0, calls);
    }

    private static TypeParameterType ResolveThisType()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("type Marker = this;"),
            diagnostics);
        var model = new Checker(file, diagnostics).Check();
        var declaration = Assert.IsType<TypeAliasDeclarationSyntax>(Assert.Single(file.Statements));
        var resolved = new TypeResolver(
            file.Source,
            model.Diagnostics,
            model.Types,
            model.Values).ResolveType(declaration.Type);
        return Assert.IsType<TypeParameterType>(resolved);
    }
}

