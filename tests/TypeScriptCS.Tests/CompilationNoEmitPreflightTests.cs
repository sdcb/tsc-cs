using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class CompilationNoEmitPreflightTests
{
    [Fact]
    public void NoEmitOnErrorCollisionSuppressesAllOutputsAndLaterDeclarationDiagnostics()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"rootDir":".","outDir":"out","target":"es2015","module":"commonjs","declaration":true,"noEmitOnError":true,"skipDefaultLibCheck":true},"files":["a.ts","a.tsx","r/entry.ts","r/node_modules/foo/index.d.ts","r/node_modules/foo/node_modules/nested/index.d.ts"]}""",
            ("a.ts", "export const a = 1;\n"),
            ("a.tsx", "export const b = 2;\n"),
            ("r/entry.ts", "import { getSpecial } from \"foo\";\nexport const special = getSpecial();\n"),
            ("r/node_modules/foo/index.d.ts", "import { MySpecialType } from \"nested\";\nexport function getSpecial(): MySpecialType;\n"),
            ("r/node_modules/foo/node_modules/nested/index.d.ts", "export interface MySpecialType { val: string; }\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.EmitSkipped);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 5056);
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Code == 2883);
        Assert.Empty(result.EmittedFiles);
        Assert.False(Directory.Exists(Path.Combine(project.Directory, "out")));
    }

    [Fact]
    public void NoEmitOnErrorOwnershipOverwriteSuppressesUnblockedOutputs()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"declaration":true,"target":"esnext","module":"esnext","moduleResolution":"bundler","noEmitOnError":true},"files":["a.ts","a.d.ts","b.ts"]}""",
            ("a.ts", "export const x = 1;\n"),
            ("a.d.ts", "export declare const y: number;\n"),
            ("b.ts", "export const z = 2;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.EmitSkipped);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 5055);
        Assert.Empty(result.EmittedFiles);
        Assert.False(File.Exists(Path.Combine(project.Directory, "a.js")));
        Assert.False(File.Exists(Path.Combine(project.Directory, "b.js")));
        Assert.False(File.Exists(Path.Combine(project.Directory, "b.d.ts")));
        Assert.Equal("export declare const y: number;\n", File.ReadAllText(Path.Combine(project.Directory, "a.d.ts")));
    }

    [Fact]
    public void NoEmitOnErrorDeclarationDiagnosticSuppressesEntryAndUnrelatedFiles()
    {
        using var project = CreateTs2883Project(noEmitOnError: true, withUnrelatedFile: true);

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.EmitSkipped);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2883);
        Assert.Empty(result.EmittedFiles);
        Assert.False(File.Exists(Path.Combine(project.Directory, "r", "entry.js")));
        Assert.False(File.Exists(Path.Combine(project.Directory, "r", "entry.d.ts")));
        Assert.False(File.Exists(Path.Combine(project.Directory, "ok.js")));
        Assert.False(File.Exists(Path.Combine(project.Directory, "ok.d.ts")));
    }

    [Fact]
    public void NoEmitOnErrorFalseStillWritesJavaScriptAndSkipsFailedDeclaration()
    {
        using var project = CreateTs2883Project(noEmitOnError: false, withUnrelatedFile: false);

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.EmitSkipped);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2883);
        Assert.Contains(
            result.EmittedFiles,
            static path => path.EndsWith(Path.Combine("r", "entry.js"), StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(Path.Combine(project.Directory, "r", "entry.js")));
        Assert.False(File.Exists(Path.Combine(project.Directory, "r", "entry.d.ts")));
        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.special = void 0;\n" +
            "const foo_1 = require(\"foo\");\n" +
            "exports.special = (0, foo_1.getSpecial)();\n",
            File.ReadAllText(Path.Combine(project.Directory, "r", "entry.js")));
    }

    [Fact]
    public void NoEmitOnErrorFalseStillWritesUnblockedFilesForOutputCollision()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"rootDir":".","outDir":"out","target":"esnext","module":"esnext","moduleResolution":"bundler","noEmitOnError":false},"files":["a.ts","a.tsx","c.ts"]}""",
            ("a.ts", "export const a = 1;\n"),
            ("a.tsx", "export const b = 2;\n"),
            ("c.ts", "export const c = 3;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.EmitSkipped);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 5056);
        Assert.False(File.Exists(Path.Combine(project.Directory, "out", "a.js")));
        Assert.Equal("export const c = 3;\n", File.ReadAllText(Path.Combine(project.Directory, "out", "c.js")));
    }

    [Fact]
    public void NoEmitOnErrorCleanParallelDeclarationProjectWritesAllArtifacts()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"target":"es2015","module":"commonjs","declaration":true,"noEmitOnError":true,"skipDefaultLibCheck":true,"rootDir":"src","outDir":"out"},"files":["src/a.ts","src/b.ts","src/c.ts","src/d.ts","src/e.ts","src/f.ts"]}""",
            ("src/a.ts", "export const a = 1;\n"),
            ("src/b.ts", "export const b = 2;\n"),
            ("src/c.ts", "export const c = 1;\n"),
            ("src/d.ts", "export const d = 2;\n"),
            ("src/e.ts", "export const e = 1;\n"),
            ("src/f.ts", "export const f = 2;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        Assert.False(result.EmitSkipped);
        Assert.Equal(12, result.EmittedFiles.Count);
        foreach (var name in new[] { "a", "b", "c", "d", "e", "f" })
        {
            Assert.True(File.Exists(Path.Combine(project.Directory, "out", name + ".js")));
            Assert.True(File.Exists(Path.Combine(project.Directory, "out", name + ".d.ts")));
        }

        Assert.Equal("export declare const a = 1;\n", File.ReadAllText(Path.Combine(project.Directory, "out", "a.d.ts")));
    }

    private static TemporaryProject CreateTs2883Project(bool noEmitOnError, bool withUnrelatedFile)
    {
        var gate = noEmitOnError ? "true" : "false";
        var files = withUnrelatedFile
            ? """["r/entry.ts","r/node_modules/foo/index.d.ts","r/node_modules/foo/node_modules/nested/index.d.ts","ok.ts"]"""
            : """["r/entry.ts","r/node_modules/foo/index.d.ts","r/node_modules/foo/node_modules/nested/index.d.ts"]""";
        var extras = withUnrelatedFile
            ? new[] { ("ok.ts", "export const ok = 1;\n") }
            : Array.Empty<(string, string)>();
        var allFiles = new (string Path, string Content)[]
        {
            ("r/entry.ts", "import { getSpecial } from \"foo\";\nexport const special = getSpecial();\n"),
            ("r/node_modules/foo/index.d.ts", "import { MySpecialType } from \"nested\";\nexport function getSpecial(): MySpecialType;\n"),
            ("r/node_modules/foo/node_modules/nested/index.d.ts", "export interface MySpecialType { val: string; }\n"),
        }.Concat(extras).ToArray();
        return TemporaryProject.Create(
            $$"""{"compilerOptions":{"target":"es2015","module":"commonjs","declaration":true,"noEmitOnError":{{gate}},"skipDefaultLibCheck":true},"files":{{files}}}""",
            allFiles);
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(
            string config,
            params (string Path, string Content)[] files)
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
