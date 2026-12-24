namespace TypeScriptCS.Tests;

public sealed class KyResidualRegressionTests
{
    [Fact]
    public void EntriesFromEntriesSpreadPreservesExplicitProperties()
    {
        const string source = """
            type Params = { methods?: string[]; codes?: number[] };
            const defaults = { methods: ['get'], codes: [1], delay: (n: number) => n };
            declare const input: Params;
            const merged = {
              ...defaults,
              ...Object.fromEntries(Object.entries(input).filter(([, value]) => value !== undefined)),
            };
            for (const key of ['methods', 'codes'] as const) {
              merged[key].some(value => value === 'get' || value === 1);
            }
            merged.methods.map(method => method.toUpperCase());
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void EntriesFromEntriesSpreadPreservesExplicitOptionalProperties()
    {
        const string source = """
            type Params = {
              methods?: readonly string[] | undefined;
              codes?: number[] | undefined;
            };
            const defaults = { methods: ['get'] as readonly string[], codes: [1] };
            declare const params: Params;
            const merged = {
              ...defaults,
              ...Object.fromEntries(Object.entries(params).filter(([, value]) => value !== undefined)),
            };
            for (const key of ['methods', 'codes'] as const) {
              merged[key].some(value => value === 'get' || value === 1);
            }
            merged.codes.map(code => code + 1);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(
            source,
            target: "es2022",
            exactOptionalPropertyTypes: true));
    }

    [Fact]
    public void UnionKeyAndUnionArrayIndexingContextualizeCallbacks()
    {
        const string source = """
            declare const map: { methods: string[]; codes: number[] };
            declare const key: 'methods' | 'codes';
            map[key].some(value => value === 'get' || value === 1);
            map[key].map(value => value);
            declare const items: string[] | readonly number[];
            items.some(value => value === 'get' || value === 1);
            items.map(value => value);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void ConstArrowExpandoPropertiesSatisfyPartialMappedTarget()
    {
        const string source = """
            type Mutable<T> = { -readonly [P in keyof T]: T[P] };
            type Handler = {
              <T>(value: string): T[];
              stop: number;
              retry: () => void;
            };
            function create(): Handler {
              const handler: Partial<Mutable<Handler>> = (value: string) => [];
              handler.stop = 1;
              handler.retry = () => {};
              return handler as Handler;
            }
            void create;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void ConstArrowExpandoIncompatiblePropertyStillReportsErrors()
    {
        const string source = """
            type Target = { stop?: number };
            const fn: Partial<Target> = () => 1;
            fn.stop = 'bad';
            void fn;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source, target: "es2022");
        Assert.Equal([(2, 2322), (3, 2322)], diagnostics.Select(static item => (item.Line, item.Code)).ToArray());
        Assert.Contains("stop", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("string", diagnostics[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GlobalThisMemberSupportsInstanceofNarrowing()
    {
        const string source = """
            function narrow(value: unknown) {
              if (value instanceof globalThis.AbortSignal) {
                const signal: AbortSignal = value;
                void signal;
              }
            }
            void narrow;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }
}

