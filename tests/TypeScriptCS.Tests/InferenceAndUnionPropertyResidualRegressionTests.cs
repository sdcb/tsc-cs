using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class InferenceAndUnionPropertyResidualRegressionTests
{
    [Fact]
    public void UnionApparentMutableArrayPropertyDoesNotReduceUnrelatedArraySubtypes()
    {
        const string source = """
            interface Left { x: "a"[]; }
            interface Right { x: string[]; }
            declare const value: Left | Right;
            value.x.push("b");
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("'\"a\"'", diagnostic.Message);

        const string reversed = """
            interface Left { x: string[]; }
            interface Right { x: "a"[]; }
            declare const value: Left | Right;
            value.x.push("b");
            """;

        Assert.Equal(2345, Assert.Single(TestCompiler.CompileDiagnostics(reversed)).Code);

        const string threeMember = """
            interface A { x: "a"[]; }
            interface B { x: string[]; }
            interface C { x: number[]; }
            declare const value: A | B | C;
            value.x.push("b");
            """;

        var threeMemberDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(threeMember));
        Assert.Equal(2345, threeMemberDiagnostic.Code);
        Assert.Contains("'never'", threeMemberDiagnostic.Message);

        const string threeMemberCollapse = """
            interface A { x: "a"[]; }
            interface B { x: "b"[]; }
            interface C { x: string[]; }
            declare const value: A | B | C;
            value.x.push("c");
            """;

        var collapseDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(threeMemberCollapse));
        Assert.Equal(2345, collapseDiagnostic.Code);
        Assert.Contains("'never'", collapseDiagnostic.Message);

        const string literalReduction = """
            interface Left { x: "a"; }
            interface Right { x: string; }
            declare const value: Left | Right;
            const probe: number = value.x;
            """;

        var literalDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(literalReduction));
        Assert.Equal(2322, literalDiagnostic.Code);
        Assert.Contains("Type 'string' is not assignable to type 'number'.", literalDiagnostic.Message);
        Assert.DoesNotContain("\"a\"", literalDiagnostic.Message);

        const string conditionalReductionControl = """
            declare const flag: boolean;
            declare const narrow: "a"[];
            declare const wide: string[];
            const conditional = flag ? narrow : wide;
            conditional.push("b");
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(conditionalReductionControl));

        const string wideningControl = """
            interface Left { x: "a"[]; }
            interface Right { x: string[]; }
            declare const value: Left | Right;
            const widened: string[] = value.x;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(wideningControl));
    }

    [Fact]
    public void IntersectionArgumentUsesWholeApparentPropertyForStructuralInference()
    {
        const string source = """
            namespace B { export interface Box<T> { value: T; } }
            declare function unwrap<T>(box: B.Box<T>): T;
            declare const mixed: B.Box<string> & { value: number };
            const exact: never = unwrap(mixed);
            const n: number = unwrap(mixed);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));

        const string reversed = """
            namespace B { export interface Box<T> { value: T; } }
            declare function unwrap<T>(box: B.Box<T>): T;
            declare const mixed: { value: number } & B.Box<string>;
            const exact: never = unwrap(mixed);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(reversed));

        const string sameMember = """
            interface Box<T> { value: T; }
            declare function unwrap<T>(box: Box<T>): T;
            declare const mixed: Box<string> & Box<number>;
            const exact: never = unwrap(mixed);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(sameMember));

        const string homogeneousControl = """
            namespace B { export interface Box<T> { value: T; } }
            declare function unwrap<T>(box: B.Box<T>): T;
            declare const mixed: B.Box<number> & { value: number };
            const n: number = unwrap(mixed);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(homogeneousControl));

    }

    [Fact]
    public void IntersectionArrayArgumentIntersectsApparentIndexValue()
    {
        const string source = """
            interface Like<T> { readonly [n: number]: T; }
            declare function first<T>(x: Like<T>): T;
            declare const value: number[] & string[];
            const exact: never = first(value);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void CallbackInferenceProjectsSourceRestArrayToTargetParameterPositions()
    {
        const string source = """
            declare function call<T>(cb: (a: T, b: T) => void): T;
            declare const restFn: (...args: number[]) => void;
            const r: number = call(restFn);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));

        const string onePosition = """
            declare function call<T>(cb: (a: T) => void): T;
            declare const restFn: (...args: number[]) => void;
            const r: number = call(restFn);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(onePosition));

        const string fixedPrefix = """
            declare function call<T>(cb: (head: number, a: T, b: T) => void): T;
            declare const restFn: (...args: number[]) => void;
            const r: number = call(restFn);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(fixedPrefix));

        const string fixedPrefixNoContext = """
            declare function call<T>(cb: (prefix: string, value: T) => void): T;
            declare const restFn: (...args: (string | number)[]) => void;
            const selected = call(restFn);
            const checked: string | number = selected;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(fixedPrefixNoContext));

        const string tupleRest = """
            declare function call<T>(cb: (a: T, b: T) => void): T;
            declare const restFn: (...args: [number, ...number[]]) => void;
            const r: number = call(restFn);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(tupleRest));

        const string targetRest = """
            declare function call<T>(cb: (...args: T[]) => void): T;
            declare const restFn: (...args: number[]) => void;
            const r: number = call(restFn);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(targetRest));

        const string targetPrefixRest = """
            declare function call<T>(cb: (head: number, ...args: T[]) => void): T;
            declare const restFn: (...args: number[]) => void;
            const r: number = call(restFn);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(targetPrefixRest));

        const string targetPrefixRestNoContext = """
            declare function call<T>(cb: (prefix: string, ...args: T[]) => void): T;
            declare const restFn: (...args: (string | number)[]) => void;
            const selected = call(restFn);
            const checked: string | number = selected;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(targetPrefixRestNoContext));

        const string targetTupleRest = """
            declare function call<T>(cb: (...args: [number, ...T[]]) => void): T;
            declare const restFn: (...args: number[]) => void;
            const r: number = call(restFn);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(targetTupleRest));

        const string fixedSourceControl = """
            declare function call<T>(cb: (a: T, b: T) => void): T;
            declare const fixed: (a: number, b: number) => void;
            const r: number = call(fixed);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(fixedSourceControl));

        const string optionalTarget = """
            declare function call<T>(cb: (a: T, b?: T) => void): T;
            declare const restFn: (...args: number[]) => void;
            const r: number = call(restFn);
            """;

        var optionalDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(optionalTarget));
        Assert.Equal(2345, optionalDiagnostic.Code);
        Assert.Equal(
            """
            Argument of type '(...args: number[]) => void' is not assignable to parameter of type '(a: number, b?: number | undefined) => void'.
              Types of parameters 'args' and 'b' are incompatible.
                Type 'number | undefined' is not assignable to type 'number'.
                  Type 'undefined' is not assignable to type 'number'.
            """,
            optionalDiagnostic.Message);
    }

    [Fact]
    public void OptionalCallbackTargetAppliesUndefinedCompatibilityControls()
    {
        const string acceptedUndefinedRest = """
            declare function select<T>(handler: (left: T, right?: T) => void): T;
            declare const variadic: (...items: (number | undefined)[]) => void;
            const selected = select(variadic);
            const checked: number | undefined = selected;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(acceptedUndefinedRest));

        const string strictOptionalTarget = """
            declare function select<T>(handler: (left: T, right?: T) => void): T;
            declare const variadic: (...items: number[]) => void;
            const selected: number = select(variadic);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(strictOptionalTarget, strict: false));

        const string fixedParams = """
            declare function select<T>(handler: (left: T, right: T) => void): T;
            declare const fixed: (left: number, right: number) => void;
            const selected: number = select(fixed);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(fixedParams));

        const string fixedSourceToOptionalTarget = """
            declare function select<T>(handler: (left: T, right?: T) => void): T;
            declare const fixed: (left: number, right: number) => void;
            const selected: number = select(fixed);
            """;

        var fixedSourceDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(fixedSourceToOptionalTarget));
        Assert.Equal(2345, fixedSourceDiagnostic.Code);
        Assert.Contains("right?: number | undefined", fixedSourceDiagnostic.Message);
    }

    [Fact]
    public void ArrayLikeInferenceProjectsTupleRestElementsForIndexedAccess()
    {
        const string main = """
            interface Like<T> { readonly length: number; readonly [n: number]: T; }
            declare function first<T>(x: Like<T>): T;
            declare const t: [string, ...number[]];
            const r: string | number = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(main));

        const string trailingFixed = """
            interface Like<T> { readonly length: number; readonly [n: number]: T; }
            declare function first<T>(x: Like<T>): T;
            declare const t: [...number[], string];
            const r: string | number = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(trailingFixed));

        const string middleRest = """
            interface Like<T> { readonly length: number; readonly [n: number]: T; }
            declare function first<T>(x: Like<T>): T;
            declare const t: [string, ...number[], boolean];
            const r: string | number | boolean = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(middleRest));

        const string readonlyRest = """
            interface Like<T> { readonly length: number; readonly [n: number]: T; }
            declare function first<T>(x: Like<T>): T;
            declare const t: readonly [string, ...number[]];
            const r: string | number = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(readonlyRest));

        const string optionalElement = """
            interface Like<T> { readonly length: number; readonly [n: number]: T; }
            declare function first<T>(x: Like<T>): T;
            declare const t: [string, number?];
            const r: string | number | undefined = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(optionalElement));

        const string emptyTuple = """
            interface Like<T> { readonly length: number; readonly [n: number]: T; }
            declare function first<T>(x: Like<T>): T;
            declare const t: [];
            const r: never = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(emptyTuple));

        const string fixedTupleControl = """
            interface Like<T> { readonly length: number; readonly [n: number]: T; }
            declare function first<T>(x: Like<T>): T;
            declare const t: [string, number];
            const r: string | number = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(fixedTupleControl));

        const string fixedArrayElementControl = """
            interface Like<T> { readonly length: number; readonly [n: number]: T; }
            declare function first<T>(x: Like<T>): T;
            declare const t: [number, number[]];
            const probe: number = first(t);
            """;

        var fixedArrayElementDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(fixedArrayElementControl));
        Assert.Equal(2322, fixedArrayElementDiagnostic.Code);
        Assert.Contains("Type 'number | number[]' is not assignable to type 'number'.", fixedArrayElementDiagnostic.Message);
    }

    [Fact]
    public void DirectArrayTargetInferenceProjectsTupleRestElements()
    {
        const string source = """
            declare function first<T>(x: T[]): T;
            declare const t: [string, ...number[]];
            const r: string | number = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));

        const string readonlySource = """
            declare function first<T>(x: readonly T[]): T;
            declare const t: readonly [string, ...number[]];
            const r: string | number = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(readonlySource));

        const string middleRest = """
            declare function first<T>(x: T[]): T;
            declare const t: [string, ...number[], boolean];
            const r: string | number | boolean = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(middleRest));

        const string optionalElement = """
            declare function first<T>(x: T[]): T;
            declare const t: [string, number?];
            const r: string | number | undefined = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(optionalElement));

        const string emptyTuple = """
            declare function first<T>(x: T[]): T;
            declare const t: [];
            const r: never = first(t);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(emptyTuple));

        const string fixedArrayElementControl = """
            declare function first<T>(x: T[]): T;
            declare const t: [number, number[]];
            const probe: number = first(t);
            """;

        var fixedArrayElementDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(fixedArrayElementControl));
        Assert.Equal(2322, fixedArrayElementDiagnostic.Code);
        Assert.Contains("Type 'number | number[]' is not assignable to type 'number'.", fixedArrayElementDiagnostic.Message);
    }
}

