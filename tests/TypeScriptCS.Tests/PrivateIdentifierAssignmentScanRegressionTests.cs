namespace TypeScriptCS.Tests;

public sealed class PrivateIdentifierAssignmentScanRegressionTests
{
    [Fact]
    public void ForInOfTargetsAndObjectLiteralMethodsCheckPrivateAssignments()
    {
        const string source = """
            let x: any;
            for (x.#p of [1]) {}
            for (x.#q in {}) {}
            const o = {
              m() { x.#r = 1; },
              get v() { x.#s = 1; return 0; },
              set v(n: number) { x.#t = n; }
            };
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [
                (2, 8, 18016, "Private identifiers are not allowed outside class bodies."),
                (3, 8, 18016, "Private identifiers are not allowed outside class bodies."),
                (5, 11, 18016, "Private identifiers are not allowed outside class bodies."),
                (6, 15, 18016, "Private identifiers are not allowed outside class bodies."),
                (7, 24, 18016, "Private identifiers are not allowed outside class bodies."),
            ],
            diagnostics);
    }
}
