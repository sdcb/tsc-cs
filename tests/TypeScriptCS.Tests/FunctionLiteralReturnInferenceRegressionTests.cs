namespace TypeScriptCS.Tests;

public sealed class FunctionLiteralReturnInferenceRegressionTests
{
    [Fact]
    public void InfersMixedLiteralAndBareReturnsWithoutWideningTheLiteral()
    {
        const string source = """
            const f = (x: string) => { if (x) { return 1; } return; };
            const g: (x: string) => 1 | undefined | void = f;
            declare function h(action: (x: string) => 1 | undefined | void): void;
            h((x) => { if (x) { return 1; } return; });
            void g;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ExposesMixedLiteralAndBareReturnType()
    {
        const string source = """
            const f = (x: string) => { if (x) { return 1; } return; };
            const bad: never = f;
            void bad;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type '(x: string) => 1 | undefined' is not assignable to type 'never'.", diagnostic.Message);
    }

    [Fact]
    public void KeepsConciseArrowUnitLiteralReturnWidened()
    {
        const string source = """
            const f = () => 1;
            const ok: () => number = f;
            const bad: () => 1 = f;
            void ok;
            void bad;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type '() => number' is not assignable to type '() => 1'.", diagnostic.Message);
    }

    [Fact]
    public void RejectsReturnTwoAgainstLiteralUndefinedCallback()
    {
        const string source = """
            declare function h(action: (x: string) => 1 | undefined): void;
            h((x) => { if (x) { return 2; } return; });
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("Argument of type '(x: string) => 2 | undefined'", diagnostic.Message);
        Assert.Contains("parameter of type '(x: string) => 1 | undefined'", diagnostic.Message);
    }

    [Fact]
    public void PreservesObjectVoidAndUndefinedReturnInference()
    {
        const string source = """
            const object = (flag: boolean) => {
              if (flag) return { value: 1 };
              return { value: 2 };
            };
            const objectOk: (flag: boolean) => { value: number } = object;
            const objectBad: (flag: boolean) => { value: 1 } = object;
            const empty = () => {};
            const bare = () => { return; };
            const value = () => { return undefined; };
            const emptyOk: () => void = empty;
            const bareOk: () => void = bare;
            const valueOk: () => undefined = value;
            const bareBad: () => undefined = bare;
            void objectOk;
            void objectBad;
            void emptyOk;
            void bareOk;
            void valueOk;
            void bareBad;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal(2, diagnostics.Count);
        Assert.Equal(2322, diagnostics[0].Code);
        Assert.Contains("Type '(flag: boolean) => { value: number; }'", diagnostics[0].Message);
        Assert.Contains("type '(flag: boolean) => { value: 1; }'", diagnostics[0].Message);
        Assert.Equal(2322, diagnostics[1].Code);
        Assert.Contains("Type '() => void' is not assignable to type '() => undefined'.", diagnostics[1].Message);
    }

    [Fact]
    public void InfersMixedLiteralReturnForFunctionExpressionsAndObjectMethods()
    {
        const string source = """
            const fn = function (x: string) { if (x) { return 1; } return; };
            const okFn: (x: string) => 1 | undefined = fn;
            const holder = { method(x: string) { if (x) return 1; return; } };
            const okMethod: (x: string) => 1 | undefined = holder.method;
            void okFn;
            void okMethod;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void PreservesLiteralReturnUnderMatchingContextualType()
    {
        const string source = """
            const f: () => 1 | 2 = () => { return 1; };
            const g: (x: string) => 1 | undefined | void = (x) => { if (x) return 1; return; };
            void f;
            void g;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}

