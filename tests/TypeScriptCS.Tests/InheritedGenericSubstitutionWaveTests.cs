using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class InheritedGenericSubstitutionWaveTests
{
    private const string ModelSource = """
        export interface Item {
          provider: number;
          options: { lifecycle: number };
        }
        """;

    private const string RegistryBaseSource = """
        export default abstract class RegistryBase<T> {
          protected map = new Map<string, T[]>();
          entries(): IterableIterator<[string, T[]]> { return this.map.entries(); }
          getAll(key: string): T[] { return this.map.get(key) ?? []; }
          get(key: string): T | null { return this.map.get(key)?.[0] ?? null; }
          set(key: string, value: T): void { this.map.get(key)!.push(value); }
          setAll(key: string, values: T[]): Map<string, T[]> { return this.map.set(key, values); }
        }
        """;

    private const string RegistrySource = """
        import RegistryBase from "./registry-base";
        import { Item } from "./model";

        export class Registry extends RegistryBase<Item> {}
        export interface Registry { marker: Item }

        export class Merged<T> extends RegistryBase<T> {}
        export interface Merged<T> { marker: T; nested: Map<string, T[]> }
        """;

    private const string DerivedSource = """
        import RegistryBase from "./registry-base";
        import { Item } from "./model";

        export class ItemChain<U> extends RegistryBase<U[]> {}
        export class ItemRegistry extends ItemChain<Item> {}
        export class TextRegistry extends RegistryBase<string> {}
        """;

    private const string ProtectedDerivedSource = DerivedSource + """

        export class ProtectedItemRegistry extends ItemRegistry {
          read(): Item[][] { return this.map.get("x") ?? []; }
          wrongRead(): string[][] { return this.map.get("x") ?? []; }
        }
        """;

    [Fact]
    public void ImportedGenericSubclassFieldsPreserveSubstitutionAcrossInheritanceAndMergedDeclarations()
    {
        const string containerSource = """
            import { Registry, Merged } from "./registry";
            import { ItemRegistry, TextRegistry } from "./derived";
            import { Item } from "./model";

            export class Container {
              private registry = new Registry();
              private merged = new Merged<Item>();
              private chain = new ItemRegistry();
              private text = new TextRegistry();

              inspect(): Item[] {
                const all: Item[] = this.registry.getAll("x");
                const one: Item | null = this.registry.get("x");
                const marker: Item = this.registry.marker;
                const first = [...this.registry.entries()][0]![1][0];
                first.options.lifecycle = 2;

                for (const [, registrations] of [...this.registry.entries()]) {
                  registrations
                    .filter(registration => registration.provider > 0)
                    .map(registration => {
                      registration.options.lifecycle = 1;
                      return registration;
                    });
                }

                this.registry.set("x", { provider: 1, options: { lifecycle: 1 } });
                this.registry.setAll("x", [{ provider: 1, options: { lifecycle: 1 } }]);

                const mergedAll: Item[] = this.merged.getAll("x");
                const mergedMarker: Item = this.merged.marker;
                const mergedNested: Map<string, Item[]> = this.merged.nested;
                this.merged.set("x", { provider: 1, options: { lifecycle: 1 } });

                const chainAll: Item[][] = this.chain.getAll("x");
                const chainOne: Item[] | null = this.chain.get("x");
                const textAll: string[] = this.text.getAll("x");
                this.chain.set("x", [{ provider: 1, options: { lifecycle: 1 } }]);
                this.text.set("x", "ok");

                void one; void marker; void mergedAll; void mergedMarker; void mergedNested;
                void chainAll; void chainOne; void textAll;
                return all;
              }
            }
            """;

        var diagnostics = Compile(containerSource);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ImportedGenericSubclassRejectsWrongElementAndNestedGenericResults()
    {
        const string containerSource = """
            import { Registry, Merged } from "./registry";
            import { ItemRegistry, TextRegistry } from "./derived";
            import { Item } from "./model";

            export class Container {
              private registry = new Registry();
              private merged = new Merged<Item>();
              private chain = new ItemRegistry();
              private text = new TextRegistry();

              compare(): void {
                const badAll: number[] = this.registry.getAll("x");
                const badOne: string = this.registry.get("x")!;
                const badEntries: [string, string[]][] = [...this.registry.entries()];
                const badNested: number[][] = [...this.registry.entries()];
                const badIterator: IterableIterator<[string, string[]]> = this.registry.entries();
                const badMergedAll: string[] = this.merged.getAll("x");
                const badMergedMarker: string = this.merged.marker;
                const badMergedNested: Map<string, string[]> = this.merged.nested;
                const badChainAll: number[][] = this.chain.getAll("x");
                const badTextAll: number[] = this.text.getAll("x");
                this.registry.set("x", 42);
                this.merged.set("x", 42);
                this.text.set("x", 42);
                void badAll; void badOne; void badEntries; void badNested; void badIterator;
                void badMergedAll; void badMergedMarker; void badMergedNested;
                void badChainAll; void badTextAll;
              }
            }
            """;

        var diagnostics = Compile(containerSource);
        Assert.Equal(
            [2322, 2322, 2322, 2322, 2322, 2322, 2322, 2322, 2322, 2322, 2345, 2345, 2345],
            diagnostics.Select(static diagnostic => diagnostic.Code));
        Assert.Contains(diagnostics, static diagnostic =>
            diagnostic.Code == 2322 && diagnostic.Message.Contains("Item[]", StringComparison.Ordinal) &&
            diagnostic.Message.Contains("number[]", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static diagnostic =>
            diagnostic.Code == 2322 && diagnostic.Message.Contains("Map<string, Item[]>", StringComparison.Ordinal));
    }

    [Fact]
    public void ProtectedInheritedMembersAndDistinctGenericInstancesKeepTheirOwnEnvironments()
    {
        const string containerSource = """
            import { ItemRegistry, TextRegistry } from "./derived";
            import { Item } from "./model";

            export class DistinctGenericInstances {
              private itemRegistry = new ItemRegistry();
              private textRegistry = new TextRegistry();

              inspect(): void {
                const items: Item[][] = this.itemRegistry.getAll("x");
                const texts: string[] = this.textRegistry.getAll("x");
                this.itemRegistry.set("x", [{ provider: 1, options: { lifecycle: 1 } }]);
                this.textRegistry.set("x", "ok");
                void items; void texts;
              }

              wrong(): void {
                const badItems: string[][] = this.itemRegistry.getAll("x");
                const badTexts: number[] = this.textRegistry.getAll("x");
                void badItems; void badTexts;
              }
            }
            """;

        var diagnostics = Compile(containerSource, ProtectedDerivedSource);
        Assert.Equal([2322, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code));
        Assert.Contains(diagnostics, static diagnostic =>
            diagnostic.FilePath.EndsWith("derived.ts", StringComparison.Ordinal) &&
            diagnostic.Message.Contains("Item[][]", StringComparison.Ordinal) &&
            diagnostic.Message.Contains("string[][]", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static diagnostic =>
            diagnostic.FilePath.EndsWith("container.ts", StringComparison.Ordinal) &&
            diagnostic.Message.Contains("Item[][]", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static diagnostic =>
            diagnostic.FilePath.EndsWith("container.ts", StringComparison.Ordinal) &&
            diagnostic.Message.Contains("string[]", StringComparison.Ordinal) &&
            diagnostic.Message.Contains("number[]", StringComparison.Ordinal));
    }

    private static IReadOnlyList<Diagnostic> Compile(string containerSource, string? derivedSource = null)
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2020",
                "lib": ["es2020"],
                "module": "nodenext",
                "moduleResolution": "nodenext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true,
                "types": []
              },
              "files": ["src/container.ts"]
            }
            """;

        using var project = TemporaryProject.Create(
            config,
            ("package.json", "{\"name\":\"inherited-generic-test\",\"private\":true}"),
            ("src/model.ts", ModelSource),
            ("src/registry-base.ts", RegistryBaseSource),
            ("src/registry.ts", RegistrySource),
            ("src/derived.ts", derivedSource ?? DerivedSource),
            ("src/container.ts", containerSource));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        return result.Diagnostics
            .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
