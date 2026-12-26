namespace TypeScriptCS.Tests;

public sealed class EscapedKeywordParserRegressionTests
{
    [Fact]
    public void EscapedAsyncModifierReportsKeywordEscapeDiagnostic()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            export \u0061sync function f(): Promise<void>;
            """,
            target: "esnext",
            strict: true));

        Assert.Equal((1, 8, 1260), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Keywords cannot contain escape characters.", diagnostic.Message);
    }

    [Fact]
    public void EscapedDeclareModifierReportsKeywordEscapeDiagnostic()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare namespace N {
              export decl\u0061re function f(): void;
            }
            """,
            target: "esnext",
            strict: true));

        Assert.Equal((2, 10, 1260), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    [Fact]
    public void UnescapedAsyncModifierHasNoKeywordEscapeDiagnostic()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            export async function f(): Promise<void> {}
            """,
            target: "esnext",
            strict: true));
    }

    [Fact]
    public void EscapedKeywordSpellingIsDecodedForIdentifierReferences()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            const \u0061sync = 1;
            function f(\u0061sync: number) { return \u0061sync; }
            const o = { \u0061sync: 1 };
            const value = o.\u0061sync;
            """,
            target: "esnext",
            strict: true));
    }
}
