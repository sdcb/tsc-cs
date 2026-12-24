using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DefaultTypeExportWaveTests
{
    [Fact]
    public void DefaultTypeAliasExportsAndReexportsRemainUsableAsTypes()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "nodenext",
                "moduleResolution": "nodenext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true,
                "types": []
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/token.ts",
                "type Token<T> = string | { new (...args: any[]): T };\n" +
                "export default Token;\n"),
            ("src/index.ts",
                "import Token from './token';\n" +
                "import type { Reexported } from './reexport';\n" +
                "declare const value: Token<number>;\n" +
                "const copy: Reexported<number> = value;\n"),
            ("src/reexport.ts", "export { default as Reexported } from './token';\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [Fact]
    public void DefaultTypeAliasStillCannotBeUsedAsAValue()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "esnext",
                "moduleResolution": "bundler",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true,
                "types": []
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/token.ts",
                "export type Token = string;\n" +
                "export default Token;\n"),
            ("src/index.ts",
                "import Token from './token';\n" +
                "const value = Token;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.HasErrors);
    }

    [Fact]
    public void CommonJsDoesNotEmitTypeOnlyDefaultExportAssignment()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2018",
                "module": "commonjs",
                "moduleResolution": "bundler",
                "strict": true,
                "rootDir": "src",
                "outDir": "out",
                "skipLibCheck": true,
                "types": []
              },
              "include": ["src/**/*.ts"]
            }
            """,
            ("src/type-only.ts",
                "type Token = string | number;\n" +
                "export default Token;\n"),
            ("src/value.ts",
                "function answer(): number { return 42; }\n" +
                "export default answer;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        Assert.DoesNotContain(
            "exports.default",
            File.ReadAllText(Path.Combine(project.Directory, "out", "type-only.js")));
        Assert.Contains(
            "exports.default = answer",
            File.ReadAllText(Path.Combine(project.Directory, "out", "value.js")));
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
