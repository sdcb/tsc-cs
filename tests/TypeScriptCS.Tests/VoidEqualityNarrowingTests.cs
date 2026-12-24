namespace TypeScriptCS.Tests;

public sealed class VoidEqualityNarrowingTests
{
    [Fact]
    public void UndefinedEqualityNarrowsVoidUnionConstituent()
    {
        const string source = """
            declare function getResponse(): Response | void;
            let response = getResponse();
            for (;;) {
                if (response === undefined) break;
                response.ok;
                response = getResponse();
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }
}
