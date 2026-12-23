using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ImplicitArgumentsWave3Tests
{
    [Fact]
    public void ParsesAdjacentMultilineCallSignatureWithoutConsumingNextTypeParameters()
    {
        const string source = """
            declare const dual: {
              <DataLast extends (...args: any[]) => any, DataFirst extends (...args: any[]) => any>(
                arity: number,
                body: DataFirst
              ): DataLast & DataFirst
              <DataLast extends (...args: any[]) => any, DataFirst extends (...args: any[]) => any>(
                isDataFirst: (args: IArguments) => boolean,
                body: DataFirst
              ): DataLast & DataFirst
            };
            const isDefault: (args: IArguments) => boolean = (args) => args.length >= 2;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void BindsArgumentsInFunctionExpressionsAndInheritsThroughArrows()
    {
        const string source = """
            function forward() {
              const direct = Array.from(arguments);
              return () => Array.from(arguments);
            }
            const wrapped = function (this: any) {
              const args = Array.from(arguments);
              return args.length;
            };
            const arrow = () => arguments;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2304], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void SuggestsDomLibraryForDisabledDomGlobals()
    {
        const string source = """
            console.log("x");
            setTimeout(() => {}, 0);
            """;

        var diagnostics = CompileCheck(source, lib: ["es2020"]);
        Assert.Equal([2304, 2584], diagnostics.Select(static diagnostic => diagnostic.Code).Order().ToArray());
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source, string[]? lib = null)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2020",
            ["strict"] = true,
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (lib is not null)
        {
            compilerOptions["lib"] = lib;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-implicit-arguments-wave3", Guid.NewGuid().ToString("N"));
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


