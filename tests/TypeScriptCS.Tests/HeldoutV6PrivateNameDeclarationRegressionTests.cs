using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6PrivateNameDeclarationRegressionTests
{
    [Fact]
    public void ReportsPrivateNameForBlockHoistedVarInNoEmitDeclarationCheck()
    {
        const string source = """
            {
                var a = "";
            }
            export let b: typeof a;
            """;

        Assert.Equal(
            [(4, 22, 4025, "Exported variable 'b' has or is using private name 'a'.")],
            CompileCheck(source));
    }

    [Fact]
    public void ReportsPrivateNameForBlockHoistedVarDuringDeclarationEmit()
    {
        using var project = TemporaryProject.Create(
            """
            {
                var a = "";
            }
            export let b: typeof a;
            """,
            noEmit: false);

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded);
        var file = Assert.Single(result.Files);
        var diagnostic = Assert.Single(result.Diagnostics);
        var position = file.Source.GetLinePosition(diagnostic.Span.Start);

        Assert.Equal((4, 22, 4025), (position.Line + 1, position.Character + 1, diagnostic.Code));
        Assert.Equal("Exported variable 'b' has or is using private name 'a'.", diagnostic.Message);
        Assert.True(result.EmitSkipped);
        Assert.False(File.Exists(Path.Combine(project.Directory, "index.d.ts")));
    }

    [Fact]
    public void ReportsPrivateNameForVarHoistedFromNestedControlFlow()
    {
        const string source = """
            if (true) {
                {
                    var a = 1;
                }
            }
            export const b: typeof a = 2;
            """;

        Assert.Equal(
            [(6, 24, 4025, "Exported variable 'b' has or is using private name 'a'.")],
            CompileCheck(source));
    }

    [Fact]
    public void KeepsTopLevelVarAndInferredUsesVisibleWithoutDiagnostics()
    {
        Assert.Empty(CompileCheck("""
            var a = "";
            export let b: typeof a;
            """));
        Assert.Empty(CompileCheck("""
            {
                var a = "";
            }
            export let b = a;
            """));
    }

    [Fact]
    public void ReportsPrivateNameInNamespaceQueryWithoutSyntheticAnyError()
    {
        const string source = """
            namespace N {
                {
                    var a = { x: 1 };
                }
                export let b: typeof a.x;
            }
            """;

        Assert.Equal(
            [(5, 26, 4025, "Exported variable 'b' has or is using private name 'a'.")],
            CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        using var project = TemporaryProject.Create(source, noEmit: true);
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        var file = Assert.Single(result.Files);
        return result.Diagnostics
            .OrderBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Span.Length)
            .ThenBy(static diagnostic => diagnostic.Code)
            .Select(diagnostic =>
            {
                var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string source, bool noEmit)
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "typescriptcs-heldout-v6-private-name",
                Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            var noEmitOption = noEmit ? ",\"noEmit\":true" : string.Empty;
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                $$"""
                {"compilerOptions":{"target":"es2015","declaration":true,"emitDeclarationOnly":true,"noErrorTruncation":true,"skipDefaultLibCheck":true{{noEmitOption}}},"files":["index.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            try
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}

