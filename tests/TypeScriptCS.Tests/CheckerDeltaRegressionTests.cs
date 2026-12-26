namespace TypeScriptCS.Tests;

public sealed class CheckerDeltaRegressionTests
{
    [Fact]
    public void NullishOptionalCallsStillCheckCalleeAndArguments()
    {
        var nullCall = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const f: null;
            f?.(missing);
            """);
        Assert.Equal([(2, 1, 2349), (2, 5, 2304)], nullCall.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.Contains("Type 'never' has no call signatures.", nullCall[0].Message);

        var undefinedCall = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const f: undefined;
            f?.(1, 2);
            """);
        var undefinedDiagnostic = Assert.Single(undefinedCall);
        Assert.Equal((2, 1, 2349), (undefinedDiagnostic.Line, undefinedDiagnostic.Column, undefinedDiagnostic.Code));
        Assert.Contains("Type 'never' has no call signatures.", undefinedDiagnostic.Message);

        var tupleBoundary = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const a: [unknown?];
            if (a.length === 0) { a[0]?.toString(missing); }
            """);
        Assert.Equal(
            [(2, 38, 2304), (2, 38, 2554)],
            tupleBoundary.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const f: ((x: number) => string) | null;
            f?.(1);
            declare const a: [(() => void)?];
            if (a.length === 0) { a[0]?.(); }
            declare const args: [patternKey?: unknown];
            if (args.length === 0) { args[0]?.toString(); }
            declare const v: (() => number) | void;
            const optionalResult: number | undefined = v?.();
            """));

        var voidUnionCall = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const f: void | undefined;
            f?.(missing);
            """);
        Assert.Equal(
            [(2, 1, 2349), (2, 5, 2304)],
            voidUnionCall.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.Contains("Type 'never' has no call signatures.", voidUnionCall[0].Message);

        var pureNullishNonnull = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const f: null | undefined;
            (f!)?.();
            """));
        Assert.Equal((2, 1, 2349), (pureNullishNonnull.Line, pureNullishNonnull.Column, pureNullishNonnull.Code));
        Assert.Contains("Type 'never' has no call signatures.", pureNullishNonnull.Message);

        var doubleParenthesized = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const f: null;
            ((f))?.(missing);
            """);
        Assert.Equal(
            [(2, 1, 2349), (2, 9, 2304)],
            doubleParenthesized.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
    }

    [Fact]
    public void OptionalCallsOnNonCallableValuesReportTs2349()
    {
        var objectCall = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: { toString(): string };
            value?.();
            """));
        Assert.Equal((2, 1, 2349), (objectCall.Line, objectCall.Column, objectCall.Code));
        Assert.Equal(
            "This expression is not callable.\n  Type '{ toString(): string; }' has no call signatures.",
            objectCall.Message);

        var methodReturningFunction = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: { get(): () => string };
            value?.();
            """));
        Assert.Equal(
            "This expression is not callable.\n  Type '{ get(): () => string; }' has no call signatures.",
            methodReturningFunction.Message);

        var missingArgument = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: { toString(): string };
            value?.(missing);
            """);
        Assert.Equal(
            [(2, 1, 2349), (2, 9, 2304)],
            missingArgument.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var numberCall = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: number;
            value?.();
            """));
        Assert.Equal(
            "This expression is not callable.\n  Type 'Number' has no call signatures.",
            numberCall.Message);

        var unionCall = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: { a: number } | { b: string };
            value?.();
            """));
        Assert.Equal((2, 1, 2349), (unionCall.Line, unionCall.Column, unionCall.Code));
        Assert.Equal(
            "This expression is not callable.\n  No constituent of type '{ a: number; } | { b: string; }' is callable.",
            unionCall.Message);

        var arrayCall = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: number[];
            value?.();
            """));
        Assert.Equal(
            "This expression is not callable.\n  Type 'number[]' has no call signatures.",
            arrayCall.Message);

        var intersectionCall = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: { a: number } & { b: string };
            value?.();
            """));
        Assert.Equal(
            "This expression is not callable.\n  Type '{ a: number; } & { b: string; }' has no call signatures.",
            intersectionCall.Message);

        var literalCall = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const value = 1;
            value?.();
            """));
        Assert.Equal(
            "This expression is not callable.\n  Type 'Number' has no call signatures.",
            literalCall.Message);

        var unknownCall = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: unknown;
            value?.();
            """));
        Assert.Equal((2, 1, 2349), (unknownCall.Line, unknownCall.Column, unknownCall.Code));
        Assert.Equal(
            "This expression is not callable.\n  Type '{}' has no call signatures.",
            unknownCall.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const ok: ((x: number) => string) | null;
            ok?.(1);
            """));
    }

    [Fact]
    public void OptionalCallsOnFunctionInterfaceRemainUntypedCallable()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const f: Function;
            f?.();
            const result: number = f?.(1);

            type F = Function;
            declare const aliased: F;
            aliased?.(1);

            interface MyF extends Function {}
            declare const extended: MyF;
            extended?.();

            declare const nullable: Function | null;
            nullable?.(1);

            declare const intersected: Function & { tag: number };
            const intersectedResult: number = intersected?.(1);

            declare const mixedWithCallable: Function | ((x: number) => string);
            const asNumber: number = mixedWithCallable?.(1);
            const asString: string = mixedWithCallable?.(1);
            """));

        var namedExtendedUnion = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            interface MyF extends Function {}
            declare const value: MyF | ((x: number) => string);
            value?.(1);
            """));
        Assert.Equal((3, 1, 2349), (namedExtendedUnion.Line, namedExtendedUnion.Column, namedExtendedUnion.Code));
        Assert.Equal(
            "This expression is not callable.\n  Not all constituents of type 'MyF | ((x: number) => string)' are callable.\n    Type 'MyF' has no call signatures.",
            namedExtendedUnion.Message);
    }

    [Fact]
    public void MixedCallableUnionsReportNotAllConstituentsCallable()
    {
        var numberUnion = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: ((x: number) => string) | number;
            value(1);
            value?.(1);
            """);
        Assert.Equal(
            [(2, 1, 2349), (3, 1, 2349)],
            numberUnion.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.All(numberUnion, static diagnostic => Assert.Equal(
            "This expression is not callable.\n  Not all constituents of type 'number | ((x: number) => string)' are callable.\n    Type 'number' has no call signatures.",
            diagnostic.Message));

        var objectUnion = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: ((x: number) => string) | { p: number };
            value?.(1);
            """));
        Assert.Equal((2, 1, 2349), (objectUnion.Line, objectUnion.Column, objectUnion.Code));
        Assert.Equal(
            "This expression is not callable.\n  Not all constituents of type '((x: number) => string) | { p: number; }' are callable.\n    Type '{ p: number; }' has no call signatures.",
            objectUnion.Message);

        var multipleCallables = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: ((x: number) => string) | ((x: string) => number) | number;
            value?.(1);
            """));
        Assert.Equal((2, 1, 2349), (multipleCallables.Line, multipleCallables.Column, multipleCallables.Code));
        Assert.Equal(
            "This expression is not callable.\n  Not all constituents of type 'number | ((x: number) => string) | ((x: string) => number)' are callable.\n    Type 'number' has no call signatures.",
            multipleCallables.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const ok: ((x: number) => string) | null | undefined;
            const result: string | undefined = ok?.(1);
            """));
    }

    [Fact]
    public void OptionalCallsUseEmptyObjectDisplayForUnknownAndObject()
    {
        var unionDiagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const left: unknown | null;
            left?.(1);
            declare const right: null | unknown;
            right?.(1);
            """);
        Assert.Equal(
            [(2, 1, 2349), (4, 1, 2349)],
            unionDiagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.All(unionDiagnostics, static diagnostic => Assert.Equal(
            "This expression is not callable.\n  Type '{}' has no call signatures.",
            diagnostic.Message));

        var objectDiagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: object;
            value?.();
            """));
        Assert.Equal(
            "This expression is not callable.\n  Type '{}' has no call signatures.",
            objectDiagnostic.Message);

        var unconstrained = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "function f<T>(x: T) { x?.(); }"));
        Assert.Equal((1, 23, 2349), (unconstrained.Line, unconstrained.Column, unconstrained.Code));
        Assert.Equal(
            "This expression is not callable.\n  Type '{}' has no call signatures.",
            unconstrained.Message);

        var constrainedUnknown = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "function f<T extends unknown>(x: T) { x?.(); }"));
        Assert.Equal((1, 39, 2349), (constrainedUnknown.Line, constrainedUnknown.Column, constrainedUnknown.Code));
        Assert.Equal(
            "This expression is not callable.\n  Type '{}' has no call signatures.",
            constrainedUnknown.Message);

        var ordinaryCall = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "function f<T>(x: T) { x(); }"));
        Assert.Equal((1, 23, 2349), (ordinaryCall.Line, ordinaryCall.Column, ordinaryCall.Code));
        Assert.Equal(
            "This expression is not callable.\n  Type 'unknown' has no call signatures.",
            ordinaryCall.Message);
    }

    [Fact]
    public void InferredObjectLiteralMethodsUseMethodSignatureDisplay()
    {
        var inferredMethod = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const value = { get() { return () => ""; } };
            const bad: number = value;
            """));
        Assert.Equal((2, 7, 2322), (inferredMethod.Line, inferredMethod.Column, inferredMethod.Code));
        Assert.Equal(
            "Type '{ get(): () => string; }' is not assignable to type 'number'.",
            inferredMethod.Message);

        var functionProperty = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const value = { get: () => () => "" };
            const bad: number = value;
            """));
        Assert.Equal(
            "Type '{ get: () => () => string; }' is not assignable to type 'number'.",
            functionProperty.Message);

        var annotatedMethods = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: { a(): string; b(x: number): () => boolean };
            const bad: number = value;
            """));
        Assert.Equal(
            "Type '{ a(): string; b(x: number): () => boolean; }' is not assignable to type 'number'.",
            annotatedMethods.Message);
    }

    [Fact]
    public void InstanceofUsesSymbolHasInstanceCallContract()
    {
        var plainProperty = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            interface B { hasInstance: number }
            declare const b: B;
            ({}) instanceof b;
            """));
        Assert.Equal((3, 17, 2359), (plainProperty.Line, plainProperty.Column, plainProperty.Code));

        var callableNamedProperty = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const o = { hasInstance(x: unknown): boolean { return true; } };
            ({}) instanceof o;
            """));
        Assert.Equal((2, 17, 2359), (callableNamedProperty.Line, callableNamedProperty.Column, callableNamedProperty.Code));

        var wrongReturn = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const o = { [Symbol.hasInstance](x: unknown) { return "no"; } };
            ({}) instanceof o;
            """));
        Assert.Equal((2, 17, 2861), (wrongReturn.Line, wrongReturn.Column, wrongReturn.Code));
        Assert.Equal(
            "An object's '[Symbol.hasInstance]' method must return a boolean value for it to be used on the right-hand side of an 'instanceof' expression.",
            wrongReturn.Message);

        var unionReturn = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const o = { [Symbol.hasInstance](x: unknown): boolean | string { return true; } };
            ({}) instanceof o;
            """));
        Assert.Equal(2861, unionReturn.Code);
        Assert.Contains("Type 'string' is not assignable to type 'boolean'.", unionReturn.Message);

        var leftMismatch = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const o = { [Symbol.hasInstance](x: number): boolean { return true; } };
            ({}) instanceof o;
            """));
        Assert.Equal((2, 2, 2860), (leftMismatch.Line, leftMismatch.Column, leftMismatch.Code));
        Assert.Contains("Argument of type '{}' is not assignable to parameter of type 'number'.", leftMismatch.Message);

        var bothFailures = TestCompiler.CompileDiagnosticsWithPositions("""
            const o = { [Symbol.hasInstance](x: number) { return "no"; } };
            ({}) instanceof o;
            """);
        Assert.Equal([2860, 2861], bothFailures.Select(static d => d.Code).ToArray());

        var wrongArity = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const o = { [Symbol.hasInstance](): boolean { return true; } };
            ({}) instanceof o;
            """));
        Assert.Equal(2860, wrongArity.Code);
        Assert.Contains("Expected 0 arguments, but got 1.", wrongArity.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const o = { [Symbol.hasInstance](x: unknown): boolean { return true; } };
            ({}) instanceof o;
            const generic = { [Symbol.hasInstance]<T>(x: T): boolean { return true; } };
            ({}) instanceof generic;
            interface Overloaded {
              [Symbol.hasInstance](x: number): boolean;
              [Symbol.hasInstance](x: object): boolean;
            }
            declare const overloaded: Overloaded;
            ({}) instanceof overloaded;
            interface Rest { [Symbol.hasInstance](...xs: unknown[]): boolean }
            declare const rest: Rest;
            ({}) instanceof rest;
            interface Returning { [Symbol.hasInstance](x: number): number; [Symbol.hasInstance](x: object): boolean; }
            declare const returning: Returning;
            ({}) instanceof returning;
            """));

        var mixedUnion = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            interface A { [Symbol.hasInstance](x: number): boolean; }
            interface B { [Symbol.hasInstance](x: string): boolean; }
            declare const o: A | B;
            ({}) instanceof o;
            """));
        Assert.Equal((4, 2, 2860), (mixedUnion.Line, mixedUnion.Column, mixedUnion.Code));
        Assert.Contains("parameter of type 'never'", mixedUnion.Message);
        Assert.DoesNotContain("number & string", mixedUnion.Message);

        var combinedUnionReturn = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            interface A { [Symbol.hasInstance](x: unknown): number; }
            interface B { [Symbol.hasInstance](x: unknown): string; }
            declare const o: A | B;
            ({}) instanceof o;
            """));
        Assert.Equal((4, 17, 2861), (combinedUnionReturn.Line, combinedUnionReturn.Column, combinedUnionReturn.Code));
        Assert.Contains("Type 'string' is not assignable to type 'boolean'.", combinedUnionReturn.Message);

        var overloadNone = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            interface O {
              [Symbol.hasInstance](x: number): boolean;
              [Symbol.hasInstance](x: string): boolean;
            }
            declare const o: O;
            ({}) instanceof o;
            """));
        Assert.Equal((6, 2, 2860), (overloadNone.Line, overloadNone.Column, overloadNone.Code));
        Assert.Contains(
            "\n  No overload matches this call.\n    The last overload gave the following error.\n      Argument of type '{}' is not assignable to parameter of type 'string'.",
            overloadNone.Message);
    }

    [Fact]
    public void UnknownNonNullInRightOperandReportsTs2638()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const u: unknown;
            "x" in u!;
            """));
        Assert.Equal((2, 8, 2638), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type '{}' may represent a primitive value, which is not permitted as the right operand of the 'in' operator.",
            diagnostic.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const u: unknown;
            "x" in (u as NonNullable<unknown>);
            const o = {};
            "x" in o;
            """));

        var unknownUnions = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const a: unknown | null;
            "x" in a!;
            declare const b: unknown | undefined;
            "x" in b!;
            declare const c: unknown | void;
            "x" in c!;
            """);
        Assert.Equal(
            [(2, 8, 2638), (4, 8, 2638), (6, 8, 2638)],
            unknownUnions.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.All(unknownUnions, static d => Assert.StartsWith("Type '{}'", d.Message));

        var aliasedUnknown = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const u: unknown;
            const v = u!;
            type V = typeof v;
            declare const w: V;
            "x" in w;
            """));
        Assert.Equal((5, 8, 2638), (aliasedUnknown.Line, aliasedUnknown.Column, aliasedUnknown.Code));
        Assert.StartsWith("Type '{}'", aliasedUnknown.Message);
    }

    [Fact]
    public void ClassSetterReturnExpressionsReportTs2408()
    {
        var classSetter = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "class C { set x(v: number) { return 1; } }"));
        Assert.Equal((1, 30, 2408), (classSetter.Line, classSetter.Column, classSetter.Code));
        Assert.Equal("Setters cannot return a value.", classSetter.Message);

        var classExpression = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const C = class { set x(v: number) { return 1; } };"));
        Assert.Equal((1, 38, 2408), (classExpression.Line, classExpression.Column, classExpression.Code));

        var staticClass = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "class C { static set x(v: number) { return 1; } }"));
        Assert.Equal((1, 37, 2408), (staticClass.Line, staticClass.Column, staticClass.Code));

        var objectSetter = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const o = { set x(v: number) { return 1; } };"));
        Assert.Equal(2408, objectSetter.Code);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            class C { set x(v: number) { return; } }
            class D { static set x(v: number) {} }
            const E = class { set x(v: number) { if (v) return; } };
            """));
    }

    [Fact]
    public void InstantiationExpressionsPreserveMembersAndFilterSignatures()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            interface F { <T>(x: T): T; p: number; }
            declare const f: F;
            const g = f<string>;
            g.p;

            interface Box<T> { v: T }
            interface Both {
              <T>(x: T): T;
              new<T>(x: T): Box<T>;
              p: number;
            }
            declare const both: Both;
            const instantiated = both<string>;
            const box: Box<string> = new instantiated("x");
            instantiated.p;
            """));

        var overload = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function f(x: number): number;
            declare function f<T>(x: T): T;
            const g = f<string>;
            g(1);
            """));
        Assert.Equal((4, 3, 2345), (overload.Line, overload.Column, overload.Code));

        var nonCallable = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const t = 1;
            const g = t<number>;
            """));
        Assert.Equal((2, 13, 2635), (nonCallable.Line, nonCallable.Column, nonCallable.Code));
        Assert.Contains("Type '1' has no signatures for which the type argument list is applicable.", nonCallable.Message);
    }

    [Fact]
    public void TaggedTemplateMultipleSubstitutionsCombineInferenceCandidates()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            declare function single<T>(s: TemplateStringsArray, x: T): T;
            const union: 1 | 2 = tag`${1}${2}`;
            const singleValue: 1 = single`${1}`;
            declare function rest<T>(s: TemplateStringsArray, ...xs: T[]): T;
            const restUnion: 1 | 2 = rest`${1}${2}`;
            """));

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const narrow: 1 = tag`${1}${2}`;
            """));
        Assert.Equal((2, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("1 | 2", diagnostic.Message);
    }

    [Fact]
    public void NoImplicitReturnsCoversArrowAsyncGeneratorAndObjectMethods()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            const arrow = (c: boolean) => { if (c) return 1; };
            async function asyncFn(c: boolean) { if (c) return 1; }
            function* generator(c: boolean) { if (c) return 1; }
            const obj = { method(c: boolean) { if (c) return 1; } };
            """, noImplicitReturns: true);
        Assert.Equal(
            [(1, 15, 7030), (2, 16, 7030), (3, 11, 7030), (4, 15, 7030)],
            diagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const arrow = (c: boolean) => { if (c) return; };
            async function bare(c: boolean) { if (c) return; }
            async function empty(c: boolean) {}
            async function undef(c: boolean) { if (c) return undefined; }
            function* genBare(c: boolean) { if (c) return; }
            function* genEmpty(c: boolean) {}
            """, noImplicitReturns: true));

        var arrowExplicit = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const f = (c: boolean): number => { if (c) return 1; };",
            noImplicitReturns: true));
        Assert.Equal((1, 25, 2366), (arrowExplicit.Line, arrowExplicit.Column, arrowExplicit.Code));

        var asyncExplicit = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "async function f(c: boolean): Promise<number> { if (c) return 1; }",
            noImplicitReturns: true));
        Assert.Equal((1, 31, 2366), (asyncExplicit.Line, asyncExplicit.Column, asyncExplicit.Code));

        var generatorExplicit = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "function* f(c: boolean): Generator<never, number, unknown> { if (c) return 1; }",
            noImplicitReturns: true));
        Assert.Equal((1, 26, 2366), (generatorExplicit.Line, generatorExplicit.Column, generatorExplicit.Code));
    }

    [Fact]
    public void DestructuringDefaultsPropagateAllowMissing()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const { x = 1 } = {};
            const { a: { b = 1 } = {} } = {};
            """));

        var constLiteral = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const { x = 1 } = {};
            const ok: 1 = x;
            const bad: 2 = x;
            """));
        Assert.Equal((3, 7, 2322), (constLiteral.Line, constLiteral.Column, constLiteral.Code));
        Assert.Contains("'1'", constLiteral.Message);

        var letWidened = TestCompiler.CompileDiagnosticsWithPositions("""
            let { x = 1 } = {};
            const n: number = x;
            const s: string = x;
            """);
        Assert.Equal([2322], letWidened.Select(static d => d.Code).ToArray());
        Assert.Equal((3, 7), (letWidened[0].Line, letWidened[0].Column));

        var tupleDefault = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const [a = 1]: [] = [];"));
        Assert.Equal((1, 8, 2322), (tupleDefault.Line, tupleDefault.Column, tupleDefault.Code));
        Assert.Equal("Type '1' is not assignable to type 'never'.", tupleDefault.Message);

        var missingWithoutDefault = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const { x } = {};"));
        Assert.Equal(2339, missingWithoutDefault.Code);

        var explicitTypeMissing = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const { x = 1 }: {} = {};"));
        Assert.Equal(2339, explicitTypeMissing.Code);

        var unionMissing = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const v: { x?: string } | {};
            const { x = 1 } = v;
            const notBoolean: boolean = x;
            """));
        Assert.Equal((2, 9, 2339), (unionMissing.Line, unionMissing.Column, unionMissing.Code));

        var explicitParameter = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "function f({ x = 1 }: {}) { const a: string = x; }"));
        Assert.Equal(2339, explicitParameter.Code);

        var explicitOptional = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const { x = undefined }: { x?: number } = {};
            const n: number = x;
            """));
        Assert.Equal((2, 7, 2322), (explicitOptional.Line, explicitOptional.Column, explicitOptional.Code));
        Assert.Contains("Type 'number | undefined' is not assignable to type 'number'.", explicitOptional.Message);
        Assert.Contains("Type 'undefined' is not assignable to type 'number'.", explicitOptional.Message);

        var explicitVoidZero = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const { x = void 0 }: { x?: number } = {};
            const n: number = x;
            """));
        Assert.Equal((2, 7, 2322), (explicitVoidZero.Line, explicitVoidZero.Column, explicitVoidZero.Code));
        Assert.Contains("Type 'number | undefined' is not assignable to type 'number'.", explicitVoidZero.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const d: undefined | 1;
            const { x = d }: { x?: 1 } = {};
            const ok: 1 | undefined = x;
            """));
    }

    [Fact]
    public void DestructuringAssignmentDefaultsKeepCombinedFlowType()
    {
        var objectDefault = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            let current: 1 | 2;
            declare const observed: { value?: 1 };
            ({ value: current = 2 } = observed);
            const narrowed: 1 = current;
            """));
        Assert.Equal((4, 7, 2322), (objectDefault.Line, objectDefault.Column, objectDefault.Code));
        Assert.Equal(
            "Type '1 | 2' is not assignable to type '1'.\n  Type '2' is not assignable to type '1'.",
            objectDefault.Message);

        var arrayDefault = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            let current: 1 | 2;
            declare const observed: [1?];
            [current = 2] = observed;
            const narrowed: 1 = current;
            """));
        Assert.Equal((4, 7, 2322), (arrayDefault.Line, arrayDefault.Column, arrayDefault.Code));

        var propertyTarget = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const holder: { slot: 1 | 2 };
            declare const observed: { slot: 1 };
            ({ slot: holder.slot = 2 } = observed);
            const narrowed: 1 = holder.slot;
            """));
        Assert.Equal((4, 7, 2322), (propertyTarget.Line, propertyTarget.Column, propertyTarget.Code));
        Assert.Contains("Type '1 | 2' is not assignable to type '1'.", propertyTarget.Message);

        var fallbackMethod = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            let payload: number | string;
            declare const observed: { payload?: number };
            ({ payload: payload = "fallback" } = observed);
            payload.toFixed(1);
            """));
        Assert.Equal((4, 9, 2339), (fallbackMethod.Line, fallbackMethod.Column, fallbackMethod.Code));
        Assert.Contains("Property 'toFixed' does not exist on type 'string | number'.", fallbackMethod.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            let current: 1 | 2 | 3;
            declare const observed: { value?: 1 };
            ({ value: current = 2 } = observed);
            const narrowed: 1 | 2 = current;
            ({ value: current = 3 } = observed);
            const stillUnion: 1 | 2 | 3 = current;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            let current: 1 | 2;
            declare const same: { value?: 1 };
            ({ value: current = 1 } = same);
            const narrowed: 1 = current;
            declare const sourceUndefined: { value: undefined };
            ({ value: current = 2 } = sourceUndefined);
            const fallbackOnly: 2 = current;
            """));
    }

    [Fact]
    public void EnumNamespaceInferenceAcceptsOnlyDirectEntityNames()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            namespace N { export const X = 1; }
            enum E { A = N.X, B }
            """));

        var elementAccess = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            namespace N { export const X = 1; }
            enum E { A = N["X"], B }
            """));
        Assert.Equal((2, 22, 1061), (elementAccess.Line, elementAccess.Column, elementAccess.Code));

        var parenthesizedReceiver = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            namespace N { export const X = 1; }
            enum E { A = (N).X, B }
            """));
        Assert.Equal((2, 21, 1061), (parenthesizedReceiver.Line, parenthesizedReceiver.Column, parenthesizedReceiver.Code));
    }

    [Fact]
    public void StaticCircularInitializerUsesEffectiveNoImplicitAny()
    {
        const string source = "class C { static a = C.b; static b = C.a; }";
        var noImplicitAnyOnly = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            strict: false,
            noImplicitAny: true);
        Assert.Equal(
            [(1, 18, 7022), (1, 24, 2729), (1, 34, 7022)],
            noImplicitAnyOnly.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var nonStrict = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source, strict: false));
        Assert.Equal(2729, nonStrict.Code);

        var strict = TestCompiler.CompileDiagnosticsWithPositions(source, strict: true);
        Assert.Equal(
            [(1, 18, 7022), (1, 24, 2729), (1, 34, 7022)],
            strict.Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var strictWithoutNoImplicitAny = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            source,
            strict: true,
            noImplicitAny: false));
        Assert.Equal(2729, strictWithoutNoImplicitAny.Code);
    }
}
