using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NamespaceMemberMergeWave12Tests
{
    [Fact]
    public void MergesNestedFunctionOverloadsAndRetainsCallableSignatures()
    {
        const string source = """
            namespace Outer {
              export namespace Inner {
                export function pick(value: string): string;
                export function pick(value: number): number;
                export function pick(value: string | number): string | number {
                  return value;
                }
              }
            }

            const fromString: string = Outer.Inner.pick("x");
            const fromNumber: number = Outer.Inner.pick(1);
            type Pick = typeof Outer.Inner.pick;
            declare const alias: Pick;
            const aliasString: string = alias("x");
            const aliasNumber: number = alias(1);
            """;

        Assert.Empty(CompileCheck(source).Diagnostics);
    }

    [Fact]
    public void ReportsNestedClassFunctionMergeDiagnosticsInBothOrders()
    {
        const string source = """
            namespace Forward {
              export namespace Inner {
                export class Merged {}
                export function Merged() {}
              }
            }

            namespace Reverse {
              export namespace Inner {
                export function Merged() {}
                export class Merged {}
              }
            }
            """;

        var result = CompileCheck(source);
        Assert.Equal(
            [
                (3, 18, 2813, "Class declaration cannot implement overload list for 'Merged'."),
                (4, 21, 2814, "Function with bodies can only merge with classes that are ambient."),
                (10, 21, 2814, "Function with bodies can only merge with classes that are ambient."),
                (11, 18, 2813, "Class declaration cannot implement overload list for 'Merged'."),
            ],
            Describe(result));
    }

    [Fact]
    public void MergesAmbientNestedClassAndFunctionInBothOrders()
    {
        const string source = """
            declare namespace AmbientOne {
              export namespace Inner {
                class Merged { value: number; }
                function Merged(): string;
              }
            }

            declare namespace AmbientTwo {
              export namespace Inner {
                function Merged(): string;
                class Merged { value: number; }
              }
            }

            const oneValue: number = new AmbientOne.Inner.Merged().value;
            const oneCall: string = AmbientOne.Inner.Merged();
            const twoValue: number = new AmbientTwo.Inner.Merged().value;
            const twoCall: string = AmbientTwo.Inner.Merged();
            """;

        Assert.Empty(CompileCheck(source).Diagnostics);
    }

    [Fact]
    public void AllowsNestedVarRedeclarationsAndReportsBlockScopedConflicts()
    {
        const string source = """
            namespace Outer {
              export namespace Vars {
                export var shared = 1;
                export var shared = 2;
              }
              export namespace Lets {
                export let block = 1;
                export let block = 2;
              }
              export namespace Mixed {
                export var mixed = 1;
                export let mixed = 2;
              }
              export namespace Frozen {
                export const frozen = 1;
                export var frozen = 2;
              }
            }

            const shared: number = Outer.Vars.shared;
            """;

        var result = CompileCheck(source);
        Assert.Equal(
            [
                (7, 16, 2451, "Cannot redeclare block-scoped variable 'block'."),
                (8, 16, 2451, "Cannot redeclare block-scoped variable 'block'."),
                (11, 16, 2300, "Duplicate identifier 'mixed'."),
                (12, 16, 2300, "Duplicate identifier 'mixed'."),
                (15, 18, 2451, "Cannot redeclare block-scoped variable 'frozen'."),
                (16, 16, 2451, "Cannot redeclare block-scoped variable 'frozen'."),
            ],
            Describe(result));
    }

    [Fact]
    public void MergesNestedNamespacesWithClassAndFunctionValues()
    {
        const string validSource = """
            namespace Outer {
              export namespace Inner {
                export class C { value = 1; }
                export namespace C { export const extra = 2; }
                export function run(): string { return "ok"; }
                export namespace run { export const extra = 3; }
              }
            }

            const constructed: number = new Outer.Inner.C().value;
            const classExtra: number = Outer.Inner.C.extra;
            const called: string = Outer.Inner.run();
            const functionExtra: number = Outer.Inner.run.extra;
            """;

        Assert.Empty(CompileCheck(validSource).Diagnostics);

        const string reversedSource = """
            namespace Outer {
              export namespace Inner {
                export namespace C { export const extra = 1; }
                export class C {}
                export function C() {}
              }
            }
            """;

        var result = CompileCheck(reversedSource);
        Assert.Equal(
            [
                (3, 22, 2434, "A namespace declaration cannot be located prior to a class or function with which it is merged."),
                (4, 18, 2813, "Class declaration cannot implement overload list for 'C'."),
                (5, 21, 2814, "Function with bodies can only merge with classes that are ambient."),
            ],
            Describe(result));
    }

    [Fact]
    public void MergesAmbientNamespaceClassFunctionAndNamespaceMembers()
    {
        const string source = """
            declare namespace Ambient {
              export namespace Inner {
                export namespace Merged { export const extra: number; }
                export class Merged { value: number; }
                export function Merged(): string;
              }
            }

            const constructed: number = new Ambient.Inner.Merged().value;
            const called: string = Ambient.Inner.Merged();
            const extra: number = Ambient.Inner.Merged.extra;
            """;

        Assert.Empty(CompileCheck(source).Diagnostics);
    }

    [Fact]
    public void ReportsNestedNamespaceValueConflictsAndAllowsUninstantiatedMerge()
    {
        const string source = """
            namespace Outer {
              export namespace NamespaceThenVar {
                export namespace M { export const value = 1; }
                export var M = 1;
              }
              export namespace NamespaceThenLet {
                export namespace M { export const value = 1; }
                export let M = 1;
              }
              export namespace LetThenNamespace {
                export let M = 1;
                export namespace M { export const value = 1; }
              }
              export namespace VarThenNamespace {
                export var M = 1;
                export namespace M { export const value = 1; }
              }
              export namespace Uninstantiated {
                export namespace M { export interface I {} }
                export var M = 1;
              }
            }
            """;

        var result = CompileCheck(source);
        Assert.Equal(
            [
                (3, 22, 2300, "Duplicate identifier 'M'."),
                (4, 16, 2300, "Duplicate identifier 'M'."),
                (7, 22, 2300, "Duplicate identifier 'M'."),
                (8, 16, 2300, "Duplicate identifier 'M'."),
                (11, 16, 2451, "Cannot redeclare block-scoped variable 'M'."),
                (12, 22, 2451, "Cannot redeclare block-scoped variable 'M'."),
                (15, 16, 2300, "Duplicate identifier 'M'."),
                (16, 22, 2300, "Duplicate identifier 'M'."),
            ],
            Describe(result));
    }

    private static (CompilationResult Result, IReadOnlyList<Diagnostic> Diagnostics) CompileCheck(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-namespace-merge-wave12", Guid.NewGuid().ToString("N"));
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
