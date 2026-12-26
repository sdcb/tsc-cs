namespace TypeScriptCS.Tests;

public sealed class HeritageNestedClassExpressionRegressionTests
{
    [Fact]
    public void HeritageTaggedTemplateChecksNestedClassExpressionMembers()
    {
        const string source = """
            declare function tag(strings: TemplateStringsArray, ...values: any[]): any;
            class C extends tag`${class { m() { const x: number = "bad"; } }}` {}
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal(
            (2, 43, 2322, "Type 'string' is not assignable to type 'number'."),
            diagnostic);
    }
}
