namespace TypeScriptCS.Tests;

public sealed class ReadonlyTupleUnionAssignabilityRegressionTests
{
    [Fact]
    public void AcceptsGenericReadonlyVariadicTupleWhereEveryElementIsAssignable()
    {
        const string source = """
            declare function consume(name: string | readonly string[] | undefined): void;

            function direct<T extends readonly string[]>(value: readonly [...T]) {
              const names: readonly string[] = value;
              consume(value);
              return names;
            }

            function propertyRelay<T extends readonly string[]>(value: {
              name?: readonly [...T] | T[number];
            }) {
              consume(value.name);
            }

            function objectRelay<T extends readonly string[]>(value: {
              name?: readonly [...T] | T[number];
              exact?: boolean;
            }) {
              const subscriber: {
                name?: string | readonly string[];
                exact?: boolean;
              } = value;
              return subscriber;
            }

            void direct;
            void propertyRelay;
            void objectRelay;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void RejectsGenericReadonlyVariadicTupleWithIncompatibleElementConstraint()
    {
        const string source = """
            declare function consume(name: string | readonly string[] | undefined): void;

            function relay<T extends readonly (string | number)[]>(value: readonly [...T]) {
              const names: readonly string[] = value;
              consume(value);
              return names;
            }

            void relay;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal([2322, 2345], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(diagnostics, diagnostic =>
            Assert.Contains("is not assignable", diagnostic.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void StillRejectsConcreteReadonlyTupleWithIncompatibleElement()
    {
        const string source = """
            declare function consume(name: string | readonly string[] | undefined): void;

            const values: readonly [string, number] = ["ok", 1];
            const names: readonly string[] = values;
            consume(values);

            void names;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal([2322, 2345], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(diagnostics, diagnostic =>
            Assert.Contains("is not assignable", diagnostic.Message, StringComparison.Ordinal));
    }
}

