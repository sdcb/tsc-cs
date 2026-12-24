namespace TypeScriptCS.Tests;

public sealed class GenericFunctionConstraintCallRegressionTests
{
    [Fact]
    public void AllowsCallingTypeParameterConstrainedToFunction()
    {
        const string source = """
            type Fn = <T extends Function>(f?: T) => void;
            const impl: Fn = (f) => { if (f) { f(); } };
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void TreatsFunctionConstraintCallAsUntypedFunctionCall()
    {
        const string source = """
            function invoke<T extends Function>(fn: T) {
                const result = fn(1, "value");
                const numeric: number = result;
                const text: string = result;
                return text;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void RejectsCallingTypeParameterConstrainedToString()
    {
        const string source = """
            type Fn = <T extends string>(f?: T) => void;
            const impl: Fn = (f) => { if (f) { f(); } };
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2349, diagnostic.Code);
        Assert.Equal(
            "This expression is not callable.\n  Type 'String' has no call signatures.",
            diagnostic.Message);
    }
}

