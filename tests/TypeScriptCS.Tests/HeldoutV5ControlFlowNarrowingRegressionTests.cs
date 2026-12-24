using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5ControlFlowNarrowingRegressionTests
{
    [Fact]
    public void NarrowsComputedElementAccessesInNullishAndTypeofGuards()
    {
        const string source = """
            function f1(obj: Record<string, unknown>, key: string) {
                if (typeof obj[key] === "string") {
                    obj[key].toUpperCase();
                }
            }

            function f2(obj: Record<string, string | undefined>, key: string) {
                if (obj[key] !== undefined) {
                    obj[key].toUpperCase();
                }
                let key2 = key + key;
                if (obj[key2] !== undefined) {
                    obj[key2].toUpperCase();
                }
                const key3 = key + key;
                if (obj[key3] !== undefined) {
                    obj[key3].toUpperCase();
                }
            }

            type Thing = { a?: string, b?: number, c?: number };

            function f3(obj: Thing, key: keyof Thing) {
                if (obj[key] !== undefined) {
                    if (typeof obj[key] === "string") {
                        obj[key].toUpperCase();
                    }
                    if (typeof obj[key] === "number") {
                        obj[key].toFixed();
                    }
                }
            }

            function f4<K extends string>(obj: Record<K, string | undefined>, key: K) {
                if (obj[key]) {
                    obj[key].toUpperCase();
                }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NarrowsElementAccessesOfKnownLiteralKeys()
    {
        const string source = """
            declare const aIndex: "key";
            const a: { key?: { x?: number } } = {};
            if (a[aIndex] && a[aIndex].x) {
                a[aIndex].x;
            }

            declare const bIndex: "key";
            const b: { key: { x?: number } } = { key: {} };
            if (b[bIndex].x) {
                b[bIndex].x;
            }

            declare const cIndex: 1;
            interface Foo {
                x: number | undefined;
            }
            const c: Foo[] = [];
            if (c[cIndex].x) {
                c[cIndex].x;
            }

            declare const aliasIndex: "alias";
            const aliasObj: { alias?: { value: number } } = {};
            if (aliasObj[aliasIndex]) {
                aliasObj.alias.value;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void StillReportsUnguardedPossiblyUndefinedElementAccess()
    {
        const string source = """
            function read(obj: Record<string, string | undefined>, key: string) {
                return obj[key].toUpperCase();
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(18048, diagnostic.Code);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-flow", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
