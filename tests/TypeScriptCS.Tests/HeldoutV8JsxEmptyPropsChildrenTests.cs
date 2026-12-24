using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV8JsxEmptyPropsChildrenTests
{
    [Fact]
    public void AllowsChildrenForEmptyIntrinsicPropsObject()
    {
        const string source = """
            declare const React: any;
            declare namespace JSX {
                interface Element { }
                interface ElementChildrenAttribute { children: {}; }
                interface IntrinsicElements { div: {}; }
            }
            const view = <div>hello</div>;
            """;
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var config = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = new Dictionary<string, object?>
                {
                    ["target"] = "es2015",
                    ["module"] = "esnext",
                    ["moduleResolution"] = "bundler",
                    ["strict"] = true,
                    ["jsx"] = "react",
                    ["noEmit"] = true,
                },
                ["files"] = new[] { "index.tsx" },
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.tsx"), source);

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            Assert.Empty(result.Diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
