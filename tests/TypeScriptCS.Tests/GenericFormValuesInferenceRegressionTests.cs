namespace TypeScriptCS.Tests;

public sealed class GenericFormValuesInferenceRegressionTests
{
    [Fact]
    public void GenericFormValuesSurviveRecordGuardCloneAndEmptyFallback()
    {
        const string source = """
            type FieldValues = Record<string, any>;
            type DeepPartial<T> = { [K in keyof T]?: T[K] };
            type AsyncDefaultValues<T> = (payload?: unknown) => Promise<T>;
            type DefaultValues<T> = T extends AsyncDefaultValues<T>
              ? DeepPartial<Awaited<T>>
              : DeepPartial<T>;
            type Props<T extends FieldValues> = Partial<{
              defaultValues: DefaultValues<T> | AsyncDefaultValues<T>;
              values: T;
              shouldUnregister: boolean;
            }>;

            declare function cloneObject<T>(data: T): T;
            declare function isObject(value: unknown): value is Record<string, unknown>;
            declare function set(object: FieldValues, path: string, value?: unknown): void;

            function createFormControl<T extends FieldValues>(props: Props<T> = {}) {
              let defaults =
                isObject(props.defaultValues) || isObject(props.values)
                  ? cloneObject(props.defaultValues || props.values) || {}
                  : {};
              let formValues = props.shouldUnregister
                ? ({} as T)
                : (cloneObject(defaults) as T);

              formValues = {
                ...formValues,
                ...defaults,
              };

              set(defaults, 'field', formValues);

              const getWatch = (names?: string, defaultValue?: DeepPartial<T>) => {
                const values = true
                  ? formValues
                  : names !== undefined
                    ? defaults
                    : defaultValue;
                return names !== undefined ? { ...values } : values;
              };

              return getWatch;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void EmptyFallbackAbsorbsCallableAndConditionalUnionMembers()
    {
        const string source = """
            type FieldValues = Record<string, any>;
            type DeepPartial<T> = { [K in keyof T]?: T[K] };
            type AsyncDefaultValues<T> = () => Promise<T>;
            type DefaultValues<T> = T extends AsyncDefaultValues<T>
              ? DeepPartial<Awaited<T>>
              : DeepPartial<T>;

            declare function cloneObject<T>(data: T): T;
            declare function acceptRecord(value: Record<string, any>): void;

            function normalize<T extends FieldValues>(
              value: DefaultValues<T> | AsyncDefaultValues<T> | T | undefined,
            ) {
              return cloneObject(value) || {};
            }

            function check<T extends FieldValues>(
              value: DefaultValues<T> | AsyncDefaultValues<T> | T | undefined,
            ) {
              acceptRecord(normalize(value));
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void LogicalOrPreservesConstrainedTypeParameterIdentity()
    {
        const string source = """
            type FieldValues = Record<string, any>;

            function choose<T extends FieldValues>(left: T | undefined, right: T): T {
              return left || right;
            }

            function chooseWithFallback<T extends FieldValues>(value: T) {
              return value || {};
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void EmptyObjectStillRejectsGenericTypeWithRequiredFields()
    {
        const string source = """
            type FieldValues = Record<string, any>;

            function inspect<T extends FieldValues>() {
              const empty: T = {};
              return empty;
            }
            """;

        var diagnostic = Assert.Single(
            TestCompiler.CompileDiagnosticsWithLineCode(source, target: "es2022"));
        Assert.Equal(4, diagnostic.Line);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("is not assignable to type 'T'.", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("could be instantiated with a different subtype", diagnostic.Message, StringComparison.Ordinal);
    }
}

