namespace TypeScriptCS.Tests;

public sealed class GenericTupleRestProjectionRegressionTests
{
    [Fact]
    public void ProjectsGenericRestTupleElementsForCallbacksIterationAndDestructuring()
    {
        const string source = """
            type TypeGuard<T> = (value: unknown) => value is T;
            declare function isArray<T = unknown>(value: unknown): value is T[];
            function check<T extends Array<TypeGuard<unknown>>>(value: unknown, guards: [...T]) {
              if (isArray(guards) && Array.isArray(value) && guards.length === value.length) {
                const every = guards.every((guard, index) => guard(value[index]));
                const [first] = guards;
                for (const guard of guards) {
                  guard(value);
                }
                return every && first(value) && guards[0](value);
              }
              return false;
            }
            void check;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void StillRejectsCallingArrayConstrainedTypeParameter()
    {
        const string source = """
            type TypeGuard<T> = (value: unknown) => value is T;
            function invoke<T extends TypeGuard<unknown>[]>(value: T) {
              return value(1);
            }
            void invoke;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
        Assert.Equal(2349, diagnostic.Code);
        Assert.Equal(
            "This expression is not callable.\n  Type 'TypeGuard<unknown>[]' has no call signatures.",
            diagnostic.Message);
    }
}
