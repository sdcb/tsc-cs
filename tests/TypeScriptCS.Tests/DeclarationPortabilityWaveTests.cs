using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DeclarationPortabilityWaveTests
{
    [Fact]
    public void DeclarationEmitReportsUnsafeNodeModulesTypeReferenceAndBlocksDeclaration()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "declaration": true
              },
              "files": ["index.ts", "node_modules/inner/index.d.ts", "node_modules/inner/other.d.ts"]
            }
            """,
            ("index.ts", "import { Thing } from \"inner/other\";\nexport const a = (await import(\"inner\")).x();\n"),
            ("node_modules/inner/index.d.ts", "export { x } from \"./other.js\";\n"),
            ("node_modules/inner/other.d.ts", "export interface Thing {}\nexport const x: () => Thing;\n"),
            ("package.json", "{\"type\":\"module\",\"exports\":\"./index.js\"}\n"),
            ("node_modules/inner/package.json", "{\"type\":\"module\",\"exports\":\"./index.js\"}\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var resolver = new ModuleResolver(loaded.Options);
        var index = Path.Combine(project.Directory, "index.ts");
        Assert.NotNull(resolver.Resolve(index, "inner"));
        Assert.NotNull(resolver.Resolve(Path.Combine(project.Directory, "node_modules", "inner", "index.d.ts"), "./other.js"));

        var result = Compiler.CompileProject(loaded);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == 2307);
        var portability = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == 2883);
        Assert.Equal("The inferred type of 'a' cannot be named without a reference to 'Thing' from './node_modules/inner/other.js'. This is likely not portable. A type annotation is necessary.", portability.Message);
        Assert.False(File.Exists(Path.Combine(project.Directory, "index.d.ts")));
        Assert.True(File.Exists(Path.Combine(project.Directory, "index.js")));
        Assert.True(result.EmitSkipped);
        Assert.Equal(CompilerExitCodes.DiagnosticsSuppressedOutput, CompilerExitCodes.FromResult(result, loaded.Options));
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
                var fullPath = Path.Combine(directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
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
