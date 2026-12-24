namespace TypeScriptCS.Tests;

public sealed class FormModeLiteralInferenceRegressionTests
{
    [Fact]
    public void ConstAssertedObjectPropertyStaysLiteralAcrossLetAccess()
    {
        const string source = """
            const defaultOptions = {
              mode: "onSubmit",
            } as const;
            let mode = defaultOptions.mode;
            const exact: "onSubmit" = mode;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void MappedPropsAndConstDefaultsKeepModeThroughLetSpreadAndSetter()
    {
        const string source = """
            type Mode = "onBlur" | "onChange" | "onSubmit" | "onTouched" | "all";
            type ReValidateMode = Exclude<Mode, "onTouched" | "all">;
            type UseFormProps = Partial<{
              mode: Mode;
              reValidateMode: ReValidateMode;
              shouldFocusError: boolean;
            }>;

            const VALIDATION_MODE = {
              onBlur: "onBlur",
              onChange: "onChange",
              onSubmit: "onSubmit",
              onTouched: "onTouched",
              all: "all",
            } as const;

            const defaultOptions = {
              mode: VALIDATION_MODE.onSubmit,
              reValidateMode: VALIDATION_MODE.onChange,
              shouldFocusError: true,
            } as const;

            declare function getValidationModes(mode?: Mode): void;

            function createFormControl(props: UseFormProps = {}) {
              let _options = {
                ...defaultOptions,
                ...props,
              };
              getValidationModes(_options.mode);
              getValidationModes(_options.reValidateMode);

              return {
                set _options(value: UseFormProps) {
                  _options = {
                    ..._options,
                    ...value,
                  };
                  getValidationModes(_options.mode);
                  getValidationModes(_options.reValidateMode);
                },
              };
            }

            void createFormControl;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void StringModeStillFailsAfterSpreadResolution()
    {
        const string source = """
            type Mode = "onBlur" | "onChange" | "onSubmit" | "onTouched" | "all";
            type UseFormProps = Partial<{ mode: Mode }>;
            const defaultOptions = { mode: "onSubmit" } as const;
            declare const props: UseFormProps;
            declare const rawMode: string;
            let options = { ...defaultOptions, ...props, mode: rawMode };
            declare function getValidationModes(mode?: Mode): void;
            getValidationModes(options.mode);
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((8, 20, 2345), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Argument of type 'string' is not assignable to parameter of type 'Mode | undefined'.",
            diagnostic.Message);
    }
}

