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
            """));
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
            """));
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
    }
}
