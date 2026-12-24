using System.Text;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ModuleGraphDirectiveScanWaveTests
{
    [Fact]
    public void ReferencePathAndLibDirectivesLoadQuotedDependenciesAndMultipleLibraries()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true,
                "lib": ["es5"]
              },
              "files": ["main.ts"]
            }
            """,
            ("dep.ts", "const sharedValue: number = 40;\n"),
            ("nested/single quoted.ts", "const quotedValue: number = 2;\n"),
            ("main.ts", """
                /// <reference path="dep.ts" />
                  /// <reference path = 'nested/single quoted.ts' />
                /// <reference lib="dom" preserve="true" />
                /// <reference lib='webworker.importscripts' />
                /// <reference lib="webworker.importscripts" />
                export declare const elem: HTMLElement;
                export function run(): void {
                    importScripts("https://example.com/worker.js");
                }
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(3, result.Files.Count);
        Assert.Contains(result.Files, file => file.Source.FilePath.EndsWith("dep.ts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Files, file =>
            file.Source.FilePath.EndsWith(Path.Combine("nested", "single quoted.ts"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains("lib.dom.d.ts", result.LoadedLibraryFiles);
        Assert.Single(result.LoadedLibraryFiles, file =>
            string.Equals(file, "lib.webworker.importscripts.d.ts", StringComparison.Ordinal));
    }

    [Fact]
    public void MismatchedQuotesAndInlineReferenceMarkersAreIgnored()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true,
                "lib": ["es5"]
              },
              "files": ["main.ts"]
            }
            """,
            ("dep.ts", "const unusedDep: number = 1;\n"),
            ("main.ts", """
                /// <reference path="missing.ts' />
                /// <reference lib="dom' />
                export const inline = "/// <reference path='missing-inline.ts' />";
                  // An indented, mismatched quote is still not a directive:
                  /// <reference path='dep.ts" />
                export const value: number = 1;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Code == 6053);
        var file = Assert.Single(result.Files);
        Assert.EndsWith("main.ts", file.Source.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lib.dom.d.ts", result.LoadedLibraryFiles);
    }

    [Fact]
    public void FilesWithoutDirectivesCompileWithoutLoadingDirectiveDependencies()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true,
                "lib": ["es5"]
              },
              "files": ["plain.ts", "markers.ts"]
            }
            """,
            ("plain.ts", "export const plain: number = 1;\n"),
            ("markers.ts", """
                // A <reference path="missing.ts" /> marker in an ordinary comment is not a directive.
                export const inline = "/// <reference path='missing.ts' /> /// <reference lib='dom' />";
                export const length: number = inline.length;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(2, result.Files.Count);
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Code == 6053);
        Assert.DoesNotContain("lib.dom.d.ts", result.LoadedLibraryFiles);
    }

    [Fact]
    public void MissingReferencePathReportsUtf8SpanOnGeneratedDiagnosticModule()
    {
        const string missingPath = "missing/文件.ts";
        const string sourceText = """
            // 😀 shifts UTF-16 and UTF-8 offsets apart
            /// <reference path="missing/文件.ts" />
            export const value: number = 1;
            """;
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            ("main.ts", sourceText));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var missingReference = Assert.Single(result.Diagnostics);
        Assert.Equal(6053, missingReference.Code);
        Assert.Equal(DiagnosticSeverity.Error, missingReference.Severity);
        Assert.Equal($"File '{missingPath}' not found.", missingReference.Message);

        var mainPath = Path.GetFullPath(Path.Combine(project.Directory, "main.ts"));
        Assert.Equal(mainPath, missingReference.FilePath, ignoreCase: true);

        var main = Assert.Single(
            result.Files,
            file => string.Equals(file.Source.FilePath, mainPath, StringComparison.OrdinalIgnoreCase));
        var fullText = main.Source.ToString(new TextSpan(0, main.Source.Length));
        var expectedCharacter = fullText.IndexOf(missingPath, StringComparison.Ordinal);
        var expectedByteOffset = Encoding.UTF8.GetByteCount(fullText[..expectedCharacter]);
        Assert.True(expectedByteOffset > expectedCharacter, "The astral comment should separate UTF-16 and UTF-8 offsets.");
        Assert.Equal(expectedByteOffset, missingReference.Span.Start);
        Assert.Equal(Encoding.UTF8.GetByteCount(missingPath), missingReference.Span.Length);
        Assert.Equal(missingPath, main.Source.ToString(missingReference.Span));
        Assert.Contains(result.Files, file =>
            file.Source.FilePath.EndsWith("::reference-directives", StringComparison.Ordinal));
    }

    [Fact]
    public void Utf16EncodedSourceRetainsReferenceDirectiveScanning()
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
              "files": ["main.ts"]
            }
            """,
            ("dep.ts", "const utf16Dependency: number = 7;\n"),
            ("main.ts", ""));

        var mainPath = Path.Combine(project.Directory, "main.ts");
        var utf16Source = "/// <reference path=\"dep.ts\" />\r\nexport const answer: number = 7;\r\n";
        File.WriteAllBytes(mainPath, [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(utf16Source)]);

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(2, result.Files.Count);
        Assert.Contains(result.Files, file => file.Source.FilePath.EndsWith("dep.ts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void JsonModulesCompileAndDoNotLeakDirectiveLikeContent()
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
                "resolveJsonModule": true,
                "lib": ["es5"]
              },
              "files": ["main.ts"]
            }
            """,
            ("data.json", """{"name":"pkg","note":"/// <reference path=\"missing.ts\" />"}"""),
            ("main.ts", """
                import data from "./data.json";
                export const name: string = data.name;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(2, result.Files.Count);
        Assert.Contains(result.Files, file =>
            file.IsJsonFile && file.Source.FilePath.EndsWith("data.json", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Code == 6053);
        Assert.DoesNotContain("lib.dom.d.ts", result.LoadedLibraryFiles);
    }

    private static string FormatDiagnostics(CompilationResult result) =>
        string.Join("\n", result.Diagnostics.Select(static diagnostic =>
            $"TS{diagnostic.Code}: {diagnostic.Message} ({diagnostic.FilePath}:{diagnostic.Span.Start})"));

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
