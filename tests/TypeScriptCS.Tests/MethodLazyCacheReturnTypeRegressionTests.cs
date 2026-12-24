namespace TypeScriptCS.Tests;

public sealed class MethodLazyCacheReturnTypeRegressionTests
{
    [Fact]
    public void NarrowsLazyCacheValueAssignedInsideUndefinedGuard()
    {
        const string source = """
            interface Template { value: number }
            const templateCache = new WeakMap<object, Template>();
            function createTemplate(): Template { return { value: 1 }; }

            class Part {
              getTemplate(key: object) {
                let template = templateCache.get(key);
                if (template === undefined) {
                  templateCache.set(key, (template = createTemplate()));
                }
                return template;
              }
            }

            const template: Template = new Part().getTemplate({});
            const value: number = template.value;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }
}
