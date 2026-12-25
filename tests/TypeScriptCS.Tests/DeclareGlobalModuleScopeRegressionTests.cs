using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DeclareGlobalModuleScopeRegressionTests
{
    [Fact]
    public void GlobalVariableAnnotationResolvesModuleLocalType()
    {
        using var project = TemporaryProject.Create(
            CreateConfig("src/module.ts", "src/consumer.ts"),
            ("src/module.ts", """
                export interface PropertyDeclaration {
                    attribute?: boolean;
                }

                declare global {
                    var litPropertyMetadata: WeakMap<object, Map<PropertyKey, PropertyDeclaration>>;
                }
                """),
            ("src/consumer.ts", """
                export {};
                const metadata: WeakMap<object, Map<PropertyKey, import('./module').PropertyDeclaration>> =
                    litPropertyMetadata;
                void metadata;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void NestedGlobalNamespaceAnnotationResolvesEnclosingModuleType()
    {
        using var project = TemporaryProject.Create(
            CreateConfig("src/module.ts", "src/consumer.ts"),
            ("src/module.ts", """
                export interface Options {
                    enabled: boolean;
                }

                declare global {
                    namespace GlobalRegistry {
                        const defaults: Options;
                    }
                }
                """),
            ("src/consumer.ts", """
                export {};
                const enabled: boolean = GlobalRegistry.defaults.enabled;
                void enabled;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
    }

    private static string CreateConfig(params string[] files)
    {
        var fileList = string.Join(",\n", files.Select(static file => $"      \"{file}\""));
        return $$"""
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "commonjs",
                "strict": true,
                "skipLibCheck": false,
                "noEmit": true,
                "types": []
              },
              "files": [
            {{fileList}}
              ]
            }
            """;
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
