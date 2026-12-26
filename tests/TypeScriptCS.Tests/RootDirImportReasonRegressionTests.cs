using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class RootDirImportReasonRegressionTests
{
    [Fact]
    public void RootDirReportsAllStaticImportReasonsInConfigOrder()
    {
        foreach (var reversed in new[] { false, true })
        {
            var files = reversed
                ? """["src/main2.ts","src/main1.ts"]"""
                : """["src/main1.ts","src/main2.ts"]""";
            var result = Compile(
                $$"""
                {"compilerOptions":{"rootDir":"src","noEmit":true},"files":{{files}}}
                """,
                ("src/main1.ts", "import { x } from \"../shared/dep\";\nexport const a: number = x;\n"),
                ("src/main2.ts", "import { x } from \"../shared/dep\";\nexport const b: number = x;\n"),
                ("shared/dep.ts", "export const x: number = 1;\n"));

            var diagnostic = Assert.Single(result.Diagnostics, static item => item.Code == 6059);
            var file = result.Files.Single(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            Assert.Equal((1, 19), (position.Line + 1, position.Character + 1));
            Assert.Contains(reversed ? "main2.ts" : "main1.ts", diagnostic.FilePath, StringComparison.Ordinal);
            var first = diagnostic.Message.IndexOf("main2.ts", StringComparison.Ordinal);
            var second = diagnostic.Message.LastIndexOf("main1.ts", StringComparison.Ordinal);
            if (reversed)
            {
                Assert.True(first >= 0 && second > first);
            }
            else
            {
                Assert.True(first > second && second >= 0);
            }

            Assert.Contains("The file is in the program because:", diagnostic.Message, StringComparison.Ordinal);
            Assert.Contains("Imported via \"../shared/dep\" from file", diagnostic.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RootDirLocatesImportTypeSpecifier()
    {
        var result = Compile(
            """{"compilerOptions":{"rootDir":"src","noEmit":true,"module":"esnext","moduleResolution":"bundler"},"files":["src/main.ts"]}""",
            ("src/main.ts", "export type T = import(\"../shared/dep\").T;\n"),
            ("shared/dep.ts", "export type T = string;\n"));

        var diagnostic = Assert.Single(result.Diagnostics, static item => item.Code == 6059);
        Assert.EndsWith("main.ts", diagnostic.FilePath, StringComparison.OrdinalIgnoreCase);
        var file = result.Files.Single(candidate => candidate.Source.FilePath == diagnostic.FilePath);
        var position = file.Source.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal((1, 24), (position.Line + 1, position.Character + 1));
        Assert.Contains("shared/dep.ts", diagnostic.Message.Replace('\\', '/'), StringComparison.Ordinal);
    }

    private static CompilationResult Compile(string config, params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-rootdir-import-reasons",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
