namespace TypeScriptCS.Tests;

public sealed class InOperatorOptionalPropertyRegressionTests
{
    [Fact]
    public void OptionalPropertyOnIntersectionDoesNotNarrowTrueBranchToNever()
    {
        const string source = """
            type Payload = Partial<{ a: boolean; b: boolean }> & {
              name?: string;
              values?: { x: number };
              type?: 'change' | 'blur';
            };
            declare const payload: Payload;
            declare const fallback: { x: number };
            declare function consume(
              value: { x: number },
              payload: { name?: string; type?: 'change' | 'blur'; value?: unknown }
            ): void;
            'values' in payload &&
              consume(
                payload.values || fallback,
                payload as { name?: string; type?: 'change' | 'blur'; value?: unknown }
              );
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void OptionalPropertyOnIntersectionPreservesBothBranchesAndMissingMemberDiagnostic()
    {
        const string source = """
            type Payload = Partial<{ enabled: boolean }> & {
              values?: { x: number };
              label: string;
            };
            declare const payload: Payload;
            if ('values' in payload) {
              payload.values?.x;
              payload.label.toUpperCase();
              payload.missing;
            } else {
              payload.label.toUpperCase();
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("'missing'", diagnostic.Message);
    }

    [Fact]
    public void RequiredPropertyOnIntersectionStillNarrowsFalseBranchToNever()
    {
        const string source = """
            type Payload = { values: { x: number }; label: string } & { enabled: boolean };
            declare const payload: Payload;
            if ('values' in payload) {
              payload.values.x;
            } else {
              payload.label;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("'label'", diagnostic.Message);
        Assert.Contains("'never'", diagnostic.Message);
    }
}

