using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NamespaceVisibilityWave11Tests
{
    [Fact]
    public void HidesNonExportedMembersInQualifiedTypeAndValueReferences()
    {
        const string source = """
            namespace N {
                export interface Visible { x: number; }
                class Hidden { value = 1; }
                const inside: Hidden = new Hidden();
                const insideValue = Hidden;
            }
            const ok: N.Visible = { x: 1 };
            const badType: N.Hidden = null as any;
            const badValue = N.Hidden;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal(2694, diagnostic.Code);
                Assert.Equal("Namespace 'N' has no exported member 'Hidden'.", diagnostic.Message);
            },
            diagnostic =>
            {
                Assert.Equal(2339, diagnostic.Code);
                Assert.Equal("Property 'Hidden' does not exist on type 'typeof N'.", diagnostic.Message);
            });
    }

    [Fact]
    public void PreservesAmbientNamespaceImplicitExports()
    {
        const string source = """
            declare namespace Ambient {
                interface HiddenType { x: number; }
                class HiddenValue { value: number; }
                namespace Nested {
                    interface Deep { y: number; }
                    class DeepValue {}
                }
                export interface Explicit { z: number; }
            }
            const typed: Ambient.HiddenType = { x: 1 };
            const value = Ambient.HiddenValue;
            const deep: Ambient.Nested.Deep = { y: 2 };
            const deepValue = Ambient.Nested.DeepValue;
            const explicitType: Ambient.Explicit = { z: 3 };
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesNestedExportVisibilityAndRelativeLookup()
    {
        const string source = """
            namespace Outer {
                namespace Local {
                    export interface Visible { x: number; }
                    class Hidden {}
                    const inside: Hidden = new Hidden();
                }
                export namespace Public {
                    export interface Visible { x: number; }
                    class Hidden {}
                    const inside: Hidden = new Hidden();
                }
                const localVisible: Local.Visible = { x: 1 };
                const publicVisible: Public.Visible = { x: 1 };
            }
            const visible: Outer.Public.Visible = { x: 1 };
            const hiddenInPublic: Outer.Public.Hidden = null as any;
            const localFromOutside: Outer.Local.Visible = { x: 1 };
            """;

        var diagnostics = CompileCheck(source);
        Assert.Collection(
            diagnostics,
            diagnostic =>
            {
                Assert.Equal(2694, diagnostic.Code);
                Assert.Equal("Namespace 'Outer.Public' has no exported member 'Hidden'.", diagnostic.Message);
            },
            diagnostic =>
            {
                Assert.Equal(2694, diagnostic.Code);
                Assert.Equal("Namespace 'Outer' has no exported member 'Local'.", diagnostic.Message);
            });
    }

    [Fact]
    public void PreservesExportMetadataAcrossClassInterfaceAndEnumMerges()
    {
        const string source = """
            namespace Merged {
                export interface Item { left: number; }
                export class Item { right = ""; }
                export enum Code { A = 1 }
                export enum Code { B = 2 }
                export namespace Code { export const value = 3; }
            }
            namespace Reverse {
                export class Item { right = ""; }
                export interface Item { left: number; }
            }
            const merged: Merged.Item = { left: 1, right: "" };
            const reverse: Reverse.Item = { left: 1, right: "" };
            const code: Merged.Code = Merged.Code.A;
            const total: number = Merged.Code.A + Merged.Code.B + Merged.Code.value;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void KeepsMixedAmbientAndNonAmbientNamespaceBlocksSeparate()
    {
        const string source = """
            namespace Mixed {
                class Hidden {}
                const inside: Hidden = new Hidden();
            }
            declare namespace Mixed {
                interface AmbientType { value: number; }
                class AmbientValue {}
            }
            const bad = Mixed.Hidden;
            const typed: Mixed.AmbientType = { value: 1 };
            const value = Mixed.AmbientValue;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal("Property 'Hidden' does not exist on type 'typeof Mixed'.", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-namespace-visibility-wave11", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"compilerOptions":{"target":"es2022","module":"esnext","noEmit":true,"strict":true,"skipDefaultLibCheck":true},"files":["index.ts"]}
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
