using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TsIgnoreWaveTests
{
    [Fact]
    public void TsIgnoreSuppressesOnlyTheFollowingLine()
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
                "skipLibCheck": true,
                "types": []
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts",
                "// @ts-ignore: intentional missing global\n" +
                "const first = missingGlobal;\n" +
                "const second = missingGlobal;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2304, diagnostic.Code);
        Assert.Equal(2, result.Files[0].Source.GetLinePosition(diagnostic.Span.Start).Line);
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
