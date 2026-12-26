namespace TypeScriptCS.Tests;

public sealed class SimpleLogicalReturnInferenceRegressionTests
{
    [Fact]
    public void NullishAndLogicalReturnInferenceUsesOperatorControlFlow()
    {
        Assert.Empty(Compile("""
            export {};
            class C {
              read(value: string | undefined) {
                return value ?? "fallback";
              }
            }
            declare const c: C;
            const text: string = c.read(undefined);
            """));

        Assert.Empty(Compile("""
            export {};
            class C {
              read(value: string | undefined) {
                return value || "fallback";
              }
            }
            declare const c: C;
            const text: string = c.read(undefined);
            """));

        Assert.Empty(Compile("""
            export {};
            class C {
              read(value: 0 | string) {
                return value || "ok";
              }
            }
            declare const c: C;
            const text: string = c.read(0);
            """));

        var andDiagnostics = Compile("""
            export {};
            class C {
              read(value: 0 | string) {
                return value && "ok";
              }
            }
            declare const c: C;
            const text: string = c.read(0);
            """);
        var diagnostic = Assert.Single(andDiagnostics);
        Assert.Equal((8, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.StartsWith(
            "Type 'string | number' is not assignable to type 'string'.",
            diagnostic.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void IntersectionPropertyReturnKeepsIntersectionType()
    {
        Assert.Empty(Compile("""
            declare const source: { p: { a: string } } & { p: { b: number } };
            class Holder {
              read() {
                return source.p;
              }
            }
            declare const holder: Holder;
            const both: { a: string; b: number } = holder.read();
            export { both };
            """));

        Assert.Empty(Compile("""
            declare const source: { p: { a: string } } & { q: { b: number } };
            class Holder {
              read() {
                return source.p;
              }
            }
            declare const holder: Holder;
            const only: { a: string } = holder.read();
            export { only };
            """));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false);
}
