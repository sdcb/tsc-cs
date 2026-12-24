using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ZodContextualCallbackWaveTests
{
    [Fact]
    public void ContextuallyTypesOptionalGenericPromiseCallbacks()
    {
        const string source = """
            declare function withOptionalCallback<TResult>(
              callback?: ((value: string) => TResult | PromiseLike<TResult>) | null
            ): Promise<TResult>;

            withOptionalCallback((value) => value.length);
            withOptionalCallback(function (value) { return value.toUpperCase(); });

            Promise.resolve(["a", "b"]).then((values) => {
              const first: string = values[0];
              return first.length;
            });
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ReportsTypedBodyErrorsWithoutImplicitAny()
    {
        const string source = """
            declare function withOptionalCallback<TResult>(
              callback?: ((value: string) => TResult | PromiseLike<TResult>) | null
            ): TResult | undefined;

            withOptionalCallback((value) => value.missing);
            withOptionalCallback(function (value) { return value.missing; });
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2339, 2339], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(diagnostics, static diagnostic =>
        {
            Assert.Equal("Property 'missing' does not exist on type 'string'.", diagnostic.Message);
        });
    }

    [Fact]
    public void KeepsImplicitAnyForAmbiguousAndMissingCallbackContexts()
    {
        const string source = """
            declare function withAmbiguousCallback(
              callback?: (((value: string) => number) | ((value: number) => number)) | null
            ): void;

            withAmbiguousCallback((value) => value.toString());
            const standalone = (value) => value;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([7006, 7006], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Contains("implicitly has an 'any' type", diagnostic.Message));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source);
}
