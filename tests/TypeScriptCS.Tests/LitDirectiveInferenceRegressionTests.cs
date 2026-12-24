using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class LitDirectiveInferenceRegressionTests
{
    [Fact]
    public void EvaluatesConditionalTypeAgainstConcreteClassConstructor()
    {
        const string source = """
            class Box {
              constructor(public value: string) {}
            }

            type Inferred = typeof Box extends abstract new (...args: any) => infer I ? I : never;
            declare const box: Inferred;
            const value: string = box.value;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void InfersGenericClassInstanceTypeAndGenericRenderParameters()
    {
        const string source = """
            abstract class Directive {
              constructor(_part: string) {}
              abstract render(...props: unknown[]): unknown;
            }

            interface DirectiveClass {
              new (part: string): Directive;
            }

            type DirectiveParameters<D extends Directive> = Parameters<D['render']>;

            interface DirectiveResult<DC extends DirectiveClass = DirectiveClass> {
              ['_$litDirective$']: DC;
              values: DirectiveParameters<InstanceType<DC>>;
            }

            declare const directive: <DC extends DirectiveClass>(c: DC) =>
              (...values: DirectiveParameters<InstanceType<DC>>) => DirectiveResult<DC>;

            class Keyed<V> extends Directive {
              render(k: unknown, v: V): V {
                return v;
              }
            }

            interface KeyedFunc {
              <V>(k: unknown, v: V): DirectiveResult<typeof Keyed<V>>;
            }

            const keyed: KeyedFunc = directive(Keyed);
            const result = keyed('k', 'v');
            const directValues: [unknown, unknown] = result.values;

            type KeyedParameters = Parameters<InstanceType<typeof Keyed>['render']>;
            declare const keyedParameters: KeyedParameters;
            const validKeyed: [k: unknown, v: unknown] = keyedParameters;

            class Renderer {
              render<T>(value: T): T {
                return value;
              }
            }

            type RenderParameters = Parameters<InstanceType<typeof Renderer>['render']>;
            declare const renderParameters: RenderParameters;
            const validRender: [value: unknown] = renderParameters;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesIncompatibleDirectiveParameterDiagnostics()
    {
        const string source = """
            abstract class Directive {
              constructor(_part: string) {}
              abstract render(...props: unknown[]): unknown;
            }

            interface DirectiveClass {
              new (part: string): Directive;
            }

            type DirectiveParameters<D extends Directive> = Parameters<D['render']>;
            interface DirectiveResult<DC extends DirectiveClass = DirectiveClass> {
              values: DirectiveParameters<InstanceType<DC>>;
            }

            declare const directive: <DC extends DirectiveClass>(c: DC) =>
              (...values: DirectiveParameters<InstanceType<DC>>) => DirectiveResult<DC>;

            class Keyed<V> extends Directive {
              render(k: unknown, v: V): V {
                return v;
              }
            }

            interface KeyedFunc {
              <V>(k: unknown, v: V): DirectiveResult<typeof Keyed<V>>;
            }

            const keyed: KeyedFunc = directive(Keyed);
            keyed('missing-value');

            type KeyedParameters = Parameters<InstanceType<typeof Keyed>['render']>;
            declare const keyedParameters: KeyedParameters;
            const invalidKeyed: [k: unknown, v: string] = keyedParameters;

            class Renderer {
              render<T>(value: T): T {
                return value;
              }
            }

            type RenderParameters = Parameters<InstanceType<typeof Renderer>['render']>;
            declare const renderParameters: RenderParameters;
            const invalidRender: [value: string] = renderParameters;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal(2554, diagnostic.Code);
                Assert.Equal("Expected 2 arguments, but got 1.", diagnostic.Message);
            },
            diagnostic =>
            {
                Assert.Equal(2322, diagnostic.Code);
                Assert.Contains("Type 'unknown' is not assignable to type 'string'.", diagnostic.Message);
            },
            diagnostic =>
            {
                Assert.Equal(2322, diagnostic.Code);
                Assert.Contains("Type 'unknown' is not assignable to type 'string'.", diagnostic.Message);
            });
    }

    [Fact]
    public void ResolvesModuleDestructuredClassAndClassMemberInferenceWithoutClobberingBindings()
    {
        const string source = """
            export {};

            class CP {
              x = 1;
            }

            const holder = {CP};
            const {CP: ChildPart} = holder;
            type ChildPart = InstanceType<typeof ChildPart>;

            declare const child: ChildPart;
            const n: number = child.x;

            function pick(containerPart: ChildPart, refPart?: ChildPart) {
              return refPart === undefined ? containerPart.x : refPart.x;
            }

            declare function render(a: unknown, b: unknown): {ok: true};
            class Cache {
              render(a: unknown) {
                return [a];
              }

              update() {
                const result = render(1, 2);
                const ok: true = result.ok;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesMappedStringIndexKeyOfAndAnyArrayAssignability()
    {
        const string source = """
            type Ordinary = {[x: string]: number};
            type Recorded = Record<string, number>;
            type Mapped = {[K in string]: number};
            type Homomorphic = {[K in keyof Ordinary]: number};

            declare const okOrdinary: keyof Ordinary;
            declare const okRecorded: keyof Recorded;
            declare const okMapped: keyof Mapped;
            declare const okHomomorphic: keyof Homomorphic;

            const ordinary: string | number = okOrdinary;
            const recorded: string = okRecorded;
            const mapped: string = okMapped;
            const homomorphic: string | number = okHomomorphic;

            const badRecorded: number = okRecorded;
            const badHomomorphic: string = okHomomorphic;

            declare const anyArray: any[];
            declare const unknownArray: unknown[];
            declare const numberArray: number[];
            const recordAny: Record<string, any> = anyArray;
            const stringAny: {[x: string]: any} = unknownArray;
            const recordUnknown: Record<string, unknown> = unknownArray;
            const ordinaryNumber: {[x: string]: number} = numberArray;
            const numericAny: {[x: number]: any} = numberArray;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal(2322, diagnostic.Code);
                Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
            },
            diagnostic =>
            {
                Assert.Equal(2322, diagnostic.Code);
                Assert.StartsWith("Type 'string | number' is not assignable to type 'string'.", diagnostic.Message);
            },
            diagnostic =>
            {
                Assert.Equal(2322, diagnostic.Code);
                Assert.Equal(
                    "Type 'unknown[]' is not assignable to type 'Record<string, unknown>'.",
                    diagnostic.Message);
            },
            diagnostic =>
            {
                Assert.Equal(2322, diagnostic.Code);
                Assert.Equal(
                    "Type 'number[]' is not assignable to type '{ [x: string]: number; }'.",
                    diagnostic.Message);
            });
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true, sortByFile: false);
}
