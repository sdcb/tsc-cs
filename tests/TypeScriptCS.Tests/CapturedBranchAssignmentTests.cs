namespace TypeScriptCS.Tests;

public sealed class CapturedBranchAssignmentTests
{
    [Fact]
    public void CapturedLocalAssignedInConditionalBranchDoesNotReportUnassigned()
    {
        const string source = """
            export {};
            function outer() {
                let hasLanded = false;
                return function inner(flag: boolean) {
                    if (flag) {
                        hasLanded = true;
                        if (!flag) return;
                    }
                    if (flag) {
                        hasLanded = false;
                    }
                    return hasLanded;
                };
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }
}
