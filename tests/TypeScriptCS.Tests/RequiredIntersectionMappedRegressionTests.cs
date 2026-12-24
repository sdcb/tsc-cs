using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class RequiredIntersectionMappedRegressionTests
{
    [Fact]
    public void RequiredOverIntersectionRemovesImplicitUndefinedAndSatisfiesConstraint()
    {
        var diagnostics = CompileCheck("""
            type WordsOptions = {
              splitOnNumbers?: boolean;
              splitOnPunctuation?: boolean;
            };
            type CamelCaseOptions = WordsOptions & {
              preserveConsecutiveUppercase?: boolean;
              preserveLeadingUnderscores?: boolean;
            };
            type RequiredCamel = Required<CamelCaseOptions>;
            type AcceptCamel<T extends CamelCaseOptions> = T;
            type Check = AcceptCamel<RequiredCamel>;

            declare const required: RequiredCamel;
            const split: boolean = required.splitOnNumbers;
            const punctuation: boolean = required.splitOnPunctuation;
            const uppercase: boolean = required.preserveConsecutiveUppercase;
            const underscores: boolean = required.preserveLeadingUnderscores;

            type Nested = Required<Readonly<{a?: boolean} & {b?: string}>>;
            declare const nested: Nested;
            const nestedA: boolean = nested.a;
            const nestedB: string = nested.b;

            type Duplicate = {shared?: boolean} & {shared?: boolean; extra?: string};
            type RequiredDuplicate = Required<Duplicate>;
            declare const duplicate: RequiredDuplicate;
            const shared: boolean = duplicate.shared;
            const extra: string = duplicate.extra;

            type Explicit = Required<{keep: boolean | undefined} & {optional?: string}>;
            declare const explicit: Explicit;
            const keep: boolean | undefined = explicit.keep;
            const optional: string = explicit.optional;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void RequiredOverIntersectionStillRejectsMissingPropertiesAndExplicitUndefinedValues()
    {
        var diagnostics = CompileCheck("""
            type CamelCaseOptions = {
              splitOnNumbers?: boolean;
              splitOnPunctuation?: boolean;
            } & {
              preserveConsecutiveUppercase?: boolean;
              preserveLeadingUnderscores?: boolean;
            };
            type RequiredCamel = Required<CamelCaseOptions>;

            const missing: RequiredCamel = {
              splitOnNumbers: true,
              splitOnPunctuation: false,
              preserveConsecutiveUppercase: true,
            };
            const wrong: RequiredCamel = {
              splitOnNumbers: "yes",
              splitOnPunctuation: false,
              preserveConsecutiveUppercase: true,
              preserveLeadingUnderscores: false,
            };

            type RequiredExplicit = Required<{required: boolean | undefined} & {optional?: string}>;
            const explicitUndefined: RequiredExplicit = {
              required: undefined,
              optional: "ok",
            };
            declare const explicit: RequiredExplicit;
            const invalidExplicit: boolean = explicit.required;
            """);

        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal(2741, diagnostic.Code);
                Assert.Contains("preserveLeadingUnderscores", diagnostic.Message, StringComparison.Ordinal);
            },
            diagnostic => Assert.Equal(2322, diagnostic.Code),
            diagnostic =>
            {
                Assert.Equal(2322, diagnostic.Code);
                Assert.Contains("boolean | undefined", diagnostic.Message, StringComparison.Ordinal);
            });
    }

    [Fact]
    public void PartialReadonlyAndCustomMinusOptionalMappedTypesRespectIntersections()
    {
        var diagnostics = CompileCheck("""
            type MakeRequired<T> = {[P in keyof T]-?: T[P]};
            type Source = {a?: boolean; b?: number | undefined; keep: string | undefined} & {c?: string};

            type PartialSource = Partial<Source>;
            const emptyPartial: PartialSource = {};
            const subsetPartial: PartialSource = {a: true};
            declare const partial: PartialSource;
            const partialC: boolean | undefined = partial.a;
            const badPartialC: boolean = partial.a;

            type ReadonlySource = Readonly<Source>;
            declare let readonlySource: ReadonlySource;
            const readonlyA: boolean | undefined = readonlySource.a;
            readonlySource.keep = "changed";
            const badReadonlyA: boolean = readonlySource.a;

            type MutableRequired<T> = {-readonly [P in keyof T]-?: T[P]};
            type MutableReadonlyIntersection = MutableRequired<Readonly<{a?: number} & {b?: string}>>;
            declare let mutableReadonly: MutableReadonlyIntersection;
            mutableReadonly.a = 1;
            mutableReadonly.b = "value";
            const mutableA: number = mutableReadonly.a;
            const mutableB: string = mutableReadonly.b;

            type RequiredSource = MakeRequired<Source>;
            declare const required: RequiredSource;
            const requiredA: boolean = required.a;
            const requiredB: number = required.b;
            const requiredC: string = required.c;
            const keep: string | undefined = required.keep;
            const badKeep: string = required.keep;

            type Picked = Required<Pick<{picked?: boolean; maybe?: string | undefined} & {other?: number}, "picked" | "maybe">>;
            declare const picked: Picked;
            const pickedValue: boolean = picked.picked;
            const maybeValue: string = picked.maybe;
            """);

        Assert.Collection(
            diagnostics,
            diagnostic => Assert.Equal(2322, diagnostic.Code),
            diagnostic => Assert.Equal(2540, diagnostic.Code),
            diagnostic => Assert.Equal(2322, diagnostic.Code),
            diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2020", strict: true, sortByFile: false);
}
