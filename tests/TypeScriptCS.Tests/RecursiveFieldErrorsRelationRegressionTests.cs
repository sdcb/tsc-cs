namespace TypeScriptCS.Tests;

public sealed class RecursiveFieldErrorsRelationRegressionTests
{
    [Fact]
    public void SameRecursiveIntersectionAliasRelatesAcrossIndependentInstances()
    {
        const string source = """
            type FieldValues = Record<string, any>;
            type BrowserNativeObject = Date | FileList | File;
            interface OpaqueTypes {}
            type OpaqueType = OpaqueTypes[keyof OpaqueTypes];
            type DeepRequired<T> = T extends BrowserNativeObject | Blob | OpaqueType
              ? T
              : { [K in keyof T]-?: NonNullable<DeepRequired<T[K]>> };
            type Merge<M, N> = Omit<M, keyof N> & N;
            type FieldError = { type?: string; message?: string };
            type GlobalError = Partial<{ type: string | number; message: string }>;
            type FieldErrorsImpl<T extends FieldValues> = {
              [K in keyof T]?: T[K] extends object
                ? Merge<FieldError, FieldErrorsImpl<T[K]>>
                : FieldError;
            };
            type FieldErrors<T extends FieldValues = FieldValues> = Partial<
              FieldErrorsImpl<DeepRequired<T>>
            > & {
              root?: Record<string, GlobalError> & GlobalError;
              form?: GlobalError & (string extends keyof T ? unknown : { [K in keyof T]?: GlobalError });
            };
            interface Control<T extends FieldValues = FieldValues> {
              _runSchema: (names: string[]) => Promise<{ errors: FieldErrors }>;
            }
            declare function runSchema(): Promise<{ errors: FieldErrors<FieldValues> }>;
            function useFieldArray<T extends FieldValues = FieldValues>(control: Control<T>) {
              control._runSchema(["name"]).then((result) => {
                void result;
              });
            }
            runSchema().then((result: { errors: FieldErrors<FieldValues> }) => {
              void result;
            });
            """;

        var diagnostics = CompileCheck(source);
        Assert.True(
            diagnostics.Length == 0,
            string.Join(
                "\n---\n",
                diagnostics.Select(static diagnostic =>
                    $"{diagnostic.Line}:{diagnostic.Column} TS{diagnostic.Code}: {diagnostic.Message}")));
    }

    [Fact]
    public void IncompatibleFieldErrorsCallbackParametersStillReportErrors()
    {
        const string source = """
            type FieldValues = Record<string, any>;
            type BrowserNativeObject = Date | FileList | File;
            interface OpaqueTypes {}
            type OpaqueType = OpaqueTypes[keyof OpaqueTypes];
            type DeepRequired<T> = T extends BrowserNativeObject | Blob | OpaqueType
              ? T
              : { [K in keyof T]-?: NonNullable<DeepRequired<T[K]>> };
            type Merge<M, N> = Omit<M, keyof N> & N;
            type FieldError = { type?: string; message?: string };
            type GlobalError = Partial<{ type: string | number; message: string }>;
            type FieldErrorsImpl<T extends FieldValues> = {
              [K in keyof T]?: T[K] extends object
                ? Merge<FieldError, FieldErrorsImpl<T[K]>>
                : FieldError;
            };
            type FieldErrors<T extends FieldValues = FieldValues> = Partial<
              FieldErrorsImpl<DeepRequired<T>>
            > & {
              root?: Record<string, GlobalError> & GlobalError;
              form?: GlobalError & (string extends keyof T ? unknown : { [K in keyof T]?: GlobalError });
            };
            declare function runSchema(): Promise<{ errors: FieldErrors }>;
            runSchema().then((result: { errors: { root: string } }) => {
              void result;
            });
            runSchema().then((result: { errors: { form: { message: number } } }) => {
              void result;
            });
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2345, 2345], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Contains("FieldErrors", diagnostic.Message, StringComparison.Ordinal));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2018", sortByFile: false);
}

