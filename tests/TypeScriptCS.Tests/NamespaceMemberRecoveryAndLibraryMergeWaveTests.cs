using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NamespaceMemberRecoveryAndLibraryMergeWaveTests
{
    [Fact]
    public void RecoversExportEqualsNamespaceMembersAccessedThroughNamespaceImport()
    {
        var diagnostics = Compile(
            ("lib.d.ts", """
                export = React;
                declare namespace React {
                  interface Ref<T> { current: T | null; }
                  function useRef<T>(initialValue: T | null): Ref<T>;
                }
                """),
            ("index.ts", """
                import * as React from "./lib";
                interface ElementLike { tag: string; }
                const ref = React.useRef<ElementLike>(null);
                const tag: string | undefined = ref.current?.tag;
                const missing = ref.current?.missing;
                void tag; void missing;
                """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("Property 'missing' does not exist on type 'ElementLike'", diagnostic.Message);
    }

    [Fact]
    public void PreservesModuleLocalTypesInMergedGlobalInterfaces()
    {
        var diagnostics = Compile(
            ("global-base.d.ts", """
                interface MergedGlobal { dom: string; }
                """),
            ("node-augmentation.d.ts", """
                export {};
                type __LocalBase = { flag: boolean };
                declare global {
                  interface MergedGlobal extends __LocalBase {}
                }
                """),
            ("index.ts", """
                declare const value: MergedGlobal;
                const dom: string = value.dom;
                const flag: boolean = value.flag;
                void dom; void flag;
                """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void InfersArrayFromElementTypeFromNumericIndexSignature()
    {
        var diagnostics = Compile(
            new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["lib"] = new[] { "es2020", "dom" },
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ("index.ts", """
                declare const nodes: NodeListOf<Element>;
                const items = Array.from(nodes);
                const bad: number = items[0];
                void bad;
                """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'Element' is not assignable to type 'number'.", diagnostic.Message);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> Compile(params (string Path, string Source)[] files) =>
        Compile(new Dictionary<string, object?>
        {
            ["target"] = "es2020",
            ["module"] = "esnext",
            ["moduleResolution"] = "bundler",
            ["strict"] = true,
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
            ["types"] = Array.Empty<string>(),
        }, files);

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> Compile(
        Dictionary<string, object?> compilerOptions,
        params (string Path, string Source)[] files)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-namespace-recovery", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, source) in files)
            {
                File.WriteAllText(Path.Combine(directory, relativePath), source);
            }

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
