namespace TypeScriptCS.Tests;

public sealed class HeldoutV7ClassHeritageCycleTests
{
    [Fact]
    public void ReportsPinnedV7CaseExactly()
    {
        const string source = """
            class C extends N.E { foo: string; } // error

            namespace M {
                export class D extends C { bar: string; }

            }

            namespace N {
                export class E extends M.D { baz: number; }
            }

            namespace O {
                class C2<T> extends Q.E2<T> { foo: T; } // error

                namespace P {
                    export class D2<T> extends C2<T> { bar: T; }
                }

                namespace Q {
                    export class E2<T> extends P.D2<T> { baz: T; }
                }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        Assert.Equal(
            [
                (1, 7, 2506, "'C' is referenced directly or indirectly in its own base expression."),
                (1, 19, 2449, "Class 'E' used before its declaration."),
                (1, 23, 2564, "Property 'foo' has no initializer and is not definitely assigned in the constructor."),
                (4, 18, 2506, "'D' is referenced directly or indirectly in its own base expression."),
                (4, 32, 2564, "Property 'bar' has no initializer and is not definitely assigned in the constructor."),
                (9, 18, 2506, "'E' is referenced directly or indirectly in its own base expression."),
                (9, 34, 2564, "Property 'baz' has no initializer and is not definitely assigned in the constructor."),
                (13, 11, 2506, "'C2' is referenced directly or indirectly in its own base expression."),
                (13, 27, 2449, "Class 'E2' used before its declaration."),
                (13, 35, 2564, "Property 'foo' has no initializer and is not definitely assigned in the constructor."),
                (16, 22, 2506, "'D2' is referenced directly or indirectly in its own base expression."),
                (16, 44, 2564, "Property 'bar' has no initializer and is not definitely assigned in the constructor."),
                (20, 22, 2506, "'E2' is referenced directly or indirectly in its own base expression."),
                (20, 46, 2564, "Property 'baz' has no initializer and is not definitely assigned in the constructor."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsDirectGenericCyclesAtClassNames()
    {
        const string source = """
            class C extends C {}
            class D<T> extends D<T> {}
            class E<T> extends E<string> {}
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        Assert.Equal(
            [
                (1, 7, 2506, "'C' is referenced directly or indirectly in its own base expression."),
                (2, 7, 2506, "'D' is referenced directly or indirectly in its own base expression."),
                (3, 7, 2506, "'E' is referenced directly or indirectly in its own base expression."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsOnlyClassesInsideIndirectCycleAndForwardBaseUses()
    {
        const string source = """
            class A extends B {}
            class B extends C {}
            class C extends B {}
            class D extends B {}
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        Assert.Equal(
            [
                (1, 17, 2449, "Class 'B' used before its declaration."),
                (2, 7, 2506, "'B' is referenced directly or indirectly in its own base expression."),
                (2, 17, 2449, "Class 'C' used before its declaration."),
                (3, 7, 2506, "'C' is referenced directly or indirectly in its own base expression."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsGenericNamespaceCycleAndForwardQualifiedBase()
    {
        const string source = """
            namespace M { export class A<T> extends N.B<T> {} }
            namespace N { export class B<T> extends M.A<T> {} }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        Assert.Equal(
            [
                (1, 28, 2506, "'A' is referenced directly or indirectly in its own base expression."),
                (1, 43, 2449, "Class 'B' used before its declaration."),
                (2, 28, 2506, "'B' is referenced directly or indirectly in its own base expression."),
            ],
            diagnostics);
    }

    [Fact]
    public void ResolvesDottedNamespaceHeritageCycle()
    {
        const string source = """
            namespace A.B {
              export class C extends D.E {}
            }
            namespace A.B.D {
              export class E extends A.B.C {}
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        Assert.Equal(
            [
                (2, 16, 2506, "'C' is referenced directly or indirectly in its own base expression."),
                (2, 28, 2449, "Class 'E' used before its declaration."),
                (5, 16, 2506, "'E' is referenced directly or indirectly in its own base expression."),
            ],
            diagnostics);
    }

    [Fact]
    public void UsesNearestNamespaceBindingWhenResolvingForwardBase()
    {
        const string source = """
            class B {}
            namespace M {
              export class A extends B {}
              class B {}
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 26, 2449, "Class 'B' used before its declaration."), diagnostic);
    }

    [Fact]
    public void AcceptsAcyclicBackwardAmbientAndTypeArgumentInheritance()
    {
        const string source = """
            class Base {}
            class Derived extends Base {}
            class GenericBase<T> {}
            class GenericDerived<T> extends GenericBase<T> {}
            declare class AmbientBase {}
            class AmbientDerived extends AmbientBase {}
            namespace N { export class QualifiedBase {} }
            class QualifiedDerived extends N.QualifiedBase {}
            class RecursiveBase<T> {}
            class RecursiveDerived extends RecursiveBase<RecursiveDerived> {}
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        Assert.Empty(diagnostics);
    }
}

