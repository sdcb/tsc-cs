namespace TypeScriptCS.Tests;

public sealed class ContextualDefaultParameterRegressionTests
{
    [Fact]
    public void ContextualMethodDefaultRemovesUndefinedInBodyAndKeepsOptionalSignature()
    {
        const string source = """
            interface Ctx {
              push(code: string, newlineIndex?: number): void;
              select(value?: number | null): void;
            }

            const ctx: Ctx = {
              push(code, newlineIndex = -2) {
                const n: number = newlineIndex;
                const c: string = code;
                void n;
                void c;
              },
              select(value = null) {
                const v: number | null = value;
                void v;
              },
            };

            ctx.push("x");
            ctx.push("x", undefined);
            ctx.push("x", 2);
            ctx.select();
            ctx.select(undefined);
            ctx.select(null);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ContextualMethodWithoutDefaultRetainsUndefinedInBody()
    {
        const string source = """
            interface Ctx {
              push(newlineIndex?: number): void;
            }

            const ctx: Ctx = {
              push(newlineIndex) {
                const n: number = newlineIndex;
                void n;
              },
            };
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'number | undefined' is not assignable to type 'number'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ContextualMethodInitializerTypeDeterminesWhetherUndefinedIsRemoved()
    {
        const string source = """
            declare const maybe: number | undefined;

            interface Ctx {
              fromMaybe(value?: number): void;
              fromUndefined(value?: number): void;
            }

            const ctx: Ctx = {
              fromMaybe(value = maybe) {
                const n: number = value;
                void n;
              },
              fromUndefined(value = undefined) {
                const n: number = value;
                void n;
              },
            };
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
        Assert.All(
            diagnostics,
            diagnostic => Assert.Contains("Type 'number | undefined' is not assignable to type 'number'", diagnostic.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void ExplicitObjectLiteralMethodDefaultsRemoveUndefinedOnlyWithoutUndefinedInitializer()
    {
        const string source = """
            const methods = {
              withNumber(value: number = 1) {
                const n: number = value;
                void n;
              },
              withUnion(value: number | undefined = 1) {
                const n: number = value;
                void n;
              },
              keepUndefined(value: number | undefined = undefined) {
                const n: number = value;
                void n;
              },
            };

            methods.withNumber();
            methods.withUnion();
            methods.keepUndefined();
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'number | undefined' is not assignable to type 'number'", diagnostic.Message, StringComparison.Ordinal);
    }
}
