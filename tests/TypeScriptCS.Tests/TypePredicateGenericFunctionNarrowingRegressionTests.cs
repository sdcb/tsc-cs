namespace TypeScriptCS.Tests;

public sealed class TypePredicateGenericFunctionNarrowingRegressionTests
{
    [Fact]
    public void NegatedTypePredicateRemovesGenericFunctionAliasFromObjectUnion()
    {
        const string source = """
            interface WritableComputedOptions<T> {
              get(): T;
              set(value: T): void;
            }

            type ComputedGetter<T> = (oldValue?: T) => T;
            declare function isFunction(value: unknown): value is Function;

            declare const option: WritableComputedOptions<number> | ComputedGetter<number>;
            if (isFunction(option)) {
              // @ts-expect-error WritableComputedOptions is excluded on the true branch.
              option.get();
            }
            if (!isFunction(option)) {
              option.get();
              option.set(1);
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void NegatedTypePredicateKeepsFunctionAliasWithDifferentTypeArgument()
    {
        const string source = """
            type Getter<T> = () => T;
            declare function isNumberGetter(value: unknown): value is Getter<number>;

            declare const value: Getter<number> | Getter<string>;
            if (!isNumberGetter(value)) {
              const stringGetter: Getter<string> = value;
              void stringGetter;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }
}
