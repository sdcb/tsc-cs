namespace TypeScriptCS.Tests;

public sealed class FunctionObjectAssignabilityTests
{
    [Fact]
    public void ClassConstructorSatisfiesNamedObjectShape()
    {
        const string source = """
            class HTTPError {}
            const descriptor: {name: string} = HTTPError;
            const length: {length: number} = HTTPError;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void ClassConstructorStillChecksSyntheticMemberTypes()
    {
        const string source = """
            class HTTPError {}
            const wrong: {name: number} = HTTPError;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
    }
}
