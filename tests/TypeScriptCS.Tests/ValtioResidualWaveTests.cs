using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ValtioResidualWaveTests
{
    [Fact]
    public void RegistersTopLevelDestructuringBeforeCrossModuleExportedArrowResolution()
    {
        var diagnostics = CompileCheck(
            ("consumer.ts", "import { isProxyMap } from './owner.ts';\nexport const check = isProxyMap;\n"),
            ("owner.ts", """
                export function states(): { proxyStateMap: WeakMap<object, number>; snapCache: WeakMap<object, [number, unknown]> } {
                  return { proxyStateMap: new WeakMap(), snapCache: new WeakMap() };
                }
                const { proxyStateMap, snapCache } = states();
                export const isProxyMap = (value: object): boolean => {
                  const cached = snapCache.get(value);
                  return proxyStateMap.has(value) && cached?.[0] === 1;
                };
                """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PredeclaresBlockLexicalBindingsWithoutErasingLaterTypes()
    {
        var diagnostics = CompileCheck(("index.ts", """
            export function build<T extends object>(value: T) {
              const readVersion = () => checkVersion;
              let checkVersion = 1;
              const readStateCount = () => propStates.size;
              const propStates = new Map<string, T>();
              const readObject = () => vObject;
              const vObject: { value: T } = { value };
              const readNested = () => nested.toUpperCase();
              const { nested }: { nested: string } = { nested: "ok" };
              const construct = () => new Local();
              class Local {}
              const wrong: number = vObject.value;
              return { readVersion, readStateCount, readObject, readNested, construct, wrong };
            }
            """));

        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code is 2304 or 7006 or 7031);
        Assert.Single(diagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void NarrowsOptionalAccessUnknownTruthinessAndBooleanLiterals()
    {
        var diagnostics = CompileCheck(("index.ts", """
            export function read(value: [version: number, snap: unknown] | undefined, version: number) {
              if (value?.[0] === version) return value[1];
              return undefined;
            }
            export function hasKnown(value: unknown, set: WeakSet<object>) {
              if (value) set.has(value);
            }
            export function enable(value: boolean | (() => void)) {
              if (value === true) return 1;
              if (value === false) return 2;
              return value();
            }
            """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void NarrowsUnconstrainedTypeParametersThroughObjectPredicates()
    {
        var diagnostics = CompileCheck(("index.ts", """
            const isObject = (value: unknown): value is object =>
              typeof value === 'object' && value !== null;
            export function clone<T>(value: T, seen: WeakSet<object>): T {
              if (!isObject(value) || seen.has(value)) return value;
              Reflect.ownKeys(value);
              const base: T = Array.isArray(value)
                ? [] as T
                : Object.create(Object.getPrototypeOf(value));
              return base;
            }
            """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void UsesDeclaredMembersFromExportEqualsNamespacesForImportedFunctions()
    {
        var diagnostics = CompileCheck(
            ("index.ts", """
                import { useCallback, useSyncExternalStore } from './lib';
                export function subscribe(proxyObject: object) {
                  return useSyncExternalStore(
                    useCallback((callback) => {
                      callback();
                      return () => {};
                    }, [proxyObject]),
                    () => proxyObject,
                  );
                }
                """),
            ("lib.d.ts", """
                export = React;
                declare namespace React {
                  function useCallback<T extends Function>(callback: T, deps: readonly unknown[]): T;
                  function useSyncExternalStore<S>(subscribe: (onStoreChange: () => void) => () => void, get: () => S): S;
                }
                """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AllowsUnassignedDeferredUnionMemberThatResolvesToAny()
    {
        var diagnostics = CompileCheck(("index.ts", """
            declare global { interface Window { extension?: () => void } }
            export {};
            export function check(enabled?: boolean) {
              let extension: (typeof window)['extension'] | false;
              try {
                extension = (enabled ?? true) && window.extension;
              } catch {}
              if (!extension) return;
              extension();
            }
            """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ExcludesExplicitThisFromOverloadedMethodAssignment()
    {
        var diagnostics = CompileCheck(("index.ts", """
            type RSetLike<T> = { has(value: T): boolean };
            type Target<T> = {
              union<U>(other: RSetLike<U>): Set<T | U>;
              union(other: Set<T>): Set<T>;
            };
            function unionImpl<T, U>(this: Target<T>, other: RSetLike<U>): Set<T | U>;
            function unionImpl<T>(this: Target<T>, other: Set<T>): Set<T>;
            function unionImpl<T>(this: Target<T>, other: RSetLike<unknown> | Set<T>): Set<unknown> {
              return new Set();
            }
            const value: Target<string> = { union: unionImpl };
            """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void RetainsDeclaredIntersectionFlowTypeAfterCompatibleObjectLiteral()
    {
        var diagnostics = CompileCheck(("index.ts", """
            type Inter = { epoch: number } & { f: () => true };
            function identity<T extends object>(value: T): T { return value; }
            const value: Inter = { epoch: 0, f: () => true };
            const proxied = identity(value);
            const asserted = proxied as Inter & { snap: Inter };
            """));

        Assert.Empty(diagnostics);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(params (string Path, string Source)[] files) =>
        CompileProject(files).Diagnostics
            .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();

    private static CompilationResult CompileProject(params (string Path, string Source)[] files)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["moduleResolution"] = "bundler",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["allowImportingTsExtensions"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-valtio-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, source) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, source);
            }

            return Compiler.CompileProject(ProjectLoader.Load(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

