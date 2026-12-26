namespace TypeScriptCS.Tests;

public sealed class TopLevelDefiniteAssignmentRegressionTests
{
    private const string UsedBeforeAssigned = "Variable '{0}' is used before being assigned.";

    [Fact]
    public void TopLevelNamedObjectAndTupleReadsReportTs2454()
    {
        Assert.Equal(
            [(2, 1, 2454, string.Format(UsedBeforeAssigned, "pair"))],
            Compile("""
                let pair: [number, number];
                pair[0];
                """));

        Assert.Equal(
            [(4, 5, 2454, string.Format(UsedBeforeAssigned, "h"))],
            Compile("""
                interface Handler {}
                function use(handler: Handler) {}
                let h: Handler;
                use(h);
                """));

        Assert.Equal(
            [(3, 1, 2454, string.Format(UsedBeforeAssigned, "x"))],
            Compile("""
                class C {}
                let x: C;
                x;
                """));
    }

    [Fact]
    public void TopLevelDefiniteAssignmentControlsRemainAligned()
    {
        Assert.Empty(Compile("""
            let pair: [number, number];
            pair = [1, 2];
            pair[0];
            """));

        Assert.Equal(
            [(3, 11, 2454, string.Format(UsedBeforeAssigned, "x"))],
            Compile("""
                class C {}
                let x: C;
                const y = x;
                """));

        Assert.Equal(
            [(2, 1, 2454, string.Format(UsedBeforeAssigned, "obj"))],
            Compile("""
                let obj: { a: number };
                obj;
                """));

        Assert.Equal(
            [(2, 1, 2454, string.Format(UsedBeforeAssigned, "value"))],
            Compile("""
                let value: number;
                value;
                """));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false);
}
