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

    [Fact]
    public void LocalAnyAssignmentTargetsReportPrivateIdentifiersOutsideClassBodies()
    {
        const string source = """
            let outer: any;
            function write() {
              let receiver: any;
              receiver.#local = 1;
              outer.#shadowed = 1;
              {
                let outer = {};
              }
              [receiver.#destructured] = [1];
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [
                (4, 12, 18016, "Private identifiers are not allowed outside class bodies."),
                (5, 9, 18016, "Private identifiers are not allowed outside class bodies."),
                (9, 13, 18016, "Private identifiers are not allowed outside class bodies."),
            ],
            diagnostics);
    }

    [Fact]
    public void KnownLocalReceiversKeepOrdinaryPrivatePropertyDiagnostics()
    {
        const string source = """
            function write() {
              let receiver = {};
              receiver.#missing = 1;
              let typed: { x: number };
              typed.#alsoMissing = 1;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [
                (3, 12, 2339, "Property '#missing' does not exist on type '{}'."),
                (5, 3, 2454, "Variable 'typed' is used before being assigned."),
                (5, 9, 2339, "Property '#alsoMissing' does not exist on type '{ x: number; }'."),
            ],
            diagnostics);
    }
}
