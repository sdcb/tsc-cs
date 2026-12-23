using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class LocalTypeDeclarationsWaveTests
{
    [Fact]
    public void ResolvesBlockScopedInterfacesAndTypeAliasesWithOuterTypeParameters()
    {
        const string source = """
            export function intercalate<M>(first: M, second: M) {
              interface Acc<T> {
                readonly init: boolean;
                readonly acc: T;
              }
              type Pair<T> = { readonly left: T; readonly right: Acc<T> };
              const state: Acc<M> = { init: true, acc: first };
              const pair: Pair<M> = { left: second, right: state };
              return pair.right.acc;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void KeepsLocalBlockTypesOutOfEnclosingScope()
    {
        const string source = """
            function localOnly() {
              interface LocalBox<T> { readonly value: T }
              const box: LocalBox<number> = { value: 1 };
              return box.value;
            }
            declare const leaked: LocalBox<number>;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2304, diagnostic.Code);
        Assert.Contains("LocalBox", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-local-types-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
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

