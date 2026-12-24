namespace TypeScriptCS.Tests;

public sealed class RegisterOptionsCompatibilityRegressionTests
{
    [Fact]
    public void SpreadRulesAndConditionalDisabledKeepRegisterOptionsCompatibility()
    {
        const string source = RegisterOptionsTypes + """

            declare function isBoolean(value: unknown): value is boolean;

            function useController<TFieldValues extends FieldValues, TName extends string>(
              props: Props<TFieldValues, TName>,
              value: FieldPathValue<TFieldValues, TName>,
              control: Control<TFieldValues>,
            ) {
              control.register(props.name, {
                ...props.rules,
                value,
                ...(isBoolean(props.disabled) ? { disabled: props.disabled } : {}),
              });

              const options = {
                ...props.rules,
                value,
                ...(isBoolean(props.disabled) ? { disabled: props.disabled } : {}),
              };
              const pattern: ValidationRule<RegExp> | undefined = options.pattern;
              const disabled: boolean | undefined = options.disabled;
              const preservedValue: FieldPathValue<TFieldValues, TName> = options.value;
              control.register(props.name, options);
              void [pattern, disabled, preservedValue];
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void IncompatibleRegisterOptionsArgumentsStillReportTs2345()
    {
        const string source = RegisterOptionsTypes + """

            declare const control: Control<{ foo: string; bar: number }>;
            declare const badValidate: { validate: number };
            declare const badPattern: { pattern: string };
            declare const badValueMode: { pattern: RegExp; valueAsNumber: true };

            control.register('foo', badValidate);
            control.register('foo', badPattern);
            control.register('foo', badValueMode);
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal(3, diagnostics.Count);
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2345, diagnostic.Code));
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Contains("RegisterOptions", diagnostic.Message, StringComparison.Ordinal));
    }

    private const string RegisterOptionsTypes = """
        type FieldValues = Record<string, any>;
        type Message = string;
        type ValidationValue = boolean | number | string | RegExp;
        type ValidationRule<T extends ValidationValue = ValidationValue> =
          | T
          | { value: T | undefined; message: Message };
        type ValidateResult = Message | Message[] | boolean | undefined;
        type Validate<TFieldValue, TFormValues> = (
          value: TFieldValue,
          formValues: TFormValues,
        ) => ValidateResult | Promise<ValidateResult>;

        type PathValueImpl<T, P extends string> = T extends unknown
          ? P extends `${infer K}.${infer R}`
            ? K extends keyof T
              ? PathValueImpl<T[K], R>
              : never
            : P extends keyof T
              ? T[P]
              : never
          : never;
        type FieldPathValue<TFieldValues extends FieldValues, TFieldPath extends string> =
          PathValueImpl<TFieldValues, TFieldPath>;

        type RegisterOptions<
          TFieldValues extends FieldValues = FieldValues,
          TFieldName extends string = string,
        > = Partial<{
          required: Message | ValidationRule<boolean>;
          min: ValidationRule<number | string>;
          max: ValidationRule<number | string>;
          maxLength: ValidationRule<number>;
          minLength: ValidationRule<number>;
          validate:
            | Validate<FieldPathValue<TFieldValues, TFieldName>, TFieldValues>
            | Record<
                string,
                Validate<FieldPathValue<TFieldValues, TFieldName>, TFieldValues>
              >;
          value: FieldPathValue<TFieldValues, TFieldName>;
          disabled: boolean;
        }> &
          (
            | { pattern?: ValidationRule<RegExp>; valueAsNumber?: false; valueAsDate?: false }
            | { pattern?: undefined; valueAsNumber?: false; valueAsDate?: true }
            | { pattern?: undefined; valueAsNumber?: true; valueAsDate?: false }
          );

        type Control<TFieldValues extends FieldValues> = {
          register: <TFieldName extends string = string>(
            name: TFieldName,
            options?: RegisterOptions<TFieldValues, TFieldName>,
          ) => void;
        };

        type Props<TFieldValues extends FieldValues, TName extends string> = {
          name: TName;
          rules?: Omit<
            RegisterOptions<TFieldValues, TName>,
            'valueAsNumber' | 'valueAsDate' | 'disabled'
          >;
          disabled?: boolean;
        };
        """;
}

