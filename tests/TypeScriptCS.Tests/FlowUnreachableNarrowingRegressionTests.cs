namespace TypeScriptCS.Tests;

public sealed class FlowUnreachableNarrowingRegressionTests
{
    [Fact]
    public void UnreachableBranchDoesNotCarryOuterNarrowingIntoNestedChecks()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare let flag: boolean;
            if (flag && false) {
              if (flag) {
                const narrowed: true = flag;
              }
            }
            """,
            target: "esnext",
            strict: true));

        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'boolean' is not assignable to type 'true'.", diagnostic.Message);
    }

    [Fact]
    public void ReachableNestedBooleanCheckStillNarrowsToTrue()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare let flag: boolean;
            if (flag) {
              if (flag) {
                const narrowed: true = flag;
              }
            }
            """,
            target: "esnext",
            strict: true));
    }
}
