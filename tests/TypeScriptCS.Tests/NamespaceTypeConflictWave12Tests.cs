using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NamespaceTypeConflictWave12Tests
{
    [Fact]
    public void ReportsDuplicateTypeAliasesInNestedExportedNamespace()
    {
        const string source = """
            namespace Outer {
              export namespace Inner {
                export type T = string;
                export type T = number;
              }
            }
            """;

        Assert.Equal(
            [
                (3, 17, 2300, "Duplicate identifier 'T'."),
                (4, 17, 2300, "Duplicate identifier 'T'."),
            ],
            Describe(CompileCheck(source)));
    }

    [Fact]
    public void ReportsAliasInterfaceConflictsInBothOrders()
    {
        const string source = """
            namespace Outer {
              export namespace AliasFirst {
                export type T = string;
                export interface T { x: number; }
              }
              export namespace InterfaceFirst {
                export interface T { x: number; }
                export type T = string;
              }
            }
            """;

        Assert.Equal(
            [
                (3, 17, 2300, "Duplicate identifier 'T'."),
                (4, 22, 2300, "Duplicate identifier 'T'."),
                (7, 22, 2300, "Duplicate identifier 'T'."),
                (8, 17, 2300, "Duplicate identifier 'T'."),
            ],
            Describe(CompileCheck(source)));
    }

    [Fact]
    public void ReportsClassAliasConflictsInBothOrders()
    {
        const string source = """
            namespace Outer {
              export namespace ClassFirst {
                export class T { x = 1; }
                export type T = string;
              }
              export namespace AliasFirst {
                export type T = string;
                export class T { x = 1; }
              }
            }
            """;

        Assert.Equal(
            [
                (3, 18, 2300, "Duplicate identifier 'T'."),
                (4, 17, 2300, "Duplicate identifier 'T'."),
                (7, 17, 2300, "Duplicate identifier 'T'."),
                (8, 18, 2300, "Duplicate identifier 'T'."),
            ],
            Describe(CompileCheck(source)));
    }

    [Fact]
    public void ReportsAliasEnumConflictsWithEnumDiagnosticInBothOrders()
    {
        const string source = """
            namespace Outer {
              export namespace AliasFirst {
                export type T = string;
                export enum T { A = 1 }
              }
              export namespace EnumFirst {
                export enum T { A = 1 }
                export type T = string;
              }
            }
            """;

        Assert.Equal(
            [
                (3, 17, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (4, 17, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (7, 17, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (8, 17, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
            ],
            Describe(CompileCheck(source)));
    }

    [Fact]
    public void PreservesDuplicateInterfacesAndClassInterfaceMerges()
    {
        const string source = """
            namespace Outer {
              export namespace Interfaces {
                export interface T { a: number; }
                export interface T { b: string; }
              }
              export namespace InterfaceClass {
                export interface T { a: number; }
                export class T { b = "ok"; }
              }
              export namespace ClassInterface {
                export class T { b = "ok"; }
                export interface T { a: number; }
              }
            }
            const merged: Outer.Interfaces.T = { a: 1, b: "ok" };
            const interfaceThenClass: Outer.InterfaceClass.T = { a: 1, b: "ok" };
            const classThenInterface: Outer.ClassInterface.T = { a: 1, b: "ok" };
            const constructedFirst = new Outer.InterfaceClass.T();
            const constructedSecond = new Outer.ClassInterface.T();
            """;

        Assert.Empty(CompileCheck(source).Diagnostics);
    }

    [Fact]
    public void PreservesDuplicateEnumMerges()
    {
        const string source = """
            namespace Outer {
              export namespace Enums {
                export enum T { A = 1 }
                export enum T { B = 2 }
              }
            }
            const total: number = Outer.Enums.T.A + Outer.Enums.T.B;
            """;

        Assert.Empty(CompileCheck(source).Diagnostics);
    }

    [Fact]
    public void KeepsFirstTypeAndValueWhenClassOrEnumPrecedesAlias()
    {
        const string source = """
            namespace Outer {
              export namespace ClassFirst {
                export class C { value = 1; }
                export type C = string;
              }
              export namespace EnumFirst {
                export enum E { A = 1 }
                export type E = string;
              }
            }
            const fromClass: number = new Outer.ClassFirst.C().value;
            const classAsType: Outer.ClassFirst.C = { value: 2 };
            const fromEnum: number = Outer.EnumFirst.E.A;
            const enumAsType: Outer.EnumFirst.E = Outer.EnumFirst.E.A;
            """;

        Assert.Equal(
            [
                (3, 18, 2300, "Duplicate identifier 'C'."),
                (4, 17, 2300, "Duplicate identifier 'C'."),
                (7, 17, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (8, 17, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
            ],
            Describe(CompileCheck(source)));
    }

    [Fact]
    public void HidesAliasConflictingClassAndEnumValues()
    {
        const string source = """
            namespace Outer {
              export namespace AliasFirstClass {
                export type C = { value: number; };
                export class C { value = 1; }
              }
              export namespace AliasFirstEnum {
                export type E = string;
                export enum E { A = 1 }
              }
            }
            const aliasType: Outer.AliasFirstClass.C = { value: 1 };
            const aliasValue = Outer.AliasFirstClass.C;
            const enumAliasType: Outer.AliasFirstEnum.E = "ok";
            const enumValue = Outer.AliasFirstEnum.E.A;
            """;

        Assert.Equal(
            [
                (3, 17, 2300, "Duplicate identifier 'C'."),
                (4, 18, 2300, "Duplicate identifier 'C'."),
                (7, 17, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (8, 17, 2567, "Enum declarations can only merge with namespace or other enum declarations."),
                (12, 42, 2339, "Property 'C' does not exist on type 'typeof AliasFirstClass'."),
                (14, 40, 2339, "Property 'E' does not exist on type 'typeof AliasFirstEnum'."),
            ],
            Describe(CompileCheck(source)));
    }

    [Fact]
    public void ReportsNonExportedConflictsWithoutExportedLookupAndPreservesLocalNamespace()
    {
        const string source = """
            namespace Outer {
              export namespace Hidden {
                type T = { value: Local };
                type T = { other: Local };
                type Local = string;
                const inside: T = { value: "ok" };
              }
            }
            const outside: Outer.Hidden.T = { value: "no" };
            """;

        Assert.Equal(
            [
                (3, 10, 2300, "Duplicate identifier 'T'."),
                (4, 10, 2300, "Duplicate identifier 'T'."),
                (9, 29, 2694, "Namespace 'Outer.Hidden' has no exported member 'T'."),
            ],
            Describe(CompileCheck(source)));
    }

    [Fact]
    public void SeparatesHiddenAndExportedBindingsAndPreservesLocalResolution()
    {
        const string source = """
            namespace Outer {
              export namespace HiddenFirst {
                type T = { hidden: Local };
                type Local = string;
                export type T = { exported: number };
                const inside: T = { hidden: "ok" };
                const wrongInside: T = { exported: 1 };
              }
              export namespace ExportedFirst {
                export type T = { exported: number };
                type T = { hidden: string };
                const inside: T = { exported: 1 };
                const wrongInside: T = { hidden: "ok" };
              }
            }
            const hiddenFirstShown: Outer.HiddenFirst.T = { exported: 1 };
            const hiddenFirstWrong: Outer.HiddenFirst.T = { hidden: "no" };
            const exportedFirstShown: Outer.ExportedFirst.T = { exported: 1 };
            const exportedFirstWrong: Outer.ExportedFirst.T = { hidden: "no" };
            """;

        Assert.Equal(
            [
                (3, 10, 2300, "Duplicate identifier 'T'."),
                (5, 17, 2300, "Duplicate identifier 'T'."),
                (7, 30, 2353, "Object literal may only specify known properties, and 'exported' does not exist in type 'T'."),
                (10, 17, 2395, "Individual declarations in merged declaration 'T' must be all exported or all local."),
                (11, 10, 2395, "Individual declarations in merged declaration 'T' must be all exported or all local."),
                (13, 30, 2353, "Object literal may only specify known properties, and 'hidden' does not exist in type 'T'."),
                (17, 49, 2353, "Object literal may only specify known properties, and 'hidden' does not exist in type 'T'."),
                (19, 53, 2353, "Object literal may only specify known properties, and 'hidden' does not exist in type 'T'."),
            ],
            Describe(CompileCheck(source)));
    }

    [Fact]
    public void KeepsFirstDuplicateExportedAliasForQualifiedLookup()
    {
        const string source = """
            namespace Outer {
              export namespace Inner {
                export type T = { left: number };
                export type T = { right: string };
              }
            }
            const good: Outer.Inner.T = { left: 1 };
            const bad: Outer.Inner.T = { right: "no" };
            """;

        Assert.Equal(
            [
                (3, 17, 2300, "Duplicate identifier 'T'."),
                (4, 17, 2300, "Duplicate identifier 'T'."),
                (8, 30, 2353, "Object literal may only specify known properties, and 'right' does not exist in type 'T'."),
            ],
            Describe(CompileCheck(source)));
    }

    [Fact]
    public void ReportsRepeatedAndMergedConflictsAgainstOriginalDeclarations()
    {
        const string source = """
            namespace N {
              export type T = string;
              export type T = number;
              export type T = boolean;
              export interface I { a: number; }
              export interface I { b: string; }
              export type I = boolean;
            }
            """;

        Assert.Equal(
            [
                (2, 15, 2300, "Duplicate identifier 'T'."),
                (3, 15, 2300, "Duplicate identifier 'T'."),
                (4, 15, 2300, "Duplicate identifier 'T'."),
                (5, 20, 2300, "Duplicate identifier 'I'."),
                (6, 20, 2300, "Duplicate identifier 'I'."),
                (7, 15, 2300, "Duplicate identifier 'I'."),
            ],
            Describe(CompileCheck(source)));
    }

    private static (CompilationResult Result, IReadOnlyList<Diagnostic> Diagnostics) CompileCheck(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-namespace-type-conflict-wave12", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"compilerOptions":{"target":"es2022","module":"esnext","noEmit":true,"skipDefaultLibCheck":true,"strict":true},"files":["index.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var diagnostics = result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
            return (result, diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (int Line, int Column, int Code, string Message)[] Describe(
        (CompilationResult Result, IReadOnlyList<Diagnostic> Diagnostics) compilation)
    {
        var file = Assert.Single(compilation.Result.Files);
        return compilation.Diagnostics
            .Select(diagnostic =>
            {
                var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }
}
