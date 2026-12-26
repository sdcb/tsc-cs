namespace TypeScriptCS.Tests;

public sealed class OptionalCallbackRelationRegressionTests
{
    [Fact]
    public void OptionalCallbackParametersKeepDirectCallbackDiagnosticChain()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode("""
            interface Promise<T> {
                then<U>(onFulfill?: (value: T) => U, onReject?: (reason: any) => U): Promise<U>;
            }
            var a = function then<U>(onFulfill?: (value: string) => U, onReject?: (reason: any) => U): Promise<U> { return null };
            var b = function then<U>(onFulFill?: (value: number) => U, onReject?: (reason: any) => U): Promise<U> { return null };
            a = b;
            """, target: "es2015", strict: true, noErrorTruncation: true);

        Assert.Equal(3, diagnostics.Length);
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2322, diagnostic.Code));
        Assert.Equal(6, diagnostics[2].Line);
        Assert.Contains("Types of parameters 'onFulFill' and 'onFulfill' are incompatible.", diagnostics[2].Message);
        Assert.Contains("Types of parameters 'value' and 'value' are incompatible.", diagnostics[2].Message);
        Assert.DoesNotContain("| undefined", diagnostics[2].Message);
    }
}
