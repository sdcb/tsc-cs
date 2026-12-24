namespace TypeScriptCS.Tests;

public sealed class HeldoutV7IntersectionUnionNarrowingTests
{
    [Fact]
    public void NarrowsIntersectionOfUnionPropertyDiscriminant()
    {
        const string source = """
            interface X {
              a?: { aProp: string };
              b?: { bProp: string };
            }
            type AorB = { a: object; b: undefined } | { a: undefined; b: object };
            declare const q: X & AorB;
            if (q.a !== undefined) {
              q.a.aProp;
            } else {
              q.b.bProp;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            sortByFile: false);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PreservesMissingPropertyDiagnosticsAfterDiscriminantNarrowing()
    {
        const string source = """
            interface X {
              a?: { aProp: string };
              b?: { bProp: string };
            }
            type AorB = { a: object; b: undefined } | { a: undefined; b: object };
            declare const q: X & AorB;
            if (q.a !== undefined) {
              q.a.missing;
            } else {
              q.b.missing;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            sortByFile: false);

        Assert.Equal(
            [(8, 7, 2339), (10, 7, 2339)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
    }
}

