namespace TypeScriptCS.Tests;

public sealed class HeldoutV7NonNullAssertionTests
{
    [Fact]
    public void NullishNarrowedNonNullAssertionDoesNotCascadePropertyErrors()
    {
        const string source = """
            function f() {
                let x: string | undefined | null;
                x = undefined;
                x!.slice();
                x = null;
                x!.slice();
                x = <undefined | null>undefined;
                x!.slice();
                x = <string | undefined>"";
                x!.slice();
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }
}
