using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class AuditWave5RegressionTests
{
    [Fact]
    public void DeepAnonymousObjectReturnSubstitutesGenericTypeArgument()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function make<T>(x: T): { a: { a: { a: { a: { a: { a: { a: T } } } } } } };
            const ok: { a: { a: { a: { a: { a: { a: { a: number } } } } } } } = make(1);
            """));

        var bad = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function make<T>(x: T): { a: { a: { a: { a: { a: { a: { a: T } } } } } } };
            const bad: { a: { a: { a: { a: { a: { a: { a: string } } } } } } } = make(1);
            """, noErrorTruncation: true));
        Assert.Equal(2322, bad.Code);
        Assert.DoesNotContain("'T'", bad.Message);
        Assert.Contains("string", bad.Message);
    }

    [Fact]
    public void ConditionalInferReachesPastFormerDepth32Cutoff()
    {
        var arrays = string.Concat(Enumerable.Repeat("[]", 33));
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions($"""
            type F<T> = T extends (infer U){arrays} ? U : never;
            type R = F<string{arrays}>;
            const ok: string = null! as R;
            const bad: number = null! as R;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void PartialExplicitTypeArgumentsFillTrailingDefaultsBeforeInference()
    {
        foreach (var (source, expectedCode) in new[]
        {
            ("declare function f<T, U = T>(a: T, b: U): [T, U]; const bad = f<string>(\"a\", 1);", 2345),
            ("declare function f<T, U = number>(a: T, b: U): [T, U]; const bad = f<string>(\"a\", \"b\");", 2345),
            ("declare function f<T, U = { x: T }>(a: T, b: U): [T, U]; const bad = f<string>(\"a\", { x: 1 });", 2322),
            ("class C<T, U = T> { constructor(public a: T, public b: U) {} } const bad = new C<string>(\"a\", 1);", 2345),
            ("class D { m<T, U = T>(a: T, b: U) {} } new D().m<string>(\"a\", 1);", 2345),
            ("declare const Ctor: new <T, U = T>(a: T, b: U) => {}; new Ctor<string>(\"a\", 1);", 2345),
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal(expectedCode, diagnostic.Code);
            Assert.Contains("number", diagnostic.Message);
            Assert.Contains("string", diagnostic.Message);
        }

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function f<T, U = T>(a: T, b: U): [T, U];
            const ok = f<string>("a", "a");
            class C<T, U = T> { constructor(public a: T, public b: U) {} }
            const ok1 = new C<string>("a", "a");
            const ok2 = new C<string, number>("a", 1);
            """));
    }

    [Fact]
    public void TypeQueryInstantiationAppliesArgumentsBeforeUtilityExtraction()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function id<U>(x: U): U;
            type R = ReturnType<typeof id<number>>;
            const ok: number = null! as R;

            declare function pair<U>(x: U, y: U): U;
            type P = Parameters<typeof pair<number>>;
            const okP: [number, number] = null! as P;

            declare namespace N { function id<U>(x: U): U; }
            type Q = ReturnType<typeof N.id<string>>;
            const okQ: string = null! as Q;

            declare class Box<U> { constructor(v: U); value: U; }
            type I = InstanceType<typeof Box<number>>;
            const okI: Box<number> = null! as I;
            type C = ConstructorParameters<typeof Box<number>>;
            const okC: [number] = null! as C;

            declare function def<T, U = T>(x: T, y: U): U;
            type D = ReturnType<typeof def<string>>;
            const okD: string = null! as D;

            declare function defaulted<T = boolean>(x?: T): T;
            type Defaulted = ReturnType<typeof defaulted<number>>;
            const okDefaulted: number = null! as Defaulted;
            """));
    }

    [Fact]
    public void ConditionalIntersectionInferenceMatchesWholeSourceAcrossArms()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type F<T> = T extends { a: infer A } & { b: infer B } ? [A, B] : never;
            type R1 = F<{ a: 1; b: "x" }>;
            type R2 = F<{ b: "x" } & { a: 1 }>;
            const ok1: [1, "x"] = null! as R1;
            const ok2: [1, "x"] = null! as R2;

            type G<T> = T extends { a: infer A } & { b: infer B } & { c: infer C }
              ? [A, B, C]
              : never;
            type R3 = G<{ b: 2; c: true; a: "x" }>;
            const ok3: ["x", 2, true] = null! as R3;
            """));
    }

    [Fact]
    public void MappedUnionKeysKeepFinitePropertiesWithPrimitiveIndexSignatures()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type M = { [K in "a" | number as K]: K };
            declare const m: M;
            const a: "a" = m.a;
            const n: number = m[1];

            type E = { [K in "a" | number as never]: K };
            type EKey = keyof E;
            const emptyKey: never = null! as EKey;

            declare const sym: unique symbol;
            type S = { [K in "a" | typeof sym as K extends string ? K : never]: number };
            declare const s: S;
            const v: number = s.a;
            type SKey = keyof S;
            const onlyA: "a" = null! as SKey;
            """));
    }

    [Fact]
    public void GenericIndexedAccessValidatesIndexAgainstConstraintKeys()
    {
        foreach (var (source, column, message) in new[]
        {
            ("type I<T> = T[\"a\"];", 13, "Type '\"a\"' cannot be used to index type 'T'."),
            ("type I<T extends { a: 1 }> = T[\"b\"];", 30, "Type '\"b\"' cannot be used to index type 'T'."),
            ("type I<T extends { a: 1 }> = T[0];", 30, "Type '0' cannot be used to index type 'T'."),
            ("type I<T extends { a: 1 }> = T[\"0\"];", 30, "Type '\"0\"' cannot be used to index type 'T'."),
            ("type I<T> = T[number];", 13, "Type 'number' cannot be used to index type 'T'."),
            ("type I<T, K extends string> = T[K];", 31, "Type 'K' cannot be used to index type 'T'."),
            ("type I<T extends { a: 1 }> = T[\"a\" | \"b\"];", 30, "Type '\"a\" | \"b\"' cannot be used to index type 'T'."),
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal((1, column, 2536, message), diagnostic);
        }

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type A<T extends { a: 1 }> = T["a"];
            type B<T, K extends keyof T> = T[K];
            type C<T> = T[keyof T];
            type D<T> = T[never];
            type E<T extends string> = T[number];
            type F<T extends any[]> = T[number];
            type G<T extends { a: 1 }, K extends "a"> = T[K];
            type H<T extends Array<any> | ReadonlyArray<any>> = T[0];
            type H2<T extends Array<any> | ReadonlyArray<any>> = T["0"];
            type J<T extends { [key: number]: unknown }> = T["0"];
            type K<T extends { [key: string]: unknown }> = T["0"];
            type L<T extends Array<any>> = T["0"];
            """));
    }

    [Fact]
    public void OptionalParameterBodyBindingsIncludeUndefined()
    {
        foreach (var (source, line, column) in new[]
        {
            ("function f(o?: { x: string }) {\n  return o.x;\n}", 2, 10),
            ("function f(o?: { m(): string }) {\n  return o.m();\n}", 2, 10),
            ("const f = (o?: { x: string }) => o.x;", 1, 34),
            ("class C {\n  m(o?: { x: string }) {\n    return o.x;\n  }\n}", 3, 12),
            ("const f = function(o?: { x: string }) {\n  return o.x;\n};", 2, 10),
            ("const obj = {\n  m(o?: { x: string }) {\n    return o.x;\n  }\n};", 3, 12),
            ("function f(o?: { m(): boolean; x: string }) {\n  if (o?.m()) return \"\";\n  return o.x;\n}", 3, 10),
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal((line, column, 18048), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
            Assert.Equal("'o' is possibly 'undefined'.", diagnostic.Message);
        }

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function optionalChain(o?: { x: string }) { return o?.x; }
            function initialized(o: { x: string } = { x: "a" }) { return o.x; }
            function guarded(o: { x: string } | undefined) { if (!o) return ""; return o.x; }
            """));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "function f(o?: { x: string }) { return o.x; }",
            strict: false));
    }

    [Fact]
    public void IdentifierUpdateExpressionsReportDefiniteAssignmentReads()
    {
        var postfix = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f() {
              let x: number;
              x++;
            }
            """));
        Assert.Equal((3, 3, 2454), (postfix.Line, postfix.Column, postfix.Code));
        Assert.Equal("Variable 'x' is used before being assigned.", postfix.Message);

        var prefix = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f() {
              let x: number;
              ++x;
            }
            """));
        Assert.Equal((3, 5), (prefix.Line, prefix.Column));

        var both = TestCompiler.CompileDiagnosticsWithPositions("""
            function f() {
              let x: number;
              x++;
              return x;
            }
            """);
        Assert.Equal(
            [(3, 3, 2454), (4, 10, 2454)],
            both.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());

        var condition = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f() {
              let x: number;
              if (x++ > 0) {}
            }
            """));
        Assert.Equal((3, 7), (condition.Line, condition.Column));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function f() {
              let x = 0;
              x++;
              ++x;
            }
            """));
    }

    [Fact]
    public void FailedDestructuringAssignmentKeepsDeclaredFlowType()
    {
        foreach (var (source, line, column) in new[]
        {
            ("function f(o: { a?: number }) {\n  let a: number;\n  ({ a } = o);\n  return a.toFixed();\n}", 3, 6),
            ("function f(o: [number?]) {\n  let a: number;\n  [a] = o;\n  return a.toFixed();\n}", 3, 4),
            ("function f(o: { a?: number }) {\n  let x: { a: number } = { a: 1 };\n  ({ a: x.a } = o);\n  return x.a.toFixed();\n}", 3, 9),
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal((line, column, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        }

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function valid() {
              let a: number;
              ({ a } = { a: 1 });
              return a.toFixed();
            }
            function ordinary(o: { a?: number }) {
              let a: number;
              a = o.a!;
              return a.toFixed();
            }
            """));
    }

    [Fact]
    public void AncestorAssignmentsAndDeletesInvalidateDescendantNarrowings()
    {
        var sources = new[]
        {
            """
            function f(x: { inner: { a?: string } }) {
              if (x.inner.a) {
                x.inner = { a: undefined };
                return x.inner.a.toUpperCase();
              }
              return "";
            }
            """,
            """
            function f(x: { inner?: { a?: string } }) {
              if (x.inner?.a) {
                delete x.inner;
                return x.inner.a.toUpperCase();
              }
              return "";
            }
            """,
            """
            function f(x: { inner: { a?: string } }) {
              if (x.inner.a) {
                x["inner"] = { a: undefined };
                return x.inner.a.toUpperCase();
              }
              return "";
            }
            """,
            """
            function f(x: { inner: { a?: string } }, y: { inner: { a?: string } }) {
              if (x.inner.a) {
                ({ inner: x.inner } = y);
                return x.inner.a.toUpperCase();
              }
              return "";
            }
            """,
        };

        foreach (var source in sources)
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal(18048, diagnostic.Code);
            Assert.Contains("is possibly 'undefined'", diagnostic.Message);
        }

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function unchanged(x: { inner: { a?: string } }) {
              if (x.inner.a) return x.inner.a.toUpperCase();
              return "";
            }
            function sibling(x: { inner: { a?: string }; other?: object }) {
              if (x.inner.a) {
                x.other = {};
                return x.inner.a.toUpperCase();
              }
              return "";
            }
            """));
    }

    [Fact]
    public void TruthyOptionalCallsNarrowTheirReceiver()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function call(o?: { m(): boolean; x: string }) {
              if (o?.m()) return o.x;
              return "";
            }
            function method(o?: { m?: () => boolean; x: string }) {
              if (o?.m?.()) return o.x;
              return "";
            }
            function element(o?: { m(): boolean; x: string }) {
              if (o?.["m"]()) return o.x;
              return "";
            }
            function negated(o?: { m(): boolean; x: string }) {
              if (!o?.m()) return "";
              return o.x;
            }
            function withArgument(o?: { m(v: string): boolean; x: string }) {
              if (o?.m("v")) return o.x;
              return "";
            }
            """));

        var elseBranch = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(o?: { m(): boolean; x: string }) {
              if (o?.m()) return "";
              return o.x;
            }
            """));
        Assert.Equal((3, 10, 18048), (elseBranch.Line, elseBranch.Column, elseBranch.Code));
        Assert.Equal("'o' is possibly 'undefined'.", elseBranch.Message);
    }

    [Fact]
    public void NonOptionalOuterAccessReportsIntermediateOptionalChainUndefined()
    {
        foreach (var (source, expected) in new[]
        {
            ("function f(o: { a?: string } | undefined) {\n  return o?.a.toUpperCase();\n}", "'o.a' is possibly 'undefined'."),
            ("function f(o: { a?: string } | undefined) {\n  return o?.a.length;\n}", "'o.a' is possibly 'undefined'."),
            ("function f(o: { a?: string } | undefined) {\n  return o?.a[0].toUpperCase();\n}", "'o.a' is possibly 'undefined'."),
            ("function f(o?: { a?: { b?: string } }) {\n  return o?.a?.b.toUpperCase();\n}", "'o.a.b' is possibly 'undefined'."),
            ("function f(o?: { a: { b?: string } }) {\n  return o?.a.b.toUpperCase();\n}", "'o.a.b' is possibly 'undefined'."),
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal((2, 10, 18048, expected), diagnostic);
        }

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function twice(o: { a?: string } | undefined) { return o?.a?.toUpperCase(); }
            function nonNull(o: { a?: string } | undefined) { return o?.a!.toUpperCase(); }
            """));
        var parenthesized = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(o: { a?: string } | undefined) {
              return (o?.a).toUpperCase();
            }
            """));
        Assert.Equal((2, 10, 2532), (parenthesized.Line, parenthesized.Column, parenthesized.Code));
    }

    [Fact]
    public void OptionalChainEqualityOnlyNarrowsForOperatorAppropriateNullishExclusion()
    {
        var strictNull = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(o: { x: string } | undefined) {
              if (o?.x === null) return "";
              return o.x.toUpperCase();
            }
            """));
        Assert.Equal((3, 10, 18048, "'o' is possibly 'undefined'."), strictNull);

        var strictNullNe = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(o: { x: string } | undefined) {
              if (o?.x !== null) return o.x.toUpperCase();
              return "";
            }
            """));
        Assert.Equal((2, 29, 18048, "'o' is possibly 'undefined'."), strictNullNe);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function strictUndefined(o: { x: string } | undefined) {
              if (o?.x !== undefined) return o.x.toUpperCase();
              return "";
            }
            function looseNull(o: { x: string } | undefined) {
              if (o?.x != null) return o.x.toUpperCase();
              return "";
            }
            """));

        var twoPaths = TestCompiler.CompileDiagnosticsWithPositions("""
            function f(o: { a?: string; b?: string } | undefined) {
              if (o?.a === o?.b) return o.a.toUpperCase();
              return "";
            }
            """);
        Assert.Equal(
            [
                (2, 29, 18048, "'o' is possibly 'undefined'."),
                (2, 29, 18048, "'o.a' is possibly 'undefined'."),
            ],
            twoPaths);
    }

    [Fact]
    public void OptionalChainVoidEqualityDoesNotNarrowTheShortCircuitTrueBranch()
    {
        foreach (var (source, line, column) in new[]
        {
            ("function f(input?: { value: string }) {\n  if (input?.value === void 0) return input.value;\n  return \"\";\n}", 2, 39),
            ("function f(input?: { value: string }) {\n  if (void 0 === input?.value) return input.value;\n  return \"\";\n}", 2, 39),
            ("function f(input?: { value: string }) {\n  if (input?.[\"value\"] === void 0) return input.value;\n  return \"\";\n}", 2, 43),
            ("function f(input?: { value: string }) {\n  if (input?.value == void 0) return input.value;\n  return \"\";\n}", 2, 38),
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal((line, column, 18048), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
            Assert.Equal("'input' is possibly 'undefined'.", diagnostic.Message);
        }

        var unsafeFalse = TestCompiler.CompileDiagnosticsWithPositions("""
            function f(input?: { value: string }) {
              if (input?.value !== void 0) return "";
              return input.value.toUpperCase();
            }
            """);
        Assert.NotEmpty(unsafeFalse);
        Assert.Equal((3, 10, 18048), (unsafeFalse[0].Line, unsafeFalse[0].Column, unsafeFalse[0].Code));
        Assert.Equal("'input' is possibly 'undefined'.", unsafeFalse[0].Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function required(input?: { value: string }) {
              if (input?.value === void 0) return "";
              return input.value.toUpperCase();
            }
            function optional(input?: { value?: string }) {
              if (input?.value === undefined) return "";
              return input.value.toUpperCase();
            }
            function notEqual(input?: { value?: string }) {
              if (input?.value !== undefined) return input.value.toUpperCase();
              return "";
            }
            function nonNullish(input?: { value: string }) {
              if (input?.value === "x") return input.value.toUpperCase();
              return "";
            }
            """));
    }

    [Fact]
    public void TupleLengthComparisonsDoNotRemoveOptionalElementUndefined()
    {
        var call = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(t: [number?, number?]) {
              if (t.length === 2) return t[1].toFixed();
              return 0;
            }
            """));
        Assert.Equal((2, 30, 2532), (call.Line, call.Column, call.Code));

        var assignment = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(t: [number?, number?]) {
              if (t.length === 2) {
                const n: number = t[1];
              }
            }
            """));
        Assert.Equal((3, 11, 2322), (assignment.Line, assignment.Column, assignment.Code));
        Assert.Contains("Type 'number | undefined' is not assignable to type 'number'.", assignment.Message);

        var reversed = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(t: [number?, number?]) {
              if (2 === t.length) return t[1].toFixed();
              return 0;
            }
            """));
        Assert.Equal((2, 30, 2532), (reversed.Line, reversed.Column, reversed.Code));

        var earlyReturn = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(t: [number?, number?]) {
              if (t.length !== 2) return 0;
              return t[1].toFixed();
            }
            """));
        Assert.Equal((3, 10, 2532), (earlyReturn.Line, earlyReturn.Column, earlyReturn.Code));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            function direct(t: [number?, number?]) {
              if (t[1] !== undefined) return t[1].toFixed();
              return 0;
            }
            function lengthOnly(t: [number?, number?]) {
              if (t.length === 2) return 0;
              return 1;
            }
            function array(t: number[]) {
              if (t.length === 2) return t[1].toFixed();
              return 0;
            }
            """));
    }

    [Fact]
    public void OptionalChainArgumentsAreConditionalForDefiniteAssignment()
    {
        foreach (var source in new[]
        {
            "declare const fn: ((v: number) => number) | undefined;\nfunction f() {\n  let x: number;\n  fn?.(x = 1);\n  return x;\n}",
            "declare const arr: any[] | undefined;\nfunction f() {\n  let x: number;\n  arr?.[x = 0];\n  return x;\n}",
            "declare const obj: { m(v: number): void } | undefined;\nfunction f() {\n  let x: number;\n  obj?.m(x = 1);\n  return x;\n}",
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal((5, 10, 2454), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
            Assert.Equal("Variable 'x' is used before being assigned.", diagnostic.Message);
        }

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const fn: ((v: number) => number) | undefined;
            function logical(c: boolean) {
              let x: number;
              if (c && fn?.(x = 1)) return x;
              return 0;
            }
            function directTruthy() {
              let x: number;
              if (fn?.(x = 1)) return x;
              return 0;
            }
            declare const predicate: ((v: number) => boolean) | undefined;
            function equality() {
              let x: number;
              if (predicate?.(x = 1) === true) return x;
              return 0;
            }
            function direct(fn: (v: number) => number) {
              let x: number;
              fn(x = 1);
              return x;
            }
            function guarded(fn?: (v: number) => number) {
              let x: number;
              if (fn) { fn(x = 1); return x; }
              return 0;
            }
            """));

        var falseBranch = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const fn: ((v: number) => number) | undefined;
            function f() {
              let x: number;
              if (fn?.(x = 1)) return 0;
              return x;
            }
            """));
        Assert.Equal((5, 10, 2454), (falseBranch.Line, falseBranch.Column, falseBranch.Code));
    }

    [Fact]
    public void JsxAttributeValueSkipsCommentTriviaBeforeTheInitializer()
    {
        var diagnostics = new DiagnosticBag();
        var source = SourceText.FromString("/* block */\n {1}");
        var scanner = new Scanner(source, diagnostics, isJsx: true);

        Assert.Equal(SyntaxKind.OpenBraceToken, scanner.ScanJsxAttributeValue());
        Assert.Equal(0, scanner.Token.FullStart);
        Assert.Equal(13, scanner.Token.Start);
        Assert.Equal(14, scanner.Token.End);
        Assert.True(scanner.Token.PrecedingLineBreak);
        Assert.Equal("{", source.ToString(scanner.Token.Span));
        Assert.Empty(diagnostics.Diagnostics);
    }

    [Fact]
    public void JsxCallsWithCommentsAfterEqualsCheckWithoutFalseDiagnostics()
    {
        var (result, _) = Compile(
            """
            declare global { namespace JSX { interface IntrinsicElements { [name: string]: any; } } }
            export const a = <div prop=/* block */ {1} />;
            export const b = <div prop=// line
              "x" />;
            export const c = <div prop=/* block */ <span /> />;
            """,
            emit: false,
            new Dictionary<string, object?> { ["jsx"] = "preserve" });

        Assert.False(result.HasErrors, FormatDiagnostics(result));
    }

    [Theory]
    [InlineData("<a b=1 />;", new[] { 1145, 1109, 1109 }, new[] { 6, 9, 10 })]
    [InlineData("<a b=/*c*/ 1 />;", new[] { 1145, 1109, 1109 }, new[] { 12, 15, 16 })]
    [InlineData("<a b=foo />;", new[] { 1145 }, new[] { 6 })]
    [InlineData("<a b={1} />;", new[] { 7026 }, new[] { 1 })]
    public void MalformedJsxAttributeValuesPreserveOracleRecovery(
        string source,
        int[] expectedCodes,
        int[] expectedColumns)
    {
        var (result, _) = Compile(
            source,
            emit: false,
            new Dictionary<string, object?> { ["jsx"] = "preserve" });

        var positions = result.Diagnostics.Select(diagnostic =>
        {
            var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            Assert.Equal(1, position.Line + 1);
            return (position.Character + 1, diagnostic.Code);
        }).ToArray();
        Assert.Equal(expectedColumns, positions.Select(static position => position.Item1).ToArray());
        Assert.Equal(expectedCodes, positions.Select(static position => position.Item2).ToArray());
    }

    [Fact]
    public void PrivateIdentifierShapedJsxNamesArePreservedAndEmitted()
    {
        const string validSource = """
            declare global { namespace JSX { interface IntrinsicElements { [name: string]: any; } } }
            declare const React: any;
            export const a = <a#$b />;
            export const b = <a #foo />;
            """;
        var (valid, _) = Compile(
            validSource,
            emit: false,
            new Dictionary<string, object?> { ["jsx"] = "preserve" });
        Assert.False(valid.HasErrors, FormatDiagnostics(valid));

        var (allocated, emitted) = Compile(
            validSource,
            emit: true,
            new Dictionary<string, object?> { ["jsx"] = "react", ["outDir"] = "out" });
        Assert.False(allocated.HasErrors, FormatDiagnostics(allocated));
        var text = Assert.Single(emitted, static pair => pair.Key.EndsWith("index.js", StringComparison.OrdinalIgnoreCase)).Value;
        Assert.Contains("\"#$b\": true", text);
        Assert.Contains("\"#foo\": true", text);

        var (tag, _) = Compile(
            """
            declare global { namespace JSX { interface IntrinsicElements { [name: string]: any; } } }
            export const x = <#tag />;
            """,
            emit: false,
            new Dictionary<string, object?> { ["jsx"] = "preserve" });
        var diagnostic = Assert.Single(tag.Diagnostics);
        Assert.Equal(2304, diagnostic.Code);
        Assert.Contains("Cannot find name '#tag'.", diagnostic.Message);
    }

    [Theory]
    [InlineData("<a.#c />;", 1, 6, 1003)]
    [InlineData("<#a.#b />;", 1, 7, 1003)]
    [InlineData("<a #\\u0061 />;", 1, 4, 17021)]
    [InlineData("<a f\\u006fo />;", 1, 4, 17021)]
    [InlineData("<#t\\u0061g />;", 1, 2, 17021)]
    public void JsxDottedPrivateAndEscapedNamesReportOracleSyntaxDiagnostics(
        string source,
        int line,
        int column,
        int code)
    {
        var (result, _) = Compile(
            source,
            emit: false,
            new Dictionary<string, object?> { ["jsx"] = "preserve" });

        var diagnostic = Assert.Single(result.Diagnostics);
        var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
        var position = file.Source.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal((line, column, code), (position.Line + 1, position.Character + 1, diagnostic.Code));
    }

    [Fact]
    public void DuplicateObjectPropertiesUseFinalValueForContextualRelationDiagnostics()
    {
        var badThenGood = TestCompiler.CompileDiagnosticsWithPositions(
            "type T = { x: number }; const a: T = { x: 'bad', x: 1 };");
        var badThenGoodDiagnostic = Assert.Single(badThenGood);
        Assert.Equal((1, 50, 1117), (badThenGoodDiagnostic.Line, badThenGoodDiagnostic.Column, badThenGoodDiagnostic.Code));

        var goodThenBad = TestCompiler.CompileDiagnosticsWithPositions(
            "type T = { x: number }; const a: T = { x: 1, x: 'bad' };");
        Assert.Equal(
            [(1, 40, 2322), (1, 46, 1117), (1, 46, 2322)],
            goodThenBad.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.All(
            goodThenBad.Where(static d => d.Code == 2322),
            static d => Assert.Equal("Type 'string' is not assignable to type 'number'.", d.Message));

        var badThenBad = TestCompiler.CompileDiagnosticsWithPositions(
            "type T = { x: number }; const a: T = { x: 'bad', x: 'bad' };");
        Assert.Equal(
            [(1, 40, 2322), (1, 50, 1117), (1, 50, 2322)],
            badThenBad.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var computedGoodThenBad = TestCompiler.CompileDiagnosticsWithPositions(
            "type T = { x: number }; const a: T = { 'x': 1, ['x']: 'bad' };");
        Assert.Equal(
            [(1, 40, 2322), (1, 48, 1117), (1, 48, 2322)],
            computedGoodThenBad.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var excess = TestCompiler.CompileDiagnosticsWithPositions(
            "type T = { x: number }; const a: T = { z: 1, z: 2 };");
        Assert.Equal(
            [(1, 40, 2353), (1, 46, 1117)],
            excess.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
    }

    [Fact]
    public void OptionalSpreadDoesNotSuppressContextualCheckOfAuthoredProperty()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const opt: { a?: number }; const x: { a: number } = { a: 'bad', ...opt };"));
        Assert.Equal((1, 63, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostic.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const opt: { a?: number };
            const ok1: { a: number } = { a: 1, ...opt };
            const ok2: { a: number } = { ...opt, a: 1 };
            """));

        var requiredSpread = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const req: { a: number };
            const x: { a: number } = { a: "bad", ...req };
            """));
        Assert.Equal(2783, requiredSpread.Code);
    }

    [Fact]
    public void TypeAssertionCompatibilityReportsComparableRelationChains()
    {
        var nested = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const x = { a: 'bad' } as { a: number };"));
        Assert.Equal(2352, nested.Code);
        Assert.EndsWith(
            "\n  Types of property 'a' are incompatible.\n    Type 'string' is not comparable to type 'number'.",
            nested.Message);

        var deep = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const x = { a: { b: 'bad' } } as { a: { b: number } };"));
        Assert.EndsWith(
            "\n  The types of 'a.b' are incompatible between these types.\n    Type 'string' is not comparable to type 'number'.",
            deep.Message);

        var tuple = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const y = ['bad'] as [number];"));
        Assert.EndsWith("\n  Type 'string' is not comparable to type 'number'.", tuple.Message);

        var union = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const u: string | number; const z = u as boolean;"));
        Assert.EndsWith("\n  Type 'number' is not comparable to type 'boolean'.", union.Message);

        var callable = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const f = (x: string) => 1; const g = f as (x: number) => string;"));
        Assert.EndsWith(
            "\n  Types of parameters 'x' and 'x' are incompatible.\n    Type 'number' is not comparable to type 'string'.",
            callable.Message);

        var targetUnion = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const x = { a: 'bad' } as { a: number } | { b: boolean };"));
        Assert.EndsWith(
            "\n  Type '{ a: string; }' is not comparable to type '{ a: number; }'.\n" +
            "    Types of property 'a' are incompatible.\n" +
            "      Type 'string' is not comparable to type 'number'.",
            targetUnion.Message);

        var shortTuple = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const x = [] as [number];"));
        Assert.EndsWith("\n  Source has 0 element(s) but target requires 1.", shortTuple.Message);
    }

    [Fact]
    public void RelationFailureElaborationDescendsThroughAssignmentAndCommaWrappers()
    {
        foreach (var (source, expected) in new[]
        {
            (
                "let temp:any; type T={a:number}; const x:T=(temp={a:'bad'});",
                new[] { (1, 51, 2322) }),
            (
                "let temp:any; type T={a:number}; declare function f(t:T):void; f(temp={a:'bad'});",
                new[] { (1, 72, 2322) }),
            (
                "let temp:any; type T={a:number}; function g():T { return temp={a:'bad'}; }",
                new[] { (1, 64, 2322) }),
            (
                "let temp:any; type T={a:number}; const x:T=(0, temp={a:'bad'});",
                new[] { (1, 45, 2695), (1, 54, 2322) }),
            (
                "let a:any,b:any; type T={a:number}; const x:T=(a=b={a:'bad'});",
                new[] { (1, 53, 2322) }),
            (
                "let temp:any; type T={a:{b:number}}; const x:T={a:(temp={b:'bad'})};",
                new[] { (1, 58, 2322) }),
            (
                "let temp:any; type T=[number]; const x:T=(temp=['bad']);",
                new[] { (1, 49, 2322) }),
        })
        {
            var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
            Assert.Equal(expected, diagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        }

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            let temp: any;
            declare function side(): void;
            type T = { a: number };
            const ok1: T = (temp = { a: 1 });
            const ok2: T = (side(), temp = { a: 2 });
            const ok3: T = { a: (temp = 3) };
            const ok4: [number] = (temp = [4]);
            """));
    }

    [Fact]
    public void BooleanComparisonInlinesStableConstConditionAliases()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function isS(value: unknown): value is string;
            function typeOfAlias(x: unknown) {
              const isStr = typeof x === "string";
              if (isStr === true) return x.toUpperCase();
              if (false !== isStr) return "";
              return "";
            }
            function inAlias(x: { a: string } | { b: number }) {
              const hasA = "a" in x;
              if (hasA === true) return x.a.toUpperCase();
              return "";
            }
            function predicateAlias(x: unknown) {
              const ok = isS(x);
              if (ok !== false) return x.toUpperCase();
              return "";
            }
            function doubleNegation(x: unknown) {
              const isStr = typeof x === "string";
              if (!!isStr === true) return x.toUpperCase();
              return "";
            }
            """));

        var mutableAlias = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f(x: unknown) {
              let isStr = typeof x === "string";
              if (isStr === true) return x.toUpperCase();
              return "";
            }
            """));
        Assert.Equal((3, 30, 18046), (mutableAlias.Line, mutableAlias.Column, mutableAlias.Code));
    }

    [Fact]
    public void TypeofNarrowingHandlesUnknownFunctionAndVoidUndefinedFacts()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function take(fn: Function): void;
            function callable(x: unknown) {
              if (typeof x === "function") return x.call(null);
              return null;
            }
            function assignable(x: unknown) {
              if (typeof x === "function") take(x);
            }
            function voidValue(x: void | string) {
              if (typeof x === "undefined") return 1;
              return x.toUpperCase();
            }
            """));
    }

    [Fact]
    public void Ts2355UsesTheReturnTypeAnnotationSpan()
    {
        var function = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("function f(): number {}"));
        Assert.Equal((1, 15, 2355), (function.Line, function.Column, function.Code));

        var method = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("const o = { m(): number {} };"));
        Assert.Equal((1, 18, 2355), (method.Line, method.Column, method.Code));
    }

    [Fact]
    public void StaticallyDeadBranchesReportTs7027AtTheFirstExecutableStatement()
    {
        foreach (var (source, expected) in new[]
        {
            (
                "function f() {\n  if (false) {\n    1;\n  }\n  return 0;\n}",
                new[] { (3, 5, 7027) }),
            (
                "function f() {\n  if (false) {\n    1;\n    2;\n  }\n  return 0;\n}",
                new[] { (3, 5, 7027) }),
            (
                "function f() {\n  while (false) {\n    1;\n  }\n  return 0;\n}",
                new[] { (3, 5, 7027) }),
            (
                "function f() {\n  if (false) {\n    const x: number = \"bad\";\n  }\n  return 0;\n}",
                new[] { (3, 5, 7027), (3, 11, 2322) }),
            (
                "function f() {\n  if (false) {\n    { 1; }\n  }\n  return 0;\n}",
                new[] { (3, 7, 7027) }),
        })
        {
            var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, allowUnreachableCode: false);
            Assert.Equal(expected, diagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        }

        foreach (var source in new[]
        {
            "function f() {\n  if (false) {\n  }\n  return 0;\n}",
            "function f() {\n  if (false) {\n    type X = number;\n  }\n  return 0;\n}",
            "function f() {\n  if (false) {\n    ;\n  }\n  return 0;\n}",
        })
        {
            Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source, allowUnreachableCode: false));
        }

        const string dead = "function f() {\n  if (false) {\n    1;\n  }\n  return 0;\n}";
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(dead));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(dead, allowUnreachableCode: true));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "function f() { if (!true) { 1; } }",
            allowUnreachableCode: false));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "function f() { if (!!false) { 1; } }",
            allowUnreachableCode: false));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "function f() { if (false) { function g() {} } }",
            allowUnreachableCode: false));
        var afterFunction = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "function f() { if (false) { function g() {} 1; } }",
            allowUnreachableCode: false));
        Assert.Equal((1, 45, 7027), (afterFunction.Line, afterFunction.Column, afterFunction.Code));
    }

    [Fact]
    public void LogicalObjectLiteralsKeepSourceTypesForOuterRelationDiagnostics()
    {
        var andBad = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const c:boolean; type T={a:number}; const x:T=c && {a:'bad'};"));
        Assert.Equal((1, 51, 2322), (andBad.Line, andBad.Column, andBad.Code));
        Assert.Equal(
            "Type 'false | { a: string; }' is not assignable to type 'T'.\n" +
            "  Type 'boolean' is not assignable to type 'T'.",
            andBad.Message);

        var orBad = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const c:boolean; type T={a:number}; const x:T=c || {a:'bad'};"));
        Assert.Equal((1, 51, 2322), (orBad.Line, orBad.Column, orBad.Code));
        Assert.Equal(
            "Type 'true | { a: string; }' is not assignable to type 'T'.\n" +
            "  Type 'boolean' is not assignable to type 'T'.",
            orBad.Message);

        var nullBad = TestCompiler.CompileDiagnosticsWithPositions(
            "type T={a:number}; const x:T=null ?? {a:'bad'};");
        Assert.Equal(
            [(1, 26, 2322), (1, 30, 2871)],
            nullBad.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.Equal(
            "Type '{ a: string; }' is not assignable to type 'T'.\n" +
            "  Types of property 'a' are incompatible.\n" +
            "    Type 'string' is not assignable to type 'number'.",
            nullBad[0].Message);

        var call = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const c:boolean; type T={a:number}; declare function f(t:T):void; f(c && {a:'bad'});"));
        Assert.Equal((1, 77, 2345), (call.Line, call.Column, call.Code));
        Assert.Equal(
            "Argument of type 'false | { a: string; }' is not assignable to parameter of type 'T'.\n" +
            "  Type 'boolean' is not assignable to type 'T'.",
            call.Message);

        var returnDiagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const c:boolean; type T={a:number}; function f():T { return c && {a:'bad'}; }"));
        Assert.Equal((1, 62, 2322), (returnDiagnostic.Line, returnDiagnostic.Column, returnDiagnostic.Code));
        Assert.Equal(
            "Type 'false | { a: string; }' is not assignable to type 'T'.\n" +
            "  Type 'boolean' is not assignable to type 'T'.",
            returnDiagnostic.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const c: boolean;
            type T = { a: number };
            const okAnd: false | { a: number } = c && { a: 1 };
            const okOr: true | { a: number } = c || { a: 1 };
            declare const maybe: T | null;
            const okNullish: T = maybe ?? { a: 1 };
            """));

        var commaLogical = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const c:boolean; declare function side():void; type T={a:number}; const x:T=(side(), c && {a:'bad'});"));
        Assert.Equal((1, 81, 2322), (commaLogical.Line, commaLogical.Column, commaLogical.Code));
        Assert.Contains("Type 'false | { a: string; }' is not assignable to type 'T'.", commaLogical.Message);

        var commaArray = TestCompiler.CompileDiagnosticsWithPositions("const a:number[]=[(0,'bad')];");
        Assert.Equal(
            [(1, 20, 2322), (1, 20, 2695)],
            commaArray.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
    }

    [Fact]
    public void BinaryOperatorValidationCoversInInstanceofPlusAndNaNEquality()
    {
        var inLeft = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const x: boolean; declare const y: object; x in y;"));
        Assert.Equal((1, 52, 2322), (inLeft.Line, inLeft.Column, inLeft.Code));
        Assert.Equal("Type 'boolean' is not assignable to type 'string | number | symbol'.", inLeft.Message);

        var inRight = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const x: string; declare const y: number; x in y;"));
        Assert.Equal((1, 56, 2322), (inRight.Line, inRight.Column, inRight.Code));
        Assert.Equal("Type 'number' is not assignable to type 'object'.", inRight.Message);

        var instanceLeft = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const x: number; declare const y: Function; x instanceof y;"));
        Assert.Equal((1, 53, 2358), (instanceLeft.Line, instanceLeft.Column, instanceLeft.Code));
        Assert.Equal(
            "The left-hand side of an 'instanceof' expression must be of type 'any', an object type or a type parameter.",
            instanceLeft.Message);

        var instanceRight = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const x: object; declare const y: number; x instanceof y;"));
        Assert.Equal((1, 64, 2359), (instanceRight.Line, instanceRight.Column, instanceRight.Code));
        Assert.Equal(
            "The right-hand side of an 'instanceof' expression must be either of type 'any', a class, function, or other type assignable to the 'Function' interface type, or an object type with a 'Symbol.hasInstance' method.",
            instanceRight.Message);

        foreach (var (source, column, message) in new[]
        {
            (
                "declare const a: {}; declare const b: {}; a + b;",
                43,
                "Operator '+' cannot be applied to types '{}' and '{}'."),
            (
                "const x = true + 1;",
                11,
                "Operator '+' cannot be applied to types 'boolean' and 'number'."),
            (
                "const x = [] + 1;",
                11,
                "Operator '+' cannot be applied to types 'never[]' and 'number'."),
            (
                "declare const x: string | number; const y = x + 1;",
                45,
                "Operator '+' cannot be applied to types 'string | number' and 'number'."),
            (
                "const x = 1n + 1;",
                11,
                "Operator '+' cannot be applied to types '1n' and '1'."),
        })
        {
            var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
            Assert.Equal((1, column, 2365), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
            Assert.Equal(message, diagnostic.Message);
        }

        var nanEquality = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const x: number; const y = x === NaN;"));
        Assert.Equal((1, 36, 2845), (nanEquality.Line, nanEquality.Column, nanEquality.Code));
        Assert.Equal("This condition will always return 'false'.", nanEquality.Message);

        var nanInequality = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const y = NaN !== NaN;"));
        Assert.Equal((1, 11, 2845), (nanInequality.Line, nanInequality.Column, nanInequality.Code));
        Assert.Equal("This condition will always return 'true'.", nanInequality.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const x: string | number;
            const okString = x + "a";
            enum E { A }
            const okEnum = E.A + 1;
            class C {}
            declare const instance: object;
            instance instanceof C;
            declare const anyLeft: any;
            declare const anyRight: any;
            anyLeft instanceof anyRight;
            function shadowed(NaN: number, value: number) { return value === NaN; }
            """));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "export {}; const NaN = 1; declare const x: number; const y = x === NaN;"));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const n: never; const a = n + 1; const b = n + {}; const c = n + n;"));
        var nullishPlus = TestCompiler.CompileDiagnosticsWithPositions(
            "const a = null + 1; const b = undefined + 1;");
        Assert.Equal([18050, 18050], nullishPlus.Select(static d => d.Code).ToArray());
        Assert.Equal(2469, Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const a: any; const x = a + Symbol();")).Code);
        var bigintMinus = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("const x = 1n - 1;"));
        Assert.Equal(2365, bigintMinus.Code);
        Assert.Equal("Operator '-' cannot be applied to types 'bigint' and 'number'.", bigintMinus.Message);
    }

    [Fact]
    public void TupleElementIndicesAndDestructuredAliasesNarrowTupleUnions()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            type NumCase = [tag: "num", payload: number];
            type TextCase = [tag: "text", payload: string];
            function direct(entry: NumCase | TextCase) {
              if (entry[0] === "num") return entry[1].toFixed();
              return "";
            }
            function reverse(entry: NumCase | TextCase) {
              if (entry[0] !== "num") return "";
              return entry[1].toFixed();
            }
            function alias(entry: NumCase | TextCase) {
              const [tag] = entry;
              if (tag === "num") return entry[1].toFixed();
              return "";
            }
            function stringIndex(entry: NumCase | TextCase) {
              if (entry["0"] === "num") return entry[1].toFixed();
              return "";
            }
            function switched(entry: NumCase | TextCase) {
              switch (entry[0]) {
                case "num": return entry[1].toFixed();
                case "text": return entry[1].length;
              }
            }
            function numeric() {
              type A = [1, number];
              type B = [2, string];
              const read = (entry: A | B) => entry[0] === 1 ? entry[1].toFixed() : entry[1].length;
              return read;
            }
            """));

        var noncanonical = TestCompiler.CompileDiagnosticsWithPositions("""
            type A = ["num", number];
            type B = ["text", string];
            function f(entry: A | B) {
              if (entry["00"] === "num") return entry[1].toFixed();
              return entry[1].length;
            }
            """);
        Assert.Contains(noncanonical, static diagnostic => diagnostic.Code == 2339);
    }

    [Fact]
    public void ConstSatisfiesPreservesLiteralTypesUnderContextualTargets()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const objectValue = { x: 1 } as const satisfies { x: number };
            const objectLiteral: 1 = objectValue.x;
            const nestedValue = { n: { x: 1 } } as const satisfies { n: { x: number } };
            const nestedLiteral: 1 = nestedValue.n.x;
            const tupleValue = [1, "x"] as const satisfies readonly [number, string];
            const tupleLiteral: 1 = tupleValue[0];
            function make() {
              return { x: 1 } as const satisfies { x: number };
            }
            const returnedLiteral: 1 = make().x;
            """));

        var invalid = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const value = { x: 1 } as const satisfies { x: string };"));
        Assert.Equal((1, 17, 2322), (invalid.Line, invalid.Column, invalid.Code));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const mutableArray = [1, 2] as const satisfies number[];
            const mutableTuple: [number, string] = [1, "x"] as const satisfies [number, string];
            const readonlyTuple: readonly [number, string] = [1, "x"] as const satisfies [number, string];
            const nested = { x: [1, 2] } as const satisfies { x: number[] };
            const first: 1 = mutableArray[0];
            """));

        var push = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const mutableArray = [1, 2] as const satisfies number[]; mutableArray.push(3);"));
        Assert.Equal(2345, push.Code);

        var excess = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const value = { x: 1, y: 2 } as const satisfies { x: number };"));
        Assert.Equal((1, 23, 2353), (excess.Line, excess.Column, excess.Code));
    }

    [Fact]
    public void ConstAssertionOperandsFollowOracleEligibilityRules()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            enum E { A = 1 }
            const a = 1 as const;
            const b = -1 as const;
            const c = +1 as const;
            const d = 1n as const;
            const e = "x" as const;
            const f = `x` as const;
            const g = `x${1}` as const;
            const h = [1] as const;
            const i = { x: 1 } as const;
            const j = E.A as const;
            const k = E["A"] as const;
            const l = (E.A) as const;
            """));

        var chained = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const v = ({ x: 1 } as const satisfies { x: number }) as const satisfies { x: number };
            const a: 1 = v.x;
            """));
        Assert.Equal((1, 11, 1355), (chained.Line, chained.Column, chained.Code));
        Assert.Equal(
            "A 'const' assertion can only be applied to references to enum members, or string, number, boolean, array, or object literals.",
            chained.Message);

        var identifier = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("let x = 1; const y = x as const;"));
        Assert.Equal((1, 22, 1355), (identifier.Line, identifier.Column, identifier.Code));
        var chainedAs = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("const y = ('x' as string) as const;"));
        Assert.Equal(1355, chainedAs.Code);
    }

    private static (CompilationResult Result, Dictionary<string, string> Emitted) Compile(
        string source,
        bool emit,
        Dictionary<string, object?> options)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2022",
            ["module"] = "esnext",
            ["skipDefaultLibCheck"] = true,
            ["noEmit"] = !emit,
        };
        foreach (var pair in options)
        {
            compilerOptions[pair.Key] = pair.Value;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.tsx" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-audit-wave5-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.tsx"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: emit);
            var emitted = result.EmittedFiles.ToDictionary(
                static path => path,
                static path => File.ReadAllText(path),
                StringComparer.OrdinalIgnoreCase);
            return (result, emitted);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string FormatDiagnostics(CompilationResult result) =>
        string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic =>
            $"{diagnostic.FilePath}: TS{diagnostic.Code} {diagnostic.Message}"));
}
