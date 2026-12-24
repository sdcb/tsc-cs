using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AmbientModuleResolutionTests
{
    [Fact]
    public void ResolvesAmbientDeclarationInScriptDeclarationFile()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "nodenext",
                "moduleResolution": "nodenext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("node_modules/@types/chai/index.d.ts",
                """
                declare namespace Chai {
                  interface Config { includeStack: boolean; }
                  function expect(value: unknown): void;
                }
                declare const chai: typeof Chai;
                declare module "chai" {
                  export = chai;
                }
                """),
            ("src/index.ts",
                """
                import { expect } from 'chai';
                import type { Config } from 'chai';
                expect(1);
                const config: Config = { includeStack: true };
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory) => Directory = directory;

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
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

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
