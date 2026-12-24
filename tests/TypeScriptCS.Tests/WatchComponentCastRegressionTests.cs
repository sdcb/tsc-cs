namespace TypeScriptCS.Tests;

public sealed class WatchComponentCastRegressionTests
{
    [Fact]
    public void AllowsGenericWatchComponentCastWithConditionalRenderReturn()
    {
        const string source = """
            type FieldValues = Record<string, any>;

            type UseWatchProps<TFieldValues extends FieldValues> = {
              defaultValue?: unknown;
              compute?: (formValues: TFieldValues) => TFieldValues;
            };

            type WatchValue<TFieldName, TFieldValues extends FieldValues> =
              TFieldName extends string ? TFieldValues : TFieldValues;

            type WatchRenderValue<
              TFieldName,
              TFieldValues extends FieldValues,
              TComputeValue,
            > = TComputeValue extends undefined
              ? WatchValue<TFieldName, TFieldValues>
              : TComputeValue;

            type WatchProps<
              TFieldName,
              TFieldValues extends FieldValues,
              TComputeValue = undefined,
            > = {
              names?: TFieldName;
              compute?: (value: TFieldValues) => TComputeValue;
              render: (
                value: WatchRenderValue<TFieldName, TFieldValues, TComputeValue>,
              ) => void;
            };

            declare function useWatch<TFieldValues extends FieldValues = FieldValues>(
              props?: UseWatchProps<TFieldValues>,
            ): any;

            function Watch<
              TFieldName extends string | undefined = undefined,
              TFieldValues extends FieldValues = FieldValues,
              TComputeValue = undefined,
            >(props: WatchProps<TFieldName, TFieldValues, TComputeValue>) {
              const value = (useWatch as (
                options: typeof props,
              ) => WatchRenderValue<TFieldName, TFieldValues, TComputeValue>)({
                names: props.names,
                ...props,
              });
              return props.render(value);
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void AllowsGenericSignatureOverlapAfterComparableErasure()
    {
        const string source = """
            declare const useWatch: <T extends string>(
              props?: { value?: T },
            ) => any;
            const cast = useWatch as (options: { value?: number }) => any;
            void cast;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void TreatsUnconstrainedSourceTypeParameterAsUnknownInReturnPosition()
    {
        const string source = """
            type FieldValues = Record<string, any>;
            type UseWatchProps = {
              compute?: (value: FieldValues) => FieldValues;
            };
            type WatchProps<TResult> = {
              compute?: (value: FieldValues) => TResult;
            };

            declare const useWatch: (props?: UseWatchProps) => any;
            function Watch<TResult>(props: WatchProps<TResult>) {
              const call = useWatch as (options: typeof props) => TResult;
              void call;
            }
            void Watch;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void AllowsComparabilityAcrossDifferentParameterArities()
    {
        const string source = """
            declare const source: (x: number, y?: number) => unknown;
            const dropsOptional = source as (x: number) => string;

            declare const target: (x: number) => unknown;
            const omitsParameter = target as (x: number, y: number) => string;

            void dropsOptional;
            void omitsParameter;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void PreservesTs2352ForUnrelatedFunctionAndConditionalReturnAssertions()
    {
        const string source = """
            declare const objectFunction: (options: { value: number }) => any;
            const unrelatedParameter = objectFunction as (options: number) => any;

            declare const booleanFunction: (x: number) => boolean;
            const incompatibleConditional = booleanFunction as (
              x: number,
            ) => undefined extends undefined ? number : string;

            void unrelatedParameter;
            void incompatibleConditional;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        Assert.Equal([2352, 2352], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void PreservesOrdinaryFunctionAssignabilityDiagnostics()
    {
        const string source = """
            declare const numberParameter: (options: number) => any;
            const invalidParameter: (options: string) => any = numberParameter;

            declare const booleanReturn: (x: number) => boolean;
            const invalidReturn: (x: number) => number = booleanReturn;

            void invalidParameter;
            void invalidReturn;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        Assert.Equal([2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }
}

