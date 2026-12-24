using TypeScriptCS.Compilation;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class UnionTypeConstructionStabilityWaveTests
{
    [Fact]
    public void OrdersCanonicalConstituentsByRankAndStableTies()
    {
        var namedLeft = new ObjectType("Left", () => []);
        var namedRight = new ObjectType("Right", () => []);
        var namedObject = new ObjectType("Zed", () => []);
        var aliasedObject = new ObjectType(null, aliasDisplayName: "Aardvark");
        var anonymousObject = new ObjectType(null, () => []);
        var typeParameter = new TypeParameterType("T");
        var enumType = new EnumType("Mode", [], hasUnknownValues: false);
        var constructor = new ConstructorType([], namedObject);
        var function = new FunctionType([], PrimitiveType.Void);
        var tuple = new TupleType([PrimitiveType.String]);
        var array = new ArrayType(PrimitiveType.String);
        var intersection = new IntersectionType([namedLeft, namedRight]);

        var union = new UnionType([
            PrimitiveType.Undefined,
            PrimitiveType.Null,
            intersection,
            constructor,
            function,
            tuple,
            array,
            anonymousObject,
            namedObject,
            aliasedObject,
            typeParameter,
            enumType,
            PrimitiveType.Symbol,
            new LiteralType(new ExpressionSyntaxValue("true"), PrimitiveType.Boolean),
            PrimitiveType.Boolean,
            new LiteralType(new ExpressionSyntaxValue("1n"), PrimitiveType.BigInt),
            PrimitiveType.BigInt,
            new LiteralType(new ExpressionSyntaxValue("1"), PrimitiveType.Number),
            PrimitiveType.Number,
            new LiteralType(new ExpressionSyntaxValue("\"s\""), PrimitiveType.String),
            PrimitiveType.String,
            PrimitiveType.Void,
            new ObjectType("Zed", () => [new TsProperty("duplicate", PrimitiveType.Number, false, false)]),
        ]);

        Assert.Equal(
            [
                "void",
                "string",
                "\"s\"",
                "number",
                "1",
                "bigint",
                "1n",
                "boolean",
                "true",
                "symbol",
                "Mode",
                "T",
                "Aardvark",
                "Zed",
                "{}",
                "string[]",
                "[string]",
                "new anonymous() => Zed",
                "() => void",
                "Left & Right",
                "null",
                "undefined",
            ],
            union.Types.Select(static type => type.DisplayName));
        Assert.Same(namedObject, union.Types[13]);
    }

    [Fact]
    public void DeduplicatesByDisplayKeyAndKeepsFirstOccurrenceAndTieOrder()
    {
        var firstString = new LiteralType(new ExpressionSyntaxValue("\"x\""), PrimitiveType.String);
        var duplicateString = new LiteralType(new ExpressionSyntaxValue("\"x\""), PrimitiveType.String);
        var firstNumber = new LiteralType(new ExpressionSyntaxValue("2"), PrimitiveType.Number);
        var duplicateNumber = new LiteralType(new ExpressionSyntaxValue("2"), PrimitiveType.Number);
        var secondNumber = new LiteralType(new ExpressionSyntaxValue("1"), PrimitiveType.Number);
        var firstObject = new ObjectType("Dup", () => []);
        var duplicateObject = new ObjectType(
            "Dup",
            () => [new TsProperty("different", PrimitiveType.Number, false, false)]);

        var union = new UnionType([
            firstNumber,
            firstString,
            duplicateNumber,
            firstObject,
            duplicateObject,
            duplicateString,
            secondNumber,
        ]);

        Assert.Collection(
            union.Types,
            type => Assert.Same(firstString, type),
            type => Assert.Same(firstNumber, type),
            type => Assert.Same(secondNumber, type),
            type => Assert.Same(firstObject, type));
        Assert.Equal("\"x\" | 2 | 1 | Dup", union.DisplayName);
    }

    [Fact]
    public void FlattensNestedUnaliasedUnions()
    {
        var inner = new UnionType([PrimitiveType.Number, PrimitiveType.String, PrimitiveType.Number]);
        var outer = new UnionType([PrimitiveType.Boolean, inner, PrimitiveType.String]);
        var empty = new UnionType(Array.Empty<TsType>());
        var withEmpty = new UnionType([PrimitiveType.Number, empty, PrimitiveType.Boolean]);
        var wrapped = new UnionType([inner]);

        Assert.Equal(
            [PrimitiveType.String, PrimitiveType.Number, PrimitiveType.Boolean],
            outer.Types);
        Assert.Equal("string | number | boolean", outer.DisplayName);
        Assert.Equal([PrimitiveType.Number, PrimitiveType.Boolean], withEmpty.Types);
        Assert.Equal([PrimitiveType.String, PrimitiveType.Number], wrapped.Types);
        Assert.Null(wrapped.AliasDisplayName);
    }

    [Fact]
    public void PreservesAliasedUnionFlatteningAndDisplayOrder()
    {
        var types = CompileTypes("""
            type A = string | number;
            type B = boolean | bigint;
            type Overlap = string | boolean;
            type MaybeString = string | null;
            type OnlyNullish = null | undefined;
            declare const value: A;
            """);
        var aliasA = Assert.IsType<UnionType>(types["A"].Type);
        var aliasB = Assert.IsType<UnionType>(types["B"].Type);
        var overlap = Assert.IsType<UnionType>(types["Overlap"].Type);
        var maybeString = Assert.IsType<UnionType>(types["MaybeString"].Type);
        var onlyNullish = Assert.IsType<UnionType>(types["OnlyNullish"].Type);

        var wrapped = new UnionType([aliasA]);
        Assert.Equal("A", wrapped.AliasDisplayName);
        Assert.Equal("A", wrapped.DisplayName);
        Assert.Same(aliasA, Assert.Single(wrapped.Types));

        var singleAliased = new UnionType([aliasA, PrimitiveType.Boolean]);
        Assert.Collection(
            singleAliased.Types,
            type => Assert.Same(aliasA, type),
            type => Assert.Same(PrimitiveType.Boolean, type));
        Assert.Equal("A | boolean", singleAliased.DisplayName);

        var combined = new UnionType([aliasB, aliasA]);
        Assert.Equal(
            [PrimitiveType.String, PrimitiveType.Number, PrimitiveType.BigInt, PrimitiveType.Boolean],
            combined.Types);
        Assert.Equal("A | B", combined.DisplayName);

        var deduplicated = new UnionType([aliasA, overlap]);
        Assert.Equal(
            [PrimitiveType.String, PrimitiveType.Number, PrimitiveType.Boolean],
            deduplicated.Types);
        Assert.Equal("A | Overlap", deduplicated.DisplayName);

        var nullishDisplay = new UnionType([onlyNullish, maybeString, PrimitiveType.Boolean]);
        Assert.Equal(
            [PrimitiveType.String, PrimitiveType.Boolean, PrimitiveType.Null, PrimitiveType.Undefined],
            nullishDisplay.Types);
        Assert.Equal("MaybeString | boolean | OnlyNullish", nullishDisplay.DisplayName);
    }

    [Fact]
    public void ShortCircuitsAnyUnknownAndDropsNever()
    {
        var neverOnly = new UnionType([PrimitiveType.Never]);
        var withoutNever = new UnionType([
            PrimitiveType.Never,
            PrimitiveType.Number,
            PrimitiveType.Never,
            PrimitiveType.String,
        ]);
        var any = new UnionType([
            PrimitiveType.String,
            ErrorType.Instance,
            PrimitiveType.Number,
            PrimitiveType.Unknown,
        ]);
        var nestedAny = new UnionType([
            new UnionType([PrimitiveType.Number, PrimitiveType.Any]),
            PrimitiveType.String,
        ]);
        var unknown = new UnionType([PrimitiveType.String, PrimitiveType.Unknown, PrimitiveType.Number]);
        var nestedUnknown = new UnionType([
            new UnionType([PrimitiveType.Number, PrimitiveType.Unknown]),
            PrimitiveType.String,
        ]);

        Assert.Empty(neverOnly.Types);
        Assert.Equal(string.Empty, neverOnly.DisplayName);
        Assert.Equal([PrimitiveType.String, PrimitiveType.Number], withoutNever.Types);
        Assert.Same(PrimitiveType.Any, Assert.Single(any.Types));
        Assert.Equal("any", any.DisplayName);
        Assert.Same(PrimitiveType.Any, Assert.Single(nestedAny.Types));
        Assert.Same(PrimitiveType.Unknown, Assert.Single(unknown.Types));
        Assert.Equal("unknown", unknown.DisplayName);
        Assert.Same(PrimitiveType.Unknown, Assert.Single(nestedUnknown.Types));
    }

    [Fact]
    public void SortsEqualRankNamedConstituentsWithOrdinalComparison()
    {
        var lowerA = new ObjectType("a", () => []);
        var underscore = new ObjectType("_", () => []);
        var upperZ = new ObjectType("Z", () => []);

        var union = new UnionType([lowerA, underscore, upperZ]);

        Assert.Collection(
            union.Types,
            type => Assert.Same(upperZ, type),
            type => Assert.Same(underscore, type),
            type => Assert.Same(lowerA, type));
        Assert.Equal("Z | _ | a", union.DisplayName);
    }

    [Fact]
    public void DeduplicatesTuplesByReferenceAndPreservesObjectDisplayOrdering()
    {
        var firstTuple = new TupleType([PrimitiveType.String]);
        var secondTuple = new TupleType([PrimitiveType.String]);
        var numberTuple = new TupleType([PrimitiveType.Number]);
        var tupleUnion = new UnionType([secondTuple, firstTuple, secondTuple, numberTuple]);

        Assert.Collection(
            tupleUnion.Types,
            type => Assert.Same(secondTuple, type),
            type => Assert.Same(firstTuple, type),
            type => Assert.Same(numberTuple, type));
        Assert.Equal("[string] | [string] | [number]", tupleUnion.DisplayName);

        var named = new ObjectType("Named", () => []);
        var duplicateNamed = new ObjectType(
            "Named",
            () => [new TsProperty("different", PrimitiveType.Number, false, false)]);
        var anonymousZ = new ObjectType(
            null,
            () => [new TsProperty("z", PrimitiveType.Number, false, false)]);
        var anonymousA = new ObjectType(
            null,
            () => [new TsProperty("a", PrimitiveType.String, false, false)]);
        var objectUnion = new UnionType([anonymousZ, named, anonymousA, duplicateNamed]);

        Assert.Collection(
            objectUnion.Types,
            type => Assert.Same(named, type),
            type => Assert.Same(anonymousZ, type),
            type => Assert.Same(anonymousA, type));
        Assert.Equal("Named | { z: number; } | { a: string; }", objectUnion.DisplayName);
    }

    private static IReadOnlyDictionary<string, TypeSymbol> CompileTypes(string source)
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2022",
                "strict": true,
                "noEmit": true,
                "skipDefaultLibCheck": true,
                "types": []
              },
              "files": ["index.ts"]
            }
            """;
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-union-stability",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            Assert.False(
                result.HasErrors,
                string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic => diagnostic.Message)));
            return Assert.Single(result.Files).Semantics.Types;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
