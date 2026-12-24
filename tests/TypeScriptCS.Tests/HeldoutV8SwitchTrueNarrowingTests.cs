namespace TypeScriptCS.Tests;

public sealed class HeldoutV8SwitchTrueNarrowingTests
{
    [Fact]
    public void NarrowsSwitchTrueClausesAndDefaultFallthrough()
    {
        const string source = """
            interface A {
                kind: "a";
                aProps: string;
            }
            interface B {
                kind: "b";
                bProps: string;
            }
            interface C {
                kind: "c";
                cProps: string;
            }

            type MyType = A | B | C;

            function isA(x: MyType) {
                switch (true) {
                    default:
                        const never: never = x;
                    case x.kind === "a":
                        x.aProps;
                        break;
                    case x.kind === "b":
                        x.bProps;
                        break;
                    case x.kind === "c":
                        x.cProps;
                        break;
                }

                switch (true) {
                    default:
                        x.aProps;
                        break;
                    case x.kind === "b":
                        x.bProps;
                        break;
                    case x.kind === "c":
                        x.cProps;
                        break;
                }

                switch (true) {
                    default:
                        const never: never = x;
                    case x.kind === "a":
                        x.aProps;
                        // fallthrough
                    case x.kind === "b":
                        x.bProps;
                        // fallthrough
                    case x.kind === "c":
                        x.cProps;
                }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            noErrorTruncation: true,
            sortByFile: false);

        Assert.Equal([(50, 15, 2339), (53, 15, 2339)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Property 'bProps' does not exist on type 'A | B'.\n  Property 'bProps' does not exist on type 'A'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Property 'cProps' does not exist on type 'MyType'.\n  Property 'cProps' does not exist on type 'A'.",
            diagnostics[1].Message);
    }
}
