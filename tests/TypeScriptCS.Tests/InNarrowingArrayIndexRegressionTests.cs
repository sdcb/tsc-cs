namespace TypeScriptCS.Tests;

public sealed class InNarrowingArrayIndexRegressionTests
{
    [Fact]
    public void InNarrowingDoesNotSynthesizeMissingNumericArrayProperties()
    {
        var tuple = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const t: [string];
            if ("5" in t) {
              const rec: { 5: unknown } = t;
            }
            """));
        Assert.Equal((3, 9), (tuple.Line, tuple.Column));
        Assert.Contains(tuple.Code, new[] { 2322, 2741 });

        var array = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const a: number[];
            if ("3000000000" in a) {
              const rec: { "3000000000": unknown } = a;
            }
            """));
        Assert.Equal((3, 9), (array.Line, array.Column));
        Assert.Contains(array.Code, new[] { 2322, 2741 });
    }

    [Fact]
    public void KnownArrayAndTupleInPropertiesRemainValid()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare const t: [string];
            if ("0" in t) {
              const copy: [string] = t;
            }
            if ("length" in t) {
              const length: number = t.length;
            }
            if ("5" in t) {
              t[0].toUpperCase();
            } else {
              t[0].toUpperCase();
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare const a: number[];
            if ("map" in a) {
              const copy: number[] = a;
            }
            if ("0" in a) {
              const copy: number[] = a;
            }
            """));
    }
}
