namespace TypeScriptCS.Tests;

public sealed class RecursiveMappedOmitDepthRegressionTests
{
    [Fact]
    public void AllowsRecursivePartialOmitChainThroughControl()
    {
        // Reduced from react-hook-form's UseFormProps/UseFormReturn/Control cycle. The two
        // generic function signatures reproduce the two declaration-level checks that used to
        // re-enter UseFormProps with the same arguments before its instantiation was cached.
        const string source = """
            type FieldValues = Record<string, any>;

            type UseFormProps<
              TFieldValues extends FieldValues = FieldValues,
              TContext = any,
              TTransformedValues = TFieldValues,
            > = Partial<{
              formControl?: Omit<
                UseFormReturn<TFieldValues, TContext, TTransformedValues>,
                'formState'
              >;
            }>;

            type UseFormReturn<
              TFieldValues extends FieldValues = FieldValues,
              TContext = any,
              TTransformedValues = TFieldValues,
            > = {
              formState: TFieldValues;
              control: Control<TFieldValues, TContext, TTransformedValues>;
            };

            type Control<
              TFieldValues extends FieldValues = FieldValues,
              TContext = any,
              TTransformedValues = TFieldValues,
            > = {
              _options: UseFormProps<TFieldValues, TContext, TTransformedValues>;
            };

            declare function useForm<
              TFieldValues extends FieldValues = FieldValues,
              TContext = any,
              TTransformedValues = TFieldValues,
            >(
              props?: UseFormProps<TFieldValues, TContext, TTransformedValues>,
            ): UseFormReturn<TFieldValues, TContext, TTransformedValues>;

            declare function createFormControl<
              TFieldValues extends FieldValues = FieldValues,
              TContext = any,
              TTransformedValues = TFieldValues,
            >(
              props?: UseFormProps<TFieldValues, TContext, TTransformedValues>,
            ): Control<TFieldValues, TContext, TTransformedValues>;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2018"));
    }

    [Fact]
    public void PreservesExcessiveDepthForInfiniteMappedAliasInsideObjectMember()
    {
        const string source = """
            type Recursive<T> = { [P in keyof T]: Recursive<T> };
            type Wrapped = {
              value: Recursive<[number, number]>;
            };
            """;

        Assert.Equal(
            [(3, 10, 2589, "Type instantiation is excessively deep and possibly infinite.")],
            TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2018", sortByFile: false));
    }
}

