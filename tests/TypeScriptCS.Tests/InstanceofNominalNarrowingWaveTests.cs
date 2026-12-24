using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class InstanceofNominalNarrowingWaveTests
{
    [Fact]
    public void NarrowsGenericUnionByClassIdentityInsteadOfVacuousStructure()
    {
        var diagnostics = CompileCheck("""
            class A<T> { private a!: string; }
            class B<T> {}
            function test<T>(x: A<T> | B<T>) {
              if (x instanceof B) {
                const b: B<T> = x;
                const a: A<T> = x;
                void b; void a;
              }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2741, diagnostic.Code);
        Assert.Equal(
            "Property 'a' is missing in type 'B<T>' but required in type 'A<T>'.",
            diagnostic.Message);
    }

    [Fact]
    public void NarrowsBaseClassCheckedByDerivedConstructorToDerivedType()
    {
        var diagnostics = CompileCheck("""
            class Base<T> { def!: { value: T }; }
            class Derived<T> extends Base<T> { override def!: { value: T; extra: number }; }
            function inspect(value: Base<string>) {
              if (value instanceof Derived) {
                const extra: number = value.def.extra;
                const derived: Derived<string> = value;
                void extra; void derived;
              }
            }
            """);

        Assert.Empty(diagnostics);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-instanceof-nominal", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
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
