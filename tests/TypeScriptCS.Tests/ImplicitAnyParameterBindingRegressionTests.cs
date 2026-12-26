namespace TypeScriptCS.Tests;

public sealed class ImplicitAnyParameterBindingRegressionTests
{
    [Fact]
    public void ParameterImplicitAnyTracksEffectiveNoImplicitAny()
    {
        const string source = "const f = (x) => x;\nfunction g(y) { return y; }\n";
        Assert.Equal(
            [
                (1, 12, 7006, "Parameter 'x' implicitly has an 'any' type."),
                (2, 12, 7006, "Parameter 'y' implicitly has an 'any' type."),
            ],
            Compile(source, strict: false, noImplicitAny: true));

        Assert.DoesNotContain(
            Compile(source, strict: true, noImplicitAny: false),
            static diagnostic => diagnostic.Code == 7006);
    }

    [Fact]
    public void BindingPatternParametersReportEligibleTs7031Leaves()
    {
        Assert.Equal(
            [
                (1, 13, 7031, "Binding element 'x' implicitly has an 'any' type."),
                (1, 24, 7031, "Binding element 'z' implicitly has an 'any' type."),
            ],
            Compile("function f([x, {y = 1, z}]) {}\n", strict: false, noImplicitAny: true));
        Assert.Equal(
            [(1, 13, 7031, "Binding element 'x' implicitly has an 'any' type.")],
            Compile("const f = ({x}) => x;\n", strict: false, noImplicitAny: true));
        Assert.Equal(
            [(1, 17, 7031, "Binding element 'b' implicitly has an 'any' type.")],
            Compile("function f({a: {b}}) {}\n", strict: false, noImplicitAny: true));
        Assert.Equal(
            [(1, 15, 7031, "Binding element 'x' implicitly has an 'any' type.")],
            Compile("function f([, x]) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile("function f({...rest}) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile("function f([...rest]) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile("function f({a = 1}) {}\n", strict: false, noImplicitAny: true));
    }

    [Fact]
    public void TypedDefaultedAndContextualBindingPatternParametersDoNotReport()
    {
        Assert.Empty(Compile("function f({x}: {x:number}) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile("function f({x} = {x:1}) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile("const f = ({x}: any) => x;\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile(
            "const f: (arg: {x:number}) => any = ({x}) => x;\n",
            strict: false,
            noImplicitAny: true));
        Assert.Empty(Compile(
            "const f: (arg: [number]) => any = ([x]) => x;\n",
            strict: false,
            noImplicitAny: true));
    }

    [Fact]
    public void RestParametersUseTs7019AndPatternRestReportsLeafTs7031()
    {
        Assert.Equal(
            [(1, 12, 7019, "Rest parameter 'xs' implicitly has an 'any[]' type.")],
            Compile("function f(...xs) {}\n", strict: false, noImplicitAny: true));
        Assert.Equal(
            [(1, 12, 7019, "Rest parameter 'ys' implicitly has an 'any[]' type.")],
            Compile("const g = (...ys) => {};\n", strict: false, noImplicitAny: true));
        Assert.Equal(
            [(1, 16, 7031, "Binding element 'x' implicitly has an 'any' type.")],
            Compile("function h(...[x]) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile(
            "const f: (...xs: number[]) => any = (...xs) => 1;\n",
            strict: false,
            noImplicitAny: true));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(
        string source,
        bool strict,
        bool noImplicitAny) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2020",
            strict: strict,
            noImplicitAny: noImplicitAny,
            sortByFile: false);
}
