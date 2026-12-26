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

    [Fact]
    public void NewAnonymousClassExpressionReturnsConstructedInstanceType()
    {
        const string source = """
            type Ctor<T> = new (...args: any[]) => T;
            const container: { get<T>(x: Ctor<T> | Function): T } = new (class {
              get<T>(x: Ctor<T>): T { throw 1; }
            })();
            const value = new (class {
              field = 1;
              method() { return "ok"; }
            })();
            const field: number = value.field;
            const method: string = value.method();
            const wrong: number = value.method();
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
    }
}
