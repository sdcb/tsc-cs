namespace TypeScriptCS.Tests;

public sealed class ReduceOverloadSelectionRegressionTests
{
    [Fact]
    public void AnyArrayReduceUsesNonGenericFallbackAndReturnsAny()
    {
        const string source = """
            interface ValidationMetadata { constraints: any[]; }
            function run(object: object, value: any, metadatas: ValidationMetadata[]): ValidationMetadata[] {
              return metadatas
                .map(metadata => metadata.constraints[0](object, value))
                .reduce((resultA, resultB) => resultA && resultB, true);
            }
            declare const values: any[];
            const reduced = values.reduce((acc, value) => acc && value, true);
            const asString: string = reduced;
            const asNumber: number = reduced;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void ArrayReduceRetainsSingleArgumentOverload()
    {
        const string source = """
            const values = [1, 2, 3];
            const total = values.reduce((acc, value) => acc + value);
            const numeric: number = total;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void ItemArrayReduceInfersGenericObjectAccumulator()
    {
        const string source = """
            interface Item { value: number }
            declare const items: Item[];
            const total = items.reduce(
              (acc, item) => ({ sum: acc.sum + item.value }),
              { sum: 0 },
            );
            const sum: number = total.sum;
            const wrong: string = total.sum;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'number' is not assignable to type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void MixedReduceOverloadsRespectBothDeclarationOrders()
    {
        const string source = """
            interface Item { value: number }

            interface NonGenericFirst<T> {
              reduce(callbackfn: (previousValue: T, currentValue: T) => T, initialValue: T): T;
              reduce<U>(callbackfn: (previousValue: U, currentValue: T) => U, initialValue: U): U;
            }

            interface GenericFirst<T> {
              reduce<U>(callbackfn: (previousValue: U, currentValue: T) => U, initialValue: U): U;
              reduce(callbackfn: (previousValue: T, currentValue: T) => T, initialValue: T): T;
            }

            declare const anyNonGenericFirst: NonGenericFirst<any>;
            const fallback = anyNonGenericFirst.reduce((a, b) => a && b, true);
            const fallbackString: string = fallback;
            const fallbackNumber: number = fallback;

            declare const anyGenericFirst: GenericFirst<any>;
            const genericFallback = anyGenericFirst.reduce((a, b) => a && b, true);
            const genericBoolean: boolean = genericFallback;
            const genericNever: never = genericFallback;

            declare const itemsNonGenericFirst: NonGenericFirst<Item>;
            const nonGenericFirstTotal = itemsNonGenericFirst.reduce(
              (acc, item) => ({ sum: acc.sum + item.value }),
              { sum: 0 },
            );
            const nonGenericSum: number = nonGenericFirstTotal.sum;

            declare const itemsGenericFirst: GenericFirst<Item>;
            const genericFirstTotal = itemsGenericFirst.reduce(
              (acc, item) => ({ sum: acc.sum + item.value }),
              { sum: 0 },
            );
            const genericSum: number = genericFirstTotal.sum;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'boolean' is not assignable to type 'never'.", diagnostic.Message);
    }

    [Fact]
    public void MixedReduceOverloadsRejectInvalidAccumulatorInBothOrders()
    {
        const string source = """
            interface Item { value: number }

            interface StrictGenericFirst<T> {
              reduce<U extends number>(callbackfn: (acc: U, item: T) => U, initialValue: U): U;
              reduce(callbackfn: (acc: T, item: T) => T, initialValue: T): T;
            }

            declare const genericFirst: StrictGenericFirst<Item>;
            const badGenericFirst = genericFirst.reduce((acc, item) => acc, 'bad');

            interface StrictNonGenericFirst<T> {
              reduce(callbackfn: (acc: T, item: T) => T, initialValue: T): T;
              reduce<U extends number>(callbackfn: (acc: U, item: T) => U, initialValue: U): U;
            }

            declare const nonGenericFirst: StrictNonGenericFirst<Item>;
            const badNonGenericFirst = nonGenericFirst.reduce((acc, item) => acc, 'bad');
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source, target: "es2022");
        Assert.Equal([2769, 2769], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Contains("No overload matches this call.", diagnostic.Message));
    }

    [Fact]
    public void PreservesNonGenericOverloadsWithDifferentArities()
    {
        const string source = """
            interface Byob { mode: 'byob' }
            interface Default { mode: 'default' }
            interface S {
              getReader(options: { mode: 'byob' }): Byob;
              getReader(): Default;
              getReader(options?: { mode: 'byob' }): Byob | Default;
            }
            declare const stream: S;
            const defaultReader: Default = stream.getReader();
            const byobReader: Byob = stream.getReader({ mode: 'byob' });
            const wrong: Default = stream.getReader({ mode: 'byob' });
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.StartsWith("Type 'Byob' is not assignable to type 'Default'.", diagnostic.Message);
    }

    [Fact]
    public void PreservesBroadFallbackForSingleParameterUnconstrainedGenericFamily()
    {
        const string source = """
            interface ElementProps { reference?: number; floating?: string; }
            declare const props: ElementProps;
            const entries = Object.entries(props);
            const value: number = entries[0][1];
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }
}

