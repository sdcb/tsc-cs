namespace TypeScriptCS.Tests;

public sealed class ClassExpressionStaticThisRegressionTests
{
    [Fact]
    public void ClassExpressionStaticAccessorsBindThisToClassValueType()
    {
        const string source = """
            const C = class {
              static other = 1;
              static get value() { return this.other; }
              static set value(v: number) { this.other = v; }
              static method() { return this.other; }
            };
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
