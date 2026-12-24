using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class Es5LibraryFeatureDiagnosticsRegressionTests
{
    [Fact]
    public void ReportsEs5LibraryFeatureDiagnosticsAgainstEs2015Surface()
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es6",
                ["lib"] = new[] { "es5" },
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
                ["noErrorTruncation"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-es5-library-features", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), """
                function Baz() { }
                Baz.name;
                var map = new Map<string, number>();
                var reflect = Reflect;
                var symbol = Symbol();
                var computed = {
                    [Symbol.hasInstance](value: any) {
                        return false;
                    }
                };
                var str = "Hello world";
                str.includes("hello");
                """);

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var diagnostics = result.Diagnostics
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .OrderBy(static diagnostic => diagnostic.Item1)
                .ThenBy(static diagnostic => diagnostic.Item2)
                .ToArray();

            Assert.Equal(
                [
                    (2, 5, 2339, "Property 'name' does not exist on type '() => void'."),
                    (3, 15, 2583, "Cannot find name 'Map'. Do you need to change your target library? Try changing the 'lib' compiler option to 'es2015' or later."),
                    (4, 15, 2583, "Cannot find name 'Reflect'. Do you need to change your target library? Try changing the 'lib' compiler option to 'es2015' or later."),
                    (5, 14, 2585, "'Symbol' only refers to a type, but is being used as a value here. Do you need to change your target library? Try changing the 'lib' compiler option to es2015 or later."),
                    (7, 6, 2585, "'Symbol' only refers to a type, but is being used as a value here. Do you need to change your target library? Try changing the 'lib' compiler option to es2015 or later."),
                    (12, 5, 2550, "Property 'includes' does not exist on type 'string'. Do you need to change your target library? Try changing the 'lib' compiler option to 'es2015' or later."),
                ],
                diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
