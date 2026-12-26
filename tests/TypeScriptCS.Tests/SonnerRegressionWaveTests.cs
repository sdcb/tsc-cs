using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class SonnerRegressionWaveTests
{
    [Fact]
    public void ClassFieldArrowKeepsCallbackParameterContext()
    {
        const string source = """
            class Observer {
              subscribe = (subscriber: (toast: string | number) => void) => {
                subscriber('x');
                return () => {};
              };
            }
            export const state = new Observer();
            state.subscribe((event) => {
              const value: string = event;
              void value;
            });
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'string | number' is not assignable to type 'string'.", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InferredFunctionReturnKeepsDestructuredStateAndCallbacksTyped()
    {
        const string source = """
            declare function useState<S>(initialState: S | (() => S)): [S, (value: S | ((prev: S) => S)) => void];
            declare function useCallback<T extends Function>(callback: T, deps: readonly unknown[]): T;
            interface Entry { toast: { id: string }; key: number }
            function useList() {
              const [entries, setEntries] = useState<Entry[]>([]);
              const remove = useCallback((toast: { id: string }) => {
                setEntries((entries) => entries.filter((entry) => entry.toast.id !== toast.id));
              }, []);
              return { entries, remove };
            }
            const { entries, remove } = useList();
            entries.map(({ toast, key }, index) => index + key);
            entries.filter((entry) => entry.toast.id === 'x');
            remove({ id: 'x' });
            void entries;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void SetStateActionCallbackMatchesOracleUnionDiagnostic()
    {
        const string source = """
            interface HeightT { height: number; toastId: number | string; position: string }
            type SetStateAction<S> = S | ((prevState: S) => S);
            type Dispatch<A> = (value: A) => void;
            declare const setHeights: Dispatch<SetStateAction<HeightT[]>>;
            declare const toast: { id: number | string; position?: string };
            setHeights((h) => [{ toastId: toast.id, height: 1, position: toast.position }, ...h]);
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.DoesNotContain("HeightT |", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(
            "Type '{ toastId: string | number; height: number; position: string | undefined; }[]' is not assignable to type 'HeightT[]'.",
            diagnostic.Message,
            StringComparison.Ordinal);
        Assert.Contains("Types of property 'position' are incompatible.", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OptionalChainComparisonKeepsNullableOperandAndDottedDiagnosticName()
    {
        const string source = """
            const getToastId = (data?: { id?: number | string }) =>
              typeof data?.id === 'number' || data?.id?.length > 0 ? data.id : 1;
            void getToastId;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, static diagnostic => Assert.Equal(18048, diagnostic.Code));
        Assert.Contains("'data.id.length' is possibly 'undefined'.", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Equal("'data' is possibly 'undefined'.", diagnostics[1].Message);
    }

    [Fact]
    public void RelationalOptionalChainDoesNotNarrowOperandAndPropertyReadKeepsType()
    {
        const string source = """
            declare const opt: { x?: number } | undefined;
            if (opt?.x > 0) {
              const narrowed: number = opt.x;
              void narrowed;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal([18048, 2322, 18048], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("'opt.x' is possibly 'undefined'.", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("Type 'number | undefined' is not assignable to type 'number'.", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.Contains("'opt' is possibly 'undefined'.", diagnostics[2].Message, StringComparison.Ordinal);
    }

}


