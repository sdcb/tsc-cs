namespace TypeScriptCS.Tests;

public sealed class VoidTruthinessRegressionTests
{
    [Fact]
    public void IfConditionRejectsVoidExpression()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare let value: void;
            if (value) {}
            """,
            target: "esnext",
            strict: true));

        Assert.Equal((2, 5, 1345), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    [Fact]
    public void LoopAndConditionalConditionsRejectVoidExpressions()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare let value: void;
            while (value) {}
            for (; value;) {}
            const result = value ? 1 : 2;
            do {} while (value);
            """,
            target: "esnext",
            strict: true);

        Assert.Equal(
            [(2, 8, 1345), (3, 8, 1345), (4, 16, 1345), (5, 14, 1345)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)));
    }

    [Fact]
    public void NonVoidConditionsRemainAccepted()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare let value: boolean;
            if (value) {}
            while (value) {}
            for (; value;) {}
            const result = value ? 1 : 2;
            do {} while (value);
            """,
            target: "esnext",
            strict: true));
    }
}
