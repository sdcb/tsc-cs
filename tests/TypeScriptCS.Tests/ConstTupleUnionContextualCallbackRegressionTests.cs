namespace TypeScriptCS.Tests;

public sealed class ConstTupleUnionContextualCallbackRegressionTests
{
    [Fact]
    public void ContextualizesMapCallbackAfterConstTupleUnionIsArrayGuard()
    {
        const string source = """
            const descriptions = ['a', 'b'] as const;
            type Description = typeof descriptions[number];

            declare function isArray<T = unknown>(
              value: unknown,
              assertion?: (value: T) => value is T,
            ): value is T[];
            declare function unique<T>(values: T[]): T[];

            function format(expectedType: Description | Description[]) {
              return unique(
                (isArray(expectedType) ? expectedType : [expectedType])
                  .map(value => `\`${value}\``),
              );
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void PreservesConstTupleLiteralInGuardedConditionalArray()
    {
        const string source = """
            const descriptions = ['a'] as const;
            type Description = typeof descriptions[number];
            declare const expectedType: Description | Description[];
            const values = Array.isArray(expectedType) ? expectedType : [expectedType];
            values[0] = 'b';
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("\"a\"", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("string", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StillReportsUncontextualizedArrayCallbackParameter()
    {
        const string source = """
            const callbacks = [value => value];
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(7006, diagnostic.Code);
        Assert.Contains("Parameter 'value' implicitly has an 'any' type.", diagnostic.Message, StringComparison.Ordinal);
    }
}
