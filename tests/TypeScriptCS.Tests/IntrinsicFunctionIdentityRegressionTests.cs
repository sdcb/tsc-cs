using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class IntrinsicFunctionIdentityRegressionTests
{
    private const string Definitions = "export interface Function { marker: number; }\n";

    [Fact]
    public void RenamedImportedFunctionInterfaceIsNotTreatedAsGlobalFunction()
    {
        Assert.Empty(Compile(
            ("defs.ts", Definitions),
            ("main.ts", """
                import type { Function as F } from "./defs";
                declare const x: F;
                if (typeof x !== "function") {
                  x.marker;
                }
                """)));

        var diagnostics = Compile(
            ("defs.ts", Definitions),
            ("main.ts", """
                import type { Function as F } from "./defs";
                declare const x: F;
                if (typeof x === "function") {
                  x.marker;
                }
                """));
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal("Property 'marker' does not exist on type 'never'.", diagnostic.Message);
        Assert.Equal(4, diagnostic.Line);
        Assert.Equal(5, diagnostic.Column);
    }

    [Fact]
    public void QualifiedFunctionInterfaceIsNotTreatedAsGlobalFunction()
    {
        Assert.Empty(Compile(
            ("defs.ts", Definitions),
            ("main.ts", """
                declare const x: import("./defs").Function;
                if (typeof x !== "function") {
                  x.marker;
                }
                """)));
    }

    [Fact]
    public void SameNamedImportAndRealIntrinsicFunctionControlsRemainExact()
    {
        Assert.Empty(Compile(
            ("defs.ts", Definitions),
            ("main.ts", """
                import type { Function } from "./defs";
                declare const x: Function;
                if (typeof x !== "function") {
                  x.marker;
                }
                """)));

        Assert.Empty(Compile(
            ("main.ts", """
                declare const f: Function;
                if (typeof f === "function") {
                  f.apply(null, []);
                }
                """)));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(
        params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-intrinsic-function",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["compilerOptions"] = new Dictionary<string, object?>
                    {
                        ["strict"] = true,
                        ["noEmit"] = true,
                        ["target"] = "es2022",
                        ["module"] = "esnext",
                        ["moduleResolution"] = "bundler",
                    },
                    ["files"] = files.Select(static file => file.Path).ToArray(),
                }));
            foreach (var (path, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, path), content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate =>
                        string.Equals(candidate.Source.FilePath, diagnostic.FilePath, StringComparison.OrdinalIgnoreCase));
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
