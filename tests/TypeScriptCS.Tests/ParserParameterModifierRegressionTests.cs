namespace TypeScriptCS.Tests;

public sealed class ParserParameterModifierRegressionTests
{
    [Fact]
    public void ConstructorParametersValidateModifierGrammar()
    {
        Assert.Equal(
            [(1, 30, 1028)],
            Compile("class C { constructor(public private x: number = 1) {} }"));
        Assert.Equal(
            [(1, 31, 1028)],
            Compile("class C { constructor(private protected x: number = 1) {} }"));
        Assert.Equal(
            [(1, 32, 1030)],
            Compile("class C { constructor(readonly readonly x: number = 1) {} }"));
        Assert.Equal(
            [(1, 23, 1090)],
            Compile("class C { constructor(static x: number = 1) {} }"));
        Assert.Equal(
            [(1, 23, 1090)],
            Compile("class C { constructor(export x: number = 1) {} }"));
        Assert.Equal(
            [(1, 23, 1090)],
            Compile("class C { constructor(declare x: number = 1) {} }"));
        Assert.Equal(
            [(1, 23, 1090)],
            Compile("class C { constructor(async x: number = 1) {} }"));
        Assert.Equal(
            [(1, 23, 1275)],
            Compile("class C { constructor(accessor x: number = 1) {} }"));
        Assert.Equal(
            [(1, 30, 1242)],
            Compile("class C { constructor(public abstract x: number = 1) {} }"));
        Assert.Equal(
            [(1, 30, 1274)],
            Compile("class C { constructor(public in x: number = 1) {} }"));
        Assert.Equal(
            [(1, 30, 1274)],
            Compile("class C { constructor(public out x: number = 1) {} }"));
    }

    [Fact]
    public void FunctionMethodAndAccessorParametersValidateModifierGrammar()
    {
        Assert.Equal(
            [(1, 12, 2369), (1, 19, 1028)],
            Compile("function f(public private x: number = 1) {}"));
        Assert.Equal(
            [(1, 13, 1090)],
            Compile("class C { m(static x: number = 1) {} }"));
        Assert.Equal(
            [(1, 21, 1275)],
            Compile("class C { set value(accessor x: number) {} }"));
    }

    [Fact]
    public void LegalParameterModifiersStayClean()
    {
        Assert.Empty(Compile("class C { constructor(x: number = 1) {} }"));
        Assert.Empty(Compile("class C { constructor(public readonly x: number = 1) {} }"));
        Assert.Empty(Compile("class C { constructor(readonly x: number) {} }"));
        Assert.Empty(Compile("class C { m(x: number) {} }"));
    }

    private static (int Line, int Column, int Code)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "esnext", module: "esnext")
            .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
            .ToArray();
}
