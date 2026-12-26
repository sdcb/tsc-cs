namespace TypeScriptCS.Tests;

public sealed class CircularTypeParameterDefaultRegressionTests
{
    [Fact]
    public void ReportsCircularDefaultForInterfaceWithoutCrashing()
    {
        const string source = "interface Box<T = Box> { value: T }";

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 19, 2716, "Type parameter 'T' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void ReportsCircularDefaultForClassWithoutCrashing()
    {
        const string source = "class Box<T = Box> { value!: T }";

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 15, 2716, "Type parameter 'T' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void ReportsCircularDefaultForTypeAlias()
    {
        const string source = "type Box<T = Box> = { value: T };";

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 14, 2716, "Type parameter 'T' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void ReportsCircularDefaultOnceWhenTheDeclarationIsReferenced()
    {
        const string source = """
            interface Box<T = Box> { value: T }
            type X = Box;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 19, 2716, "Type parameter 'T' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void DoesNotReportConstraintErrorForCircularDefault()
    {
        const string source = "interface Box<T extends {} = Box> { value: T }";

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 30, 2716, "Type parameter 'T' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void ReportsMutualInterfaceDefaultCycleOnceAtTheInnerDeclaration()
    {
        const string source = """
            interface A<T = B> { a: T }
            interface B<U = A> { b: U }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(2, 17, 2716, "Type parameter 'U' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void ReportsMutualAliasDefaultCycleOnceAtTheInnerDeclaration()
    {
        const string source = """
            type A<T = B> = T;
            type B<U = A> = U;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(2, 12, 2716, "Type parameter 'U' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void PreservesRegularExplicitAndMultiLayerDefaults()
    {
        const string source = """
            interface Box<T = Box<number>> { value: T }
            interface Plain<T = string> { value: T }
            class Pair<T, U = T[]> { left!: T; right!: U }
            type Alias<T = string> = { value: T };
            type Layer<T = string> = { value: T };
            type Outer<U = Layer> = { value: U };
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
