using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class GlobalNamespaceAugmentationWaveTests
{
    [Fact]
    public void DeclareGlobalNamespacesExposeTypesAndValuesAcrossModules()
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
                "skipLibCheck": false,
                "types": []
              },
              "files": ["src/index.ts", "src/augment.d.ts"]
            }
            """,
            ("src/augment.d.ts",
                "export {};\n" +
                "declare global {\n" +
                "  namespace JSX {\n" +
                "    interface Element { readonly tag: string; }\n" +
                "    interface IntrinsicElements { div: { id?: string }; }\n" +
                "  }\n" +
                "  namespace Reflect {\n" +
                "    function getMetadata(key: string): unknown;\n" +
                "  }\n" +
                "}\n"),
            ("src/index.ts",
                "const element: JSX.Element | null = null;\n" +
                "const metadata: unknown = Reflect.getMetadata('key');\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [Fact]
    public void JsxCheckerUsesGloballyAugmentedIntrinsicElements()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "jsx": "preserve",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": false,
                "types": []
              },
              "files": ["src/index.tsx", "src/augment.d.ts"]
            }
            """,
            ("src/augment.d.ts",
                "export {};\n" +
                "declare global {\n" +
                "  namespace JSX {\n" +
                "    interface Element { readonly tag: string; }\n" +
                "    interface IntrinsicElements { div: { id?: string }; }\n" +
                "  }\n" +
                "}\n"),
            ("src/index.tsx", "const view = <div id={42} />;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2322);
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
