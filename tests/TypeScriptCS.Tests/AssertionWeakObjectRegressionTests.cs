namespace TypeScriptCS.Tests;

public sealed class AssertionWeakObjectRegressionTests
{
    [Fact]
    public void ArrayAssertionsAreComparableToWeakOptionalObjectTargets()
    {
        const string source = """
            declare const array: unknown[];
            declare const readonlyArray: readonly unknown[];
            declare const tuple: [string];
            const obj = array as { root?: unknown };
            const reverse = obj as unknown[];
            const readonlyObj = readonlyArray as { root?: unknown };
            const tupleObj = tuple as { root?: unknown };
            void obj;
            void reverse;
            void readonlyObj;
            void tupleObj;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void NonOverlappingArrayAssertionsStillReport2352()
    {
        const string source = """
            declare const array: unknown[];
            const required = array as { root: unknown };
            const indexed = array as { [key: string]: unknown };
            const incompatibleMember = array as { push?: string };
            void required;
            void indexed;
            void incompatibleMember;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        Assert.Equal([2352, 2352, 2352], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void ArrayRemainsNonAssignableToWeakObjectTarget()
    {
        const string source = """
            declare const array: unknown[];
            const obj: { root?: unknown } = array;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));

        Assert.Contains(diagnostic.Code, new[] { 2322, 2559 });
    }
}

