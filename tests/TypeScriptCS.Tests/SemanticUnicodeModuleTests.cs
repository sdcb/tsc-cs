using System.Text;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SemanticUnicodeModuleTests
{
    [Fact]
    public void MissingModuleDiagnosticSpanUsesUtf8ByteOffsetsAndUtf16Columns()
    {
        const string rawSpecifier = "\"./模块缺失\"";
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts", $"import /* 😀 */ {{ missing }} from {rawSpecifier};\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2307, diagnostic.Code);
        Assert.Contains("./模块缺失", diagnostic.Message);
        var source = Assert.Single(result.Files).Source;
        var fullText = source.ToString(new TextSpan(0, source.Length));
        var expectedCharacter = fullText.IndexOf(rawSpecifier, StringComparison.Ordinal);
        var expectedByteOffset = Encoding.UTF8.GetByteCount(fullText[..expectedCharacter]);
        Assert.Equal(expectedByteOffset, diagnostic.Span.Start);
        Assert.Equal(Encoding.UTF8.GetByteCount(rawSpecifier), diagnostic.Span.Length);
        Assert.Equal(new LinePosition(0, expectedCharacter), source.GetLinePosition(diagnostic.Span.Start));
    }

    [Fact]
    public void MissingExportDiagnosticKeepsMemberSpanOnUnicodeSpecifierLine()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/模块.ts", "export const present: number = 1;\n"),
            ("src/index.ts", "import /* 😀 */ { missing } from \"./模块\";\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2305, diagnostic.Code);
        var source = Assert.Single(result.Files, file => file.Source.FilePath.EndsWith("index.ts", StringComparison.OrdinalIgnoreCase)).Source;
        var fullText = source.ToString(new TextSpan(0, source.Length));
        var expectedCharacter = fullText.IndexOf("missing", StringComparison.Ordinal);
        var expectedByteOffset = Encoding.UTF8.GetByteCount(fullText[..expectedCharacter]);
        Assert.Equal(expectedByteOffset, diagnostic.Span.Start);
        Assert.Equal(Encoding.UTF8.GetByteCount("missing"), diagnostic.Span.Length);
        Assert.Equal(new LinePosition(0, expectedCharacter), source.GetLinePosition(diagnostic.Span.Start));
    }

    [Fact]
    public void ResolvesAndEmitsUnicodeModuleFileNames()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "rootDir": "src",
                "outDir": "out"
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/模块.ts", "export const value: number = 1;\n"),
            ("src/index.ts", "import /* 😀 */ { value } from \"./模块\";\nexport const answer: number = value;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, string.Join("\n", result.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        Assert.Equal(2, result.Files.Count);
        Assert.Equal(2, result.EmittedFiles.Count);
        Assert.Contains(result.EmittedFiles, path => path.EndsWith(Path.Combine("out", "模块.js"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains("value", File.ReadAllText(Path.Combine(project.Directory, "out", "模块.js")));
    }

    [Fact]
    public void CheckerDiagnosticAfterAstralCharacterReportsUtf16Column()
    {
        const string line = "const icon = \"😀\"; export const bad: number = \"x\";\n";
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts", line));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        var expectedCharacter = line.IndexOf("\"x\"", StringComparison.Ordinal);
        Assert.Equal(Encoding.UTF8.GetByteCount(line[..expectedCharacter]), diagnostic.Span.Start);
        Assert.Equal(new LinePosition(0, expectedCharacter), Assert.Single(result.Files).Source.GetLinePosition(diagnostic.Span.Start));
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
