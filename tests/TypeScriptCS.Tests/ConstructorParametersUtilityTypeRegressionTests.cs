namespace TypeScriptCS.Tests;

public sealed class ConstructorParametersUtilityTypeRegressionTests
{
    [Fact]
    public void ResolvesConstructorParametersForDefaultedAndOptionalParameters()
    {
        const string source = """
            class Handler {
              constructor(
                readonly api: { name: string } = { name: 'default' },
                readonly token?: number,
              ) {}
            }

            type Params = ConstructorParameters<typeof Handler>;
            declare const params: Params;
            const first: { name: string } | undefined = params[0];
            const second: number | undefined = params[1];
            const length: number = params.length;
            const mismatch: boolean = params[0];
            void first; void second; void length; void mismatch;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("is not assignable to type 'boolean'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolvesConstructorParametersThroughTupleRestSignatures()
    {
        const string source = """
            class TupleCtor {
              constructor(...args: [label: string, count?: number]) {
                void args;
              }
            }

            type Params = ConstructorParameters<typeof TupleCtor>;
            declare const params: Params;
            const label: string = params[0];
            const count: number | undefined = params[1];
            void label; void count;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
