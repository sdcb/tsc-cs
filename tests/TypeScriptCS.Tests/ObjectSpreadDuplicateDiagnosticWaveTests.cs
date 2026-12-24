using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ObjectSpreadDuplicateDiagnosticWaveTests
{
    [Fact]
    public void ConsecutiveSpreadsDoNotReportOverwrittenExplicitProperties()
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
                "const defaults = { enabled: false, label: 'default' };\n" +
                "const options: { enabled: boolean; label: string } = { enabled: true, label: 'x' };\n" +
                "const merged = { ...defaults, ...options };\n" +
                "const check: boolean = merged.enabled;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [Fact]
    public void SpreadOverEarlierExplicitPropertyReportsAtThatProperty()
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
                "const source = { value: 1 };\n" +
                "const merged = {\n" +
                "  value: 0,\n" +
                "  ...source\n" +
                "};\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics, static diagnostic => diagnostic.Code == 2783);
        var position = result.Files[0].Source.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal(2, position.Line);
        Assert.Equal(2, position.Character);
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
