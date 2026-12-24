using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SkipLibCheckWaveTests
{
    [Fact]
    public void SkipLibCheckSuppressesDeclarationResolutionAndTypeErrors()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "strict": true,
                "skipLibCheck": true,
                "noEmit": true,
                "types": []
              },
              "files": ["src/index.ts", "src/badlib.d.ts"]
            }
            """,
            ("src/badlib.d.ts",
                "import { Missing } from './missing';\n" +
                "export interface Bad { value: Missing; }\n" +
                "export declare const bad: number;\n"),
            ("src/index.ts", "import { Bad } from './badlib';\nconst value: Bad | null = null;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void WithoutSkipLibCheckDeclarationErrorsRemainVisible()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "strict": true,
                "skipLibCheck": false,
                "noEmit": true,
                "types": []
              },
              "files": ["src/index.ts", "src/badlib.d.ts"]
            }
            """,
            ("src/badlib.d.ts",
                "import { Missing } from './missing';\n" +
                "export interface Bad { value: Missing; }\n" +
                "export declare const bad: number;\n"),
            ("src/index.ts", "import { Bad } from './badlib';\nconst value: Bad | null = null;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2307);
    }

    [Fact]
    public void SelfReferentialExportAssignmentNamespaceDoesNotOverflow()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "strict": true,
                "skipLibCheck": true,
                "noEmit": true,
                "types": []
              },
              "files": ["src/index.ts", "src/loop.d.ts"]
            }
            """,
            ("src/loop.d.ts",
                "declare module 'loop' {\n" +
                "  namespace loop {\n" +
                "    const strict: Omit<typeof loop, 'value'> & { strict: typeof strict };\n" +
                "    const value: number;\n" +
                "  }\n" +
                "  export = loop;\n" +
                "}\n"),
            ("src/index.ts", "export const ok = true;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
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
