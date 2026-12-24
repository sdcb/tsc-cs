namespace TypeScriptCS.Tests;

public sealed class HeldoutV8DecoratorComputedMethodTests
{
    [Fact]
    public void ReportsUncalledLegacyDecoratorBeforeComputedMethodName()
    {
        const string source = """
            declare function dec(): <T>(target: any, propertyKey: string, descriptor: TypedPropertyDescriptor<T>) => TypedPropertyDescriptor<T>;

            class C {
                @dec ["method"]() {}
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: false,
            sortByFile: false,
            experimentalDecorators: true);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 5, 1329), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "'dec' accepts too few arguments to be used as a decorator here. Did you mean to call it first and write '@dec()'?",
            diagnostic.Message);
    }

    [Fact]
    public void ParsesComputedMethodNamesAfterDecoratorCallsAndAcceptsTwoParameterDecorator()
    {
        const string source = """
            declare function dec(value: any): any;
            declare function field(target: any, key: string): void;

            const holder = { value: 1 };
            const method = "computed";
            class C {
                @dec(holder["value"]) [method]() {}
                @field ["two"]() {}
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: false,
            sortByFile: false,
            experimentalDecorators: true);

        Assert.Empty(diagnostics);
    }
}
