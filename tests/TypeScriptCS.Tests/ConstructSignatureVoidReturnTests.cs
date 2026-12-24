namespace TypeScriptCS.Tests;

public sealed class ConstructSignatureVoidReturnTests
{
    [Fact]
    public void AllowsGenericConstructSignatureAssignableToVoidReturn()
    {
        const string source = """
            interface A {
              a: new (x: number) => void;
            }
            interface I extends A {
              a: new <T>(x: T) => T;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void RejectsMismatchedNonVoidConstructReturnType()
    {
        const string source = """
            interface A {
              a: new (x: number) => string;
            }
            interface I extends A {
              a: new <T>(x: T) => T;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2015"));
        Assert.Equal(2430, diagnostic.Code);
    }
}
