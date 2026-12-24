namespace TypeScriptCS.Tests;

public sealed class AsyncGenericEmptyReturnRegressionTests
{
    [Fact]
    public void ExplicitPromiseContextAcceptsEmptyObjectFromAsyncGenericArrow()
    {
        const string source = """
            type Values = Record<string, unknown>;
            type Errors = Partial<Record<string, { message?: string }>>;

            export default async <T extends Values>(
              value: T,
              shouldReturnEmpty: boolean,
            ): Promise<Errors> => {
              if (shouldReturnEmpty) {
                return {};
              }

              const errors: Errors = {};
              return errors;
            };

            export const concise = async <T extends Values>(
              value: T,
            ): Promise<Errors> => ({});
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void IncompatibleAsyncReturnsStillReportDiagnostics()
    {
        const string source = """
            type Values = Record<string, unknown>;

            export const missingRequired = async <T extends Values>(
              value: T,
            ): Promise<{ required: number }> => {
              return {};
            };

            export const wrongField = async <T extends Values>(
              value: T,
            ): Promise<Partial<Record<string, { message?: string }>>> => {
              return { field: { message: 1 } };
            };

            export const genericReturn = async <T extends Values>(
              value: T,
            ): Promise<T> => {
              return {};
            };
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source, target: "es2022");
        Assert.Equal([2741, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Property 'required' is missing", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("Type 'number' is not assignable to type 'string'.", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.Contains("Type '{}' is not assignable to type 'T'.", diagnostics[2].Message, StringComparison.Ordinal);
    }
}

