namespace TypeScriptCS.Tests;

public sealed class DestructuringTupleProjectionRegressionTests
{
    [Fact]
    public void AssignmentMiddleRestProjectsBecomingRestUnion()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [number, ...string[], boolean];
            let middle: string;
            let tail: boolean;
            [, middle, tail] = source;
            void [middle, tail];
            """);

        Assert.Equal(
            [
                (4, 4, 2322, "Type 'string | boolean' is not assignable to type 'string'.\n  Type 'boolean' is not assignable to type 'string'."),
                (4, 12, 2322, "Type 'string | boolean' is not assignable to type 'boolean'.\n  Type 'string' is not assignable to type 'boolean'."),
            ],
            diagnostics);
    }

    [Fact]
    public void DeclarationMiddleRestAndRestSlicePreserveTrailingElement()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [number, ...string[], boolean];
            const [head, middle, tail] = source;
            const tailCheck: string = tail;
            const [head2, ...rest] = source;
            const restCheck: [...string[], boolean] = rest;
            void [head, middle, tail, tailCheck, head2, rest, restCheck];
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type 'string | boolean' is not assignable to type 'string'.\n  Type 'boolean' is not assignable to type 'string'.",
            diagnostic.Message);
    }

    [Fact]
    public void ReadonlyTupleRestSlicesAreMutable()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const frozen: readonly [number, number];
            let values: number[];
            [...values] = frozen;
            const selected = values[2];
            const [...declaredValues] = frozen;
            const check: number[] = declaredValues;
            declare const fixed: [number, number];
            let fixedValues: number[];
            [...fixedValues] = fixed;
            fixedValues[2].toFixed();
            void [values, selected, declaredValues, check, fixedValues];
            """));
    }

    [Fact]
    public void TupleRestSlicePastFixedPrefixUsesRestUnionArray()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [number, ...string[], boolean];
            let head: number;
            let middle: string | boolean;
            let rest: string[];
            [head, middle, ...rest] = source;
            void [head, middle, rest];
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((5, 19, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type '(string | boolean)[]' is not assignable to type 'string[]'.\n  Type 'string | boolean' is not assignable to type 'string'.\n    Type 'boolean' is not assignable to type 'string'.",
            diagnostic.Message);
    }

    [Fact]
    public void DeclarationRestSlicePastFixedPrefixUsesRestUnionArray()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [number, ...string[], boolean];
            const [head, middle, ...rest] = source;
            const narrow: string[] = rest;
            void [head, middle, rest, narrow];
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type '(string | boolean)[]' is not assignable to type 'string[]'.\n  Type 'string | boolean' is not assignable to type 'string'.\n    Type 'boolean' is not assignable to type 'string'.",
            diagnostic.Message);
    }

    [Fact]
    public void StringNoUncheckedIndexedAccessAddsUndefinedToElementsOnly()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const text: string;
            let first: string;
            [first] = text;
            const [declaredFirst] = text;
            const strict: string = declaredFirst;
            void [first, declaredFirst, strict];
            """, noUncheckedIndexedAccess: true);

        Assert.Equal(
            [
                (3, 2, 2322, "Type 'string | undefined' is not assignable to type 'string'.\n  Type 'undefined' is not assignable to type 'string'."),
                (5, 7, 2322, "Type 'string | undefined' is not assignable to type 'string'.\n  Type 'undefined' is not assignable to type 'string'."),
            ],
            diagnostics);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const items: number[];
            let copy: number[];
            [...copy] = items;
            const [...declaredCopy] = items;
            void [copy, declaredCopy];
            """, noUncheckedIndexedAccess: true));
    }

    [Fact]
    public void UnionOfFixedTuplesReportsMissingNumericPropertyInBindingPaths()
    {
        const string message = "Property '2' does not exist on type '[string, number] | [string, boolean]'.";

        var assignment = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [string, number] | [string, boolean];
            let first: string;
            let second: number | boolean;
            let third: undefined;
            [first, second, third] = source;
            void [first, second, third];
            """));
        Assert.Equal((5, 17, 2339), (assignment.Line, assignment.Column, assignment.Code));
        Assert.Equal(message, assignment.Message);

        var declaration = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [string, number] | [string, boolean];
            const [first, second, third] = source;
            void [first, second, third];
            """));
        Assert.Equal((2, 23, 2339), (declaration.Line, declaration.Column, declaration.Code));
        Assert.Equal(message, declaration.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [string, number] | [string, boolean];
            const [first, second, third = undefined] = source;
            void [first, second, third];
            """));
    }

    [Fact]
    public void UnionTupleProjectionControlsAvoidOverDiagnosis()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const unequal: [string, number, boolean] | [string, number];
            let a: string;
            let b: number;
            let c: boolean | undefined;
            [a, b, c] = unequal;
            declare const variable: [string, ...number[]] | [string, ...boolean[]];
            let x: string;
            let y: number | boolean;
            let z: number | boolean;
            [x, y, z] = variable;
            declare const mixed: [number, string] | number[];
            let head: number;
            [head] = mixed;
            declare const variableAndFixed: [number, ...Date[]] | [boolean, string];
            let firstDate: number | boolean;
            let secondDate: Date | string;
            let thirdDate: Date | undefined;
            [firstDate, secondDate, thirdDate] = variableAndFixed;
            void [a, b, c, x, y, z, head, firstDate, secondDate, thirdDate];
            """));
    }

    [Fact]
    public void MixedTupleArrayUnionUsesPropertyAndIndexSignatureProjection()
    {
        var noFixedProperty = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [number, ...string[]] | string[];
            let second: string;
            [, second] = source;
            void second;
            """));
        Assert.Equal((3, 4, 2322), (noFixedProperty.Line, noFixedProperty.Column, noFixedProperty.Code));
        Assert.Equal(
            "Type 'string | number' is not assignable to type 'string'.\n  Type 'number' is not assignable to type 'string'.",
            noFixedProperty.Message);

        var noFixedPropertyNui = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [number, ...string[]] | string[];
            let second: string | number;
            [, second] = source;
            void second;
            """, noUncheckedIndexedAccess: true));
        Assert.Equal((3, 4, 2322), (noFixedPropertyNui.Line, noFixedPropertyNui.Column, noFixedPropertyNui.Code));
        Assert.Equal(
            "Type 'string | number | undefined' is not assignable to type 'string | number'.\n  Type 'undefined' is not assignable to type 'string | number'.",
            noFixedPropertyNui.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [number, ...Date[]] | [boolean, string] | number[];
            let second: Date | string | number;
            [, second] = source;
            void second;
            """, noUncheckedIndexedAccess: true));
    }

    [Fact]
    public void UnionTupleFixedPropertySuppressesNoUncheckedUndefined()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const fused: [string, ...number[]] | [string, number, boolean];
            let first: string;
            let second: number;
            let third: number | boolean;
            [first, second, third] = fused;
            declare const dateFused: [number, ...Date[]] | [boolean, string];
            let firstDate: number | boolean;
            let secondDate: Date | string;
            [firstDate, secondDate] = dateFused;
            void [first, second, third, firstDate, secondDate];
            """, noUncheckedIndexedAccess: true));

        var variableOnly = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [string, ...number[]] | [string, ...boolean[]];
            let third: number | boolean;
            [, , third] = source;
            void third;
            """, noUncheckedIndexedAccess: true));
        Assert.Equal((3, 6, 2322), (variableOnly.Line, variableOnly.Column, variableOnly.Code));
        Assert.Equal(
            "Type 'number | boolean | undefined' is not assignable to type 'number | boolean'.\n  Type 'undefined' is not assignable to type 'number | boolean'.",
            variableOnly.Message);
    }

    [Fact]
    public void ParameterAndLocalBindingsUseSharedTupleProjection()
    {
        var parameterTuple = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            function f([a, b, c]: [string, number]) { void [a, b, c]; }
            void f;
            """));
        Assert.Equal((1, 19, 2493), (parameterTuple.Line, parameterTuple.Column, parameterTuple.Code));
        Assert.Equal(
            "Tuple type '[string, number]' of length '2' has no element at index '2'.",
            parameterTuple.Message);

        var localUnion = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const source: [string, number] | [string, boolean];
            function f() {
              const [a, b, c] = source;
              void [a, b, c];
            }
            void f;
            """));
        Assert.Equal((3, 16, 2339), (localUnion.Line, localUnion.Column, localUnion.Code));
        Assert.Equal(
            "Property '2' does not exist on type '[string, number] | [string, boolean]'.",
            localUnion.Message);
    }

    [Fact]
    public void AnyRestAssignmentIsAnyArrayButDeclarationRemainsAny()
    {
        var assignment = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: any;
            let target: [number, string];
            [...target] = value;
            void target;
            """));
        Assert.Equal((3, 5, 2322), (assignment.Line, assignment.Column, assignment.Code));
        Assert.Equal(
            "Type 'any[]' is not assignable to type '[number, string]'.\n  Target requires 2 element(s) but source may have fewer.",
            assignment.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: any;
            const [...declared] = value;
            const ok: [number, string] = declared;
            void [declared, ok];
            """));
    }
}
