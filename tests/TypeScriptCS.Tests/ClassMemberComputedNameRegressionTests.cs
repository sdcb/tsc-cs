namespace TypeScriptCS.Tests;

public sealed class ClassMemberComputedNameRegressionTests
{
    [Fact]
    public void CompoundComputedClassMemberNamesCheckNestedExpressions()
    {
        const string source = """
            class A { [e + 1]() {} }
            class B { [foo()]() {} }
            class C { get [bar as string]() { return 1; } }
            class D { set [flag ? baz : qux](v: number) {} }
            """;

        Assert.Equal(
            [
                (1, 12, 2304, "Cannot find name 'e'."),
                (2, 12, 2304, "Cannot find name 'foo'."),
                (3, 16, 2304, "Cannot find name 'bar'."),
                (4, 16, 2304, "Cannot find name 'flag'."),
                (4, 23, 2304, "Cannot find name 'baz'."),
                (4, 29, 2304, "Cannot find name 'qux'."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions(source));
    }
}
