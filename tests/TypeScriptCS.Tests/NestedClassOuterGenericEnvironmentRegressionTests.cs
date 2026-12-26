namespace TypeScriptCS.Tests;

public sealed class NestedClassOuterGenericEnvironmentRegressionTests
{
    [Fact]
    public void NestedClassesInheritOuterGenericEnvironment()
    {
        const string source = """
            function f<T>() {
              return class {
                m(x: T): T { return x; }
              };
            }
            function g<T>() {
              class C { m(x: T): T { return x; } }
              return new C();
            }
            function h<T>() {
              class C {
                static { const x: T | undefined = undefined; void x; }
              }
              return C;
            }
            class Outer<T> {
              m() {
                return class {
                  x?: T;
                  get(): T { return this.x!; }
                };
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
