namespace TypeScriptCS.Tests;

public sealed class DeclareGlobalNameCollisionTests
{
    [Fact]
    public void LocalGlobalBindingDoesNotCollideWithGlobalAugmentation()
    {
        const string source = """
            export {};
            const global = 1;
            declare global {
                interface Array<T> { marker?: T; }
            }
            const values: number[] = [];
            values.marker = global;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }
}
