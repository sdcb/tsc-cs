namespace TypeScriptCS.Tests;

public sealed class GlobalThisPropertyNarrowingRegressionTests
{
    [Fact]
    public void EqualityNarrowingAppliesToGlobalThisProperties()
    {
        const string source = """
            declare var issuedWarnings: undefined | Set<string | undefined>;
            if (globalThis.issuedWarnings != null) {
              const values = [...globalThis.issuedWarnings];
              void values;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2021", strict: true));
    }
}
