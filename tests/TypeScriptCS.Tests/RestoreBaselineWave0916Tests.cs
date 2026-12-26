namespace TypeScriptCS.Tests;

public sealed class RestoreBaselineWave0916Tests
{
    [Fact]
    public void GenericFunctionCompositionKeepsContextualParameterType()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function combine<A, B, C>(f: (x: A) => B, g: (x: B) => C): (x: A) => C;
            declare function identity<T>(x: T): T;
            let f: (x: string) => number = combine(identity, s => s.length);

            declare function wrap<T, U>(cb: (x: T) => U): (x: T) => U;
            let f2: (x: string) => number = combine(wrap(s => s.length), identity);
            let f3: (x: string) => number = combine<string, string, number>(identity, s => s.length);
            """));

        var bad = TestCompiler.CompileDiagnosticsWithPositions("""
            declare function combine<A, B, C>(f: (x: A) => B, g: (x: B) => C): (x: A) => C;
            declare function identity<T>(x: T): T;
            const f: (x: string) => number = combine(identity, (s: string) => s.toUpperCase());
            """);
        Assert.NotEmpty(bad);
        Assert.Contains(bad, static diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void DefaultParameterInitializerAndClassExpressionStaticSideDriveInference()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function foo<T>(x = class { static prop: T }): T {
              return undefined as any;
            }
            const length = foo(class { static prop = "hello" }).length;

            function fooObject<T>(x = { prop: null as unknown as T }): T {
              return undefined as any;
            }
            const objectLength = fooObject({ prop: "hello" }).length;

            const ClassValue = class { static prop = "hello" };
            const prop: string = ClassValue.prop;
            """));
    }

    [Fact]
    public void ArrayListBindingBindsPolymorphicThisAcrossUnionConstituents()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            class Location {
              uri = "";
              range = "";
              constructor(uri: string, range: string) { this.uri = uri; this.range = range; }
            }
            interface LocationLink {
              targetUri: string;
              targetRange: string;
            }
            declare const locations: Location[] | LocationLink[];
            for (const entry of locations.sort(() => 0)) {
              const value = entry instanceof Location ? entry.uri : entry.targetUri;
            }
            """));
    }

    [Fact]
    public void ImportTypeResolvesMergedGlobalNamespaceOfAmbientExportEquals()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare class Mocha {
              constructor(options?: Mocha.MochaOptions);
            }
            declare namespace Mocha {
              interface MochaOptions { color?: boolean }
            }
            declare module "mocha" {
              export = Mocha;
            }
            const ok: import("mocha").MochaOptions = { color: true };
            const bad: import("mocha").MochaOptions = { color: true, bogus: 1 };
            """));
        Assert.Equal(2353, diagnostic.Code);
        Assert.Contains("bogus", diagnostic.Message);
    }

    [Fact]
    public void UnknownReceiverDiagnosticRemainsActive()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: unknown;
            value.toString();
            """));
        Assert.Equal(18046, diagnostic.Code);
    }

    [Fact]
    public void ClassTypeArgumentsUseDeclarationOrderForContextualInference()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type output<T> = T extends { _output: infer O } ? O : never;
            type input<T> = T extends { _input: infer I } ? I : never;
            class ZodType<Output = any, Def = any, Input = Output> {
              _output!: Output; _input!: Input; _def!: Def;
              constructor(def: Def) { this._def = def; }
              refine2(): ZodEffects<this, Output, Input> { return new ZodEffects({ schema: this }); }
            }
            interface ZodEffectsDef<T extends ZodType<any, any, any>> { schema: T; }
            class ZodEffects<T extends ZodType<any, any, any>, Output = output<T>, Input = input<T>>
              extends ZodType<Output, ZodEffectsDef<T>, Input> {}
            declare const z: ZodType<string, any, number>;
            const ok: ZodEffects<typeof z, string, number> = z.refine2();
            """));
    }

    [Fact]
    public void PolymorphicThisKeepsInheritedMembersAndInstantiationIdentity()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            class Base<Output = any> {
              optional(): Optional<this> { return null as any; }
              nullable(): Nullable<this> { return null as any; }
              nullish(): Optional<Nullable<this>> { return this.nullable().optional(); }
            }
            class Optional<T> extends Base<T> {}
            class Nullable<T> extends Base<T> {}
            declare const n: Nullable<Base<string>>;
            n.optional();
            """));
    }

    [Fact]
    public void ArrayIsArrayGuardPreservesGenericParameterIdentity()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type ZAny = { _output: any; _input: any };
            type TupleItems = [ZAny, ...ZAny[]] | [];
            interface TupleDef<T extends TupleItems, Rest> { items: T; rest: Rest }
            class Base<D> { constructor(def: D) {} }
            class Tuple<T extends TupleItems, Rest> extends Base<TupleDef<T, Rest>> {
              static create = <Items extends TupleItems>(schemas: Items): Tuple<Items, null> => {
                if (!Array.isArray(schemas)) throw new Error();
                return new Tuple({ items: schemas, rest: null });
              };
            }
            """));
    }

    [Fact]
    public void RecursiveAliasThroughInterfaceTerminates()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type Flatten<T> = Identity<{ [K in keyof T]: T[K] }>;
            type Identity<T> = T;
            type Raw<T> = Flatten<{ value: T; schema?: Shape }>;
            interface Shape { error?: Raw<never>; }
            declare const value: Raw<string>;
            const text: string = value.value;
            """));
    }

    [Fact]
    public void ConditionalTrueBranchDefersGenericIndexedAccessValidation()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type TupleElement<T> = T extends readonly [any, ...any[]] ? T[number] : never;
            type Normalize<T> = T extends Record<PropertyKey, any>
              ? "error" extends keyof T ? T["error"] : unknown
              : never;
            declare const value: TupleElement<[string, number]>;
            const ok: string | number = value;
            """));
    }

    [Fact]
    public void InferredInvariantVarianceRejectsCovariantInstantiation()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            interface Invariant<T> { consume: (value: T) => void; }
            declare const narrow: Invariant<"a">;
            const widened: Invariant<string> = narrow;
            """));
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void UnknownNullishCoalescingProducesEmptyObject()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: unknown;
            const combined = value ?? 5;
            const ok: {} = combined;
            const bad: number = combined;
            """));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal(4, diagnostic.Line);
    }
}
