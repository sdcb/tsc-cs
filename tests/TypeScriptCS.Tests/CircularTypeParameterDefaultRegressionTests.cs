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

    [Fact]
    public void ReportsMutualInterfaceCycleAtSecondDeclarationAfterReference()
    {
        const string source = """
            interface A<T = B> { a: T }
            interface B<U = A> { b: U }
            type X = B;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(2, 17, 2716, "Type parameter 'U' has a circular default.")],
            diagnostics);
    }

    [Theory]
    [InlineData("interface A<T = B> { a: T }\ninterface B<U = C> { b: U }\ninterface C<V = A> { c: V }", 2, 17, "U")]
    [InlineData("type A<T = B> = T;\ntype B<U = C> = U;\ntype C<V = A> = V;", 2, 12, "U")]
    [InlineData("interface A<T = B> { a: T }\ninterface B<U = C> { b: U }\ninterface C<V = D> { c: V }\ninterface D<W = A> { d: W }", 2, 17, "U")]
    [InlineData("interface C<V = A> { c: V }\ninterface B<U = C> { b: U }\ninterface A<T = B> { a: T }", 3, 17, "T")]
    [InlineData("interface A<T = B> { a: T }\nclass B<U = A> { b!: U }", 2, 13, "U")]
    [InlineData("class A<T = B> { a!: T }\ntype B<U = A> = U;", 2, 12, "U")]
    public void ReportsMutualCycleAtPinnedOracleParameter(
        string source,
        int line,
        int column,
        string parameter)
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(line, column, 2716, $"Type parameter '{parameter}' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void ReportsNamespaceInterfaceCircularDefault()
    {
        const string source = "namespace N { export interface Box<T = N.Box> { value: T } }";

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 40, 2716, "Type parameter 'T' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void ReportsNamespaceAliasCircularDefault()
    {
        const string source = "namespace N { export type Box<T = Box> = { value: T }; }";

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 35, 2716, "Type parameter 'T' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void ReportsNestedNamespaceInterfaceCircularDefault()
    {
        const string source = "namespace N { export namespace M { export interface Box<T = Box> { value: T } } }";

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 61, 2716, "Type parameter 'T' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void ReportsNonExportedNamespaceInterfaceCircularDefault()
    {
        const string source = "namespace N { interface Box<T = Box> { value: T } }";

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 33, 2716, "Type parameter 'T' has a circular default.")],
            diagnostics);
    }

    [Theory]
    [InlineData("namespace N { export interface Box<T = Box> { value: T } }\ntype X = N.Box;", 40)]
    [InlineData("namespace N { export class Box<T = Box> { value!: T } }\ntype X = N.Box;", 36)]
    [InlineData("namespace N { export type Box<T = Box> = { value: T }; }\ntype X = N.Box;", 35)]
    public void ReportsNamespaceCircularDefaultOnQualifiedReferenceWithoutMissingName(
        string source,
        int column)
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, column, 2716, "Type parameter 'T' has a circular default.")],
            diagnostics);
    }

    [Fact]
    public void ReportsAliasConstraintAndCircularDefault()
    {
        const string source = "type Box<T extends Box<string> = Box> = { value: T };";

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [
                (1, 24, 2344, "Type 'string' does not satisfy the constraint 'Box<string>'."),
                (1, 34, 2716, "Type parameter 'T' has a circular default."),
            ],
            diagnostics);
    }

    [Fact]
    public void DoesNotReportCircularDefaultWhenExplicitArgumentBreaksCycle()
    {
        const string source = """
            interface A<T = B> { a: T }
            interface B<U = A<string>> { b: U }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void DoesNotReportExcessiveInstantiationForMutualConstraintsWithAnyDefault()
    {
        const string source = """
            type Evolvable<E extends Evolver> = { [P in keyof E]: never; };
            type Evolver<T extends Evolvable<any> = any> = { [key in keyof Partial<T>]: never; };
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void PreservesConstrainedMappedKeyThroughGenericAliasDefault()
    {
        const string source = """
            type Tag<Token extends PropertyKey, TagMetadata> = { [K in Token]: TagMetadata };
            type Tagged<Type, TagName extends PropertyKey, TagMetadata = never> =
              Type & Tag<TagName, TagMetadata>;
            type Example = Tagged<{ value: string }, "tag", number>;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ReportsSecondParameterDefaultReenteringSameInterface()
    {
        const string source = "interface Box<T = string, U = Box<T>> { value: U }";

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [(1, 31, 2716, "Type parameter 'U' has a circular default.")],
            diagnostics);
    }
}
