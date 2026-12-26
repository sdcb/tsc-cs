namespace TypeScriptCS.Tests;

public sealed class GenericInferenceIdentityRegressionTests
{
    [Fact]
    public void ShadowedIterableUsesStructuralPropertyInference()
    {
        Assert.Empty(Compile("""
            interface Iterable<T> {
                x: T;
            }
            declare function pick<T>(value: Iterable<T>): T;
            const mixed = Object.assign(["discard"], { x: 42 });
            const result: number = pick(mixed);
            export { result };
            """));

        Assert.Empty(Compile("""
            declare function pick<T>(value: Iterable<T>): T;
            const values = ["discard"];
            const result: string = pick(values);
            export { result };
            """));
    }

    [Fact]
    public void SameNamedGenericInterfacesFromDifferentSymbolsInferStructurally()
    {
        Assert.Empty(Compile("""
            namespace A {
                export interface Box<T> { a: T; b: number; }
            }
            namespace B {
                export interface Box<T> { b: T; }
            }
            declare function pick<T>(box: B.Box<T>): T;
            declare const x: A.Box<string>;
            const n: number = pick(x);
            export { n };
            """));

        Assert.Empty(Compile("""
            namespace B {
                export interface Box<T> { b: T; }
            }
            declare function pick<T>(box: B.Box<T>): T;
            declare const x: B.Box<number>;
            const n: number = pick(x);
            export { n };
            """));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false);
}
