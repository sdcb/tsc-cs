namespace TypeScriptCS.Tests;

public sealed class ExcessiveDepthDiagnosticsRegressionTests
{
    [Fact]
    public void DoesNotReportExcessiveDepthForDeferredAliasInSpeculativeConditionalBranch()
    {
        // Reduced from ts-pattern's IsMatching.ts union branch. Recursive is active when
        // IsMatching is first instantiated, so the branch walk sees a deferred alias argument
        // even though real conditional evaluation does not re-enter the active instantiation.
        const string source = """
            type UnionToIntersection<union> = (
              union extends unknown ? (arg: union) => 0 : never
            ) extends (arg: infer intersection) => 0
              ? intersection
              : never;
            type IsUnion<a> = [a] extends [UnionToIntersection<a>] ? false : true;
            type Recursive<P, I> = P extends { x: infer N } ? IsMatching<unknown, Recursive<N, I>> : I;
            type IsMatching<a, b> = true extends IsUnion<a> | IsUnion<b>
              ? true extends (b extends any ? (a extends any ? IsMatching<a, b> : never) : never)
                ? true
                : false
              : false;
            type Result = Recursive<{ x: { x: string } }, unknown>;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void PreservesExcessiveDepthForGenuineRecursiveConditionalInstantiation()
    {
        const string source = """
            type Loop<T> = T extends any ? Loop<T> : never;
            type Result = Loop<string>;
            """;

        Assert.Equal(
            [(2, 15, 2589, "Type instantiation is excessively deep and possibly infinite.")],
            TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", sortByFile: false));
    }

    [Fact]
    public void PreservesExcessiveDepthForGenuineRecursiveMappedInstantiation()
    {
        const string source = """
            type Circular<T> = { [P in keyof T]: Circular<T> };
            type Tuple = [number, number, number, number];
            function take(value: Circular<Tuple>): Tuple { return value; }
            """;

        Assert.Equal(
            [(3, 22, 2589, "Type instantiation is excessively deep and possibly infinite.")],
            TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", sortByFile: false));
    }

    [Fact]
    public void PreservesExcessiveDepthInsideGenericConditionalBranchDiagnosticPass()
    {
        const string source = """
            type Loop<T> = T extends any ? Loop<T> : never;
            type Choose<T> = T extends true ? Loop<string> : never;
            declare const value: Choose<true>;
            """;

        Assert.Equal(
            [(2, 35, 2589, "Type instantiation is excessively deep and possibly infinite.")],
            TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", sortByFile: false));
    }
}
