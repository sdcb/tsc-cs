namespace TypeScriptCS.Tests;

public sealed class CanonicalInferenceRegressionTests
{
    [Fact]
    public void ReduceCallbackAccumulatorInfersFromContextIndependentCallExpression()
    {
        const string source = """
            interface Semigroup<S> { readonly concat: (first: S, second: S) => S; }
            interface NEA<A> extends ReadonlyArray<A> { readonly 0: A; }
            export const foldMap =
              <S>(S: Semigroup<S>) =>
              <A>(f: (a: A) => S) =>
              (as: NEA<A>): S =>
                as.slice(1).reduce((s, a) => S.concat(s, f(a)), f(as[0]));
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, strict: true));
    }

    [Fact]
    public void GenericTupleRestIterableDoesNotLeakRestArrayIntoElementType()
    {
        const string source = """
            interface NodeValue { parse(): void; }
            type Options = Readonly<[NodeValue, NodeValue, ...NodeValue[]]>;
            function parseAll<T extends Options>(values: T) {
              for (const value of values) {
                value.parse();
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, strict: true));
    }
}
