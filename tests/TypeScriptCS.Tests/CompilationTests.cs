using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class CompilationTests
{
    [Fact]
    public void EmitsByteIdenticalSmokeDeclarationsAndJavaScript()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "declaration": true,
                "rootDir": "src",
                "outDir": "out"
              },
              "include": ["src/**/*.ts"]
            }
            """,
            ("src/index.ts",
                "export interface Item { name: string; count: number; values: readonly number[] }\n" +
                "export const value: Item = { name: 'hello', count: 1, values: [1, 2, 3] };\n" +
                "export function add(a: number, b: number): number { return a + b; }\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        Assert.Equal(
            "export interface Item {\n    name: string;\n    count: number;\n    values: readonly number[];\n}\nexport declare const value: Item;\nexport declare function add(a: number, b: number): number;\n",
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.d.ts")));
        Assert.Equal(
            "export const value = { name: 'hello', count: 1, values: [1, 2, 3] };\nexport function add(a, b) {\n    return a + b;\n}\n",
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.js")));
    }

    [Fact]
    public void ReportsStructuralInitializerMismatch()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"strict":true,"noEmit":true},"files":["src/index.ts"]}""",
            ("src/index.ts", "interface Item { name: string; count: number }\nconst value: Item = { name: 'wrong', count: 'one' };\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.HasErrors);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("not assignable to type 'Item'", diagnostic.Message);
    }

    [Fact]
    public void NoEmitOnErrorSuppressesAllOutput()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"noEmitOnError":true,"outDir":"out"},"files":["src/index.ts"]}""",
            ("src/index.ts", "export const answer: number = 'nope';\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.HasErrors);
        Assert.Empty(result.EmittedFiles);
        Assert.False(Directory.Exists(Path.Combine(project.Directory, "out")));
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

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

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
