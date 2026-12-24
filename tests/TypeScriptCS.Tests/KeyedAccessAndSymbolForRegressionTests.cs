namespace TypeScriptCS.Tests;

public sealed class KeyedAccessAndSymbolForRegressionTests
{
    [Fact]
    public void SymbolForConstProducesUniqueSymbolPropertyKey()
    {
        const string source = """
            const matcher = Symbol.for('@example/matcher');
            interface Protocol {
              [matcher](): number;
            }
            declare const protocol: Protocol;
            const literal: { [matcher](): number } = protocol;
            const object = { [matcher]: () => 1 };
            const exact: { [matcher]: () => number } = object;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void IndexedAccessOnDirectNeverRemainsNever()
    {
        const string source = """
            type N = never['value'];
            type Check = [N] extends [never] ? true : false;
            const check: Check = true;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void TemplateLiteralIndexSignatureKeyIsAccepted()
    {
        const string source = """
            type Imports = {
              [key: `#${string}`]: number;
            };
            declare const imports: Imports;
            const value: number | undefined = imports['#foo'];
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }
}
