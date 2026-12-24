using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV8VerbatimModuleSyntaxImportEqualsTests
{
    private const string VerbatimCommonJsConfig = """
        {
          "compilerOptions": {
            "noErrorTruncation": true,
            "skipDefaultLibCheck": true,
            "target": "esnext",
            "module": "commonjs",
            "moduleResolution": "bundler",
            "verbatimModuleSyntax": true,
            "noEmit": true
          },
          "files": ["a.ts", "b.ts", "c.ts", "d.ts", "e.d.ts", "f.ts", "z.ts"]
        }
        """;

    [Fact]
    public void ReportsVerbatimCommonJsTypeOnlyImportEqualsAndExportEqualsDiagnostics()
    {
        var (diagnostics, exitCode, _) = CompileProject(
            VerbatimCommonJsConfig,
            ("a.ts", """
                interface I {}
                export = I;
                """),
            ("b.ts", """
                import I = require("./a");
                """),
            ("c.ts", """
                interface I {}
                namespace I {
                    export const x = 1;
                }
                export = I;
                """),
            ("d.ts", """
                import I = require("./c");
                import type J = require("./c");
                export = J;
                """),
            ("e.d.ts", """
                interface I {}
                export = I;
                """),
            ("f.ts", """
                import type I = require("./e");
                const I = {};
                export = I;
                """),
            ("z.ts", """
                // test harness is weird if the last file includs a require >:(
                """));

        Assert.Equal(2, exitCode);
        Assert.Equal(
            Normalize("""
                a.ts(2,10): error TS1282: An 'export =' declaration must reference a value when 'verbatimModuleSyntax' is enabled, but 'I' only refers to a type.
                b.ts(1,1): error TS1484: 'I' is a type and must be imported using a type-only import when 'verbatimModuleSyntax' is enabled.
                d.ts(3,10): error TS1283: An 'export =' declaration must reference a real value when 'verbatimModuleSyntax' is enabled, but 'J' resolves to a type-only declaration.
                """),
            FormatDiagnostics(diagnostics));
    }

    [Fact]
    public void KeepsLegalVerbatimCommonJsExportEqualsControlsClean()
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "commonjs",
                "moduleResolution": "bundler",
                "verbatimModuleSyntax": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["merged.ts", "ambient.d.ts", "consumer.ts", "shadow.ts"]
            }
            """;

        var (diagnostics, exitCode, _) = CompileProject(
            config,
            ("merged.ts", """
                interface I {}
                namespace I {
                    export const x = 1;
                }
                export = I;
                """),
            ("ambient.d.ts", """
                interface I {}
                export = I;
                """),
            ("consumer.ts", """
                import Merged = require("./merged");
                """),
            ("shadow.ts", """
                import type Ambient = require("./ambient");
                const Ambient = {};
                export = Ambient;
                """));

        Assert.Equal(0, exitCode);
        Assert.Empty(diagnostics);
    }

    private static string Normalize(string value) => value.Replace("\r\n", "\n").Trim();

    private static string FormatDiagnostics(IReadOnlyList<CompiledDiagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(static diagnostic =>
            $"{diagnostic.File}({diagnostic.Line},{diagnostic.Column}): error TS{diagnostic.Code}: {diagnostic.Message}"));

    private static (CompiledDiagnostic[] Diagnostics, int ExitCode, string[] Files) CompileProject(
        string config,
        params (string Path, string Content)[] files)
    {
        using var project = TemporaryProject.Create(config, files);
        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);
        var diagnostics = result.Diagnostics
            .Select(diagnostic =>
            {
                var source = result.Files
                    .FirstOrDefault(file => string.Equals(
                        file.Source.FilePath,
                        diagnostic.FilePath,
                        StringComparison.OrdinalIgnoreCase))?.Source
                    ?? SourceText.FromFile(diagnostic.FilePath);
                var position = source.GetLinePosition(diagnostic.Span.Start);
                var file = Path.GetRelativePath(project.Directory, diagnostic.FilePath).Replace('\\', '/');
                return new CompiledDiagnostic(
                    file,
                    position.Line + 1,
                    position.Character + 1,
                    diagnostic.Severity,
                    diagnostic.Code,
                    diagnostic.Message);
            })
            .OrderBy(static diagnostic => diagnostic.File, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Line)
            .ThenBy(static diagnostic => diagnostic.Column)
            .ThenBy(static diagnostic => diagnostic.Severity)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ThenBy(static diagnostic => diagnostic.Message, StringComparer.Ordinal)
            .ToArray();
        var relativeFiles = result.Files
            .Select(file => Path.GetRelativePath(project.Directory, file.Source.FilePath).Replace('\\', '/'))
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();
        return (diagnostics, CompilerExitCodes.FromResult(result, loaded.Options), relativeFiles);
    }

    private sealed record CompiledDiagnostic(
        string File,
        int Line,
        int Column,
        DiagnosticSeverity Severity,
        int Code,
        string Message);

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "typescriptcs-heldout-v8-verbatim-cjs",
                Guid.NewGuid().ToString("N"));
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

