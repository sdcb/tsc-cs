using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DecoratorMetadataImportElisionWaveTests
{
    [Fact]
    public void EmitDecoratorMetadataKeepsOnlyTypeImportsUsedByMetadataOrValues()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2018",
                "module": "commonjs",
                "moduleResolution": "bundler",
                "experimentalDecorators": true,
                "emitDecoratorMetadata": true,
                "rootDir": "src",
                "outDir": "out",
                "skipLibCheck": true,
                "types": []
              },
              "include": ["src/**/*.ts"]
            }
            """,
            ("src/types.ts",
                "export interface Options { flag: boolean }\n" +
                "export class Service {}\n" +
                "export function decorate(...args: any[]): any { return () => {}; }\n"),
            ("src/type-only.ts",
                "import { Options } from './types';\n" +
                "export function inspect(options: Options): boolean { return options.flag; }\n"),
            ("src/plain.ts",
                "import { Options, Service } from './types';\n" +
                "export function build(options: Options): Service { return new Service(); }\n"),
            ("src/decorated.ts",
                "import { decorate, Service } from './types';\n" +
                "@decorate\n" +
                "export class Example { constructor(public service: Service) {} }\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        Assert.DoesNotContain("require(\"./types\")", File.ReadAllText(Path.Combine(project.Directory, "out", "type-only.js")));
        Assert.Contains("require(\"./types\")", File.ReadAllText(Path.Combine(project.Directory, "out", "plain.js")));
        var decorated = File.ReadAllText(Path.Combine(project.Directory, "out", "decorated.js"));
        Assert.Contains("require(\"./types\")", decorated);
        Assert.Contains("__metadata(\"design:paramtypes\", [types_1.Service])", decorated);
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
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
