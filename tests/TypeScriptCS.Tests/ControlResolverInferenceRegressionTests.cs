namespace TypeScriptCS.Tests;

public sealed class ControlResolverInferenceRegressionTests
{
    [Fact]
    public void UseWatchInfersTransformedValuesThroughControlProperty()
    {
        const string source = """
            type FieldValues = Record<string, any>;

            type ResolverSuccess<TTransformedValues> = {
              values: TTransformedValues;
              errors: Record<string, never>;
            };
            type ResolverError<TFieldValues extends FieldValues> = {
              values: Record<string, never>;
              errors: Partial<Record<keyof TFieldValues, string>>;
            };
            type ResolverResult<
              TFieldValues extends FieldValues,
              TTransformedValues = TFieldValues,
            > = ResolverSuccess<TTransformedValues> | ResolverError<TFieldValues>;
            type Resolver<
              TFieldValues extends FieldValues,
              TContext = any,
              TTransformedValues = TFieldValues,
            > = (
              values: TFieldValues,
              context: TContext | undefined,
            ) =>
              | Promise<ResolverResult<TFieldValues, TTransformedValues>>
              | ResolverResult<TFieldValues, TTransformedValues>;
            type UseFormProps<
              TFieldValues extends FieldValues = FieldValues,
              TContext = any,
              TTransformedValues = TFieldValues,
            > = Partial<{
              resolver: Resolver<TFieldValues, TContext, TTransformedValues>;
              context: TContext;
              values: TFieldValues;
            }>;
            type Control<
              TFieldValues extends FieldValues = FieldValues,
              TContext = any,
              TTransformedValues = TFieldValues,
            > = {
              _options: UseFormProps<TFieldValues, TContext, TTransformedValues>;
            };

            function useWatch<
              TFieldValues extends FieldValues = FieldValues,
              TTransformedValues = TFieldValues,
            >(props: {
              name?: undefined;
              control?: Control<TFieldValues, any, TTransformedValues>;
            }): TFieldValues;

            function useWatch<
              TFieldValues extends FieldValues = FieldValues,
              TFieldName extends keyof TFieldValues = keyof TFieldValues,
              TTransformedValues = TFieldValues,
            >(props: {
              name: TFieldName;
              defaultValue?: TFieldValues[TFieldName];
              control?: Control<TFieldValues, any, TTransformedValues>;
              exact?: boolean;
            }): TFieldValues[TFieldName];

            type UseWatchProps<TFieldValues extends FieldValues> = {
              control?: Control<TFieldValues, any, TFieldValues>;
              name?: keyof TFieldValues;
              defaultValue?: TFieldValues[keyof TFieldValues];
              exact?: boolean;
            };

            function useWatch<TFieldValues extends FieldValues>(
              props?: UseWatchProps<TFieldValues>,
            ) {
              return props;
            }

            declare function useFormControlContext<
              TFieldValues extends FieldValues,
              TContext = any,
              TTransformedValues = TFieldValues,
            >(): Control<TFieldValues, TContext, TTransformedValues>;

            type UseControllerProps<
              TFieldValues extends FieldValues = FieldValues,
              TName extends keyof TFieldValues = keyof TFieldValues,
              TTransformedValues = TFieldValues,
            > = {
              name: TName;
              defaultValue?: TFieldValues[TName];
              control?: Control<TFieldValues, any, TTransformedValues>;
              exact?: boolean;
            };

            function useController<
              TFieldValues extends FieldValues = FieldValues,
              TName extends keyof TFieldValues = keyof TFieldValues,
              TTransformedValues = TFieldValues,
            >(
              props: UseControllerProps<TFieldValues, TName, TTransformedValues>,
            ) {
              const formControl = useFormControlContext<
                TFieldValues,
                unknown,
                TTransformedValues
              >();
              const { name, control = formControl, defaultValue, exact = true } = props;
              return useWatch({
                control,
                name,
                defaultValue,
                exact,
              });
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void OverloadCallsUseDeclarationsAfterImplementationBodyCheck()
    {
        const string source = """
            function select(value: string): string;
            function select(value: number): number;
            function select(value: unknown) {
              return value;
            }
            select(true);
            """;

        var diagnostic = Assert.Single(
            TestCompiler.CompileDiagnosticsWithLineCode(source));
        Assert.Equal(6, diagnostic.Line);
        Assert.Equal(2769, diagnostic.Code);
    }
}

