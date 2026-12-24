namespace TypeScriptCS.Tests;

public sealed class DiagnosticDirectiveTests
{
    [Fact]
    public void ExpectErrorSuppressesFollowingLinesIncludingAcrossBlankLine()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics(
            "// @ts-expect-error\nconst value: number = 'bad';\n",
            target: "es2022"));

        Assert.Empty(TestCompiler.CompileDiagnostics(
            "// @ts-expect-error\n\nconst value: number = 'bad';\n",
            target: "es2022"));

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
