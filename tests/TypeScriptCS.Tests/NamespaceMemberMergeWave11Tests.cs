using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NamespaceMemberMergeWave11Tests
{
    [Fact]
    public void MergesInterfaceAndClassInBothDeclarationOrders()
    {
        const string source = """
            namespace N1 {
                export interface I { a: number; }
                export class I { b: string = ""; }
            }
            namespace N2 {
                export class J { b: string = ""; }
                export interface J { a: number; }
            }
            const one: N1.I = { a: 1, b: "" };
            const two: N2.J = { a: 1, b: "" };
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void MergesNamespaceInterfacesAndPreservesRelativeTypeLookup()
    {
        const string source = """
            namespace Outer {
                export namespace Inner {
                    export interface Item { value: number; }
                    export interface Merged { left: Item; }
                    export class Merged { right?: Item; }
                    export interface Reverse { left: Item; }
                    export interface Reverse { right: Item; }
                }
            }
            const merged: Outer.Inner.Merged = { left: { value: 1 }, right: { value: 2 } };
            const reverse: Outer.Inner.Reverse = { left: { value: 1 }, right: { value: 2 } };
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesEnumMergingAndEnumNamespaceValuesInsideNamespaces()
    {
        const string source = """
            namespace N {
                export enum E { A = 1 }
                export enum E { B = 2 }
                export namespace E { export const value = 3; }
            }
            const whole: N.E = N.E.B;
            const total: number = N.E.A + N.E.B + N.E.value;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void DoesNotExposeNonExportedNamespaceMembersAsAmbientExports()
    {
        const string source = """
            namespace N {
                class Hidden {}
            }
            const value = N.Hidden;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("Property 'Hidden' does not exist", diagnostic.Message);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-namespace-merge-wave11", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"compilerOptions":{"target":"es2022","module":"esnext","noEmit":true,"skipDefaultLibCheck":true},"files":["index.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false).Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
