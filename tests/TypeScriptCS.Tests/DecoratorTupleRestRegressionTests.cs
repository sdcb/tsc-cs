namespace TypeScriptCS.Tests;

public sealed class DecoratorTupleRestRegressionTests
{
    [Fact]
    public void StandardDecoratorsUseEffectiveTupleRestArityAndPositions()
    {
        Assert.Empty(Compile("""
            declare function dec(...args: [Function, any]): void;
            @dec
            class C {}
            """));

        Assert.Empty(Compile("""
            declare function dec(
              ...args: [() => number, ClassMethodDecoratorContext<C, () => number>]
            ): void;
            class C {
              @dec
              m(): number { return 1; }
            }
            """));

        Assert.Empty(Compile("""
            declare function dec(...args: [Function, any, number?]): void;
            @dec
            class C {}
            """));

        var fixedExtra = Assert.Single(Compile("""
            declare function dec(...args: [Function, any, number]): void;
            @dec
            class C {}
            """));
        Assert.Equal((2, 1, 1238), (fixedExtra.Line, fixedExtra.Column, fixedExtra.Code));
        Assert.Contains("with 2 arguments, but the decorator expects 3.", fixedExtra.Message);

        var variableRestBadContext = Assert.Single(Compile("""
            declare function dec(...args: [Function, ...number[]]): void;
            @dec
            class C {}
            """));
        Assert.Equal((2, 2, 1238), (variableRestBadContext.Line, variableRestBadContext.Column, variableRestBadContext.Code));
        Assert.Contains(
            "Argument of type 'ClassDecoratorContext<typeof C>' is not assignable to parameter of type 'number'.",
            variableRestBadContext.Message);

        var fixedBadContext = Assert.Single(Compile("""
            declare function dec(...args: [Function, string]): void;
            @dec
            class C {}
            """));
        Assert.Equal((2, 2, 1238), (fixedBadContext.Line, fixedBadContext.Column, fixedBadContext.Code));
        Assert.Contains(
            "Argument of type 'ClassDecoratorContext<typeof C>' is not assignable to parameter of type 'string'.",
            fixedBadContext.Message);
    }

    [Fact]
    public void LegacyDecoratorsUseEffectiveTupleRestArityAndPositions()
    {
        var legacyClass = Assert.Single(Compile("""
            declare function dec(...args: [Function, any]): void;
            @dec
            class C {}
            """, experimentalDecorators: true));
        Assert.Equal((2, 1, 1238), (legacyClass.Line, legacyClass.Column, legacyClass.Code));
        Assert.Contains("with 1 arguments, but the decorator expects 2.", legacyClass.Message);

        Assert.Empty(Compile("""
            declare function dec(...args: [Function, ...any[]]): void;
            @dec
            class C {}
            """, experimentalDecorators: true));

        var firstPosition = Assert.Single(Compile("""
            declare function dec(...args: [string, any, number]): void;
            class C { constructor(@dec x: number) {} }
            """, experimentalDecorators: true));
        Assert.Equal((2, 24, 1239), (firstPosition.Line, firstPosition.Column, firstPosition.Code));
        Assert.Contains(
            "Argument of type 'typeof C' is not assignable to parameter of type 'string'.",
            firstPosition.Message);

        var reversed = Assert.Single(Compile("""
            declare function dec(...args: [number, any, string]): void;
            class C { constructor(@dec x: number) {} }
            """, experimentalDecorators: true));
        Assert.Equal(1239, reversed.Code);
        Assert.Contains(
            "Argument of type 'typeof C' is not assignable to parameter of type 'number'.",
            reversed.Message);

        var secondPosition = Assert.Single(Compile("""
            declare function dec(...args: [any, string, number]): void;
            class C { constructor(@dec x: number) {} }
            """, experimentalDecorators: true));
        Assert.Equal(1239, secondPosition.Code);
        Assert.Contains(
            "Argument of type 'undefined' is not assignable to parameter of type 'string'.",
            secondPosition.Message);

        Assert.Empty(Compile("""
            declare function dec(...args: [any, any, number]): void;
            class C { constructor(@dec x: number) {} }
            """, experimentalDecorators: true));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(
        string source,
        bool experimentalDecorators = false) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "esnext",
            strict: null,
            sortByFile: false,
            module: "esnext",
            experimentalDecorators: experimentalDecorators);
}
