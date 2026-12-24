using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class ElementTypeMappedConditionalRegressionTests
{
    [Fact]
    public void ResolvesAnyAndUnknownConditionsInMappedElementTypeWithPolymorphicThis()
    {
        const string source = """
            interface ElementWithThis {
              clone(): this;
            }

            interface ElementMap {
              a: ElementWithThis;
              button: ElementWithThis;
            }

            type ComponentType<P = any> = ((props: P) => unknown) | (new (props: P) => unknown);

            type ElementType<
              P = any,
              Tag extends keyof ElementMap = keyof ElementMap,
            > = {
              [K in Tag]: P extends ElementMap[K] ? K : never;
            }[Tag] | ComponentType<P>;

            declare function acceptAny(value: string | ComponentType<unknown>): void;
            declare function acceptUnknown(value: ComponentType<unknown>): void;

            declare const anyElement: ElementType;
            declare const unknownElement: ElementType<unknown>;

            acceptAny(anyElement);
            acceptUnknown(unknownElement);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesAnyAndUnknownBranchRulesInMappedIndexedAccess()
    {
        const string source = """
            type Equal<A, B> =
              (<T>() => T extends A ? 1 : 2) extends <T>() => T extends B ? 1 : 2 ? true : false;
            type Expect<T extends true> = T;

            type _AnyString = Expect<Equal<any extends string ? 1 : 2, 1 | 2>>;
            type _AnyNever = Expect<Equal<any extends never ? 1 : 2, 1 | 2>>;
            type _AnyAny = Expect<Equal<any extends any ? 1 : 2, 1>>;
            type _AnyUnknown = Expect<Equal<any extends unknown ? 1 : 2, 1>>;
            type _UnknownString = Expect<Equal<unknown extends string ? 1 : 2, 2>>;
            type _UnknownAny = Expect<Equal<unknown extends any ? 1 : 2, 1>>;
            type _UnknownUnknown = Expect<Equal<unknown extends unknown ? 1 : 2, 1>>;

            interface Fields {
              anyKey: any;
              unknownKey: unknown;
              stringKey: string;
            }

            type KeysForAny<F> = {
              [K in keyof F]: any extends F[K] ? K : never;
            }[keyof F];

            type KeysForUnknown<F> = {
              [K in keyof F]: unknown extends F[K] ? K : never;
            }[keyof F];

            type _AnyKeys = Expect<Equal<KeysForAny<Fields>, keyof Fields>>;
            type _UnknownKeys = Expect<Equal<KeysForUnknown<Fields>, 'anyKey' | 'unknownKey'>>;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesIncompatibleMappedConditionalResults()
    {
        const string source = """
            type Equal<A, B> =
              (<T>() => T extends A ? 1 : 2) extends <T>() => T extends B ? 1 : 2 ? true : false;
            type Expect<T extends true> = T;

            interface ElementMap {
              link: { href: string };
              button: { disabled: boolean };
            }

            type MatchingKeys<P> = {
              [K in keyof ElementMap]: P extends ElementMap[K] ? K : never;
            }[keyof ElementMap];

            type _None = Expect<Equal<MatchingKeys<number>, never>>;

            declare const linkOnly: MatchingKeys<{ href: string }>;
            const valid: 'link' = linkOnly;
            const invalid: 'button' = linkOnly;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type '\"link\"' is not assignable to type '\"button\"'.", diagnostic.Message);
    }

    [Fact]
    public void InfersCallableParametersBeforeReturnTypeLikeOracle()
    {
        const string source = """
            declare function inferFromSignature<T>(
              target: (value: T) => T,
              source: (value: string) => number,
            ): T;

            declare const source: (value: string) => number;
            const inferred = inferFromSignature(source, source);
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Equal(
            "Argument of type '(value: string) => number' is not assignable to parameter of type '(value: string) => string'.\n" +
            "  Type 'number' is not assignable to type 'string'.",
            diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true, sortByFile: false);
}
