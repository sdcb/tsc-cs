using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class PrivateUnionVisibilityWave12Tests
{
    [Fact]
    public void UnionDoesNotExposePrivateOrProtectedMembersFromDistinctDeclarations()
    {
        const string source = """
            class A { private x = 1; public y = "a" }
            class B { private x = 2; public y = "b" }
            declare const value: A | B
            const y: string = value.y
            const x = value.x

            class Base { protected p = 1 }
            class C extends Base { protected p = 2 }
            declare const pv: Base | C
            const p = pv.p
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, diagnostic => Assert.Equal(2339, diagnostic.Code));
        Assert.Contains(diagnostics, diagnostic => diagnostic.Message.Contains("Property 'x' does not exist on type 'A | B'."));
        Assert.Contains(diagnostics, diagnostic => diagnostic.Message.Contains("Property 'p' does not exist on type 'Base | C'."));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2022",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["index.ts"]
            }
            """;
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-private-union-wave12", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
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
