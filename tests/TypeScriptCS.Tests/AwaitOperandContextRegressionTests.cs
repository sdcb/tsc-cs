namespace TypeScriptCS.Tests;

public sealed class AwaitOperandContextRegressionTests
{
    [Fact]
    public void AwaitInfersPromiseTypeFromContextualOperandType()
    {
        const string source = """
            declare function load(): Promise<Response>;
            async function inferred(): Promise<Response> {
              return await new Promise((resolve, reject) => {
                load().then(response => resolve(response)).catch(reject);
              });
            }
            async function valueContext() {
              const value: number = await new Promise(resolve => resolve(1));
              return value;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, strict: true));
    }

    [Fact]
    public void AwaitContextStillReportsRealMismatch()
    {
        const string source = """
            async function wrong() {
              const value: string = await new Promise<number>(resolve => resolve(1));
              return value;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, strict: true));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("number", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("string", diagnostic.Message, StringComparison.Ordinal);
    }
}
