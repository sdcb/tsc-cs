namespace TypeScriptCS.Tests;

public sealed class Aud0087ResidualIsolationRegressionTests
{
    [Fact]
    public void OrdinaryAndOptionalCallsReportZeroCallableUnions()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const functionOrNumber: Function | number;
            functionOrNumber(1);
            functionOrNumber?.(1);
            declare const objectUnion: { a: number } | { b: string };
            objectUnion(1);
            objectUnion?.(1);
            """);

        Assert.Equal(
            [(2, 1, 2349), (3, 1, 2349), (5, 1, 2349), (6, 1, 2349)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "This expression is not callable.\n  No constituent of type 'number | Function' is callable.",
            diagnostics[0].Message);
        Assert.Equal(diagnostics[0].Message, diagnostics[1].Message);
        Assert.Equal(
            "This expression is not callable.\n  No constituent of type '{ a: number; } | { b: string; }' is callable.",
            diagnostics[2].Message);
        Assert.Equal(diagnostics[2].Message, diagnostics[3].Message);
    }

    [Fact]
    public void CollapsedUnknownUnionsReportUnknownOnDirectCalls()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const numberUnion: unknown | number;
            numberUnion();
            numberUnion?.();
            declare const nullUnion: unknown | null;
            nullUnion();
            nullUnion?.();
            declare const reversed: null | unknown;
            reversed?.();
            """);

        Assert.Equal(
            [(2, 1, 18046), (3, 1, 2349), (5, 1, 18046), (6, 1, 2349), (8, 1, 2349)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal("'numberUnion' is of type 'unknown'.", diagnostics[0].Message);
        Assert.Equal("'nullUnion' is of type 'unknown'.", diagnostics[2].Message);
        Assert.All(
            new[] { diagnostics[1], diagnostics[3], diagnostics[4] },
            static diagnostic => Assert.Equal(
                "This expression is not callable.\n  Type '{}' has no call signatures.",
                diagnostic.Message));
    }

    [Fact]
    public void AliasedFunctionUnionMembersUseAliasDisplayWithoutParentheses()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            type F = (x: number) => string;
            declare const forward: F | { p: number };
            forward(1);
            declare const reverse: { p: number } | F;
            reverse(1);
            forward?.(1);
            reverse?.(1);
            """);

        Assert.Equal(
            [(3, 1, 2349), (5, 1, 2349), (6, 1, 2349), (7, 1, 2349)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(
            "This expression is not callable.\n  Not all constituents of type 'F | { p: number; }' are callable.\n    Type '{ p: number; }' has no call signatures.",
            diagnostic.Message));
    }

    [Fact]
    public void ObjectAssignArrayIntersectionSatisfiesGlobalIterable()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function pick<T>(value: Iterable<T>): T;
            const mixed = Object.assign(["discard"], { x: 42 });
            const result: string = pick(mixed);
            export { result };
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function pick<T>(value: Iterable<T>): T;
            declare const mixed: string[] & { x: number };
            const result: string = pick(mixed);
            export { result };
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function pick<T>(value: Iterable<T>): T;
            const mixed = Object.assign([1], { x: 42 });
            const result: number = pick(mixed);
            export { result };
            """));
    }

    [Fact]
    public void FunctionAndArrowContextualDefaultInitializersAreChecked()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            const arrow: (x: number) => number = (x = "bad") => x;
            const fn: (x: number) => number = function (x = "bad") { return x; };
            const optional: (x?: number) => number = (x = "bad") => x;
            """);

        Assert.Equal(
            [(1, 39, 2322), (2, 45, 2322), (3, 43, 2322)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(
            "Type 'string' is not assignable to type 'number'.",
            diagnostic.Message));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const maybe: number | undefined;
            const arrow: (x?: number) => void = (x = maybe) => {
              const keep: number | undefined = x;
              void keep;
            };
            const fn: (x?: number) => void = function (x = maybe) {
              const keep: number | undefined = x;
              void keep;
            };
            """));
    }

    [Fact]
    public void ExplicitFunctionAndArrowParameterDefaultsAreChecked()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            const arrow = (x: number = "bad") => x;
            const fn = function (x: number = "bad") { return x; };
            """);

        Assert.Equal(
            [(1, 16, 2322), (2, 22, 2322)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(
            "Type 'string' is not assignable to type 'number'.",
            diagnostic.Message));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const arrow = (x: number = 1) => x;
            const fn = function (x: number = 1) { return x; };
            """));
    }

    [Fact]
    public void TaggedTemplateMergesInlineObjectAndArrayLiteralCandidates()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(strings: TemplateStringsArray, ...values: T[]): T;
            const result = tag`${{ a: 1 }}${{ b: "x" }}`;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(strings: TemplateStringsArray, ...values: T[]): T;
            const result = tag`${[1] as const}${[2] as const}`;
            const probe: (readonly [1]) | (readonly [2]) = result;
            """));

        var objectString = TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(strings: TemplateStringsArray, ...values: T[]): T;
            const result = tag`${{ a: 1 }}${"x"}`;
            const probe: never = result;
            """);
        Assert.Equal(
            [(2, 22, 2345), (3, 7, 2322)],
            objectString.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Argument of type '{ a: number; }' is not assignable to parameter of type '\"x\"'.",
            objectString[0].Message);
        Assert.Equal(
            "Type '\"x\"' is not assignable to type 'never'.",
            objectString[1].Message);

        var arrayString = TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(strings: TemplateStringsArray, ...values: T[]): T;
            const result = tag`${[1]}${"x"}`;
            const probe: never = result;
            """);
        Assert.Equal(
            [(2, 22, 2345), (3, 7, 2322)],
            arrayString.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Argument of type 'number[]' is not assignable to parameter of type '\"x\"'.",
            arrayString[0].Message);

        var variableObjects = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(strings: TemplateStringsArray, ...values: T[]): T;
            const a = { a: 1 } as const;
            const b = { b: "x" } as const;
            const result = tag`${a}${b}`;
            """));
        Assert.Equal((4, 26, 2741), (variableObjects.Line, variableObjects.Column, variableObjects.Code));
        Assert.Equal(
            "Property 'a' is missing in type '{ readonly b: \"x\"; }' but required in type '{ readonly a: 1; }'.",
            variableObjects.Message);
    }

    [Fact]
    public void TaggedTemplateStructuredWideningPreservesConstraintsAndUnionMembers()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(strings: TemplateStringsArray, ...values: T[]): T;
            const value = tag`${{ a: 1, b: 2 }}${{ a: 3 }}`;
            const b: number | undefined = value.b;
            void b;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T extends { v: number }>(strings: TemplateStringsArray, ...values: T[]): T;
            const value = tag`${{ v: 1 }}${{ v: 2 }}`;
            value.v = 3;
            """));

        var narrowedConstraint = TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T extends { v: number }>(strings: TemplateStringsArray, ...values: T[]): T;
            const value = tag`${{ v: 1 }}${{ v: 2 }}`;
            const narrow: 1 | 2 = value.v;
            """);
        var narrowedDiagnostic = Assert.Single(narrowedConstraint);
        Assert.Equal((3, 7, 2322), (narrowedDiagnostic.Line, narrowedDiagnostic.Column, narrowedDiagnostic.Code));
        Assert.Equal(
            "Type 'number' is not assignable to type '1 | 2'.",
            narrowedDiagnostic.Message);

        var literalConstraint = TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T extends { v: 1 }>(strings: TemplateStringsArray, ...values: T[]): T;
            const value = tag`${{ v: 1 }}${{ v: 2 }}`;
            """);
        var literalDiagnostic = Assert.Single(literalConstraint);
        Assert.Equal(2322, literalDiagnostic.Code);
        Assert.Contains("Type '2' is not assignable to type '1'.", literalDiagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnannotatedObjectBindingPatternChecksFreshInitializerAgainstImpliedShape()
    {
        var constBasic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 } = { present: 2 };"));
        Assert.Equal((1, 26, 2353), (constBasic.Line, constBasic.Column, constBasic.Code));
        Assert.Equal(
            "Object literal may only specify known properties, and 'present' does not exist in type '{ absent?: 1 | undefined; }'.",
            constBasic.Message);

        var letDefault = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "let { absent = 1 } = { present: 2 };"));
        Assert.Equal((1, 24, 2353), (letDefault.Line, letDefault.Column, letDefault.Code));
        Assert.Equal(
            "Object literal may only specify known properties, and 'present' does not exist in type '{ absent?: number | undefined; }'.",
            letDefault.Message);

        var varDefault = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "var { absent = 1 } = { present: 2 };"));
        Assert.Equal((1, 24, 2353), (varDefault.Line, varDefault.Column, varDefault.Code));
        Assert.Equal(letDefault.Message, varDefault.Message);

        var missingAndExcess = TestCompiler.CompileDiagnosticsWithPositions(
            "const { ghost } = { present: 1 };");
        Assert.Equal(
            [(1, 9, 2339), (1, 21, 2353)],
            missingAndExcess.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Property 'ghost' does not exist on type '{ present: number; }'.",
            missingAndExcess[0].Message);
        Assert.Equal(
            "Object literal may only specify known properties, and 'present' does not exist in type '{ ghost: any; }'.",
            missingAndExcess[1].Message);

        var nested = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const { nested: { absent = 1 } } = { nested: { present: 2 } };"));
        Assert.Equal((1, 48, 2353), (nested.Line, nested.Column, nested.Code));
        Assert.Equal(
            "Object literal may only specify known properties, and 'present' does not exist in type '{ absent?: 1 | undefined; }'.",
            nested.Message);

        var local = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f() {
              const { absent = 1 } = { present: 2 };
            }
            """));
        Assert.Equal((2, 28, 2353), (local.Line, local.Column, local.Code));
        Assert.Equal(constBasic.Message, local.Message);

        var identifierControl = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: { present: number };
            const { fromSource = 1 } = source;
            """));
        Assert.Equal(2339, identifierControl.Code);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const { ...rest } = { present: 2 };
            const { fromEmpty = 1 } = {};
            """));

        var explicitDefaults = TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 }: { present: number } = { present: 2 };");
        var explicitDiagnostic = Assert.Single(explicitDefaults);
        Assert.Equal((1, 9, 2339), (explicitDiagnostic.Line, explicitDiagnostic.Column, explicitDiagnostic.Code));

        var asserted = TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 } = { present: 2 } as { present: number };");
        var assertedDiagnostic = Assert.Single(asserted);
        Assert.Equal((1, 9, 2339), (assertedDiagnostic.Line, assertedDiagnostic.Column, assertedDiagnostic.Code));
    }

    [Fact]
    public void ImpliedObjectBindingPatternExcessCheckDoesNotCrossAssignmentRhs()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 } = (globalThis as any).x = { present: 2 };"));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            let target: { present: number };
            const { absent = 1 } = (target = { present: 2 });
            """));
    }

    [Fact]
    public void ImpliedObjectBindingPatternExcessCheckSkipsAccessorsWithoutWeakeningControls()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 } = { get present() { return 2; } };"));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 } = { set present(v: number) {} };"));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 } = { get present() { return 2; }, get other() { return 3; } };"));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 } = ({ get present() { return 2; } } as const);"));

        const string otherMessage =
            "Object literal may only specify known properties, and 'other' does not exist in type '{ absent?: 1 | undefined; }'.";
        var getterThenProperty = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 } = { get present() { return 2; }, other: 3 };"));
        Assert.Equal((1, 55, 2353), (getterThenProperty.Line, getterThenProperty.Column, getterThenProperty.Code));
        Assert.Equal(otherMessage, getterThenProperty.Message);

        var propertyThenGetter = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 } = { other: 3, get present() { return 2; } };"));
        Assert.Equal((1, 26, 2353), (propertyThenGetter.Line, propertyThenGetter.Column, propertyThenGetter.Code));
        Assert.Equal(otherMessage, propertyThenGetter.Message);

        const string presentMessage =
            "Object literal may only specify known properties, and 'present' does not exist in type '{ absent?: 1 | undefined; }'.";
        var explicitGetter = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const x: { absent?: 1 } = { get present() { return 2; } };"));
        Assert.Equal((1, 33, 2353), (explicitGetter.Line, explicitGetter.Column, explicitGetter.Code));
        Assert.Equal(presentMessage, explicitGetter.Message);

        var ordinaryProperty = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 } = { present: 2 };"));
        Assert.Equal((1, 26, 2353), (ordinaryProperty.Line, ordinaryProperty.Column, ordinaryProperty.Code));
        Assert.Equal(presentMessage, ordinaryProperty.Message);

        var methodProperty = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "const { absent = 1 } = { present() { return 2; } };"));
        Assert.Equal((1, 26, 2353), (methodProperty.Line, methodProperty.Column, methodProperty.Code));
        Assert.Equal(presentMessage, methodProperty.Message);
    }
}
