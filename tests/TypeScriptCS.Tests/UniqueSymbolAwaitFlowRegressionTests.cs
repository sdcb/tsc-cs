using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class UniqueSymbolAwaitFlowRegressionTests
{
    [Fact]
    public void PreservesUniqueSymbolIdentityThroughAwaitedReturnAndCatch()
    {
        const string source = """
            const timedOut = Symbol('timedOut');
            declare function race<T>(promise: Promise<T>): Promise<T | typeof timedOut>;
            async function f(): Promise<number | undefined> {
              const data = await race(Promise.resolve(1)).catch(() => undefined);
              if (data === timedOut) {
                return undefined;
              }
              return data;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void NarrowsGenericUnionAfterUniqueSymbolEqualityCheck()
    {
        const string source = """
            const timedOut = Symbol('timedOut');
            function unwrap<T>(data: T | typeof timedOut): T {
              if (data === timedOut) throw new Error('timed out');
              return data;
            }
            function unwrapSymbol<T extends symbol>(data: T | typeof timedOut): T {
              if (data === timedOut) throw new Error('timed out');
              return data;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void KeepsPlainSymbolAfterUnequalUniqueSymbolComparison()
    {
        const string source = """
            const timedOut = Symbol('timedOut');
            function normalize(data: string | symbol): string {
              if (data === timedOut) return '';
              return data;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("string | symbol", diagnostic.Message);
    }

    [Fact]
    public void KeepsUniqueSymbolUnassignableWithoutNarrowing()
    {
        const string source = """
            const timedOut = Symbol('timedOut');
            function unsound(data: string | typeof timedOut): string {
              return data;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("not assignable to type 'string'", diagnostic.Message);
    }
}

