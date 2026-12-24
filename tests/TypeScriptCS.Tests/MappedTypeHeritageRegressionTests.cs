using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MappedTypeHeritageRegressionTests
{
    [Fact]
    public void InterfaceInheritsNestedMappedIntersectionProperties()
    {
        var diagnostics = CompileCheck("""
            type Flatten<T> = { [k in keyof T]: T[k] };
            type EmptyToNever<T> = keyof T extends never ? never : T;
            interface Def { type: string; foo?: number; input?: unknown; }
            type Params<T extends Def, IssueTypes> = Flatten<
              Partial<
                EmptyToNever<
                  Omit<T, "type"> &
                    ([IssueTypes] extends [never]
                      ? {}
                      : { error?: string | undefined; message?: string | undefined; })
                >
              >
            >;
            type TypeParams<T extends { _zod: { def: Def; isst: unknown } } = { _zod: { def: Def; isst: string } }> =
              Params<T["_zod"]["def"], NonNullable<T["_zod"]["isst"]>>;
            interface P extends TypeParams { x?: number; }
            declare const p: P;
            const err = p.error;
            const x = p.x;
            const foo = p.foo;
            const bad: P = { error: 1 };
            void err; void x; void foo; void bad;
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'number' is not assignable to type 'string'.", diagnostic.Message, StringComparison.Ordinal);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2020", sortByFile: false);
}
