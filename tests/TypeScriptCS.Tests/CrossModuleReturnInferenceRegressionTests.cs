using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class CrossModuleReturnInferenceRegressionTests
{
    [Fact]
    public void ImporterSeesFullOwnerInferenceBeforeModuleCheckLoopReachesOwner()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/consumer.ts", "src/provider.ts"]
            }
            """,
            ("src/consumer.ts", "import { makeLabel } from './provider';\nconst value: number = makeLabel();\n"),
            ("src/provider.ts", "export function makeLabel() {\n  const value = `label-${1}`;\n  return value;\n}\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.EndsWith("consumer.ts", diagnostic.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void OptionalSpreadPropertyIsNotReportedAsDuplicateRequiredProperty()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", "declare const defaults: { label?: string };\nconst merged = { ...defaults, label: 'value' };\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Empty(result.Diagnostics);
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory) => Directory = directory;

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-cross-module-regression", Guid.NewGuid().ToString("N"));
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
