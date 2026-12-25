using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TypeReferencedPathExpansionTests
{
    [Fact]
    public void LoadsPathReferencesFromModulesAddedByTypeReferenceDirectives()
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
                "paths": { "electron": ["./electron.d.ts"] }
              },
              "files": ["index.ts"]
            }
            """,
            ("package.json", "{\"type\":\"module\"}\n"),
            ("electron.d.ts", """
                /// <reference types="node" />
                declare module "electron" {
                  export const app: unknown;
                }
                """),
            ("index.ts", """
                import "electron";
                import assert from "assert";
                void assert;
                """),
            ("node_modules/@types/node/package.json", "{\"name\":\"@types/node\",\"version\":\"1.0.0\",\"types\":\"index.d.ts\"}\n"),
            ("node_modules/@types/node/index.d.ts", "/// <reference path=\"assert.d.ts\" />\n"),
            ("node_modules/@types/node/assert.d.ts", """
                declare module "assert" {
                  function assert(value: unknown): asserts value;
                  export = assert;
                }
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Empty(result.Diagnostics);
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-type-referenced-paths", Guid.NewGuid().ToString("N"));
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
