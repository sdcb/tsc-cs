namespace TypeScriptCS.Tests;

public sealed class BindingPatternGenericContextRegressionTests
{
    [Fact]
    public void GenericIdentityWithBindingPatternContextDoesNotRejectExtraArgumentProperties()
    {
        const string source = """
            declare function make<T>(x: T): T;
            const { a } = make({ a: 1, b: 2 });
            const ok: number = a;
            let assigned: number;
            ({ a: assigned } = make({ a: 1, b: 2 }));
            const combined: { a: number } = make({ a: 1, b: 2 });
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void GenericIdentityContextualMismatchIsReportedAtOuterContext()
    {
        const string source = """
            declare function make<T>(x: T): T;
            const badObject: { a: string } = make({ a: 1 });
            const badTuple: [number, number] = make([1, "x", 3]);
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(2, 7, 2322), (3, 7, 2322)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Type '{ a: number; }' is not assignable to type '{ a: string; }'.\n" +
            "  Types of property 'a' are incompatible.\n" +
            "    Type 'number' is not assignable to type 'string'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Type '[number, string, number]' is not assignable to type '[number, number]'.\n" +
            "  Source has 3 element(s) but target allows only 2.",
            diagnostics[1].Message);
    }

    [Fact]
    public void ComputedBindingKeyWithAnyUsesApplicableNumericIndexSignature()
    {
        const string source = """
            declare const k: any;
            declare const o: { [n: number]: string };
            const { [k]: a } = o;
            const ok: string = a;
            let assigned: string;
            ({ [k]: assigned } = o);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ObjectBindingDefaultPreservesLiteralContextWithoutHidingExcessProperties()
    {
        const string source = """
            const { x = 1 } = { x: 2 };
            const good: 1 | 2 = x;
            const bad: 2 = x;
            const { text = 1 } = { text: "x" };
            const { c = 1 } = { c: 2, d: 3 };
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [
                (3, 7, 2322, "Type '1 | 2' is not assignable to type '2'.\n  Type '1' is not assignable to type '2'."),
                (5, 27, 2353, "Object literal may only specify known properties, and 'd' does not exist in type '{ c?: 1 | undefined; }'."),
            ],
            diagnostics);
    }
}
