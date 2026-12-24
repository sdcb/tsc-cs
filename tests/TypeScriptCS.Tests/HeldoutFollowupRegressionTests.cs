using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutFollowupRegressionTests
{
    [Fact]
    public void ForConditionAssignmentDoesNotBecomeLoopEntryType()
    {
        const string source = """
            declare let cond: boolean;
            function c() {
              let x: string | number | boolean;
              for (x = 5; x = x.toExponential(); x = 5) {
                x;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ResolvesExportedImportAliasesInsideNamespaces()
    {
        const string source = """
            namespace K {
              export class L {
                constructor(public name: string) {}
              }
              export namespace L {
                export var y = 12;
                export interface Point { x: number; y: number; }
              }
            }
            namespace M {
              export import D = K.L;
            }
            var o: { name: string };
            var o = new M.D('Hello');
            var p: { x: number; y: number; };
            var p: M.D.Point;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void InfersClassMethodReturnFromTypedParametersAndLocals()
    {
        const string source = """
            class Base { foo: string = ''; }
            class Derived extends Base { bar: string = ''; }
            declare const b: Base;
            declare const d1: Derived;
            class C<T extends Base, U extends Derived> {
              constructor(public t: T, public u: U) {}
              foo(t: T, u: U) { return t; }
              bar(u: U) { var x: U = u; return x; }
            }
            const c = new C(b, d1);
            const badT: number = c.foo(d1, d1);
            const badU: number = c.bar(d1);
            """;

        var diagnostics = CompileCheck(source);

        Assert.Equal([11, 12], diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2322, diagnostic.Code));
        Assert.Contains("Type 'Base' is not assignable to type 'number'.", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("Type 'Derived' is not assignable to type 'number'.", diagnostics[1].Message, StringComparison.Ordinal);
    }

    private static (int Line, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-followup", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    return (file.Source.GetLinePosition(diagnostic.Span.Start).Line + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
