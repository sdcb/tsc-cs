using TypeScriptCS.Compilation;

namespace TypeScriptCS.Tests;

public sealed class RealProjectSemanticWaveTests
{
    [Fact]
    public void ResolvesTemplateInferNestedNamespacesAndGlobalThis()
    {
        const string source = """
            export namespace Outer {
              namespace Inner { type K = 'a' | 'b'; }
              type Config = { key?: Inner.K };
              namespace Watch { type Mode = 'auto' | 'manual'; }
              type Watch = { mode?: Watch.Mode };
            }

            export type Fix<S extends string> = S extends `[${infer Head}]${infer Tail}`
              ? Tail extends `[${string}` ? `${Head}.${Fix<Tail>}` : `${Head}${Fix<Tail>}`
              : S;

            export type FindGlobal<Name extends string> =
              typeof globalThis extends { [K in Name]: infer Value } ? Value : never;
            """;

        var path = Path.Combine(Path.GetTempPath(), "typescriptcs-real-semantic-wave.ts");
        try
        {
            File.WriteAllText(path, source);
            var compilation = Compiler.CompileFile(path);
            Assert.Empty(compilation.Diagnostics.Diagnostics);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
