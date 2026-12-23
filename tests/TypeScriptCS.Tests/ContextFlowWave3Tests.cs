using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ContextFlowWave3Tests
{
    [Fact]
    public void ContextualizesLogicalAssignmentAndAssertionCallbacks()
    {
        const string source = """
            interface Def { when?: (payload: { value: number }) => boolean }
            interface Holder { def: Def }
            declare const holder: Holder;
            holder.def.when ??= (payload) => payload.value > 0;
            const create = ((arg) => arg.length) as ((arg: string) => number);
            class Factory {
              static create = (params?: { coerce?: boolean }) => params;
            }
            const coerce = ((arg) => arg?.coerce) as (typeof Factory)["create"];
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ContextualizesCallbacksInGenericConstructorAggregates()
    {
        const string source = """
            interface Def<T> { callback: (value: T) => T }
            declare const Box: new <T>(def: Def<T>) => { value: T };
            const box = new Box({ callback: (value) => value });
            interface Eq<A> { equals(x: A, y: A): boolean }
            function compareTuple<A extends ReadonlyArray<unknown>>(
              ...eqs: { [K in keyof A]: Eq<A[K]> }
            ): Eq<Readonly<A>> {
              return { equals: (first, second) => eqs.every((eq, i) => eq.equals(first[i], second[i])) };
            }
            interface Ord { compare(x: string, y: string): number }
            declare function collect(O: Ord): <K extends string, A, B>(
              f: (key: K, value: A) => B
            ) => (record: Record<K, A>) => B[];
            declare const ord: Ord;
            const joined = collect(ord)((key, value: string) => `${key}:${value}`)({}).join(",");
            declare function mapTuple<T extends readonly unknown[]>(
              values: T
            ): { [K in keyof T]: T[K] extends string ? (value: T[K]) => number : (value: T[K]) => string };
            mapTuple(["a", "b"]).map((transform) => transform("x"));
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void CountsTryCatchReturnsAndAllowsVoidAssertionSignatures()
    {
        const string source = """
            function bothReturn(flag: boolean): number {
              try { return flag ? 1 : 2; } catch { return 3; }
            }
            function tryTransform(): number {
              try { return Number("1"); } catch { return 0; }
            }
            function assertValue(value: unknown): asserts value is string {}
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void KeepsMissingTryCatchReturnAndNonAssertionSignatureRejected()
    {
        const string source = """
            function missingCatch(): number {
              try { return 1; } catch {}
            }
            function needsValue(value: unknown): value is string {}
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2366, 2355], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void NarrowsOptionalPropertyInsideTryBlock()
    {
        const string source = """
            interface Def { hostname?: RegExp }
            function check(def: Def): boolean {
              try {
                if (def.hostname) {
                  def.hostname.lastIndex = 0;
                  return def.hostname.test("x");
                }
                return false;
              } catch {
                return false;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-context-flow-wave3", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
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

