using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class CmdkGenericWaveTests
{
    [Fact]
    public void InheritedInterfaceIndexSignatureKeepsDerivedGenericElementType()
    {
        const string source = """
            declare const list: NodeListOf<Element>;
            const first: Element = list[0];
            const id: string | null = first.getAttribute("id");
            """;

        Assert.Empty(CompileCheck(new Dictionary<string, string> { ["index.ts"] = source }));
    }

    [Fact]
    public void HoistedFunctionInfersOverloadedArrayFromAndGenericDefault()
    {
        const string source = """
            interface Item { value: string }
            interface Box<T> { readonly value: T }
            interface List<T> { readonly length: number; readonly [index: number]: T }
            interface ArrayLike<T> { readonly length: number; readonly [index: number]: T }
            interface Factory {
              from<T>(arrayLike: ArrayLike<T>): T[];
              from<T, U>(arrayLike: ArrayLike<T>, map: (value: T) => U): U[];
            }
            declare const Factory: Factory;
            declare const box: Box<Item>;
            declare function choose<E extends Item = Item>(selector: string): List<E>;

            function outer() {
              const malformedDefault: number = choose("item")[0];
              const malformedFrom: number = Factory.from(choose("item"))[0];
              Factory.from(box.value ? choose("item") : choose("item"))
                .sort((left, right) => left.value.localeCompare(right.value))
                .forEach(item => item.value);

              function getItems() {
                return Factory.from(choose("item"));
              }

              const earlyCall: number = getItems()[0];
              getItems().forEach(item => item.value);
            }
            """;

        var diagnostics = CompileCheck(new Dictionary<string, string> { ["index.ts"] = source });
        Assert.Equal(3, diagnostics.Count);
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2322, diagnostic.Code));
        Assert.All(diagnostics, static diagnostic => Assert.Contains("'Item'", diagnostic.Message));
        Assert.All(diagnostics, static diagnostic => Assert.DoesNotContain("type 'U'", diagnostic.Message));
        Assert.All(diagnostics, static diagnostic => Assert.DoesNotContain("type 'E'", diagnostic.Message));
    }

    [Fact]
    public void HoistedFunctionUsesArrayFromSingleArgumentOverloadWithDomTypes()
    {
        const string source = """
            declare const root: Element;
            function outer() {
              const wrong: number = getValidItems()[0];
              getValidItems()
                .sort((left, right) =>
                  (left.getAttribute("id") ?? "").localeCompare(right.getAttribute("id") ?? ""))
                .forEach(item => item.closest("[data-item]"));

              function getValidItems() {
                return Array.from(root.querySelectorAll(".item"));
              }
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(new Dictionary<string, string> { ["index.ts"] = source }));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("'Element'", diagnostic.Message);
        Assert.Contains("'number'", diagnostic.Message);
    }

    [Fact]
    public void NamespaceFunctionRetainsTypePredicateDuringFlowNarrowing()
    {
        const string source = """
            interface Item { value: string }
            declare namespace Guards {
              function isItem(value: {} | null | undefined): value is Item;
            }
            declare const value: Item | string | null;
            if (Guards.isItem(value)) {
              const narrowed: Item = value;
              const text: string = value.value;
            }
            """;

        Assert.Empty(CompileCheck(
            new Dictionary<string, string> { ["index.ts"] = source },
            strict: true));
    }

    [Fact]
    public void AmbientModuleNestedJsxNamespaceResolvesThroughExportedNamespace()
    {
        const string declarations = """
            export = React;
            export as namespace React;
            declare namespace React {
              export type Marker = string;

              namespace JSX {
                type ElementType = GlobalJSXElementType;
                interface Element extends GlobalJSXElement {}
              }
            }
            declare global {
              namespace JSX {
                type ElementType = string | ((props: any) => React.Marker);
                interface Element { marker: React.Marker; }
              }
            }
            type GlobalJSXElementType = JSX.ElementType;
            interface GlobalJSXElement extends JSX.Element {}
            """;
        const string source = """
            import * as React from "./react";
            declare const render: (props: any) => React.Marker;
            const functionTag: React.JSX.ElementType = render;
            const element: React.JSX.Element = null as any;
            const marker: React.Marker = element.marker;
            """;

        Assert.Empty(CompileCheck(new Dictionary<string, string>
        {
            ["react.d.ts"] = declarations,
            ["index.ts"] = source,
        }));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(
        IReadOnlyDictionary<string, string> files,
        bool strict = false)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2018",
            ["module"] = "esnext",
            ["noEmit"] = true,
            ["strict"] = strict,
            ["skipLibCheck"] = true,
        };
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files.Keys.Order(StringComparer.Ordinal).ToArray(),
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-cmdk-generic-wave",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var pair in files)
            {
                var path = Path.Combine(directory, pair.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, pair.Value);
            }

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
