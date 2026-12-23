using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NonNullableNormalizationWave12Tests
{
    [Fact]
    public void NormalizesNullableConstituentsInsideGenericUnionIntersection()
    {
        const string source = """
            type NN<T> = T & {}
            type Obj = { a: number }

            declare const textSource: NN<string | null | undefined>
            const text: string = textSource

            declare const numberSource: NN<number | null>
            const number: number = numberSource

            declare const nullishSource: NN<null | undefined>
            const neverValue: never = nullishSource

            declare const objectSource: NN<Obj | null>
            const objectValue: Obj = objectSource
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NormalizesUnknownAnyVoidAndEmptyObjectIntersections()
    {
        const string source = """
            type NN<T> = T & {}
            type Obj = { a: number }

            declare const unknownSource: NN<unknown | null>
            const emptyFromUnknown: {} = unknownSource

            declare const anySource: NN<any | null>
            const objectFromAny: Obj = anySource

            declare const voidSource: NN<void | undefined>
            const voidValue: void = voidSource
            declare const directVoid: void & {}
            const voidIntersection: void & {} = voidSource
            const nullableVoidRoundTrip: NN<void | undefined> = directVoid

            declare const emptyIntersection: {} & {}
            const emptyTarget: {} = emptyIntersection
            declare const emptyValue: {}
            const emptyIntersectionBack: {} & {} = emptyValue

            declare const stringIntersection: string & {}
            const stringTarget: string = stringIntersection
            declare const stringValue: string
            const stringIntersectionBack: string & {} = stringValue
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesBrandedIntersectionsAndNonNullableDiagnostics()
    {
        const string source = """
            type NN<T> = T & {}
            type BrandSym = string & { readonly brand: unique symbol }
            type BrandLit = string & { readonly __brand: "id" }

            declare const brandSym: BrandSym
            const brandSymString: string = brandSym
            const brandSymValue = brandSym.brand

            declare const brandLit: BrandLit
            const brandLitString: string = brandLit
            const brandLitValue: "id" = brandLit.__brand

            declare const plain: string
            declare const empty: {}
            const invalidBrandSym: BrandSym = plain
            const invalidBrandSymEmpty: BrandSym = empty
            const invalidBrandLit: BrandLit = plain
            const invalidBrandLitEmpty: BrandLit = empty

            declare const nullableString: NN<string | null | undefined>
            const invalidNull: null = nullableString
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322, 2322, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("BrandSym", diagnostics[0].Message);
        Assert.Contains("BrandSym", diagnostics[1].Message);
        Assert.Contains("BrandLit", diagnostics[2].Message);
        Assert.Contains("BrandLit", diagnostics[3].Message);
        Assert.Contains("null", diagnostics[4].Message);
    }

    [Fact]
    public void NormalizesContainerAndNestedUnionIntersections()
    {
        const string source = """
            type Left = { left: number }
            type Right = { right: string }
            type Nested = (Left | Right) & {}
            type NestedWithNullish = (Left | Right | null | undefined) & {}
            type ReverseNested = {} & (null | undefined | Left)
            type MixedNested = (Left | null) & (Right | undefined)

            declare const arrayIntersection: string[] & {}
            const arrayValue: string[] = arrayIntersection
            declare const arraySource: string[]
            const arrayIntersectionBack: string[] & {} = arraySource

            declare const tupleIntersection: [string, number] & {}
            const tupleValue: [string, number] = tupleIntersection
            declare const tupleSource: [string, number]
            const tupleIntersectionBack: [string, number] & {} = tupleSource

            declare const objectIntersection: Left & {}
            const objectValue: Left = objectIntersection
            declare const leftSource: Left
            const objectIntersectionBack: Left & {} = leftSource

            declare const nested: Nested
            const nestedUnion: Left | Right = nested
            declare const rightSource: Right
            const nestedFromLeft: Nested = leftSource
            const nestedFromRight: Nested = rightSource

            declare const nestedWithNullish: NestedWithNullish
            const nestedWithNullishUnion: Left | Right = nestedWithNullish
            const nestedWithNullishFromLeft: NestedWithNullish = leftSource

            declare const reverseNested: ReverseNested
            const reverseNestedValue: Left = reverseNested
            const reverseNestedBack: ReverseNested = leftSource

            declare const mixedNested: MixedNested
            const mixedNestedValue: Left & Right = mixedNested
            declare const bothSource: Left & Right
            const mixedNestedBack: MixedNested = bothSource
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NormalizesGenericNonNullableInInterfaceAndAliasPositions()
    {
        const string source = """
            type NN<T> = T & {}
            type Obj = { a: number }
            type BoxAlias<T> = { value: T & {} }
            interface Box<T> { value: T & {} }
            interface NestedBox<T> { box: Box<T> }
            interface BuiltInBox<T> { value: NonNullable<T> }

            declare const textBox: Box<string | null | undefined>
            const text: string = textBox.value

            declare const objectBox: Box<Obj | null>
            const objectValue: Obj = objectBox.value

            declare const neverBox: Box<null | undefined>
            const neverValue: never = neverBox.value

            declare const aliasBox: BoxAlias<string | null | undefined>
            const aliasText: string = aliasBox.value

            declare const nestedBox: NestedBox<Obj | null>
            const nestedObject: Obj = nestedBox.box.value

            declare const builtInBox: BuiltInBox<Obj | null>
            const builtInObject: Obj = builtInBox.value

            declare const builtIn: NonNullable<string | null | undefined>
            const builtInText: string = builtIn

            function unwrap<T>(input: Box<T>): T & {} { return input.value }
            function unwrapAlias<T>(input: BoxAlias<T>): NN<T> { return input.value }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ReportsNormalizedVoidAndGenericBoxDiagnostics()
    {
        const string source = """
            type NN<T> = T & {}
            interface Box<T> { value: T & {} }
            declare const directVoid: void & {}
            const invalidVoid: never = directVoid
            declare const directUnionVoid: (void | undefined) & {}
            const invalidUndefined: undefined = directUnionVoid
            declare const numberBox: Box<number | null>
            const invalidNumber: string = numberBox.value
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("void & {}", diagnostics[0].Message);
        Assert.StartsWith("Type 'void & {}'", diagnostics[1].Message);
        Assert.Contains("number", diagnostics[2].Message);
        Assert.DoesNotContain("null", diagnostics[2].Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-nonnullable-normalization-wave12", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
