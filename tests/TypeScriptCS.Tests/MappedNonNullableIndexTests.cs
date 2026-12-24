using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class MappedNonNullableIndexTests
{
    [Fact]
    public void IndexesNonNullableMappedPropertyValue()
    {
        const string source = """
            type Hook = (value: string) => number;
            type Hooks = { beforeRetry?: readonly Hook[] | undefined };
            type NormalizedHooks = {[K in keyof Hooks]-?: Array<NonNullable<Hooks[K]>[number]>};
            declare const hooks: NormalizedHooks;
            const exact: readonly Hook[] = hooks.beforeRetry;
            for (const hook of hooks.beforeRetry) {
              const result: number = hook('value');
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2020"));
    }
}
