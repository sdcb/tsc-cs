namespace TypeScriptCS.Tests;

public sealed class ClassExpressionStaticPrivateNameRegressionTests
{
    [Fact]
    public void StaticMethodsOnAnonymousClassExpressionResolvePrivateNamesThroughThis()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            const C = class {
              static async #bar() { return await Promise.resolve(42); }
              static async foo() {
                const b = await this.#bar();
                return b + (this.#baz().next().value || 0) + ((await this.#qux().next()).value || 0);
              }
              static *#baz() { yield 42; }
              static async *#qux() {
                yield (await Promise.resolve(42));
              }
              async static *#bazBad() { yield 42; }
            };
            """, target: "es2019");

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((11, 9, 1029), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }
}
