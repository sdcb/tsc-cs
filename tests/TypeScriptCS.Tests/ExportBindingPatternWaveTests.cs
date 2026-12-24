using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ExportBindingPatternWaveTests
{
    [Fact]
    public void ExportsNamesFromTopLevelArrayBindingPattern()
    {
        using var project = TemporaryProject.Create("""
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "strict": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", """
                const [first, , third] = [1, 2, 3];
                export { first, third };
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [Fact]
    public void DirectlyExportsBoundNamesFromDeclaration()
    {
        using var project = TemporaryProject.Create("""
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts", "consumer.ts"]
            }
            """,
            ("index.ts", "export const { value: renamed } = { value: 1 };"),
            ("consumer.ts", "import { renamed } from './index'; const check: number = renamed; void check;"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-export-binding-pattern", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, relativePath), content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
