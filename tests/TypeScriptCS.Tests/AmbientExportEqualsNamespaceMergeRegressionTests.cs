using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AmbientExportEqualsNamespaceMergeRegressionTests
{
    [Fact]
    public void PreservesNamespaceLocalTypesInAmbientExportEqualsValueSignatures()
    {
        var diagnostics = Compile(
            ("globals.d.ts", """
                declare namespace Ns {
                  type Arg = string;
                  type Out = number;
                  interface Options { value: number; }
                  function f(x: Arg): void;
                  function g(): Out;
                  class C { constructor(x: Options); }
                }
                declare module "ns" { export = Ns; }
                """),
            ("main.ts", """
                import { f, g, C } from "ns";
                f(1);
                const s: string = g();
                new C({ value: "bad" });
                """));

        Assert.Equal([2345, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("'number' is not assignable to parameter of type 'string'", diagnostics[0].Message);
        Assert.Contains("Type 'number' is not assignable to type 'string'", diagnostics[1].Message);
        Assert.Contains("Type 'string' is not assignable to type 'number'", diagnostics[2].Message);
    }

    [Fact]
    public void PreservesNamespaceLocalTypesForImportEquals()
    {
        var diagnostics = Compile(
            ("globals.d.ts", """
                declare namespace Ns {
                  type Arg = string;
                  function f(x: Arg): void;
                }
                declare module "ns" { export = Ns; }
                """),
            ("main.ts", """
                import Ns = require("ns");
                Ns.f(1);
                """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("'number' is not assignable to parameter of type 'string'", diagnostic.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MergesSplitTypeAndValueExportsWithoutDroppingEitherMeaning(bool typeFirst)
    {
        var first = typeFirst
            ? "declare namespace Ns {\n  type Both = string;\n}"
            : "declare namespace Ns {\n  const Both: number;\n}";
        var second = typeFirst
            ? "declare namespace Ns {\n  const Both: number;\n}\ndeclare module \"ns\" { export = Ns; }"
            : "declare namespace Ns {\n  type Both = string;\n}\ndeclare module \"ns\" { export = Ns; }";

        var diagnostics = Compile(
            ("a.d.ts", first),
            ("b.d.ts", second),
            ("main.ts", """
                import { Both } from "ns";
                const n: number = Both;
                const s: Both = "ok";
                const wrongN: string = Both;
                const wrongS: Both = 1;
                """));

        Assert.Equal([2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void MergesCrossFileInterfacesForFunctionsAndDirectImports()
    {
        var diagnostics = Compile(
            ("a.d.ts", """
                declare namespace Ns {
                  interface Arg { a: number; }
                  function f(x: Arg): void;
                }
                """),
            ("b.d.ts", """
                declare namespace Ns {
                  interface Arg { b: string; }
                }
                declare module "ns" { export = Ns; }
                """),
            ("main.ts", """
                import { Arg, f } from "ns";
                const ok: Arg = { a: 1, b: "ok" };
                const bad: Arg = { a: 1 };
                f({ a: 1, b: "ok" });
                f({ a: 1 });
                """));

        Assert.Equal([2741, 2741], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Contains("Property 'b' is missing", diagnostic.Message));
    }

    [Fact]
    public void MergesClassAndInterfaceAcrossFilesWithoutRejectingValidConstruction()
    {
        var diagnostics = Compile(
            ("a.d.ts", """
                declare namespace Ns {
                  class C { x: number; }
                }
                """),
            ("b.d.ts", """
                declare namespace Ns {
                  interface C { y: string; }
                  function f(c: C): void;
                }
                declare module "ns" { export = Ns; }
                """),
            ("main.ts", """
                import { C, f } from "ns";
                const c = new C();
                const x: number = c.x;
                const y: string = c.y;
                f(c);
                """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ResolvesHeritageBaseFromAnotherFileInSameGlobalNamespace()
    {
        var diagnostics = Compile(
            ("a.d.ts", """
                declare namespace Ns {
                  interface Base { id: number; }
                }
                """),
            ("b.d.ts", """
                declare namespace Ns {
                  interface Arg extends Base { name: string; }
                }
                """),
            ("c.d.ts", """
                declare namespace Ns {
                  interface Arg { active: boolean; }
                  function f(x: Arg): void;
                }
                declare module "ns" { export = Ns; }
                """),
            ("main.ts", """
                import { f } from "ns";
                f({ id: 1, name: "x", active: true });
                """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void QualifiedReferencesSeeCrossFileNamespaceMembers()
    {
        var diagnostics = Compile(
            ("a.d.ts", """
                declare namespace Ns {
                  interface Base { id: number; }
                }
                """),
            ("b.d.ts", """
                declare namespace Ns {
                  function f(x: Ns.Base): void;
                }
                declare module "ns" { export = Ns; }
                """),
            ("main.ts", """
                import { f } from "ns";
                f({ id: 1 });
                f({});
                """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2741, diagnostic.Code);
        Assert.Contains("Property 'id' is missing", diagnostic.Message);
    }

    [Fact]
    public void RetainsLaterGenericConstraintWhileRejectingRenamedTypeParameterList()
    {
        var constrained = Compile(
            ("a.d.ts", """
                declare namespace Ns {
                  interface Box<T> { value: T; }
                }
                """),
            ("b.d.ts", """
                declare namespace Ns {
                  interface Box<T extends string> { tag: T; }
                }
                declare module "ns" { export = Ns; }
                """),
            ("main.ts", """
                import { Box } from "ns";
                const bad: Box<number> = { value: 1, tag: 2 };
                """));

        var constrainedDiagnostic = Assert.Single(constrained);
        Assert.Equal(2344, constrainedDiagnostic.Code);
        Assert.Contains("does not satisfy the constraint 'string'", constrainedDiagnostic.Message);

        var renamed = Compile(
            new (string Path, string Content)[]
            {
                ("a.d.ts", """
                declare namespace Ns {
                  interface Box<T> { value: T; }
                }
                """),
                ("b.d.ts", """
                declare namespace Ns {
                  interface Box<U> { tag: U; }
                }
                declare module "ns" { export = Ns; }
                """),
                ("main.ts", """
                import { Box } from "ns";
                const x: Box<number> = { value: 1, tag: 2 };
                """),
            },
            skipLibCheck: false);

        Assert.Contains(renamed, static diagnostic => diagnostic.Code == 2314);
        Assert.DoesNotContain(renamed, static diagnostic => diagnostic.Code == 2353);
    }

    [Fact]
    public void ConflictingOwnInterfacePropertiesKeepFirstDeclarationType()
    {
        var diagnostics = Compile(
            ("a.d.ts", """
                declare namespace Ns {
                  interface Arg { a: number; }
                }
                """),
            ("b.d.ts", """
                declare namespace Ns {
                  interface Arg { a: string; }
                }
                declare module "ns" { export = Ns; }
                """),
            ("main.ts", """
                import { Arg } from "ns";
                const first: Arg = { a: 1 };
                const second: Arg = { a: "s" };
                """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'string' is not assignable to type 'number'", diagnostic.Message);
    }

    [Fact]
    public void ExposesExportedImportEqualsAliasesThroughAmbientExportEquals()
    {
        var named = Compile(
            ("globals.d.ts", """
                declare namespace Base { const v: number; }
                declare namespace Ns { export import Alias = Base; }
                declare module "ns" { export = Ns; }
                """),
            ("main.ts", """
                import { Alias } from "ns";
                const n: number = Alias.v;
                """));
        Assert.Empty(named);

        var importEquals = Compile(
            ("globals.d.ts", """
                declare namespace Base { const v: number; }
                declare namespace Ns { export import Alias = Base; }
                declare module "ns" { export = Ns; }
                """),
            ("main.ts", """
                import Ns = require("ns");
                const n: number = Ns.Alias.v;
                """));
        Assert.Empty(importEquals);
    }

    private static Diagnostic[] Compile(
        params (string Path, string Content)[] files) =>
        Compile(files, skipLibCheck: true);

    private static Diagnostic[] Compile(
        (string Path, string Content)[] files,
        bool skipLibCheck)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-tests",
            "ambient-export-equals-merge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var config = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = new Dictionary<string, object?>
                {
                    ["target"] = "es2022",
                    ["module"] = "commonjs",
                    ["strict"] = true,
                    ["noEmit"] = true,
                    ["skipLibCheck"] = skipLibCheck,
                },
                ["files"] = files.Select(static file => file.Path).ToArray(),
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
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
