using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ExportEqualsNamespaceTypeWaveTests
{
    [Fact]
    public void NamedTypeImportsSeeTypeFacesOfExportEqualsNamespaceMembers()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2018",
                "module": "esnext",
                "moduleResolution": "bundler",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true,
                "esModuleInterop": true,
                "types": []
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/reactlike.d.ts",
                "export = React;\n" +
                "export as namespace React;\n" +
                "declare namespace React {\n" +
                "  interface Component<P = {}, S = {}> { props: P; state: S; }\n" +
                "  class Component<P, S> { constructor(props: P); props: P; state: S; }\n" +
                "  function createElement(): Component<{}, {}>;\n" +
                "}\n"),
            ("src/index.ts",
                "import { Component, createElement } from './reactlike';\n" +
                "declare const declared: Component<{}, {}>;\n" +
                "const created: Component<{}, {}> = createElement();\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic => diagnostic.Message)));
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
