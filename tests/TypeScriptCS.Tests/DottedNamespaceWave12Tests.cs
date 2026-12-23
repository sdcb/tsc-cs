using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class DottedNamespaceWave12Tests
{
    [Fact]
    public void ResolvesTwoAndThreeLevelDottedNamespacesWithLeafVisibility()
    {
        const string source = """
            namespace A.B.C {
                export const value = 1
                const hidden = 2
                export interface I { x: string }
                interface Private { y: number }
                export const interior: number = hidden
            }
            const n: number = A.B.C.value
            const i: A.B.C.I = { x: "ok" }
            const badValue = A.B.C.hidden
            const badType: A.B.C.Private = { y: 1 }
            """;

        var diagnostics = CompileCheck(source);

        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal(2339, diagnostic.Code);
                Assert.Equal("Property 'hidden' does not exist on type 'typeof C'.", diagnostic.Message);
            },
            diagnostic =>
            {
                Assert.Equal(2694, diagnostic.Code);
                Assert.Equal("Namespace 'A.B.C' has no exported member 'Private'.", diagnostic.Message);
            });
    }

    [Fact]
    public void AmbientDottedNamespaceImplicitlyExportsLeafMembers()
    {
        const string source = """
            declare namespace Ambient.Deep {
                const value: number
                interface Shape { x: string }
                function run(): void
                class Item { m(): void }
                namespace Inner { interface Settings { enabled: boolean } }
            }
            declare function Ambient(): void
            const n: number = Ambient.Deep.value
            const shape: Ambient.Deep.Shape = { x: "ok" }
            Ambient.Deep.run()
            const item: Ambient.Deep.Item = new Ambient.Deep.Item()
            const settings: Ambient.Deep.Inner.Settings = { enabled: true }
            const runtimeShape: typeof Ambient.Deep = Ambient.Deep
            const runtimeValue: number = runtimeShape.value
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void MergesDottedDeclarationsWithOuterInnerAndNestedNamespaces()
    {
        const string source = """
            namespace A.B {
                export const fromDotted = 1
                export interface I { a: number }
            }
            namespace A {
                export const outer = 2
                export namespace B {
                    export const fromNested = 3
                    export interface J { b: string }
                }
            }
            namespace A.B.C { export const deep = 4 }
            const total: number = A.B.fromDotted + A.outer + A.B.fromNested + A.B.C.deep
            const i: A.B.I = { a: 1 }
            const j: A.B.J = { b: "" }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void DottedExportHidesMembersFromAPreviouslyLocalNestedNamespace()
    {
        const string source = """
            namespace Shadow {
                namespace Inner {
                    export const localOnly = 1
                    export interface LocalOnly { one: number }
                }
            }
            namespace Shadow.Inner {
                export const visible = 2
                export interface Visible { two: number }
            }
            const ok = Shadow.Inner.visible
            const badLocal = Shadow.Inner.localOnly
            const okType: Shadow.Inner.Visible = { two: 2 }
            const badLocalType: Shadow.Inner.LocalOnly = { one: 1 }
            """;

        var diagnostics = CompileCheck(source);

        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal(2339, diagnostic.Code);
                Assert.Equal("Property 'localOnly' does not exist on type 'typeof Inner'.", diagnostic.Message);
            },
            diagnostic =>
            {
                Assert.Equal(2694, diagnostic.Code);
                Assert.Equal("Namespace 'Shadow.Inner' has no exported member 'LocalOnly'.", diagnostic.Message);
            });
    }

    [Fact]
    public void ReportsDottedNamespaceConflictsAndOrderingLikeOracle()
    {
        const string conflictSource = """
            namespace A.B { export const x = 1 }
            namespace A { export const B = 2 }
            namespace A.B { export const x = 3 }
            """;

        var conflictDiagnostics = CompileCheck(conflictSource);
        var conflictPositions = conflictDiagnostics
            .Select(diagnostic =>
            {
                var position = SourceText.FromString(conflictSource).GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
        Assert.Equal(
            [
                (1, 13, 2300, "Duplicate identifier 'B'."),
                (1, 30, 2451, "Cannot redeclare block-scoped variable 'x'."),
                (2, 28, 2300, "Duplicate identifier 'B'."),
                (3, 30, 2451, "Cannot redeclare block-scoped variable 'x'."),
            ],
            conflictPositions);

        const string orderingSource = """
            namespace A.B { export const y = 1 }
            function A() { return 1 }
            namespace C.D { export const z = 1 }
            class C {}
            """;

        var orderingDiagnostics = CompileCheck(orderingSource);
        var orderingPositions = orderingDiagnostics
            .Select(diagnostic =>
            {
                var position = SourceText.FromString(orderingSource).GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code);
            })
            .ToArray();
        Assert.Equal([(1, 11, 2434), (3, 11, 2434)], orderingPositions);
    }

    [Fact]
    public void ExportsAndImportsDottedNamespacesAcrossModules()
    {
        const string declarations = """
            export namespace A.B.C {
                export const value = 1
                export interface I { x: string }
            }
            """;
        const string consumer = """
            import { A } from "./a"
            const n: number = A.B.C.value
            const i: A.B.C.I = { x: "ok" }
            """;

        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "commonjs",
                "strict": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["src/a.ts", "src/b.ts"]
            }
            """,
            ("src/a.ts", declarations),
            ("src/b.ts", consumer));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.False(result.HasErrors);
    }

    [Fact]
    public void EmitsRuntimeNamespacePropertyShapeForDottedDeclarations()
    {
        const string source = """
            namespace A.B {
                export const value = 1
                export function getValue(): number { return value }
            }
            const shape = A.B
            """;
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "commonjs",
                "strict": true,
                "rootDir": "src",
                "outDir": "out",
                "noEmitOnError": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts", source));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        var javaScript = File.ReadAllText(Path.Combine(project.Directory, "out", "index.js"));
        Assert.Contains("B.value = 1;", javaScript);
        Assert.Contains("(B = A.B || (A.B = {}))", javaScript);
        Assert.Contains("const shape = A.B;", javaScript);
    }

    [Fact]
    public void SingleFileCheckerResolvesDottedNamespaceValuesTypesAndBlocks()
    {
        const string validSource = """
            namespace A.B.C {
                export const value = 1
                export interface I { x: string }
            }
            const n: number = A.B.C.value
            const i: A.B.C.I = { x: "ok" }
            """;
        var validText = SourceText.FromString(validSource, "index.ts");
        var validDiagnostics = new DiagnosticBag();
        var validSyntax = Parser.ParseSourceFile(validText, validDiagnostics);
        var model = new Checker(validSyntax, validDiagnostics).Check();

        Assert.Empty(validDiagnostics.Diagnostics);
        Assert.IsType<ObjectType>(model.Values["A"].Type);

        const string invalidSource = "namespace A.B { export const bad: number = \"wrong\" }";
        var invalidText = SourceText.FromString(invalidSource, "index.ts");
        var invalidDiagnostics = new DiagnosticBag();
        var invalidSyntax = Parser.ParseSourceFile(invalidText, invalidDiagnostics);
        _ = new Checker(invalidSyntax, invalidDiagnostics).Check();

        var diagnostic = Assert.Single(invalidDiagnostics.Diagnostics);
        Assert.Equal(2322, diagnostic.Code);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", source));

        return Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false).Diagnostics
            .OrderBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-dotted-namespace-wave12", Guid.NewGuid().ToString("N"));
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
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
    }
}
