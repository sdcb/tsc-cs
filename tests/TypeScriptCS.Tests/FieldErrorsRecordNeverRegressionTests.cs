namespace TypeScriptCS.Tests;

public sealed class FieldErrorsRecordNeverRegressionTests
{
    [Fact]
    public void RecordNeverUnionAssignsThroughNestedGenericMappedFieldErrors()
    {
        const string source = """
            type FieldValues = Record<string, any>;
            type DeepRequired<T> = { [K in keyof T]-?: NonNullable<DeepRequired<T[K]>> };
            type Merge<M, N> = Omit<M, keyof N> & N;
            type FieldError = { message?: string };
            type GlobalError = { message?: string };
            type FieldErrorsImpl<T extends FieldValues> = {
              [K in keyof T]?: T[K] extends object
                ? Merge<FieldError, FieldErrorsImpl<T[K]>>
                : FieldError;
            };
            type FieldErrors<T extends FieldValues = FieldValues> =
              Partial<FieldErrorsImpl<DeepRequired<T>>> & {
                root?: GlobalError;
                form?: GlobalError;
              };
            declare function lookup<T extends FieldValues = FieldValues>(
              errors: FieldErrors<T>,
              fields: FieldValues,
              name: string,
            ): { error?: FieldError; name: string };
            function assign<T extends FieldValues>(
              errors: FieldErrors<T> | Record<string, never>,
              fields: FieldValues,
              name: string,
            ): FieldErrors<T> {
              lookup(errors, fields, name);
              return errors;
            }
            function copy<T extends FieldValues>(errors: FieldErrors<T>): FieldErrors<T> {
              const cloned = { ...errors };
              return cloned;
            }
            type Opt<T> = { [K in keyof T]?: T[K] };
            type Payload<T extends FieldValues> = { [K in keyof T]?: FieldError };
            function emptyMapped<T extends FieldValues>(
              x: Record<string, never> | Record<number, never> | Record<symbol, never>,
            ): Opt<Payload<T>> {
              return x;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void IncompatibleRecordsAndFieldValuesStillReportErrors()
    {
        const string source = """
            type FieldValues = Record<string, any>;
            type DeepRequired<T> = { [K in keyof T]-?: NonNullable<DeepRequired<T[K]>> };
            type Merge<M, N> = Omit<M, keyof N> & N;
            type FieldError = { message?: string; type?: string };
            type GlobalError = { message?: string };
            type FieldErrorsImpl<T extends FieldValues> = {
              [K in keyof T]?: T[K] extends object
                ? Merge<FieldError, FieldErrorsImpl<T[K]>>
                : FieldError;
            };
            type FieldErrors<T extends FieldValues = FieldValues> =
              Partial<FieldErrorsImpl<DeepRequired<T>>> & {
                root?: GlobalError;
                form?: GlobalError;
              };
            function badMapped<T extends FieldValues>(x: Record<string, string>): FieldErrorsImpl<T> { return x; }
            function badRecord<T extends FieldValues>(x: Record<string, string>): FieldErrors<T> { return x; }
            function badRoot<T extends FieldValues>(x: Record<string, never> | { root: string }): FieldErrors<T> { return x; }
            function badField<T extends FieldValues>(x: Record<string, never> | { foo: number }): FieldErrors<T> { return x; }
            function badNumbers<T extends FieldValues>(x: Record<string, number>): FieldErrors<T> { return x; }
            function badIndex<T extends FieldValues>(x: { [x: string]: string }): FieldErrors<T> { return x; }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322, 2322, 2322, 2322, 2322], diagnostics.Select(static d => d.Code).ToArray());
        Assert.Equal(
            "Type 'Record<string, string>' is not assignable to type 'FieldErrorsImpl<T>'.",
            diagnostics[0].Message);
        Assert.Contains("Record<string, string>", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.Contains("Type '{ root: string; }' is not assignable to type 'FieldErrors<T>'.", diagnostics[2].Message, StringComparison.Ordinal);
        Assert.Contains("Type '{ foo: number; }' is not assignable to type 'FieldErrors<T>'.", diagnostics[3].Message, StringComparison.Ordinal);
        Assert.Contains("Record<string, number>", diagnostics[4].Message, StringComparison.Ordinal);
        Assert.Contains("{ [x: string]: string; }", diagnostics[5].Message, StringComparison.Ordinal);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2018", sortByFile: false);
}

