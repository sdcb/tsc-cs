using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutNamespaceClassScopeTests
{
    [Fact]
    public void ResolvesSiblingNamespaceInterfaceInClassMethodParameter()
    {
        const string source = """
            namespace M {
                export interface I {
                    z: number;
                }
                export class C {
                    f(x: I) {
                        x.z;
                        x.e;
                    }
                }
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal("Property 'e' does not exist on type 'I'.", diagnostic.Message);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-namespace-class", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"compilerOptions":{"target":"es2022","module":"esnext","noEmit":true,"skipDefaultLibCheck":true},"files":["index.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            return Compiler.CompileProject(ProjectLoader.Load(directory)).Diagnostics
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
