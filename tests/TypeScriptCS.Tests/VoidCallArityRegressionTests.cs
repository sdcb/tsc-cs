namespace TypeScriptCS.Tests;

public sealed class VoidCallArityRegressionTests
{
    [Fact]
    public void TrailingVoidAndVoidUnionParametersAcceptZeroArguments()
    {
        const string source = """
            interface PromiseLike<T> {}
            declare function fVoid(value: void): void;
            declare function fVoidUnion(value: void | PromiseLike<void>): void;
            declare function fVoidOrNumber(value: void | number): void;
            declare function fVoidWithOptionalTail(value: void, trailing?: number): void;
            fVoid();
            fVoidUnion();
            fVoidOrNumber();
            fVoidWithOptionalTail();
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void NonVoidRequiredParametersStillReportMissingArguments()
    {
        const string source = """
            declare function fUnknown(value: unknown): void;
            declare function fNumber(value: number): void;
            fUnknown();
            fNumber();
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        Assert.Equal(2, diagnostics.Length);
        Assert.Equal((3, 2554, "Expected 1 arguments, but got 0."), diagnostics[0]);
        Assert.Equal((4, 2554, "Expected 1 arguments, but got 0."), diagnostics[1]);
    }

    [Fact]
    public void EarlierNonVoidRequiredParameterRemainsMandatory()
    {
        const string source = """
            declare function fTwo(value: void, required: number): void;
            fTwo();
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2554, diagnostic.Code);
        Assert.Equal("Expected 2 arguments, but got 0.", diagnostic.Message);
    }

    [Fact]
    public void TrailingVoidKeepsEarlierRequiredPrefixAndReportsRange()
    {
        const string source = """
            declare function prefixed(prefix: string, value: void): void;
            prefixed("ok");
            prefixed();
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithLineCode(source));
        Assert.Equal((3, 2554, "Expected 1-2 arguments, but got 0."), diagnostic);
    }

    [Fact]
    public void OverloadResolutionRecognizesApplicableTrailingVoidSignature()
    {
        const string source = """
            interface Overloaded {
              (value: void): "void";
              (value: number): "number";
            }
            declare const overloaded: Overloaded;
            declare function pick(value: number, trailing: void): "first";
            declare function pick(value: void): "second";
            const fromInterface: "void" = overloaded();
            const fromFunction: "second" = pick();
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void AsyncPromiseReturnProvidesVoidExecutorContext()
    {
        const string source = """
            async function delay(): Promise<void> {
              return new Promise((resolve) => {
                resolve();
              });
            }
            const explicit = new Promise<void>((resolve) => resolve());
            const concise = async (): Promise<void> => new Promise((resolve) => resolve());
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
