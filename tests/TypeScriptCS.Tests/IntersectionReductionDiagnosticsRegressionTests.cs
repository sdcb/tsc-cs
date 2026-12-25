namespace TypeScriptCS.Tests;

public sealed class IntersectionReductionDiagnosticsRegressionTests
{
    [Fact]
    public void InstanceofConflictReductionReportsMissingPropertyChain()
    {
        const string source = """
            interface Payload { enabled: string; count: number; }
            class Flagged { enabled = true; }
            declare let value: Payload;
            if (value instanceof Flagged) {
                value.enabled;
                value.missing;
                const assignable: string = value;
            }
            const count: number = value.count;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2339, diagnostic.Code));
        Assert.Equal(
            "Property 'enabled' does not exist on type 'never'.\n" +
            "  The intersection 'Payload & Flagged' was reduced to 'never' because property 'enabled' has conflicting types in some constituents.",
            diagnostics[0].Message);
        Assert.Equal(
            "Property 'missing' does not exist on type 'never'.\n" +
            "  The intersection 'Payload & Flagged' was reduced to 'never' because property 'enabled' has conflicting types in some constituents.",
            diagnostics[1].Message);
    }

    [Fact]
    public void PlainNeverPropertyAccessHasNoReductionChain()
    {
        const string source = """
            declare const stopped: never;
            stopped.missing;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));

        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal("Property 'missing' does not exist on type 'never'.", diagnostic.Message);
        Assert.DoesNotContain("intersection", diagnostic.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CompatibleInstanceofIntersectionKeepsPropertyAndFlowTypes()
    {
        const string source = """
            interface Payload { count: number; }
            class Compatible { count = 1; }
            declare let value: Payload;
            if (value instanceof Compatible) {
                const count: number = value.count;
            }
            const countAfterBranch: number = value.count;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}

