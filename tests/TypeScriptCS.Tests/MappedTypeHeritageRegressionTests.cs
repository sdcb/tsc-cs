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

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-mapped-heritage", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
