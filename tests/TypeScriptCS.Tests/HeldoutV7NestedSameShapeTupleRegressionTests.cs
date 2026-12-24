namespace TypeScriptCS.Tests;

public sealed class HeldoutV7NestedSameShapeTupleRegressionTests
{
    private const string ExpectedNestedTupleDiagnostic =
        """
        Type 'T1<U>' is not assignable to type 'T2<U>'.
          Type at position 0 in source is not compatible with type at position 0 in target.
            Type 'number' is not assignable to type '42'.
        """;

    [Fact]
    public void RejectsRecursiveTupleWithDifferentLiteralHeadWithoutStackOverflow()
    {
        const string source = """
            type T1<T> = [number, T1<{ x: T }>];
            type T2<T> = [42, T2<{ x: T }>];

            function qq<U>(x: T1<U>, y: T2<U>) {
                x = y;
                y = x;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((6, 5, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(ExpectedNestedTupleDiagnostic, diagnostic.Message);
    }

    [Fact]
    public void HandlesOfficialNestedSameShapeTupleCaseWithOneDiagnostic()
    {
        const string source = """
            type Magic<X> = X extends [[infer Y, ...infer _], ...infer __] ? Y : never;

            type R = Magic<[[number]]>

            type Recursive<Id> = {
                id: Id
                children: readonly Recursive<Id>[]
            }

            declare function getIds<Id>(items: readonly Recursive<Id>[]): Id[];

            const items = [{
                id: 'a',
                children: [{
                    id: 'b',
                    children: []
                }]
            }] as const satisfies readonly Recursive<string>[]

            const foo = getIds(items)

            const foo2 = getIds([{
                id: 'a',
                children: [{
                    id: 'b',
                    children: []
                }]
            }] as const)

            type T1<T> = [number, T1<{ x: T }>];
            type T2<T> = [42, T2<{ x: T }>];

            function qq<U>(x: T1<U>, y: T2<U>) {
                x = y;
                y = x;  // Error
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((35, 5, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(ExpectedNestedTupleDiagnostic, diagnostic.Message);
    }
}
