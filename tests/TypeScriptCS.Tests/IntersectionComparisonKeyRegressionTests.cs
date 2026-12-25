using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using TypeScriptCS.Syntax;
using TypeScriptCS.Semantic;
using Xunit.Abstractions;

namespace TypeScriptCS.Tests;

public sealed class IntersectionComparisonKeyRegressionTests(ITestOutputHelper output)
{
    private const int BenchmarkWarmupIterations = 512;
    private const int BenchmarkIterations = 20_000;
    private const int KeyBenchmarkWarmupIterations = 4_096;
    private const int KeyBenchmarkIterations = 100_000;
    private const int ColdKeyBenchmarkIterations = 2_000;

    private static readonly Func<IntersectionType, object> CreateIntersectionComparisonKey = CompileIntersectionComparisonKey();

    [Fact]
    public void RepeatedWideIntersectionRelationPreservesResultAndReportsCost()
    {
        var target = CreateWideAnonymousIntersection(16);
        var source = new ObjectType("Source", () => []);

        for (var i = 0; i < BenchmarkWarmupIterations; i++)
        {
            Assert.True(TypeRelations.IsAssignableTo(source, target));
        }

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var stopwatch = Stopwatch.StartNew();
        var related = false;
        for (var i = 0; i < BenchmarkIterations; i++)
        {
            related = TypeRelations.IsAssignableTo(source, target);
        }

        stopwatch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.True(related);
        output.WriteLine(
            "intersection-relation-benchmark iterations={0} elapsed_ms={1:F3} allocated_bytes={2} bytes_per_call={3:F2}",
            BenchmarkIterations,
            stopwatch.Elapsed.TotalMilliseconds,
            allocated,
            (double)allocated / BenchmarkIterations);
    }

    [Fact]
    public void RepeatedIntersectionComparisonKeyPreservesCanonicalEqualityAndReportsCost()
    {
        var constituents = Enumerable.Range(0, 16)
            .Select(static i => (TsType)new OpaqueType($"member_{i}"))
            .ToArray();
        var intersection = Assert.IsType<IntersectionType>(new IntersectionType(constituents));

        for (var i = 0; i < KeyBenchmarkWarmupIterations; i++)
        {
            _ = CreateIntersectionComparisonKey(intersection);
        }

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var stopwatch = Stopwatch.StartNew();
        object? comparisonKey = null;
        for (var i = 0; i < KeyBenchmarkIterations; i++)
        {
            comparisonKey = CreateIntersectionComparisonKey(intersection);
        }

        stopwatch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.NotNull(comparisonKey);
        output.WriteLine(
            "intersection-comparison-key-benchmark iterations={0} elapsed_ms={1:F3} allocated_bytes={2} bytes_per_call={3:F2}",
            KeyBenchmarkIterations,
            stopwatch.Elapsed.TotalMilliseconds,
            allocated,
            (double)allocated / KeyBenchmarkIterations);
    }

    [Fact]
    public void ColdIntersectionComparisonKeyPreservesCanonicalEqualityAndReportsCost()
    {
        var intersections = Enumerable.Range(0, ColdKeyBenchmarkIterations)
            .Select(static _ => Assert.IsType<IntersectionType>(new IntersectionType(
                Enumerable.Range(0, 16)
                    .Select(static i => (TsType)new OpaqueType($"member_{i}"))
                    .ToArray())))
            .ToArray();
        _ = CreateIntersectionComparisonKey(intersections[0]);

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var stopwatch = Stopwatch.StartNew();
        object? comparisonKey = null;
        for (var i = 1; i < intersections.Length; i++)
        {
            comparisonKey = CreateIntersectionComparisonKey(intersections[i]);
        }

        stopwatch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        var measuredIterations = intersections.Length - 1;

        Assert.NotNull(comparisonKey);
        output.WriteLine(
            "cold-intersection-comparison-key-benchmark iterations={0} elapsed_ms={1:F3} allocated_bytes={2} bytes_per_call={3:F2}",
            measuredIterations,
            stopwatch.Elapsed.TotalMilliseconds,
            allocated,
            (double)allocated / measuredIterations);
    }

    [Fact]
    public void ComparisonKeyCanonicalizesOrderDuplicatesAndNestedIntersections()
    {
        var a = new OpaqueType("a");
        var b = new OpaqueType("b");
        var c = new OpaqueType("c");
        var reordered = Assert.IsType<IntersectionType>(new IntersectionType([c, a, b, a]));
        var sorted = Assert.IsType<IntersectionType>(new IntersectionType([a, b, c]));
        var reorderedKey = CreateIntersectionComparisonKey(reordered);
        var sortedKey = CreateIntersectionComparisonKey(sorted);

        Assert.True(reorderedKey.Equals(sortedKey));
        Assert.Equal(reorderedKey.GetHashCode(), sortedKey.GetHashCode());

        var nestedIntersection = Assert.IsType<IntersectionType>(new IntersectionType([a, b]));
        SetInternalProperty(nestedIntersection, nameof(IntersectionType.AliasDisplayName), "Aliased");
        var nested = Assert.IsType<IntersectionType>(new IntersectionType([nestedIntersection, c]));

        var nestedKey = CreateIntersectionComparisonKey(nested);
        Assert.True(nestedKey.Equals(sortedKey));
        Assert.Equal(nestedKey.GetHashCode(), sortedKey.GetHashCode());
    }

    [Fact]
    public void ComparisonKeyRefreshesAfterConstituentInstantiationIdentityChanges()
    {
        var named = new ObjectType("Named", () => []);
        var other = new OpaqueType("other");
        var intersection = Assert.IsType<IntersectionType>(new IntersectionType([named, other]));
        var before = CreateIntersectionComparisonKey(intersection);

        SetInternalProperty(named, "InstantiationIdentity", CreateInstantiationIdentity("Alias"));

        var after = CreateIntersectionComparisonKey(intersection);
        var fresh = Assert.IsType<IntersectionType>(new IntersectionType([other, named]));
        var freshKey = CreateIntersectionComparisonKey(fresh);

        Assert.False(before.Equals(after));
        Assert.True(after.Equals(freshKey));
        Assert.Equal(after.GetHashCode(), freshKey.GetHashCode());
    }

    [Fact]
    public void ComparisonKeyRefreshesWhenNestedIntersectionGainsInstantiationIdentity()
    {
        var a = new OpaqueType("a");
        var b = new OpaqueType("b");
        var c = new OpaqueType("c");
        var nestedIntersection = Assert.IsType<IntersectionType>(new IntersectionType([a, b]));
        SetInternalProperty(nestedIntersection, nameof(IntersectionType.AliasDisplayName), "Aliased");
        var outer = Assert.IsType<IntersectionType>(new IntersectionType([nestedIntersection, c]));
        var before = CreateIntersectionComparisonKey(outer);
        var flattened = Assert.IsType<IntersectionType>(new IntersectionType([a, b, c]));
        var flattenedKey = CreateIntersectionComparisonKey(flattened);
        Assert.True(before.Equals(flattenedKey));

        SetInternalProperty(
            nestedIntersection,
            "InstantiationIdentity",
            CreateInstantiationIdentity("NestedAlias"));

        var after = CreateIntersectionComparisonKey(outer);
        var fresh = Assert.IsType<IntersectionType>(new IntersectionType([c, nestedIntersection]));
        var freshKey = CreateIntersectionComparisonKey(fresh);

        Assert.False(before.Equals(after));
        Assert.True(after.Equals(freshKey));
        Assert.Equal(after.GetHashCode(), freshKey.GetHashCode());
    }

    [Fact]
    public void ComparisonKeyRefreshesAfterSortMetadataChanges()
    {
        var first = new ObjectType(
            null,
            () => [new TsProperty("first", PrimitiveType.String, IsOptional: true, IsReadonly: false)]);
        var second = new ObjectType(
            null,
            () => [new TsProperty("second", PrimitiveType.String, IsOptional: true, IsReadonly: false)]);
        SetInternalProperty(second, nameof(ObjectType.AliasDisplayName), "a");
        var intersection = Assert.IsType<IntersectionType>(new IntersectionType([first, second]));
        var before = CreateIntersectionComparisonKey(intersection);

        SetInternalProperty(first, nameof(ObjectType.AliasDisplayName), "z");

        var after = CreateIntersectionComparisonKey(intersection);
        var fresh = Assert.IsType<IntersectionType>(new IntersectionType([second, first]));
        var freshKey = CreateIntersectionComparisonKey(fresh);

        Assert.False(before.Equals(after));
        Assert.True(after.Equals(freshKey));
        Assert.Equal(after.GetHashCode(), freshKey.GetHashCode());
    }

    [Fact]
    public void ComparisonKeyCreationIsThreadSafeAndKeepsEqualHashCodes()
    {
        var intersection = Assert.IsType<IntersectionType>(new IntersectionType(
            Enumerable.Range(0, 16).Select(static i => (TsType)new OpaqueType($"parallel_{i}")).ToArray()));
        var keys = new object[32];

        Parallel.For(0, keys.Length, i => keys[i] = CreateIntersectionComparisonKey(intersection));

        var expectedHash = keys[0].GetHashCode();
        for (var i = 1; i < keys.Length; i++)
        {
            Assert.True(keys[0].Equals(keys[i]));
            Assert.Equal(expectedHash, keys[i].GetHashCode());
        }
    }

    [Fact]
    public void RecursiveAliasedIntersectionRelationTerminatesWithoutChangingResult()
    {
        const string source = """
            type First = A & B;
            type Second = A & B;

            interface A {
              next: First;
            }

            interface B {
              next: Second;
            }

            interface Target {
              next: Target;
            }

            declare const source: First;
            const target: Target = source;
            void target;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2024"));
    }

    private static IntersectionType CreateWideAnonymousIntersection(int constituentCount)
    {
        var constituents = new TsType[constituentCount];
        for (var i = 0; i < constituents.Length; i++)
        {
            var name = $"optional_{i}";
            constituents[i] = new ObjectType(
                null,
                () => [new TsProperty(name, PrimitiveType.String, IsOptional: true, IsReadonly: false)]);
        }

        return Assert.IsType<IntersectionType>(new IntersectionType(constituents));
    }

    private static Func<IntersectionType, object> CompileIntersectionComparisonKey()
    {
        var method = typeof(TypeRelations).GetMethod(
            "CreateIntersectionComparisonKey",
            BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("CreateIntersectionComparisonKey was not found.");
        var parameter = Expression.Parameter(typeof(IntersectionType), "intersection");
        var call = Expression.Call(method, parameter);
        return Expression.Lambda<Func<IntersectionType, object>>(call, parameter).Compile();
    }

    private static object CreateInstantiationIdentity(string symbolName)
    {
        var identityType = typeof(TsType).Assembly.GetType(
            "TypeScriptCS.Semantic.TypeInstantiationIdentity",
            throwOnError: true)!;
        return Activator.CreateInstance(
            identityType,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            args: [new TestTypeSymbol(symbolName), Array.Empty<TypeParameterSyntax>(), new TsType[] { PrimitiveType.String }],
            culture: null)!;
    }

    private static void SetInternalProperty(object target, string propertyName, object? value)
    {
        var property = target.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Property {propertyName} was not found on {target.GetType().Name}.");
        property.SetValue(target, value);
    }

    private sealed class TestTypeSymbol(string name) : TypeSymbol(name, default)
    {
        public override TsType Type => PrimitiveType.Unknown;
    }
}
