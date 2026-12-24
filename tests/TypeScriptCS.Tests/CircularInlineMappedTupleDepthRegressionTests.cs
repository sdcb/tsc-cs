namespace TypeScriptCS.Tests;

public sealed class CircularInlineMappedTupleDepthRegressionTests
{
    [Fact]
    public void ReportsExcessiveInstantiationForInlineMappedRecursiveTuple()
    {
        // Reduced from tests/cases/compiler/circularInlineMappedGenericTupleTypeNoCrash.ts.
        // Mapping a tuple whose variadic rest element is the mapped source variable itself
        // re-enters the same inline mapped tuple instantiation until the depth limit is hit.
        const string source = """
            class Foo<T extends readonly unknown[]> {
              constructor(x: { [P in keyof T]: "abc" }) {}
              add() {
                return new Foo<[...T, "abc"]>(null as any);
              }
            }
            """;

        Assert.Equal(
            [(4, 12, 2589, "Type instantiation is excessively deep and possibly infinite.")],
            TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", sortByFile: false));
    }

    [Fact]
    public void PreservesArgumentMismatchForFiniteMappedTupleInstantiation()
    {
        const string source = """
            type Boxified<T extends readonly unknown[]> = { [P in keyof T]: { bar: T[P] } };
            declare function take<T extends readonly unknown[]>(value: Boxified<T>): void;
            declare const value: Boxified<[string, number]>;
            take<[string, boolean]>(value);
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 25, 2345), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }
}

