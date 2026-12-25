namespace TypeScriptCS.Tests;

public sealed class LiteralEqualityNarrowingRegressionTests
{
    [Fact]
    public void StrictLiteralsNarrowPrimitiveTrueBranches()
    {
        const string source = """
            declare const text: string;
            if (text === 'a') {
              const exactText: 'a' = text;
              void exactText;
            }

            declare const numberValue: number;
            if (numberValue === 1) {
              const one: 1 = numberValue;
              void one;
            }

            declare const booleanValue: boolean;
            if (booleanValue === true) {
              const yes: true = booleanValue;
              void yes;
            }

            declare const bigintValue: bigint;
            if (bigintValue === 1n) {
              const oneBig: 1n = bigintValue;
              void oneBig;
            }

            declare const mixed: string | number;
            if (mixed === 'a') {
              const narrowedText: 'a' = mixed;
              void narrowedText;
            }
            if (mixed === 1) {
              const narrowedNumber: 1 = mixed;
              void narrowedNumber;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void OrChainNarrowsStringToLiteralUnion()
    {
        const string source = """
            let target: "'" | '"' | '`' | null = null;
            function test(char: string, other: boolean) {
              if (char === `'` || char === `"` || char === '`') {
                target = char;
              }
              if (other) {
                const c: string = char;
                if (c === 'a' || c === 'b') {
                  const lit: 'a' | 'b' = c;
                  void lit;
                }
              }
            }
            void test;
            void target;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void InequalityDoesNotExcludeOneLiteralFromPrimitive()
    {
        const string source = """
            declare const text: string;
            if (text !== 'a') {
              const general: string = text;
              const exact: 'a' = text;
              void general;
              void exact;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false));
        Assert.Equal(2322, diagnostic.Code);
    }
}
