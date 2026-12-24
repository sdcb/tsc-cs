namespace TypeScriptCS.Tests;

public sealed class DiagnosticDirectiveTests
{
    [Fact]
    public void ExpectErrorSuppressesNextLineAndReportsUnusedDirectives()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics(
            "// @ts-expect-error\nconst value: number = 'bad';\n",
            target: "es2022"));

        Assert.Empty(TestCompiler.CompileDiagnostics(
            "// @ts-expect-error\n\nconst value: number = 'bad';\n",
            target: "es2022"));

        var unused = TestCompiler.CompileDiagnosticsWithPositions(
            "  // @ts-expect-error\nconst value = 1;\n",
            target: "es2022",
            sortByFile: false);
        var diagnostic = Assert.Single(unused);
        Assert.Equal((1, 3, 2578), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Unused '@ts-expect-error' directive.", diagnostic.Message);
    }

    [Fact]
    public void IgnoreDirectiveSuppressesErrorsWithoutUnusedWarning()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics(
            "// @ts-ignore\nconst value: number = 'bad';\n",
            target: "es2022"));
        Assert.Empty(TestCompiler.CompileDiagnostics(
            "// @ts-ignore\nconst value = 1;\n",
            target: "es2022"));
    }
}
