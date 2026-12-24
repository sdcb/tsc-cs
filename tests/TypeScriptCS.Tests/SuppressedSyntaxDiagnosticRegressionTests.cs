using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SuppressedSyntaxDiagnosticRegressionTests
{
    [Fact]
    public void SuppressedSyntaxDiagnosticDoesNotDisableSemanticEsmExportElision()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2021",
                "module": "NodeNext",
                "moduleResolution": "NodeNext",
                "strict": true,
                "skipLibCheck": true,
                "types": [],
                "rootDir": ".",
                "outDir": "out"
              },
              "files": ["expected.ts", "types.ts", "index.ts"]
            }
            """,
            ("package.json", """
            { "type": "module" }
            """),
            ("expected.ts", """
            abstract class Example {
              // @ts-expect-error 'accessor' modifier cannot be used with 'declare' modifier.
              declare accessor value: number;
            }
            """),
            ("types.ts", """
            export type {Child};
            class Child { value = 1; }
            """),
            ("index.ts", """
            export {Child} from './types.js';
            export const value = 1;
            """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
        Assert.Equal("export const value = 1;\n", Emit(project, "index"));
    }

    [Fact]
    public void SuppressedSyntaxDiagnosticStillAllowsOtherModulesToBeChecked()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2021",
                "module": "NodeNext",
                "moduleResolution": "NodeNext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true,
                "types": []
              },
              "files": ["expected.ts", "bad.ts"]
            }
            """,
            ("package.json", """
            { "type": "module" }
            """),
            ("expected.ts", """
            abstract class Example {
              // @ts-expect-error 'accessor' modifier cannot be used with 'declare' modifier.
              declare accessor value: number;
            }
            """),
            ("bad.ts", "const wrong: number = 'bad';\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.EndsWith("bad.ts", diagnostic.FilePath, StringComparison.OrdinalIgnoreCase);
    }

    private static string Emit(TemporaryProject project, string fileName) =>
        File.ReadAllText(Path.Combine(project.Directory, "out", fileName + ".js"));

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
