using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ReduceAndMemoInferenceWaveTests
{
    [Fact]
    public void InfersReduceAccumulatorFromInitialValueAndBranchReturns()
    {
        const string source = """
            interface HeightT { height: number }
            declare const heights: HeightT[];
            declare const heightIndex: number;
            const toastsHeightBefore = heights.reduce((prev, curr, reducerIndex) => {
              if (reducerIndex >= heightIndex) {
                return prev;
              }

              return prev + curr.height;
            }, 0);
            const numeric: number = toastsHeightBefore;
            toastsHeightBefore.toFixed();
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void InfersObjectReduceAccumulatorFromInitialValue()
    {
        const string source = """
            interface Item { value: number }
            declare const items: Item[];
            const total = items.reduce((acc, item) => {
              acc.sum += item.value;
              return acc;
            }, { sum: 0 });
            const sum: number = total.sum;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void InfersReduceAccumulatorFromAssertedEmptyArrayInitialValue()
    {
        const string source = """
            interface Item { value: number }
            declare const items: Item[];
            const values = items.reduce((acc, item) => {
              acc.push(item.value);
              return acc;
            }, [] as number[]);
            const first: number = values[0];
            values.push(1);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void SelectsGenericReduceOverloadWhenInitialValueIsSupplied()
    {
        const string source = """
            interface HeightT { height: number }
            interface Collection<T> {
              reduce(callbackfn: (previousValue: T, currentValue: T, currentIndex: number) => T): T;
              reduce<U>(callbackfn: (previousValue: U, currentValue: T, currentIndex: number) => U, initialValue: U): U;
            }
            declare const heights: Collection<HeightT>;
            const total = heights.reduce((prev, curr, reducerIndex) => {
              if (reducerIndex > 0) {
                return prev;
              }

              return prev + curr.height;
            }, 0);
            const first = heights.reduce((prev, curr) => prev.height >= curr.height ? prev : curr);
            const numeric: number = total;
            const firstHeight: number = first.height;
            total.toFixed();
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void InferredReduceAccumulatorDoesNotFallBackToAny()
    {
        const string source = """
            interface HeightT { height: number }
            declare const heights: HeightT[];
            const total = heights.reduce((prev, curr) => prev + curr.height, 0);
            const wrong: string = total;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'number' is not assignable to type 'string'", diagnostic.Message);
    }

    [Fact]
    public void PreservesLiteralUnionArrayThroughGenericMemoInference()
    {
        const string source = """
            type SwipeDirection = 'top' | 'right' | 'bottom' | 'left';
            interface ToasterProps { swipeDirections?: SwipeDirection[] }
            declare function useMemo<T>(factory: () => T, deps: readonly unknown[]): T;
            declare function forwardRef<T, P>(render: (props: P, ref: T | null) => unknown): (props: P) => unknown;
            declare function getDefaultSwipeDirections(position: string): Array<SwipeDirection>;
            declare const props: ToasterProps;
            declare const position: string;

            const fallback = useMemo(
              () => props.swipeDirections ?? getDefaultSwipeDirections(position),
              [props.swipeDirections, position],
            );
            const optional = useMemo(() => props.swipeDirections, [props.swipeDirections]);
            const directions: SwipeDirection[] = fallback;
            const optionalDirections: SwipeDirection[] | undefined = optional;

            const Toaster = forwardRef<HTMLElement, ToasterProps>(function Toaster(localProps) {
              const memoized = useMemo(
                () => localProps.swipeDirections ?? getDefaultSwipeDirections(position),
                [localProps.swipeDirections, position],
              );
              const memoizedDirections: SwipeDirection[] = memoized;
              const directDirections: SwipeDirection[] | undefined = localProps.swipeDirections;
              return null;
            });
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void MemoizedLiteralUnionArrayDoesNotWidenToPrimitiveArray()
    {
        const string source = """
            type SwipeDirection = 'top' | 'right' | 'bottom' | 'left';
            interface ToasterProps { swipeDirections?: SwipeDirection[] }
            declare function useMemo<T>(factory: () => T, deps: readonly unknown[]): T;
            declare function getDefaultSwipeDirections(position: string): Array<SwipeDirection>;
            declare const props: ToasterProps;
            declare const position: string;
            const directions = useMemo(
              () => props.swipeDirections ?? getDefaultSwipeDirections(position),
              [props.swipeDirections, position],
            );
            const onlyTop: 'top'[] = directions;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("\"top\" | \"right\" | \"bottom\" | \"left\"", diagnostic.Message);
    }

    [Fact]
    public void PreservesLiteralUnionArrayAtJsxAttributeBoundary()
    {
        const string source = """
            namespace JSX {
              export interface Element {}
              export interface IntrinsicElements {}
            }
            type SwipeDirection = 'top' | 'right' | 'bottom' | 'left';
            interface ToasterProps { swipeDirections?: SwipeDirection[] }
            declare function Toast(props: { swipeDirections?: SwipeDirection[] }): JSX.Element;
            declare const props: ToasterProps;
            const fromProps = <Toast swipeDirections={props.swipeDirections} />;
            """;

        Assert.Empty(CompileCheck(source, jsx: true));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source, bool jsx = false)
    {
        var options = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["strict"] = true,
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (jsx)
        {
            options["jsx"] = "preserve";
        }

        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = options,
            ["files"] = new[] { jsx ? "index.tsx" : "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-reduce-memo-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var fileName = jsx ? "index.tsx" : "index.ts";
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, fileName), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
