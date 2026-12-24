namespace TypeScriptCS.Tests;

public sealed class UseFormHandleSubmitRegressionTests
{
    [Fact]
    public void AssignsGenericAsyncHandleSubmitWithAwaitedReturn()
    {
        const string source = """
            type FieldValues = Record<string, any>;
            type FieldError = { message?: string };
            type Mapped<T extends FieldValues> = {
              [K in keyof T]?: T[K] extends object ? FieldError & Mapped<T[K]> : FieldError;
            };
            type FieldErrors<T extends FieldValues> = Partial<Mapped<T>> & {
              root?: FieldError;
            };
            type SubmitHandler<T, TResult = unknown> = (data: T) => TResult;
            type SubmitErrorHandler<T extends FieldValues> = (
              errors: FieldErrors<T>,
            ) => unknown;
            type UseFormHandleSubmit<
              TFieldValues extends FieldValues,
              TTransformedValues = TFieldValues,
            > = <TResult>(
              onValid: SubmitHandler<TTransformedValues, TResult>,
              onInvalid?: SubmitErrorHandler<TFieldValues>,
            ) => (e?: object) => Promise<Awaited<TResult> | undefined>;

            function createFormControl<
              TFieldValues extends FieldValues = FieldValues,
              TTransformedValues = TFieldValues,
            >() {
              const handleSubmit: UseFormHandleSubmit<
                TFieldValues,
                TTransformedValues
              > = <TResult>(
                onValid: SubmitHandler<TTransformedValues, TResult>,
                onInvalid?: SubmitErrorHandler<TFieldValues>,
              ) =>
                async (e?: object): Promise<Awaited<TResult> | undefined> => undefined;

              const methods = { handleSubmit };
              const result: Pick<
                { handleSubmit: UseFormHandleSubmit<TFieldValues, TTransformedValues> },
                'handleSubmit'
              > = methods;
              return result;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void RelatesResolverErrorsToConcreteOptionalMappedShape()
    {
        const string source = """
            type FieldValues = Record<string, any>;
            type FieldError = { message?: string };
            type DeepRequired<T> = T extends object
              ? { [K in keyof T]-?: NonNullable<DeepRequired<T[K]>> }
              : T;
            type FieldErrors<T extends FieldValues = FieldValues> = Partial<{
              [K in keyof DeepRequired<T>]?: T[K] extends object
                ? FieldError & FieldErrors<T[K]>
                : FieldError;
            }> & { root?: FieldError };
            type ResolverSuccess<TTransformedValues> = {
              values: TTransformedValues;
              errors: Record<string, never>;
            };
            type ResolverError<TFieldValues extends FieldValues> = {
              values: Record<string, never>;
              errors: FieldErrors<TFieldValues>;
            };
            type ResolverResult<
              TFieldValues extends FieldValues,
              TTransformedValues = TFieldValues,
            > = ResolverSuccess<TTransformedValues> | ResolverError<TFieldValues>;
            type Control = {
              _runSchema: (names: string[]) => Promise<{ errors: FieldErrors }>;
            };

            function createFormControl<
              TFieldValues extends FieldValues = FieldValues,
              TTransformedValues = TFieldValues,
            >() {
              const runSchema = async (
                name?: string[],
                onlyCheckValid?: boolean,
              ): Promise<ResolverResult<TFieldValues, TTransformedValues>> =>
                null as unknown as Promise<ResolverResult<TFieldValues, TTransformedValues>>;
              const methods = { control: { _runSchema: runSchema } };
              const result: { control: Control } = methods;
              return result;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }
}

