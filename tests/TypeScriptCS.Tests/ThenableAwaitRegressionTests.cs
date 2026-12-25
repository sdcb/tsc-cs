namespace TypeScriptCS.Tests;

public sealed class ThenableAwaitRegressionTests
{
    [Fact]
    public void AwaitUnwrapsCustomPromiseLikeSubinterfaceAndNestedThenables()
    {
        const string source = """
            interface Thenable<T> extends PromiseLike<T> {}
            declare const value: Thenable<{ x: number }>;
            declare const nested: Thenable<Thenable<{ text: string }>>;
            async function f() {
              const item = await value;
              const x: number = item.x;
              const inner = await nested;
              const text: string = inner.text;
              return { x, text };
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void AwaitFollowsStructuralAndOverloadedThenSignatures()
    {
        const string source = """
            interface Structural<T> {
              then<TResult = T>(
                onfulfilled?: ((value: T) => TResult | PromiseLike<TResult>) | null
              ): Structural<TResult>;
            }
            interface Overloaded<T, U> {
              then(onfulfilled: (value: T) => any): Overloaded<T, U>;
              then(onfulfilled: (value: U) => any): Overloaded<T, U>;
            }
            declare const structural: Structural<{ label: string }>;
            declare const overloaded: Overloaded<{ first: string }, { second: number }>;
            async function f() {
              const item = await structural;
              const label: string = item.label;
              const combined = await overloaded;
              const both: { first: string } & { second: number } = combined;
              const wrong: string = combined.second;
              return { label, both, wrong };
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("number", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("string", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AwaitDistributesOverUnionsAndUnwrapsIntersectionsOfThenables()
    {
        const string source = """
            interface Thenable<T> extends PromiseLike<T> {}
            interface Custom<T> {
              then(onfulfilled: (value: T) => any): Custom<T>;
            }
            declare const union: Thenable<{ x: number }> | PromiseLike<string> | number;
            declare const intersection: Custom<{ first: string }> & Custom<{ second: number }> & { outer: boolean };
            async function f() {
              const unionValue = await union;
              const allowed: { x: number } | string | number = unionValue;
              const wrong: { x: number } = unionValue;
              const intersectionValue = await intersection;
              const both: { first: string } & { second: number } = intersectionValue;
              const outer = intersectionValue.outer;
              return { allowed, wrong, both, outer };
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal([2322, 2339], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("string | number | { x: number; }", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("'outer'", diagnostics[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AwaitUnwrapsGenericConstraintsOnThenableTypes()
    {
        const string source = """
            interface Thenable<T> extends PromiseLike<T> {}
            async function unwrap<T extends Thenable<{ x: number }>>(value: T) {
              const awaited = await value;
              const x: number = awaited.x;
              const wrong: string = awaited.x;
              return { x, wrong };
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("number", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("string", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AwaitRejectsMalformedThenablesWithoutTreatingIndexSignaturesAsThen()
    {
        const string source = """
            interface OptionalThen {
              then?: (onfulfilled: (value: { x: number }) => void) => void;
            }
            interface PlainThen {
              then(): void;
            }
            declare const optional: OptionalThen;
            declare const plain: PlainThen;
            declare const indexed: { [key: string]: (onfulfilled: (value: number) => void) => void };
            async function f() {
              const first = await optional;
              const second = await plain;
              const third = await indexed;
              const wrong: number = third;
              return { first, second, wrong };
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal([1320, 1320, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("valid promise", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("valid promise", diagnostics[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AwaitReportsRecursiveFulfillmentCyclesInExpressionsAndAsyncReturns()
    {
        const string source = """
            interface Direct {
              then(onfulfilled: (value: Direct) => any): any;
            }
            interface Left {
              then(onfulfilled: (value: Right) => any): any;
            }
            interface Right {
              then(onfulfilled: (value: Left) => any): any;
            }
            interface BadThen {
              then(onfulfilled: number): void;
            }
            declare const direct: Direct;
            declare const left: Left;
            async function expressions() {
              await direct;
              await left;
            }
            async function invalidReturn(): Promise<BadThen> {
              return null as any;
            }
            async function recursiveReturn(): Promise<Direct> {
              return null as any;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal([1062, 1062, 1058, 1062], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }
}

