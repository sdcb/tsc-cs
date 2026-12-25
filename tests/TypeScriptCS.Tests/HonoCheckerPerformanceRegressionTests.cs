namespace TypeScriptCS.Tests;

public sealed class HonoCheckerPerformanceRegressionTests
{
    [Fact]
    public void RecursiveBuilderStateParametersAreUnobservableAcrossInstantiations()
    {
        const string source = """
            interface Handler<
              E extends object,
              S extends object,
              BasePath extends string,
              CurrentPath extends string,
            > {
              <SubPath extends string>(
                path: SubPath,
              ): Hono<E, S & { path: SubPath }, BasePath, `${BasePath}${SubPath}`>
            }

            class Hono<
              E extends object,
              S extends object = {},
              BasePath extends string = '/',
              CurrentPath extends string = BasePath,
            > {
              get!: Handler<E, S, BasePath, CurrentPath>
              clone!: () => Hono<E, S, BasePath, CurrentPath>
            }

            declare const app: Hono<{}, { route: string }, '/api'>
            declare function filterStaticRoutes<E extends object>(app: Hono<E>): void
            filterStaticRoutes(app)
            const compatible: Hono<{}> = app
            """;

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source));
    }

    [Fact]
    public void MutuallyRecursivePhantomGenericInstantiationsRemainAssignable()
    {
        const string source = """
            interface Grow<T> {
              next: Grow<T[]>
            }

            interface Left<T> {
              right: Right<T>
            }

            interface Right<T> {
              left: Left<T[]>
            }

            declare const grow: Grow<string>
            declare const left: Left<string>
            const growTarget: Grow<number> = grow
            const leftTarget: Left<number> = left
            """;

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source));
    }

    [Fact]
    public void ObservableRecursiveGenericParameterStillRejectsAssignment()
    {
        const string source = """
            interface Box<T> {
              next: Box<T>
              value: T
            }

            declare const box: Box<string>
            const target: Box<number> = box
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void NestedInstantiationOfRootGenericStillObservesArguments()
    {
        const string source = """
            interface Box<T> {
              get(): T | undefined
            }

            declare const box: Box<Box<string>>
            const target: Box<Box<number>> = box
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void NestedCollectiveInstantiationStillObservesArguments()
    {
        const string source = """
            interface Box<T> {
              get(): T
            }

            declare const box: Box<Box<string>[]>
            const target: Box<Box<number>[]> = box
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void NestedObjectMemberInstantiationStillObservesArguments()
    {
        const string source = """
            interface Box<T> {
              get(): T
            }

            declare const box: Box<{ inner: Box<string> }>
            const target: Box<{ inner: Box<number> }> = box
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void GenericSignatureConstraintsDoNotCreateObservableParameterUses()
    {
        const string source = """
            interface ConstraintOnly<P extends string> {
              call: <Q extends P>(value: Q) => void
            }

            declare const value: ConstraintOnly<'a'>
            const target: ConstraintOnly<'b'> = value
            """;

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source));
    }
}
