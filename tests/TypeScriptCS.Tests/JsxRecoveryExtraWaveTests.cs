using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class JsxRecoveryExtraWaveTests
{
    [Fact]
    public void JsxExpressionBeforeClosingTagRecoversWithoutCascades()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "jsx": "preserve",
                "skipDefaultLibCheck": true
              },
              "files": ["file.tsx"]
            }
            """,
            ("file.tsx", """
                declare namespace JSX { interface Element { } }

                function foo() {
                	var x = <div>  { </div>
                }
                // Shouldn't see any errors down here
                var y = { a: 1 };
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(1109, diagnostic.Code);
        Assert.Equal("\"use strict\";\nfunction foo() {\n    var x = <div>  {} </div>;\n}\n// Shouldn't see any errors down here\nvar y = { a: 1 };\n", File.ReadAllText(Path.Combine(project.Directory, "file.jsx")));
    }

    [Fact]
    public void AdjacentJsxExpressionsReportOneParentAndPreserveCommaFormatting()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "jsx": "preserve",
                "skipDefaultLibCheck": true
              },
              "files": ["file1.tsx", "file2.tsx"]
            }
            """,
            ("file1.tsx", "declare namespace JSX { interface Element { } }\n\n<div></div>\n<div></div>\n"),
            ("file2.tsx", "var x = <div></div><div></div>\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Equal([2657, 2657], result.Diagnostics.Select(static diagnostic => diagnostic.Code).Order().ToArray());
        Assert.Equal(
            "\"use strict\";\n<div></div>\n    ,\n        <div></div>;\n",
            File.ReadAllText(Path.Combine(project.Directory, "file1.jsx")));
        Assert.Equal(
            "\"use strict\";\nvar x = (<div></div>, <div></div>);\n",
            File.ReadAllText(Path.Combine(project.Directory, "file2.jsx")));
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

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
