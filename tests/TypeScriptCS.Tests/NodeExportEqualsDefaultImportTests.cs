using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NodeExportEqualsDefaultImportTests
{
    [Fact]
    public void EsmDefaultImportOfCommonJsExportEqualsKeepsCallableValue()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "ES2022",
                "module": "NodeNext",
                "moduleResolution": "NodeNext",
                "strict": true,
                "skipLibCheck": true,
                "noEmit": true
              },
              "files": ["mod.cts", "index.mts"]
            }
            """,
            ("mod.cts", "declare function fun(): void;\nexport = fun;\n"),
            ("index.mts", """
                import a from "./mod.cjs";
                import { default as b } from "./mod.cjs";
                a();
                b();
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void AmbientCommonJsExportEqualsDefaultImportIsCallableFromEsm()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "ES2022",
                "module": "NodeNext",
                "moduleResolution": "NodeNext",
                "strict": true,
                "skipLibCheck": true,
                "types": [],
                "noEmit": true
              },
              "files": ["shim.d.ts", "index.mts"]
            }
            """,
            ("shim.d.ts", """
                declare module "assert" {
                  function assert(value: unknown): asserts value;
                  export = assert;
                }
                """),
            ("index.mts", "import assert from \"assert\";\nassert(1);\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Empty(result.Diagnostics);
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-node-export-equals", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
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
