namespace TypeScriptCS.Tests;

public sealed class HeldoutV7AssertionTypeParameterTests
{
    [Fact]
    public void UnconstrainedTypeParameterAllowsNullAssertion()
    {
        const string source = """
            function f<T>(x: T) {
                return <T>null;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void ConstrainedTypeParameterRejectsNullAssertion()
    {
        const string source = """
            function f<T extends string>(x: T) {
                return <T>null;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source, target: "es2015");

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2352, diagnostic.Code);
    }
}
