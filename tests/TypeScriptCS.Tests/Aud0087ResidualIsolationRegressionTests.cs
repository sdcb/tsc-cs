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
}
