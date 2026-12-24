namespace TypeScriptCS.Tests;

public sealed class ContextualTypePropagationRegressionTests
{
    [Fact]
    public void LogicalOrContextualizesFallbackCallbacks()
    {
        const string source = """
            declare const maybeFn: ((value: string) => string) | undefined;
            export const fn = maybeFn || (value => value.toUpperCase());
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void LogicalOrKeepsTypedArrayElementBeforeSpread()
    {
        const string source = """
            declare const auto: {
              overflows?: Array<{ placement: 'top' | 'bottom'; overflows: number[] }>;
            } | undefined;
            export function sortOverflows() {
              const all = [
                ...(auto?.overflows || []),
                { placement: 'top' as const, overflows: [1, 2] },
              ];
              const amount = ({ overflows }: (typeof all)[number]) =>
                overflows[0] + overflows[1];
              return all.sort((a, b) => amount(a) - amount(b));
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void TrailingEmptyArrayUsesOtherConditionalBranchType()
    {
        const string source = """
            declare const maybe: string[] | undefined;
            const values = maybe ? maybe : [];
            const rejected: never = values;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'string[]' is not assignable to type 'never'.", diagnostic.Message);
        Assert.DoesNotContain("any[]", diagnostic.Message);
    }
}
