namespace TypeScriptCS.Tests;

public sealed class ComputedEnumMemberPropertyKeyRegressionTests
{
    [Fact]
    public void InterfaceComputedStringEnumMembersAreAddressableByTheirValues()
    {
        const string source = """
            enum LifecycleHooks {
              BEFORE_MOUNT = 'bm',
              MOUNTED = 'm',
              DEACTIVATED = 'da',
              ACTIVATED = 'a',
            }

            interface ComponentInternalInstance {
              [LifecycleHooks.BEFORE_MOUNT]: string;
              [LifecycleHooks.MOUNTED]: string;
              [LifecycleHooks.DEACTIVATED]: string;
              [LifecycleHooks.ACTIVATED]: string;
            }

            declare const instance: ComponentInternalInstance;
            const bm: string = instance.bm;
            const m: string = instance.m;
            const da: string = instance.da;
            const a: string = instance.a;
            void bm; void m; void da; void a;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void InterfaceComputedNumericEnumMemberUsesItsValueName()
    {
        const string source = """
            enum Keys {
              Zero,
              One,
            }

            interface Values {
              [Keys.Zero]: string;
              [Keys.One]: number;
            }

            declare const values: Values;
            const zero: string = values[0];
            const one: number = values["1"];
            void zero; void one;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }
}
