namespace TypeScriptCS.Tests;

public sealed class ReadonlyPropertyNarrowingAliasRegressionTests
{
    [Fact]
    public void ReadonlyPropertyAliasNarrowsOriginalPropertyInTrueBranch()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare const obj: { readonly a?: string };
            const hasA = obj.a;
            if (hasA) {
              obj.a.toUpperCase();
            }
            """));
    }

    [Fact]
    public void MutablePropertyAliasDoesNotNarrowOriginalProperty()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            declare const obj: { a?: string };
            const hasA = obj.a;
            if (hasA) {
              obj.a.toUpperCase();
            }
            """));
        Assert.Equal(18048, diagnostic.Code);
        Assert.Contains("'obj.a' is possibly 'undefined'.", diagnostic.Message);
    }
}

