using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MergedDeclarationExportSpaceRegressionTests
{
    [Fact]
    public void TypeOnlyNamespacesAndDefaultExportsUseDeclarationSpaces()
    {
        Assert.Empty(Compile("""
            export function f() {}
            namespace f { export interface I { x: number; } }
            export const ok: f.I = { x: 1 };
            """));
        Assert.Empty(Compile("""
            export class C {}
            namespace C { export interface I { x: number; } }
            """));
        Assert.Empty(Compile("""
            export const x = 1;
            namespace x { export type T = typeof x; }
            """));

        var defaultClassNamespace = Compile("""
            export default class C {}
            export namespace C { export const x = 1; }
            """);
        Assert.Equal(new[] { (1, 22, 2652), (2, 18, 2652) }, defaultClassNamespace);

        var defaultInterface = Compile("""
            export default interface I { a: number; }
            interface I { b: string; }
            """);
        Assert.Equal(new[] { (1, 26, 2652), (2, 11, 2652) }, defaultInterface);

        var defaultClassInterface = Compile("""
            export default class C {}
            export interface C { x: number; }
            """);
        Assert.Equal(new[] { (1, 22, 2652), (2, 18, 2652) }, defaultClassInterface);

        var exportedInstantiatedNamespace = Compile("""
            export function f() {}
            namespace f { export const x = 1; }
            """);
        Assert.Equal(new[] { (1, 17, 2395), (2, 11, 2395) }, exportedInstantiatedNamespace);

        Assert.Empty(Compile("""
            export default function f() {}
            interface f { x: number; }
            """));
        Assert.Empty(Compile("""
            export default function f() {}
            export namespace f { export interface I { x: number; } }
            """));
        Assert.Empty(Compile("""
            function f() {}
            namespace f { export interface I { x: number; } }
            """));
    }

    [Fact]
    public void MixedFunctionOverloadsReportTS2383()
    {
        Assert.Equal(
            new[] { (1, 17, 2383) },
            Compile("""
                export function f(x: number): void;
                function f(x: any): void {}
                """));

        Assert.Equal(
            new[] { (2, 19, 2383) },
            Compile("""
                namespace N {
                  export function f(x: number): void;
                  function f(x: any): void {}
                }
                """));

        Assert.Empty(Compile("""
            export function f(x: number): void;
            export function f(x: any): void {}
            """));
        Assert.Empty(Compile("""
            function f(x: number): void;
            function f(x: any): void {}
            """));
    }

    [Fact]
    public void DeclarationFileMixedOverloadsReportTS2383()
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """{"compilerOptions":{"strict":true,"noEmit":true,"target":"esnext","module":"esnext","moduleResolution":"bundler"},"files":["main.d.ts"]}""");
            File.WriteAllText(
                Path.Combine(directory, "main.d.ts"),
                "export declare function f(x: number): void;\ndeclare function f(x: any): void;\n");
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(2383, diagnostic.Code);
            var source = result.Files.Single().Source;
            var position = source.GetLinePosition(diagnostic.Span.Start);
            Assert.Equal((2, 18), (position.Line + 1, position.Character + 1));
            Assert.Equal("Overload signatures must all be exported or non-exported.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DeclareGlobalBodyParticipatesInMergedExportChecks()
    {
        Assert.Equal(
            new[] { (3, 20, 2395), (4, 13, 2395) },
            Compile("""
                export {};
                declare global {
                  export interface I { a: number; }
                  interface I { b: string; }
                }
                """));

        Assert.Equal(
            new[] { (3, 16, 2395), (4, 13, 2395) },
            Compile("""
                export {};
                declare global {
                  export class C {}
                  namespace C { export const x: number; }
                }
                """));

        Assert.Equal(
            new[] { (4, 12, 2383) },
            Compile("""
                export {};
                declare global {
                  export function f(): void;
                  function f(): void;
                }
                """));

        Assert.Equal(
            new[] { (3, 20, 2395), (4, 13, 2395) },
            Compile("""
                export {};
                declare global {
                  export namespace N { export interface I {} }
                  namespace N { export interface J {} }
                }
                """));

        Assert.Empty(Compile("""
            export {};
            declare global { interface G { x: number; } }
            """));
        Assert.Empty(Compile("""
            export {};
            declare global {
              interface G { x: number; }
              interface G { y: string; }
            }
            """));
    }

    [Fact]
    public void AmbientExportContextSurvivesExplicitExports()
    {
        Assert.Empty(CompileFile("main.d.ts", """
            declare namespace N {
              export function f(x: number): void;
              function f(x: any): void;
            }
            """));
        Assert.Empty(CompileFile("main.d.ts", """
            declare module "m" {
              export class C { a: number; }
              interface C { b: string; }
            }
            """));
        Assert.Empty(Compile("""
            export {};
            declare global {
              namespace N {
                export interface I { a: number; }
                interface I { b: string; }
              }
            }
            """));

        // An explicit declare modifier does not receive the container's implicit export.
        Assert.Equal(
            new[] { (2, 18, 2383) },
            CompileFile("main.d.ts", """
                export declare function f(x: number): void;
                declare function f(x: any): void;
                """));
    }

    [Fact]
    public void ExportImportMakesMergedNamespaceInstantiated()
    {
        Assert.Equal(
            new[] { (2, 17, 2395), (3, 11, 2395) },
            Compile("""
                namespace host { export const y = 1; }
                export function f() { return host.y; }
                namespace f { export import y = host.y; }
                """));
    }

    [Fact]
    public void DefaultClassMergesReportOnlyTS2652()
    {
        Assert.Equal(
            new[] { (1, 22, 2652), (2, 7, 2652) },
            Compile("""
                export default class C { a = 1; }
                class C { b = 2; }
                """));
        Assert.Equal(
            new[] { (1, 22, 2652), (2, 14, 2652) },
            Compile("""
                export default class C { a = 1; }
                export class C { b = 2; }
                """));
        Assert.Equal(
            new[] { (1, 22, 2652), (2, 18, 2652), (3, 7, 2652) },
            Compile("""
                export default class C { a = 1; }
                export interface C { b: string; }
                class C { c = 3; }
                """));
    }

    [Fact]
    public void OverloadAgreementIsIndependentOfMergedNamespaceAndDefaultExport()
    {
        Assert.Equal(
            new[] { (1, 17, 2383), (1, 17, 2395), (2, 10, 2395) },
            Compile("""
                export function f(x: number): void;
                function f(x: any): void {}
                namespace f { export interface I { x: number; } }
                """));
        Assert.Equal(
            new[] { (1, 25, 2383) },
            Compile("""
                export default function f(x: number): void;
                function f(x: any): void {}
                """));
    }

    [Fact]
    public void DeclareGlobalMixedTypeAliasesReportDuplicateAndMergedSpaceDiagnostics()
    {
        Assert.Equal(
            new[] { (3, 15, 2300), (3, 15, 2395), (4, 8, 2300), (4, 8, 2395) },
            CompileFile("main.d.ts", """
                export {};
                declare global {
                  export type T = string;
                  type T = number;
                }
                """));
    }

    private static (int Line, int Column, int Code)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(
                source,
                target: "esnext",
                sortByFile: false,
                module: "esnext")
            .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
            .ToArray();

    private static (int Line, int Column, int Code)[] CompileFile(string fileName, string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                "{\"compilerOptions\":{\"strict\":true,\"noEmit\":true,\"target\":\"esnext\",\"module\":\"esnext\",\"moduleResolution\":\"bundler\"},\"files\":[\"" + fileName + "\"]}");
            File.WriteAllText(Path.Combine(directory, fileName), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var file = Assert.Single(result.Files);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
