namespace TypeScriptCS.Tests;

public sealed class LogicalConstantAlternativesRegressionTests
{
    [Fact]
    public void RightConstantMakesLogicalAlternativeBranchesUnreachable()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            let x: string | number = 1;
            declare let flag: boolean;
            if (flag || true) {} else { x = "s"; }
            x.toFixed();
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            let x: string | number = 1;
            declare let flag: boolean;
            if (flag && false) { x = "s"; }
            x.toFixed();
            """));
    }

    [Fact]
    public void RightConstantStillNarrowsLiveLogicalBranch()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare let flag: boolean;
            if (flag && true) {} else { const f: false = flag; }
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare let flag: boolean;
            if (flag || false) { const t: true = flag; }
            """));
    }

    [Fact]
    public void ImpossibleElseBranchUsesDeclaredFlowType()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare let flag: boolean;
            if (flag || true) {} else { const f: false = flag; }
            """));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'boolean' is not assignable to type 'false'.", diagnostic.Message);
    }

    [Fact]
    public void ParenthesizedRightConstantsFollowDirectLiteralBinderSemantics()
    {
        var andDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare let flag: boolean;
            if (flag && (true)) {} else { const f: false = flag; }
            """));
        Assert.Equal(2322, andDiagnostic.Code);
        Assert.Equal("Type 'boolean' is not assignable to type 'false'.", andDiagnostic.Message);

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare let flag: boolean;
            if (flag || (true)) {} else { const f: false = flag; }
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare let flag: boolean;
            if (flag && (false)) { const t: true = flag; }
            """));
    }

    [Fact]
    public void UnreachableThenBranchKeepsDeclaredFlowType()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare let flag: boolean;
            if (flag && false) { const t: true = flag; }
            """));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'boolean' is not assignable to type 'true'.", diagnostic.Message);
    }
}

