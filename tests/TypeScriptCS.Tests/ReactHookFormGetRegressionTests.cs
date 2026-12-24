namespace TypeScriptCS.Tests;

public sealed class ReactHookFormGetRegressionTests
{
    [Fact]
    public void NonDiscriminatedUnionSpreadKeepsDistributedMembers()
    {
        const string source = """
            type FieldOptions = Partial<{ flag: boolean; label: string }> &
              (
                | { kind?: 1; alternate?: undefined }
                | { kind?: undefined; alternate?: 1 }
                | { kind?: undefined; alternate?: undefined }
              );
            type Field = {
              _f: {
                ref: string;
                name: string;
                refs?: string[];
              } & FieldOptions;
            };
            declare const field: Field;
            const next = { ...field._f };
            next.refs = [];
            next.ref = "updated";
            delete next.refs;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ExplicitGenericReturnInCapturedCallbackPreservesSpreadMembers()
    {
        const string source = """
            type FieldOptions = Partial<{ flag: boolean; label: string }> &
              (
                | { kind?: 1; alternate?: undefined }
                | { kind?: undefined; alternate?: 1 }
                | { kind?: undefined; alternate?: undefined }
              );
            type FieldRefs = Partial<{ [key: string]: Field | FieldRefs }>;
            type Field = {
              _f: {
                ref: string;
                name: string;
                refs?: string[];
              } & FieldOptions;
            };
            declare function get<T, TResult = unknown>(
              object: T,
              path: string,
              defaultValue?: unknown,
            ): TResult;
            declare const fields: FieldRefs;
            function register(name: string) {
              let field: Field | undefined = get(fields, name);
              const callback = (value: string | null): void => {
                if (value) {
                  field = get<FieldRefs, Field>(fields, name);
                  const next = { ...field._f };
                  next.refs = [];
                  next.ref = value;
                  delete next.refs;
                } else {
                  field = get<FieldRefs, Field>(fields, name, {});
                }
              };
              return callback;
            }
            void register;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}

