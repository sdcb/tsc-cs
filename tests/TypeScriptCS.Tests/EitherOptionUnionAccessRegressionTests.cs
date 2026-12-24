namespace TypeScriptCS.Tests;

public sealed class EitherOptionUnionAccessRegressionTests
{
    [Fact]
    public void EitherOptionUnionAllowsAccessToEitherBranchProperty()
    {
        const string source = """
            type EitherOption<T> = {
              [K in keyof T]: { [P in K]: T[P] } & Partial<Record<Exclude<keyof T, K>, never>>;
            }[keyof T];
            declare const config: EitherOption<{ first: string; second: number }> | undefined;
            const first: string | undefined = config?.first;
            const second: number | undefined = config?.second;
            void first; void second;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void EitherOptionUnionStillRejectsMissingProperty()
    {
        const string source = """
            type EitherOption<T> = {
              [K in keyof T]: { [P in K]: T[P] } & Partial<Record<Exclude<keyof T, K>, never>>;
            }[keyof T];
            declare const config: EitherOption<{ first: string; second: number }> | undefined;
            const missing = config?.missing;
            void missing;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("Property 'missing' does not exist on type 'EitherOption<{ first: string; second: number; }> | undefined'.", diagnostic.Message);
    }
}

