namespace TypeScriptCS.Tests;

public sealed class OptionalPropertyRelationRegressionTests
{
    [Fact]
    public void OptionalSourcePropertyDoesNotSatisfyRequiredPropertyOrConditionalPattern()
    {
        const string source = """
            interface MayLackX { x?: number; }
            interface NeedsX { x: number; }
            declare const mayLackX: MayLackX;
            const needsX: NeedsX = mayLackX;
            type Match = MayLackX extends { x: infer R } ? R : 'none';
            declare const match: Match;
            const resolved: 'none' = match;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source, strict: true));
        Assert.Equal((4, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type 'MayLackX' is not assignable to type 'NeedsX'.\n" +
            "  Types of property 'x' are incompatible.\n" +
            "    Type 'number | undefined' is not assignable to type 'number'.\n" +
            "      Type 'undefined' is not assignable to type 'number'.",
            diagnostic.Message);
    }

    [Fact]
    public void OptionalReactManagedAttributeShapeDoesNotMatchRequiredPatterns()
    {
        const string source = """
            interface ComponentShape<P> {
              (props: P): unknown;
              propTypes?: any;
              defaultProps?: Partial<P>;
            }
            type Managed<C, P> = C extends { propTypes: infer T; defaultProps: infer D }
              ? 'managed'
              : C extends { propTypes: infer T }
                ? 'propTypes'
                : C extends { defaultProps: infer D }
                  ? 'defaults'
                  : P;
            type Props = { onFocus?: (event: { x: number }) => void };
            declare const Component: ComponentShape<Props>;
            type Resolved = Managed<typeof Component, Props>;
            declare const resolved: Resolved;
            const handler = resolved.onFocus;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, strict: true));
    }

    [Fact]
    public void ExactOptionalOptionReportsOptionalVersusRequiredTrace()
    {
        const string source = """
            interface OptionalAny { x?: any; }
            interface NeedsAny { x: any; }
            interface MayLackX { x?: number; }
            interface NeedsX { x: number; }
            declare const optionalAny: OptionalAny;
            declare const mayLackX: MayLackX;
            const needsAny: NeedsAny = optionalAny;
            const needsX: NeedsX = mayLackX;
            type MatchAny = OptionalAny extends { x: infer T } ? 'yes' : 'no';
            type MatchX = MayLackX extends { x: infer T } ? 'yes' : 'no';
            declare const matchAny: MatchAny;
            declare const matchX: MatchX;
            const resolvedAny: 'no' = matchAny;
            const resolvedX: 'no' = matchX;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            strict: true,
            exactOptionalPropertyTypes: true);
        Assert.Equal([(7, 7, 2322), (8, 7, 2322)], diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Equal(
            "Type 'OptionalAny' is not assignable to type 'NeedsAny'.\n" +
            "  Property 'x' is optional in type 'OptionalAny' but required in type 'NeedsAny'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Type 'MayLackX' is not assignable to type 'NeedsX'.\n" +
            "  Property 'x' is optional in type 'MayLackX' but required in type 'NeedsX'.",
            diagnostics[1].Message);
    }

    [Fact]
    public void SpreadOfOptionalPartialKeepsRequiredPropertyWhenExactOptionalEnabled()
    {
        const string source = """
            interface State { delay: number; }
            declare const previous: State;
            declare const next: Partial<State>;
            const merged: State = {...previous, ...next};
            const missing: State = {...next};
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            source,
            strict: true,
            exactOptionalPropertyTypes: true,
            sortByFile: false));
        Assert.Equal((5, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type '{ delay?: number; }' is not assignable to type 'State'.\n" +
            "  Property 'delay' is optional in type '{ delay?: number; }' but required in type 'State'.",
            diagnostic.Message);
    }

    [Fact]
    public void ReportsWeakTypeCommonPropertyFailures()
    {
        const string source = """
            interface Weak { a?: number; }
            let objectSource = { c: 2 };
            let objectTarget: Weak = objectSource;
            let functionSource = () => 1;
            let functionTarget: Weak = functionSource;
            let literalTarget: Weak = 1;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, strict: true);
        Assert.Equal(
            [(3, 5, 2559), (5, 5, 2559), (6, 5, 2559)],
            diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Equal(
            "Type '{ c: number; }' has no properties in common with type 'Weak'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Type '() => number' has no properties in common with type 'Weak'.",
            diagnostics[1].Message);
        Assert.Equal(
            "Type '1' has no properties in common with type 'Weak'.",
            diagnostics[2].Message);
    }
}
