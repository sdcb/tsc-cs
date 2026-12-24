namespace TypeScriptCS.Tests;

public sealed class NonNullableIndexedOptionalRegressionTests
{
    [Fact]
    public void NonNullableRemovesUndefinedFromOptionalIndexedProperties()
    {
        const string source = """
            interface Options {
              fetch?: ((input: Request, init?: RequestInit) => Promise<Response>) | undefined;
              credentials?: 'omit' | 'same-origin' | 'include' | undefined;
            }
            type Fetch = NonNullable<Options['fetch']>;
            type Credentials = NonNullable<Options['credentials']>;
            declare const fetchValue: Fetch;
            declare const credentialValue: Credentials;
            const fetchFn: ((input: Request, init?: RequestInit) => Promise<Response>) | undefined = fetchValue;
            const credential: 'omit' | 'same-origin' | 'include' = credentialValue;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, strict: true));
    }

    [Fact]
    public void RawOptionalIndexedPropertyStillIncludesUndefined()
    {
        const string source = """
            interface Options { credentials?: 'omit' | 'same-origin' | 'include' | undefined; }
            type Raw = Options['credentials'];
            declare const raw: Raw;
            const credential: 'omit' | 'same-origin' | 'include' = raw;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, strict: true));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("undefined", diagnostic.Message, StringComparison.Ordinal);
    }
}
