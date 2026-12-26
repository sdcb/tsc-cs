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
}
