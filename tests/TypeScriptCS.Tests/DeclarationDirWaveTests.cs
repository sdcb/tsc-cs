using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DeclarationDirWaveTests
{
    [Fact]
    public void RoutesDeclarationsAndDeclarationMapsToDeclarationDir()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "declaration": true,
                "declarationMap": true,
                "rootDir": "src",
                "outDir": "js",
                "declarationDir": "types"
              },
              "include": ["src"]
            }
            """,
            ("src/nested/index.ts", "export const value: number = 1;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded);

        Assert.False(result.HasErrors);
        Assert.Equal(Path.Combine(project.Directory, "types"), loaded.Options.DeclarationDir);
        Assert.True(File.Exists(Path.Combine(project.Directory, "js", "nested", "index.js")));
        var declarationPath = Path.Combine(project.Directory, "types", "nested", "index.d.ts");
        var mapPath = declarationPath + ".map";
        Assert.True(File.Exists(declarationPath));
        Assert.True(File.Exists(mapPath));
        Assert.False(File.Exists(Path.Combine(project.Directory, "js", "nested", "index.d.ts")));

        using var map = JsonDocument.Parse(File.ReadAllBytes(mapPath));
        Assert.Equal("index.d.ts", map.RootElement.GetProperty("file").GetString());
        Assert.Equal("../../src/nested/index.ts", map.RootElement.GetProperty("sources")[0].GetString());
    }

    [Fact]
    public void DeclarationDirRequiresDeclarationOrComposite()
    {
        using var project = TemporaryProject.Create(
            """{ "compilerOptions": { "declarationDir": "types", "noEmit": true }, "files": ["index.ts"] }""",
            ("index.ts", "export const value = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 5069 && diagnostic.Message.Contains("declarationDir"));
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory) => Directory = directory;

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-declaration-dir", Guid.NewGuid().ToString("N"));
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
