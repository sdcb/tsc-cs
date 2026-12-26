using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class AuditWave4RegressionTests
{
    [Fact]
    public void PolymorphicThisInterfaceExpansionDoesNotEmitFalseTs2526()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            interface Base {
              clone(): this;
              check(value: Out<this>): this;
            }
            type Out<T> = T extends { _zod: { output: any } }
              ? Required<T["_zod"]>["output"]
              : unknown;
            """));
    }

    [Fact]
    public void ClassBodyDiagnosticsMatchOracleForRestAbstractAndOverwrite()
    {
        var rest = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "class C { constructor(public ...args: any[]) {} }"));
        Assert.Equal((1, 23, 1317), (rest.Line, rest.Column, rest.Code));

        var abstractMember = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "abstract class A { abstract m(): void; } class B extends A {}"));
        Assert.Equal((1, 48, 2515), (abstractMember.Line, abstractMember.Column, abstractMember.Code));

        var overwrite = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "class B { x = 1; } class C extends B { x!: number; }",
            target: "es2022"));
        Assert.Equal((1, 40, 2612), (overwrite.Line, overwrite.Column, overwrite.Code));
    }

    [Fact]
    public void ConstructorThisReadsRespectInferredOptionalAndWrappedReceivers()
    {
        var inferred = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "class C { x; constructor(){ this?.x; this.x=1; } }"));
        Assert.Equal(2565, inferred.Code);
        Assert.Contains("Property 'x' is used before being assigned.", inferred.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "class C { x: number; constructor(){ (this).x; this!.x; this.x=1; } }"));
        var plain = TestCompiler.CompileDiagnosticsWithPositions(
            "class C { x: number; constructor(){ this.x; this.x=1; } }");
        Assert.DoesNotContain(plain, static diagnostic => diagnostic.Code != 2565);
    }

    [Fact]
    public void ClassFlowFixesCoverSwitchTypeofLabelsAndBaseConstructorArity()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(x: unknown): number {
              switch (typeof x) {
                case "undefined": return 1;
                case "object": return 1;
                case "boolean": return 1;
                case "number": return 1;
                case "bigint": return 1;
                case "string": return 1;
                case "symbol": return 1;
                case "function": return 1;
              }
            }
            """));

        var labels = TestCompiler.CompileDiagnosticsWithPositions(
            "class C { x: number; constructor(v: boolean){ label: { if (v) break label; this.x=1; } } }");
        Assert.Equal([2564], labels.Select(static diagnostic => diagnostic.Code).ToArray());

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("class D extends Array {}"));
        var tooMany = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "class D extends Array<number, string> {}"));
        Assert.Equal(2508, tooMany.Code);
        var constructorVariance = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const Base: new <T>() => { x: T }; class D extends Base {}"));
        Assert.Equal(2508, constructorVariance.Code);
    }

    [Fact]
    public void CheckerExpressionFixesCoverAsConstThisTypeAccessorsAndNullishness()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const a: number[] = [1, 2] as const;
            const b: [number, string] = [1, "x"] as const;
            function g(x: number[]) {}
            g([1] as const);
            function f(): number[] { return [1] as const; }
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            interface State { secret: string; }
            const obj: { a: number; getA(): number } & ThisType<State> = {
              a: 1,
              getA() { return this.secret.length; }
            };
            """));

        var accessor = TestCompiler.CompileDiagnosticsWithPositions("""
            const o = {
              get x(): number { const s: string = 1; return "bad"; },
              set x(v: number) { const s: string = v; return 1; }
            };
            """);
        Assert.Equal([2322, 2322, 2322, 2408], accessor.Select(static d => d.Code).ToArray());

        var nullish = TestCompiler.CompileDiagnosticsWithPositions(
            "declare function foo<T>(): number; const x = foo<number> ?? 1;");
        Assert.Empty(nullish);
        var mixed = TestCompiler.CompileDiagnosticsWithPositions("declare const a:any,b:any,c:any,d:any; a ?? b || c ?? d;");
        Assert.Equal([5076, 5076], mixed.Select(static d => d.Code).ToArray());
    }

    [Fact]
    public void CheckerExpressionFixesCoverObjectRestWithAndUsingGrammar()
    {
        var spreads = TestCompiler.CompileDiagnosticsWithPositions("const a = { ...1 }; const b = { [true]: 1 };");
        Assert.Equal([2698, 2464], spreads.Select(static d => d.Code).ToArray());

        var withModule = TestCompiler.CompileDiagnosticsWithPositions("""
            export {};
            const o = { x: 1 };
            with (o) { x; }
            """);
        Assert.Equal([1101, 2410], withModule.Select(static d => d.Code).ToArray());

        var forOf = TestCompiler.CompileDiagnosticsWithPositions("""
            export {};
            for (const x of {}) {}
            for (const x of null) {}
            declare const maybe: number[] | null;
            for (const x of maybe) {}
            """);
        Assert.Equal([2488, 18050, 18047], forOf.Select(static d => d.Code).ToArray());

        var missing = TestCompiler.CompileDiagnosticsWithPositions("""
            const { missing }: { a: number } = { a: 1 };
            const { ...r1 } = 1;
            """);
        Assert.Equal([2339, 2700], missing.Select(static d => d.Code).ToArray());
    }

    [Fact]
    public void CheckerExpressionFixesCoverComputedKeysAndParameterRules()
    {
        var duplicateParameters = TestCompiler.CompileDiagnosticsWithPositions("""
            function f(a: number, a: number) { return a; }
            const g = (b: number, b: number) => b;
            """);
        Assert.Equal([2300, 2300, 2300, 2300], duplicateParameters.Select(static d => d.Code).ToArray());

        var thisParameters = TestCompiler.CompileDiagnosticsWithPositions("""
            function f(a: number, this: void) {}
            class C { constructor(this: C) {} }
            const g = (this: void) => 1;
            """);
        Assert.Equal([2680, 2681, 2730], thisParameters.Select(static d => d.Code).ToArray());

        var initializerGrammar = TestCompiler.CompileDiagnosticsWithPositions("""
            const a: number;
            const { b };
            let { c };
            """);
        Assert.Equal([1155, 1182, 7031, 1182, 7031], initializerGrammar.Select(static d => d.Code).ToArray());
    }

    [Fact]
    public void BundledTypeAndInterfaceFixesCoverEnumsUnionsAndConstructorImplements()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            enum M { A = 0, B = "b", C = 3 }
            const m0: M = 0;
            const m3: M = 3;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const cond: boolean;
            const c = cond ? { x: 1 } : {};
            const v: number | undefined = c.x;
            """));

        var invalidUnion = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const cond: boolean;
            const c = cond ? { x: 1 } : { y: 2 };
            const n: number = c.x;
            """);
        Assert.Equal([2322], invalidUnion.Select(static d => d.Code).ToArray());

        var classTarget = TestCompiler.CompileDiagnosticsWithPositions(
            "class B { x = 1; } class C implements B {}");
        Assert.Equal([2720], classTarget.Select(static d => d.Code).ToArray());

        var intersectionTarget = TestCompiler.CompileDiagnosticsWithPositions("""
            interface A { x: number; }
            interface B { y: string; }
            type AB = A & B;
            class C implements AB { x = 1; }
            """);
        Assert.Equal([2420], intersectionTarget.Select(static d => d.Code).ToArray());
    }

    [Fact]
    public void NumericPropertyNamesCanonicalizeButStringSpellingsStayDistinct()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            type T = { 1e2: number };
            const ok: T = { 100: 1 };
            const bad: T = { "1e2": 1 };
            """);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2353, diagnostic.Code);
        Assert.Contains("'\"1e2\"' does not exist in type 'T'", diagnostic.Message);
    }

    [Fact]
    public void ObjectLiteralUnionWideningClearsOriginAndAddsSiblingProperties()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            interface A { foo: string; }
            declare const a: A;
            declare const choose: boolean;
            let letA = { label: "a" };
            let letB = { label: "b", param: "p" };
            [letA, letB].map(v => v.param ? v.param : v.label);
            const c = choose ? { x: 1 } : {};
            const ok: number | undefined = c.x;
            let widened = choose ? { x: 1 } : {};
            const n: number = widened.x;
            const mixed = choose ? { x: 1 } : a;
            const bad = mixed.foo;
            """);

        Assert.Equal([2339, 2339, 2322, 2339], diagnostics.Select(static d => d.Code).ToArray());
    }

    [Fact]
    public void AmbientModuleExportAssignmentsAndDeclarationsArePreserved()
    {
        Assert.Equal(
            "declare module \"pkg\" {\n" +
            "    namespace N {\n" +
            "        interface I {\n" +
            "            x: number;\n" +
            "        }\n" +
            "    }\n" +
            "    export = N;\n" +
            "}\n",
            EmitDeclaration("""
                declare module "pkg" {
                  namespace N { interface I { x: number } }
                  export = N;
                }
                """));

        Assert.Equal(
            "declare module \"*.css\" {\n" +
            "    const content: string;\n" +
            "    export default content;\n" +
            "}\n",
            EmitDeclaration("""
                declare module "*.css" {
                  const content: string;
                  export default content;
                }
                """));

        Assert.Equal(
            "declare module \"pkg\" {\n" +
            "    export { Foo } from \"other\";\n" +
            "    export * as NS from \"other\";\n" +
            "}\n",
            EmitDeclaration("""
                declare module "pkg" {
                  export { Foo } from "other";
                  export * as NS from "other";
                }
                """));
    }

    [Fact]
    public void DeclarationInferenceMatchesOracleForComputedNullableCallableOverloadAndBigInt()
    {
        Assert.Equal(
            "export declare const a: {\n" +
            "    [x: string]: number;\n" +
            "};\n" +
            "export declare const b: {\n" +
            "    [x: number]: number;\n" +
            "};\n" +
            "export declare const c: {\n" +
            "    [x: string]: string | number;\n" +
            "    x: number;\n" +
            "};\n",
            EmitDeclaration("""
                export const a = { ["a" + "b"]: 1 };
                export const b = { [1 + 1]: 2 };
                export const c = { x: 1, ["a" + "b"]: "s" };
                """));

        Assert.Equal(
            "export declare const a: number | undefined;\n" +
            "export declare const b: number | undefined;\n" +
            "export declare const c: number;\n",
            EmitDeclaration("""
                declare const o: { p?: number } | undefined;
                export const a = o?.p;
                declare const f: ((x: string) => number) | undefined;
                export const b = f?.(1);
                export const c = o?.p ?? 0;
                """));

        Assert.Equal(
            "export interface F {\n" +
            "    (x: string): number;\n" +
            "}\n" +
            "export declare const called: number;\n" +
            "export declare const overloaded: string;\n" +
            "export declare const first: number;\n",
            EmitDeclaration("""
                export interface F { (x: string): number; }
                declare const f: F;
                export const called = f("x");
                declare const o: { m(x: string): number; m(x: number): string; };
                export const overloaded = o.m(1);
                export const first = o.m("x");
                """));

        Assert.Equal(
            "export declare function add(a: bigint, b: bigint): bigint;\n" +
            "export declare function neg(a: bigint): bigint;\n" +
            "export declare function inc(a: bigint): bigint;\n",
            EmitDeclaration("""
                export function add(a: bigint, b: bigint) { return a + b; }
                export function neg(a: bigint) { return -a; }
                export function inc(a: bigint) { return a++; }
                """));
    }

    [Fact]
    public void DefaultedDestructuredParametersInferDeclaredAndLocalTypes()
    {
        const string source = """
            export function f({ a = "x", b = 1 } = {}) {
              return { a, b };
            }
            export function g([a = 1] = []) { return a; }
            export function h({ a = "x" }: { a?: string } = {}) { return a; }
            """;
        Assert.Empty(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(
            "export declare function f({ a, b }?: {\n" +
            "    a?: string | undefined;\n" +
            "    b?: number | undefined;\n" +
            "}): {\n" +
            "    a: string;\n" +
            "    b: number;\n" +
            "};\n" +
            "export declare function g([a]?: [(number | undefined)?]): number;\n" +
            "export declare function h({ a }?: {\n" +
            "    a?: string;\n" +
            "}): string;\n",
            EmitDeclaration(source));
    }

    [Fact]
    public void TypeofAndEmptyTupleIndexingUsePinnedResultTypes()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare const x: unknown;
            const t: "bigint" | "boolean" | "function" | "number" | "object" | "string" | "symbol" | "undefined" = typeof x;
            """));
        var comparison = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const x: unknown;
            if (typeof x === "array") {}
            """));
        Assert.Equal(2367, comparison.Code);
        Assert.Contains("have no overlap", comparison.Message, StringComparison.Ordinal);
        Assert.Contains("'\"bigint\" | \"boolean\" | \"function\" | \"number\" | \"object\" | \"string\" | \"symbol\" | \"undefined\"'", comparison.Message, StringComparison.Ordinal);

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare const t: [];
            declare const i: number;
            const x = t[i];
            const n: never = x;
            """));
        Assert.Equal(
            "export declare const e: never[];\n",
            EmitDeclaration("export const e = [];"));
    }

    [Fact]
    public void CheckerControlFindingsCoverEnumsDecoratorsSuperAndThisParameters()
    {
        Assert.Equal(
            [2304, 2474],
            TestCompiler.CompileDiagnosticsWithPositions("const enum E { A = missing }")
                .Select(static diagnostic => diagnostic.Code).ToArray());

        Assert.Equal(
            [1101, 2410],
            TestCompiler.CompileDiagnosticsWithPositions("with ({}) {}")
                .Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            [1101, 1300, 2410],
            TestCompiler.CompileDiagnosticsWithPositions("class C { static { with ({}) {} } }")
                .Select(static diagnostic => diagnostic.Code).ToArray());

        Assert.Equal(
            [2680, 2681],
            TestCompiler.CompileDiagnosticsWithPositions("class C { constructor(a: number, this: C) {} }")
                .Select(static diagnostic => diagnostic.Code).ToArray());

        Assert.Equal(
            [1206],
            TestCompiler.CompileDiagnosticsWithPositions("""
                declare function d1(...args: any[]): void;
                class C { m(@d1 @d1 x: number) {} }
                """)
                .Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type Dec = ((target: any) => void) & { tag: string };
            declare const d: Dec;
            @d
            class C {}
            """, experimentalDecorators: true));

        Assert.Equal(
            [17009],
            TestCompiler.CompileDiagnosticsWithPositions("""
                class Base { value = 1; }
                class Derived extends Base {
                  constructor() {
                    try { throw {}; } catch ({ x = this.value }: any) { super(); }
                  }
                }
                """)
                .Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            [2339],
            TestCompiler.CompileDiagnosticsWithPositions("""
                class Base { value = 1; }
                class Derived extends Base {
                  constructor() {
                    try { throw {}; } catch ({ x }) { super(); }
                  }
                }
                """)
                .Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void TopLevelInitializersObserveFinalInferredFunctionReturns()
    {
        const string switchTrue = """
            function f(x: "a" | "b") {
              switch (true) {
                case x === "a": return 1;
                case x === "b": return 2;
              }
            }
            const n: number = f("a");
            """;
        var switchDiagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(switchTrue));
        Assert.Equal((7, 7, 2322), (switchDiagnostic.Line, switchDiagnostic.Column, switchDiagnostic.Code));
        Assert.Equal(
            "Type 'number | undefined' is not assignable to type 'number'.\n" +
            "  Type 'undefined' is not assignable to type 'number'.",
            switchDiagnostic.Message);

        const string forward = """
            const n: number = f("a");
            function f(x: "a" | "b") {
              switch (true) {
                case x === "a": return 1;
                case x === "b": return 2;
              }
            }
            """;
        var forwardDiagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(forward));
        Assert.Equal((1, 7, 2322), (forwardDiagnostic.Line, forwardDiagnostic.Column, forwardDiagnostic.Code));
        Assert.Equal(switchDiagnostic.Message, forwardDiagnostic.Message);

        const string literalUnion = """
            function f(x: boolean) { if (x) return 1; return 2; }
            const c = f(true);
            const e: 1 = c;
            """;
        var unionDiagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(literalUnion));
        Assert.Equal((3, 7, 2322), (unionDiagnostic.Line, unionDiagnostic.Column, unionDiagnostic.Code));
        Assert.Equal(
            "Type '1 | 2' is not assignable to type '1'.\n  Type '2' is not assignable to type '1'.",
            unionDiagnostic.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(x: boolean) { if (x) return 1; return 2; }
            const a: number = f(true);
            const b: 1 | 2 = f(true);
            """));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(x: "a" | "b") { switch (x) { case "a": return 1; case "b": return 2; } }
            const n: number = f("a");
            function g() { while (true) { return 1; } }
            const m: number = g();
            """));

        var partial = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const b: boolean;
            function f() { if (b) return 1; }
            const x: number = f();
            const y = f();
            const z: number = y;
            """);
        Assert.Equal([(3, 7, 2322), (5, 7, 2322)],
            partial.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
    }

    [Fact]
    public void TopLevelInitializersUsePrecedingAssignmentFlow()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            let slot: number | undefined;
            slot = 7;
            const picked: number = slot;
            """));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const box: { value: string | undefined };
            box.value = "x";
            const picked: string = box.value;
            """));

        var negative = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            let slot: number | undefined;
            const picked: number = slot;
            """));
        Assert.Equal((2, 7, 2322), (negative.Line, negative.Column, negative.Code));
        Assert.Equal(
            "Type 'number | undefined' is not assignable to type 'number'.\n" +
            "  Type 'undefined' is not assignable to type 'number'.",
            negative.Message);
    }

    [Fact]
    public void FlowNarrowingWave4FollowUpsMatchPinnedOracle()
    {
        const string directPredicate = """
            interface MutableBox { value?: string; isReady(): this is MutableBox & { value: string }; }
            function read(box: MutableBox) {
              if (box.isReady()) { const text: string = box.value; return text; }
              return "";
            }
            """;
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(directPredicate));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(directPredicate.Replace("box.isReady()", "box?.isReady()")));

        foreach (var callee in new[] { "(box.isReady)()", "(box.isReady!)()", "box[\"isReady\"]()" })
        {
            var invalid = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
                interface MutableBox { value?: string; isReady(): this is MutableBox & { value: string }; }
                function read(box: MutableBox) {
                  if (__CALLEE__) { const text: string = box.value; return text; }
                  return "";
                }
                """.Replace("__CALLEE__", callee)));
            Assert.Equal(2322, invalid.Code);
            Assert.Contains("Type 'string | undefined' is not assignable to type 'string'.", invalid.Message, StringComparison.Ordinal);
        }

        var defaulted = TestCompiler.CompileDiagnosticsWithPositions("""
            type WithCount = { mode: "on"; count: number };
            type WithHint = { mode?: undefined; hint: string };
            function process(value: WithCount | WithHint) {
              const { mode = "on" } = value;
              if (mode === "on") return value.count;
              return value.hint.length;
            }
            """);
        Assert.Equal([(5, 35, 2339), (6, 16, 2339)],
            defaulted.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Property 'count' does not exist on type 'WithCount | WithHint'.\n" +
            "  Property 'count' does not exist on type 'WithHint'.",
            defaulted[0].Message);
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type WithCount = { mode: "on"; count: number };
            type WithHint = { mode?: undefined; hint: string };
            function process(value: WithCount | WithHint) {
              const { mode } = value;
              if (mode === "on") return value.count;
              return value.hint.length;
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function a(xs: string[]) { if (0 in xs) return xs.length; return 0; }
            function b(xs: readonly number[]) { if ("length" in xs) return xs.length; return 0; }
            function c(pair: [number, string]) { if (0 in pair) return pair.length; if (2 in pair) return 0; return 0; }
            """));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function upper(input: string | boolean) {
              if (typeof input === `string`) return input.toUpperCase();
              return "false";
            }
            function other(input: string | number) {
              switch (typeof input) {
                case `string`: return input.toUpperCase();
                case `number`: return input.toFixed();
              }
            }
            """));

        var enumError = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            enum Code { Red = "r", Blue = "b" }
            function bad(value: Code) {
              if (value === "r") {
                const blue: Code.Blue = value;
                return blue;
              }
              return Code.Red;
            }
            """));
        Assert.Equal((4, 11, 2322), (enumError.Line, enumError.Column, enumError.Code));
        Assert.Equal("Type 'Code.Red' is not assignable to type 'Code.Blue'.", enumError.Message);
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            enum Code { Red = "r", Blue = "b" }
            function ok(value: Code) {
              if (value !== "r") {
                const blue: Code.Blue = value;
                return blue;
              }
              return Code.Red;
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function rest(values: [boolean, ...string[]]) {
              for (const value of values) { const ok: boolean | string = value; }
            }
            function empty(values: []) {
              for (const value of values) { const ok: never = value; }
            }
            """));

        var escapedEmptyArray = TestCompiler.CompileDiagnosticsWithPositions("""
            function expose() {
              let items = [];
              return items;
            }
            """);
        Assert.Equal([(2, 7, 7034), (3, 10, 7005)],
            escapedEmptyArray.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Variable 'items' implicitly has type 'any[]' in some locations where its type cannot be determined.",
            escapedEmptyArray[0].Message);
        Assert.Equal("Variable 'items' implicitly has an 'any[]' type.", escapedEmptyArray[1].Message);

        var argumentEscape = TestCompiler.CompileDiagnosticsWithPositions("""
            declare function take(x: any[]): void;
            function expose() {
              let items = [];
              take(items);
            }
            """);
        Assert.Equal([(3, 7, 7034), (4, 8, 7005)],
            argumentEscape.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function a() { let items = []; return items.length; }
            function b() { let items = []; return () => items.push(1); }
            function c() { let items = []; items.push(1); return items; }
            function d() { let items: any[] = []; return items; }
            """));
    }

    [Fact]
    public void GlobalThisAndUnassignedDiscriminantsRespectLexicalScope()
    {
        var lexical = TestCompiler.CompileDiagnosticsWithPositions("""
            let setting: boolean | undefined = false;
            if (globalThis.setting) { globalThis.setting.valueOf(); }
            """);
        Assert.Equal([(2, 16, 2339), (2, 38, 2339)],
            lexical.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(lexical, static diagnostic =>
            Assert.Equal("Property 'setting' does not exist on type 'typeof globalThis'.", diagnostic.Message));

        Assert.Equal([2339], TestCompiler.CompileDiagnosticsWithPositions("class C {}\nglobalThis.C;")
            .Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal([2339], TestCompiler.CompileDiagnosticsWithPositions("enum E { A }\nglobalThis.E;")
            .Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            var setting: boolean = false;
            if (globalThis.setting) { globalThis.setting.valueOf(); }
            function fn() {}
            globalThis.fn();
            namespace NS { export const x = 1; }
            globalThis.NS.x;
            """));

        var missing = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("const x = globalThis.nope;"));
        Assert.Equal((1, 22, 7017), (missing.Line, missing.Column, missing.Code));
        Assert.Equal(
            "Element implicitly has an 'any' type because type 'typeof globalThis' has no index signature.",
            missing.Message);
        var moduleVar = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("export {};\nvar setting = 1;\nglobalThis.setting;"));
        Assert.Equal((3, 12, 7017), (moduleVar.Line, moduleVar.Column, moduleVar.Code));

        var guard = TestCompiler.CompileDiagnosticsWithPositions("""
            function inspect() {
              let item: { tag: "num"; count: number } | { tag: "txt"; body: string };
              if (item.tag === "num") {
                item.count.toFixed();
              }
            }
            """);
        Assert.Equal([(3, 7, 2454), (4, 5, 2454), (4, 10, 2339)],
            guard.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
    }

    [Fact]
    public void LegacyDecoratorTargetEligibilityAndComputedAccessorConflictsMatchOracle()
    {
        var overloadParameter = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function p(target: any, key: any, index: number): void;
            class C {
              m(@p x: number): void;
              m(x: number) {}
            }
            """, experimentalDecorators: true));
        Assert.Equal((3, 5, 1206), (overloadParameter.Line, overloadParameter.Column, overloadParameter.Code));

        var classExpressionProperty = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(x: number): void;
            const C = class { @dec x = 1; };
            """, experimentalDecorators: true));
        Assert.Equal((2, 19, 1206), (classExpressionProperty.Line, classExpressionProperty.Column, classExpressionProperty.Code));
        var classExpressionParameter = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function p(target: any, key: any, index: number): void;
            const C = class { m(@p x: number) {} };
            """, experimentalDecorators: true));
        Assert.Equal((2, 21, 1206), (classExpressionParameter.Line, classExpressionParameter.Column, classExpressionParameter.Code));

        Assert.Equal((2, 17, 1206), SingleCodeAndPosition("""
            declare function p(...a: any[]): void;
            interface I { m(@p x: number): void; }
            """, 1206, experimentalDecorators: true));
        Assert.Equal((2, 12, 1206), SingleCodeAndPosition("""
            declare function p(...a: any[]): void;
            function f(@p x: number) {}
            """, 1206, experimentalDecorators: true));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function p(...a: any[]): void;
            class C { m(@p x: number) {} }
            """, experimentalDecorators: true));
        Assert.Equal((2, 11, 1249), SingleCodeAndPosition("""
            declare function dec(...a: any[]): any;
            class C { @dec m(): void; m() {} }
            """, 1249, experimentalDecorators: true));
        Assert.Equal((2, 13, 1433), SingleCodeAndPosition("""
            declare function p(...a: any[]): void;
            class C { m(@p this: C) {} }
            """, 1433, experimentalDecorators: true));

        var computedConflict = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(target: any, key: any, desc?: any): any;
            const k = "x";
            class C {
              @dec get [k]() { return 1; }
              @dec set ["x"](v: number) {}
            }
            """, experimentalDecorators: true));
        Assert.Equal((5, 3, 1207), (computedConflict.Line, computedConflict.Column, computedConflict.Code));
        Assert.Equal((4, 3, 1207), SingleCodeAndPosition("""
            declare function dec(...a: any[]): any;
            class C {
              @dec get [1]() { return 1; }
              @dec set 1.0(v: number) {}
            }
            """, 1207, experimentalDecorators: true));
        Assert.Equal((4, 3, 1207), SingleCodeAndPosition("""
            declare function dec(...a: any[]): any;
            class C {
              @dec get "1"() { return 1; }
              @dec set [1](v: number) {}
            }
            """, 1207, experimentalDecorators: true));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function dec(...a: any[]): any;
            const a = "x"; const b = "y";
            class C {
              @dec static get [a]() { return 1; }
              @dec set [b](v: number) {}
            }
            """, experimentalDecorators: true));
    }

    [Fact]
    public void MappedTypeKeyUnionsAndCollisionsAggregateProperties()
    {
        var unionError = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            type A = { [K in 'a' as K | 'b']: K };
            const bad: A = { a: 'b', b: 'a' };
            """));
        Assert.Equal((2, 18, 2322), (unionError.Line, unionError.Column, unionError.Code));
        Assert.Equal("Type '\"b\"' is not assignable to type '\"a\"'.", unionError.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type A = { [K in 'a' as K | 'b']: K };
            declare const a: A;
            const expected: { a: 'a'; b: 'a' } = a;
            type C = { [K in 'a' as K extends 'a' ? K | 'b' : never]: K };
            declare const c: C;
            const cExpected: { a: 'a'; b: 'a' } = c;
            type H<T> = { [K in keyof T as K | 'x']: K };
            declare const h: H<{ a: 1 }>;
            const hExpected: { a: 'a'; x: 'a' } = h;
            type M<T> = { [K in keyof T as 'same']: T[K] };
            declare const m: M<{ b: 2; a: 1 }>;
            const ok1: { same: 1 | 2 } = m;
            const ok2: { same: 1 | 2 } = m;
            type I = M<{ a: 1 } & { b: 2 }>;
            const i1: I = { same: 1 };
            const i2: I = { same: 2 };
            """));

        var collisionRead = TestCompiler.CompileDiagnosticsWithPositions("""
            type M<T> = { [K in keyof T as 'same']: T[K] };
            type A = M<{ b: 2; a: 1 }>;
            declare const a: A;
            const x: 1 = a.same;
            const y: 2 = a.same;
            """);
        Assert.Equal([(4, 7, 2322), (5, 7, 2322)],
            collisionRead.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Type '1 | 2' is not assignable to type '1'.\n  Type '2' is not assignable to type '1'.",
            collisionRead[0].Message);
        Assert.Equal(
            "Type '1 | 2' is not assignable to type '2'.\n  Type '1' is not assignable to type '2'.",
            collisionRead[1].Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type M = { [K in 'a' | 'b' as 'x']: K };
            const ok1: M = { x: 'a' };
            const ok2: M = { x: 'b' };
            type O<T> = { [K in keyof T as 'x']: T[K] };
            const ok3: O<{ a?: 1; b: 2 }> = { x: 1 };
            type N<T> = { [K in keyof T as never]: T[K] };
            const ok4: N<{ a: 1 }> = {};
            type D<T> = { [K in keyof T]: T[K] };
            const ok5: D<{ a: 1; b: 2 }> = { a: 1, b: 2 };
            """));
    }

    [Fact]
    public void RelationWave4OptionalIndexesComputedKeysAndDepthBoundary()
    {
        var optionalNumeric = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const src: { 0?: number };
            const bad: { [n: number]: number } = src;
            """));
        Assert.Equal((2, 7, 2322), (optionalNumeric.Line, optionalNumeric.Column, optionalNumeric.Code));
        Assert.Equal(
            "Type '{ 0?: number | undefined; }' is not assignable to type '{ [n: number]: number; }'.\n" +
            "  Property '0' is incompatible with index signature.\n" +
            "    Type 'number | undefined' is not assignable to type 'number'.\n" +
            "      Type 'undefined' is not assignable to type 'number'.",
            optionalNumeric.Message);

        var requiredMismatch = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const src: { 0: string };
            const bad: { [n: number]: number } = src;
            """));
        Assert.Equal(
            "Type '{ 0: string; }' is not assignable to type '{ [n: number]: number; }'.\n" +
            "  Property '0' is incompatible with index signature.\n" +
            "    Type 'string' is not assignable to type 'number'.",
            requiredMismatch.Message);
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const src: { 0?: number };
            const bad: { [n: number]: number } = src;
            """, exactOptionalPropertyTypes: true));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const a: { 0: number };
            const ok1: { [n: number]: number } = a;
            declare const b: { 0?: number };
            const ok2: { [n: number]: number | undefined } = b;
            declare const c: { a?: number };
            const ok3: { [k: string]: number } = c;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type A = { [n: number]: () => string };
            interface I { [n: number]: () => string }
            const a: A = { [0]: () => 'x' };
            const i: I = { [1]: () => 'x' };
            const k = 0;
            const b: A = { [k]: () => 'x' };
            const c: A = { [1 - 1]: () => 'x' };
            const d: A = { 0: () => 'x' };
            """));

        for (var depth = 99; depth <= 101; depth++)
        {
            var objectSource = CreateNestedObjectRelationSource(depth);
            var objectDiagnostics = CompileDiagnosticsWithLargeStack(objectSource);
            Assert.Equal(depth <= 100 ? 1 : 0, objectDiagnostics.Length);
            if (objectDiagnostics.Length == 1)
            {
                Assert.Equal(2322, objectDiagnostics[0].Code);
            }

            var brackets = string.Concat(Enumerable.Repeat("[]", depth));
            var arraySource = $"type T = string{brackets};\ntype U = number{brackets};\ndeclare const t: T;\nconst bad: U = t;";
            Assert.Equal(depth <= 100 ? 1 : 0, CompileDiagnosticsWithLargeStack(arraySource).Length);
        }
    }

    [Fact]
    public void DeclarationOptionalChainsStripNullishnessAndInferMethodReturns()
    {
        Assert.Equal(
            "export declare const a: number;\n",
            EmitDeclaration("""
                declare const o: { nested: { p: number | null } } | undefined;
                export const a = o?.nested.p ?? 0;
                """));
        Assert.Equal(
            "export declare const a: string | number;\n",
            EmitDeclaration("""
                declare const o: { nested: { p: number | null } } | undefined;
                export const a = o?.nested["p"] ?? "x";
                """));
        Assert.Equal(
            "export declare const a: number;\n",
            EmitDeclaration("""
                declare const o: { p: number | null } | undefined;
                export const a = o?.p ?? 0;
                """));
        Assert.Equal(
            "export declare const a: string | number;\n",
            EmitDeclaration("""
                declare const o: { p: number | null } | undefined;
                export const a = o?.p ?? "x";
                """));
        Assert.Equal(
            "export declare const x: string | undefined;\n",
            EmitDeclaration("""
                declare const a: number[] | undefined;
                export const x = a?.[0].toFixed();
                """));
        Assert.Equal(
            "export declare const x: string | undefined;\n",
            EmitDeclaration("""
                declare const t: [number, string] | undefined;
                export const x = t?.[0].toFixed(2);
                """));
        Assert.Equal(
            "export declare const x: string | undefined;\n",
            EmitDeclaration("""
                declare const a: (string | undefined)[] | undefined;
                export const x = a?.[0]?.toUpperCase();
                """));
        Assert.Equal(
            "export declare const x: number | boolean | undefined;\n",
            EmitDeclaration("""
                declare const t: [number, string] | [boolean, Date] | undefined;
                export const x = t?.[0];
                """));
    }

    [Fact]
    public void EnumAdditionAndMixedBigIntDiagnosticsMatchOracle()
    {
        var declaration = EmitDeclaration("""
            export enum E { A = 1, B = 2 }
            export function eadd(a: E, b: E) { return a + b; }
            export const s = E.A + E.B;
            export enum S { X = "x", Y = "y" }
            export function sadd(a: S, b: S) { return a + b; }
            export const enum CE { A = 1, B = 2 }
            export function ceadd(a: CE, b: CE) { return a + b; }
            """);
        Assert.Contains("export declare function eadd(a: E, b: E): number;", declaration, StringComparison.Ordinal);
        Assert.Contains("export declare const s: number;", declaration, StringComparison.Ordinal);
        Assert.Contains("export declare function sadd(a: S, b: S): string;", declaration, StringComparison.Ordinal);
        Assert.Contains("export declare const enum CE", declaration, StringComparison.Ordinal);
        Assert.Contains("export declare function ceadd(a: CE, b: CE): number;", declaration, StringComparison.Ordinal);

        var mixedPlus = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const a: bigint;
            declare const b: number;
            a + b;
            """));
        Assert.Equal((3, 1, 2365), (mixedPlus.Line, mixedPlus.Column, mixedPlus.Code));
        Assert.Equal("Operator '+' cannot be applied to types 'bigint' and 'number'.", mixedPlus.Message);

        var unary = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const a: bigint;
            const x = +a;
            const y = +1n;
            """);
        Assert.Equal([(2, 12, 2736), (3, 12, 2736)],
            unary.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(unary, static diagnostic =>
            Assert.Equal("Operator '+' cannot be applied to type 'bigint'.", diagnostic.Message));

        var shift = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const a: bigint;
            declare const b: bigint;
            a >>> b;
            """));
        Assert.Equal((3, 1, 2365), (shift.Line, shift.Column, shift.Code));
        Assert.Equal("Operator '>>>' cannot be applied to types 'bigint' and 'bigint'.", shift.Message);

        var compound = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            let x = 1n;
            x += 1;
            """));
        Assert.Equal((2, 1, 2365), (compound.Line, compound.Column, compound.Code));
        Assert.Equal("Operator '+=' cannot be applied to types 'bigint' and '1'.", compound.Message);
    }

    [Fact]
    public void FlowInferenceResidualFixesMatchOracle()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            interface MutableBox { value?: string; isReady(): this is MutableBox & { value: string }; }
            function read(box: MutableBox | undefined) {
              if (box?.isReady()) { return box.value.length; }
              return 0;
            }
            function early(box: MutableBox | undefined) {
              if (!box?.isReady()) return 0;
              return box.value.length;
            }
            """));

        const string guarded = """
            interface GuardedBox { value?: string; confirm(): asserts this is GuardedBox & { value: string }; }
            function f(box: GuardedBox) {
              __CALL__;
              const s: string = box.value;
            }
            """;
        foreach (var call in new[] { "box.confirm()", "(box).confirm()", "(box.confirm)()", "box.confirm?.()", "box?.confirm()" })
        {
            Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(guarded.Replace("__CALL__", call)));
        }

        foreach (var call in new[] { "(box.confirm!)()", "box[\"confirm\"]()" })
        {
            var invalid = TestCompiler.CompileDiagnosticsWithPositions(guarded.Replace("__CALL__", call));
            Assert.Equal([2776, 2322], invalid.Select(static diagnostic => diagnostic.Code).ToArray());
        }

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            enum Alias { First = "same", Second = "same" }
            const second: Alias.Second = Alias.First;
            const first: Alias.First = Alias.Second;
            function flow(value: Alias) {
              if (value === "same") { const s: Alias.Second = value; }
            }
            enum Code { Red = "r", Copy = Code.Red, Blue = "b" }
            function computed(value: Code) {
              if (value === "r") { const copy: Code.Copy = value; }
            }
            """));

        var inGuard = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function inspect() {
              let item: { a: number } | { b: string };
              if ("a" in item) {
                item.a.toFixed();
              }
            }
            """));
        Assert.Equal((3, 14, 2454), (inGuard.Line, inGuard.Column, inGuard.Code));

        const string supply = """
            function supply(b: boolean) { if (b) return 5; }
            """;
        Assert.Equal(2322, Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const x: { count: number } = { count: supply(true) };\n" + supply)).Code);
        Assert.Equal(2322, Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const x: number[] = [supply(true)];\n" + supply)).Code);
        Assert.Equal(2532, Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const x = supply(true) + 1;\n" + supply)).Code);
        Assert.Equal(2322, Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const f = () => { const x: number = supply(true); };\n" + supply)).Code);

        var argument = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function take(x: number): void;
            take(supply(true));
            function supply(b: boolean) { if (b) return 5; }
            """));
        Assert.Equal((2, 6, 2345), (argument.Line, argument.Column, argument.Code));
        Assert.Equal(
            "Argument of type 'number | undefined' is not assignable to parameter of type 'number'.\n" +
            "  Type 'undefined' is not assignable to type 'number'.",
            argument.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileDiagnosticsWithLargeStack(string source)
    {
        (int Line, int Column, int Code, string Message)[] result = [];
        Exception? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = TestCompiler.CompileDiagnosticsWithPositions(source);
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            },
            64 * 1024 * 1024);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw failure;
        }

        return result;
    }

    private static string CreateNestedObjectRelationSource(int depth)
    {
        var lines = new List<string> { "type W0 = string;", "type V0 = number;" };
        for (var i = 1; i <= depth; i++)
        {
            lines.Add($"type W{i} = {{ x: W{i - 1} }};");
            lines.Add($"type V{i} = {{ x: V{i - 1} }};");
        }

        lines.Add($"declare const w: W{depth};");
        lines.Add($"const bad: V{depth} = w;");
        return string.Join('\n', lines);
    }

    private static (int Line, int Column, int Code) SingleCodeAndPosition(
        string source,
        int code,
        bool experimentalDecorators)
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            source,
            experimentalDecorators: experimentalDecorators));
        Assert.Equal(code, diagnostic.Code);
        return (diagnostic.Line, diagnostic.Column, diagnostic.Code);
    }

    private static string EmitDeclaration(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new DeclarationEmitter().Emit(file);
    }
}
