using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ModuleAugmentationWaveTests
{
    [Fact]
    public void AmbientModuleExportsAndMergesClassWithInterfaceAugmentation()
    {
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["observable.d.ts"] = """
                    declare module "observable" {
                        class Observable<T> {
                            filter(pred: (e: T) => boolean): Observable<T>;
                        }
                        namespace Observable {
                            let someValue: number;
                        }
                    }
                    """,
                ["map.ts"] = """
                    import { Observable } from "observable";
                    (<any>Observable.prototype).map = function() { };
                    declare module "observable" {
                        interface Observable<T> {
                            map<U>(proj: (e: T) => U): Observable<U>;
                        }
                        namespace Observable {
                            let someAnotherValue: number;
                        }
                    }
                    """,
                ["main.ts"] = """
                    /// <reference path="observable.d.ts" />
                    import { Observable } from "observable";
                    import "./map";
                    declare let x: Observable<number>;
                    let filtered: Observable<number> = x.filter((e: number) => e > 0);
                    let mapped: Observable<number> = x.map((e: number) => e + 1);
                    """,
            },
            new Dictionary<string, object?> { ["module"] = "commonjs" });

        Assert.Empty(Describe(result, diagnostics));
    }

    [Fact]
    public void AmbientModuleAndNamespaceMembersAreImplicitlyExported()
    {
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["ambient.d.ts"] = """
                    declare module "amb" {
                        namespace Inner {
                            let d: number;
                        }
                        let e: number;
                    }
                    """,
                ["use.ts"] = """
                    import { Inner, e } from "amb";
                    let x: number = Inner.d;
                    let y: number = e;
                    """,
            },
            new Dictionary<string, object?> { ["module"] = "commonjs" });

        Assert.Empty(Describe(result, diagnostics));
    }

    [Theory]
    [InlineData(false, new int[0])]
    [InlineData(true, new[] { 2459 })]
    public void DeclarationFileWithoutExportDeclarationsImplicitlyExportsTopLevelDeclarations(
        bool hasExportDeclaration,
        int[] expectedCodes)
    {
        var declaration = hasExportDeclaration
            ? """
                interface Hidden { x: number; }
                export interface Shown { y: number; }
                export {};
                """
            : """
                interface Hidden { x: number; }
                export interface Shown { y: number; }
                """;
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["d.d.ts"] = declaration,
                ["use.ts"] = """
                    import { Hidden, Shown } from "./d";
                    declare let h: Hidden;
                    declare let s: Shown;
                    """,
            },
            new Dictionary<string, object?> { ["module"] = "commonjs" });

        Assert.Equal(
            expectedCodes,
            Describe(result, diagnostics).Select(static d => d.Code).ToArray());
    }

    [Fact]
    public void RelativeModuleAugmentationMergesIntoExportedClass()
    {
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["observable.ts"] = """
                    export declare class Observable<T> {
                        filter(pred: (e: T) => boolean): Observable<T>;
                    }
                    export namespace Observable {
                        let someValue: number;
                    }
                    """,
                ["map.ts"] = """
                    import { Observable } from "./observable";
                    declare module "./observable" {
                        interface Observable<T> {
                            map<U>(proj: (e: T) => U): Observable<U>;
                        }
                        namespace Observable {
                            let someAnotherValue: number;
                        }
                    }
                    """,
                ["main.ts"] = """
                    import { Observable } from "./observable";
                    import "./map";
                    declare let x: Observable<number>;
                    let filtered: Observable<number> = x.filter((e: number) => e > 0);
                    let mapped: Observable<number> = x.map((e: number) => e + 1);
                    """,
            },
            new Dictionary<string, object?> { ["module"] = "commonjs" });

        Assert.Empty(Describe(result, diagnostics));
    }

    [Theory]
    [InlineData("export * from \"./file\";")]
    [InlineData("export { Foo } from \"./file\";")]
    public void ModuleAugmentationMergesThroughReexportChain(string reexport)
    {
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["file.ts"] = "export interface Foo { x: number; }",
                ["reexport.ts"] = reexport,
                ["augment.ts"] = """
                    import * as ns from "./reexport";
                    declare module "./reexport" {
                        export interface Foo {
                            self: Foo;
                        }
                    }
                    declare const f: ns.Foo;
                    f.x;
                    f.self;
                    f.self.x;
                    f.self.self;
                    """,
            },
            new Dictionary<string, object?> { ["module"] = "commonjs" });

        Assert.Empty(Describe(result, diagnostics));
    }

    [Fact]
    public void UmdNamespaceExportProvidesGlobalNamespaceToScripts()
    {
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["node_modules/math2d/index.d.ts"] = """
                    export as namespace Math2d;
                    export interface Point {
                        x: number;
                        y: number;
                    }
                    export class Vector implements Point {
                        x: number;
                        y: number;
                        constructor(x: number, y: number);
                        translate(dx: number, dy: number): Vector;
                    }
                    export function getLength(p: Vector): number;
                    """,
                ["math2d-augment.d.ts"] = """
                    import * as Math2d from "math2d";
                    declare module "math2d" {
                        interface Vector {
                            reverse(): Math2d.Point;
                        }
                    }
                    """,
                ["a.ts"] = """
                    /// <reference path="node_modules/math2d/index.d.ts" />
                    /// <reference path="math2d-augment.d.ts" />
                    let v = new Math2d.Vector(3, 2);
                    let magnitude = Math2d.getLength(v);
                    let p: Math2d.Point = v.translate(5, 5);
                    p = v.reverse();
                    var t = p.x;
                    """,
                ["b.ts"] = """
                    /// <reference path="math2d-augment.d.ts" />
                    let v2 = new Math2d.Vector(1, 2);
                    let p2: Math2d.Point = v2.reverse();
                    """,
            },
            new Dictionary<string, object?> { ["module"] = "commonjs" });

        Assert.Empty(Describe(result, diagnostics));
    }

    [Fact]
    public void GlobalFunctionAugmentationOverloadRemainsAccepted()
    {
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["mod.d.ts"] = """
                    declare function expect(spy: Function): void;
                    declare module "mod" {
                        class mod {}
                        export = mod;
                    }
                    """,
                ["mine.ts"] = """
                    import "mod";
                    declare global {
                        function expect(element: string): void;
                    }
                    """,
            },
            new Dictionary<string, object?> { ["module"] = "commonjs" });

        Assert.Empty(Describe(result, diagnostics));
    }

    [Fact]
    public void CrossFileNamespaceClassMembersResolveThroughCircularImports()
    {
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["foo1.ts"] = """
                    import foo2 = require("./foo2");
                    export namespace M1 {
                        export class C1 {
                            m1!: foo2.M1.C1;
                            x: number = 0;
                        }
                    }
                    let other = new foo2.M1.C1();
                    other.y = 1;
                    other.x = 2;
                    other.m1.x = 3;
                    other.m1.y = 4;
                    let local = new M1.C1();
                    local.x = 5;
                    local.y = 6;
                    """,
                ["foo2.ts"] = """
                    import foo1 = require("./foo1");
                    export namespace M1 {
                        export class C1 {
                            m1!: foo1.M1.C1;
                            y: number = 0;
                        }
                    }
                    let other = new foo1.M1.C1();
                    other.x = 1;
                    other.y = 2;
                    let local = new M1.C1();
                    local.y = 3;
                    local.x = 4;
                    """,
            },
            new Dictionary<string, object?> { ["module"] = "commonjs" });

        Assert.Equal(
            new[]
            {
                ("foo1.ts", 2339, "Property 'x' does not exist on type 'C1'."),
                ("foo1.ts", 2339, "Property 'y' does not exist on type 'C1'."),
                ("foo1.ts", 2339, "Property 'y' does not exist on type 'C1'."),
                ("foo2.ts", 2339, "Property 'y' does not exist on type 'C1'."),
                ("foo2.ts", 2339, "Property 'x' does not exist on type 'C1'."),
            },
            Describe(result, diagnostics).Select(static d => (d.File, d.Code, d.Message)).ToArray());
    }

    private static (CompilationResult Result, IReadOnlyList<Diagnostic> Diagnostics) CompileCheck(
        IReadOnlyDictionary<string, string> files,
        Dictionary<string, object?>? extraOptions = null)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (extraOptions is not null)
        {
            foreach (var pair in extraOptions)
            {
                compilerOptions[pair.Key] = pair.Value;
            }
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files.Keys.ToArray(),
        });
        using var project = TemporaryProject.Create(
            config,
            files.Select(static pair => (pair.Key, pair.Value)).ToArray());
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        var diagnostics = result.Diagnostics
            .OrderBy(static diagnostic => Path.GetFileName(diagnostic.FilePath), StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
        return (result, diagnostics);
    }

    private static (string File, int Line, int Column, int Code, string Message)[] Describe(
        CompilationResult result,
        IReadOnlyList<Diagnostic> diagnostics)
    {
        return diagnostics.Select(diagnostic =>
        {
            var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            return (Path.GetFileName(diagnostic.FilePath), position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
        }).ToArray();
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-module-augmentation-wave", Guid.NewGuid().ToString("N"));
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
