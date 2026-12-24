namespace TypeScriptCS.Tests;

public sealed class RealProjectRegressionTests
{
    [Fact]
    public void ArrayLiteralOverloadsPreserveArrayLikeAndTupleCandidates()
    {
        const string source = """
            interface NonEmptyArray<A> extends ReadonlyArray<A> {
              readonly 0: A;
            }
            type NonEmptyTuple<A> =
              | readonly [A, ...A[]]
              | { 0: A; length: number; concat(other: readonly A[]): NonEmptyTuple<A> };
            declare function concat<A>(second: NonEmptyArray<A>): (first: ReadonlyArray<A>) => NonEmptyArray<A>;
            declare function concat<A>(second: ReadonlyArray<A>): (first: NonEmptyArray<A>) => NonEmptyArray<A>;
            declare function choose(x: NonEmptyTuple<string>): 'first';
            declare function choose(x: readonly string[]): 'second';
            declare function pipe<A, B>(value: A, fn: (value: A) => B): B;
            declare const init: ReadonlyArray<string>;
            export const snoc = (items: ReadonlyArray<string>, end: string): NonEmptyArray<string> =>
              pipe(items, concat([end]));
            const chosen: 'first' = choose(['x']);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void BlockArrowContextualizedByOverloadedObjectRetainsAssignability()
    {
        const string source = """
            interface Dual {
              <DataLast extends (...args: any[]) => any, DataFirst extends (...args: any[]) => any>(
                arity: Parameters<DataFirst>['length'],
                body: DataFirst,
              ): DataLast & DataFirst;
              <DataLast extends (...args: any[]) => any, DataFirst extends (...args: any[]) => any>(
                isDataFirst: (args: IArguments) => boolean,
                body: DataFirst,
              ): DataLast & DataFirst;
            }
            const dual: Dual = (arity: any, body: any) => {
              const isDataFirst: (args: IArguments) => boolean =
                typeof arity === 'number' ? (args) => args.length >= arity : arity;
              return function (this: any) {
                const args = Array.from(arguments);
                if (isDataFirst(arguments)) {
                  return body.apply(this, args);
                }
                return (self: any) => body(self, ...args);
              };
            };
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }
}
