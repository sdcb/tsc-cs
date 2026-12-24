using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV8NodeNextRootedFixturesTests
{
    [Theory]
    [InlineData("node16", 2823)]
    [InlineData("node18", 2856)]
    [InlineData("node20", 2856)]
    [InlineData("nodenext", 2856)]
    public void ImportAttributesResolutionModeDiagnosticsMatchOracle(string moduleKind, int attributeCode)
    {
        var config = $$"""
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "{{moduleKind}}",
                "declaration": true,
                "noEmit": true,
                "noErrorTruncation": true,
                "skipDefaultLibCheck": true,
                "outDir": "out"
              },
              "files": ["index.ts"]
            }
            """;
        var attributeMessage = attributeCode == 2823
            ? "Import attributes are only supported when the '--module' option is set to 'esnext', 'node18', 'node20', 'nodenext', or 'preserve'."
            : "Import attributes are not allowed on statements that compile to CommonJS 'require' calls.";

        var (diagnostics, exitCode, _) = CompileProject(
            config,
            ("node_modules/pkg/package.json", """
                {
                    "name": "pkg",
                    "version": "0.0.1",
                    "exports": {
                        "import": "./import.js",
                        "require": "./require.js"
                    }
                }
                """),
            ("node_modules/pkg/import.d.ts", "export interface ImportInterface {}\n"),
            ("node_modules/pkg/require.d.ts", "export interface RequireInterface {}\n"),
            ("index.ts", """
                // incorrect mode
                import type { RequireInterface } from "pkg" with { "resolution-mode": "foobar" };
                // not type-only
                import { ImportInterface } from "pkg" with { "resolution-mode": "import" };
                // not exclusively type-only
                import {type RequireInterface as Req, RequireInterface as Req2} from "pkg" with { "resolution-mode": "require" };

                export interface LocalInterface extends RequireInterface, ImportInterface {}
                """));

        Assert.Equal(2, exitCode);
        Assert.Equal(
            Normalize($$"""
                index.ts(2,45): error TS{{attributeCode}}: {{attributeMessage}}
                index.ts(2,71): error TS1453: `resolution-mode` should be either `require` or `import`.
                index.ts(4,10): error TS2305: Module '"pkg"' has no exported member 'ImportInterface'.
                index.ts(4,39): error TS{{attributeCode}}: {{attributeMessage}}
                index.ts(6,76): error TS{{attributeCode}}: {{attributeMessage}}
                """),
            FormatDiagnostics(diagnostics));
    }

    [Fact]
    public void ValidTypeOnlyResolutionModeAttributeIsAccepted()
    {
        var config = CreateConfig("node18", """["index.ts"]""");
        var (diagnostics, exitCode, files) = CompileProject(
            config,
            ("package.json", """
                {
                    "name": "app",
                    "private": true,
                    "type": "module"
                }
                """),
            ("node_modules/pkg/package.json", """
                {
                    "name": "pkg",
                    "version": "0.0.1",
                    "exports": {
                        "import": "./import.js",
                        "require": "./require.js"
                    }
                }
                """),
            ("node_modules/pkg/import.d.ts", "export interface ImportInterface { value: number; }\n"),
            ("node_modules/pkg/require.d.ts", "export interface RequireInterface { other: string; }\n"),
            ("index.ts", """
                import type { ImportInterface } from "pkg" with { "resolution-mode": "import" };
                export interface LocalInterface extends ImportInterface {}
                """));

        Assert.Empty(diagnostics);
        Assert.Equal(0, exitCode);
        Assert.Contains("node_modules/pkg/import.d.ts", files);
        Assert.DoesNotContain("node_modules/pkg/require.d.ts", files);
    }

    [Theory]
    [InlineData("node16")]
    [InlineData("node18")]
    [InlineData("node20")]
    [InlineData("nodenext")]
    public void TripleSlashReferenceResolvesPackageUsingContainingFileMode(string moduleKind)
    {
        var config = CreateConfig(moduleKind, """["index.ts"]""");
        var (diagnostics, exitCode, files) = CompileProject(
            config,
            ("node_modules/pkg/package.json", """
                {
                    "name": "pkg",
                    "version": "0.0.1",
                    "exports": {
                        "import": "./import.js",
                        "require": "./require.js"
                    }
                }
                """),
            ("node_modules/pkg/import.d.ts", """
                export {};
                declare global {
                    interface ImportInterface {}
                    function getInterI(): ImportInterface;
                }
                """),
            ("node_modules/pkg/require.d.ts", """
                export {};
                declare global {
                    interface RequireInterface {}
                    function getInterR(): RequireInterface;
                }
                """),
            ("uses.ts", """
                /// <reference types="pkg" preserve="true" />
                export default getInterR();
                """),
            ("index.ts", """
                import obj from "./uses.js";
                export default (obj as typeof obj);
                """));

        Assert.Empty(diagnostics);
        Assert.Equal(0, exitCode);
        Assert.Contains("uses.ts", files);
        Assert.Contains("node_modules/pkg/require.d.ts", files);
        Assert.DoesNotContain("node_modules/pkg/import.d.ts", files);
    }

    [Theory]
    [InlineData("node16")]
    [InlineData("node18")]
    [InlineData("node20")]
    [InlineData("nodenext")]
    public void TripleSlashReferenceResolutionUsesNestedPackageJsonModes(string moduleKind)
    {
        var config = CreateConfig(moduleKind, """["index.ts"]""");
        var (diagnostics, exitCode, files) = CompileProject(
            config,
            ("package.json", """
                {
                    "private": true,
                    "type": "module"
                }
                """),
            ("sub1/package.json", """
                {
                    "private": true,
                    "type": "module"
                }
                """),
            ("sub2/package.json", """
                {
                    "private": true,
                    "type": "commonjs"
                }
                """),
            ("node_modules/pkg/package.json", """
                {
                    "name": "pkg",
                    "version": "0.0.1",
                    "exports": {
                        "import": "./import.js",
                        "require": "./require.js"
                    }
                }
                """),
            ("node_modules/pkg/import.d.ts", """
                export {};
                declare global {
                    interface ImportInterface { _i: any; }
                    function getInterI(): ImportInterface;
                }
                """),
            ("node_modules/pkg/require.d.ts", """
                export {};
                declare global {
                    interface RequireInterface { _r: any; }
                    function getInterR(): RequireInterface;
                }
                """),
            ("sub1/uses.ts", """
                /// <reference types="pkg" preserve="true" />
                export default getInterI();
                """),
            ("sub2/uses.ts", """
                /// <reference types="pkg" preserve="true" />
                export default getInterR();
                """),
            ("index.ts", """
                // only an esm file can `import` both kinds of files
                import obj1 from "./sub1/uses.js"
                import obj2 from "./sub2/uses.js"
                export default [obj1, obj2.default] as const;
                """));

        Assert.Empty(diagnostics);
        Assert.Equal(0, exitCode);
        Assert.Contains("sub1/uses.ts", files);
        Assert.Contains("sub2/uses.ts", files);
        Assert.Contains("node_modules/pkg/import.d.ts", files);
        Assert.Contains("node_modules/pkg/require.d.ts", files);
    }

    [Theory]
    [InlineData(null, "import", "MODULE", "node_modules/@types/foo/index.d.mts", "node_modules/@types/foo/index.d.cts")]
    [InlineData("module", "require", "SCRIPT", "node_modules/@types/foo/index.d.cts", "node_modules/@types/foo/index.d.mts")]
    public void TripleSlashResolutionModeOverrideSelectsMatchingCondition(
        string? packageType,
        string resolutionMode,
        string globalName,
        string expectedFile,
        string unexpectedFile)
    {
        var config = CreateConfig("nodenext", """["usage.ts"]""");
        var files = new List<(string Path, string Content)>
        {
            ("node_modules/@types/foo/package.json", """
                {
                    "name": "@types/foo",
                    "version": "1.0.0",
                    "exports": {
                        ".": {
                            "import": "./index.d.mts",
                            "require": "./index.d.cts"
                        }
                    }
                }
                """),
            ("node_modules/@types/foo/index.d.mts", """
                export {};
                declare global {
                    const MODULE: any;
                }
                """),
            ("node_modules/@types/foo/index.d.cts", """
                export {};
                declare global {
                    const SCRIPT: any;
                }
                """),
            ("usage.ts", $"""
                /// <reference types="foo" resolution-mode="{resolutionMode}" />
                {globalName};
                """),
        };
        if (packageType is not null)
        {
            files.Add(("package.json", $$"""
                {
                    "private": true,
                    "type": "{{packageType}}"
                }
                """));
        }

        var (diagnostics, exitCode, compiledFiles) = CompileProject(config, files.ToArray());

        Assert.Empty(diagnostics);
        Assert.Equal(0, exitCode);
        Assert.Contains(expectedFile, compiledFiles);
        Assert.DoesNotContain(unexpectedFile, compiledFiles);
    }

    [Fact]
    public void TripleSlashMissingTypeReportsOracleDiagnosticAndKeepsChecking()
    {
        var config = CreateConfig("nodenext", """["usage.ts"]""");
        var (diagnostics, exitCode, _) = CompileProject(
            config,
            ("node_modules/pkg/package.json", """
                {
                    "name": "pkg",
                    "version": "0.0.1",
                    "types": "index.d.ts",
                    "exports": "some-other-thing.js"
                }
                """),
            ("node_modules/pkg/index.d.ts", "interface GlobalThing { a: number }\n"),
            ("usage.ts", """
                /// <reference types="pkg" />
                const a: GlobalThing = { a: 0 };
                """));

        Assert.Equal(2, exitCode);
        Assert.Equal(
            Normalize("""
                usage.ts(1,23): error TS2688: Cannot find type definition file for 'pkg'.
                usage.ts(2,10): error TS2304: Cannot find name 'GlobalThing'.
                """),
            FormatDiagnostics(diagnostics));
    }

    [Fact]
    public void TripleSlashInvalidResolutionModeReports1453AndUsesDefaultMode()
    {
        var config = CreateConfig("nodenext", """["usage.ts"]""");
        var (diagnostics, exitCode, _) = CompileProject(
            config,
            ("node_modules/pkg/package.json", """
                {
                    "name": "pkg",
                    "version": "0.0.1",
                    "types": "index.d.ts"
                }
                """),
            ("node_modules/pkg/index.d.ts", "interface GlobalThing { a: number }\n"),
            ("usage.ts", """
                /// <reference types="pkg" resolution-mode="foobar" />
                const a: GlobalThing = { a: 0 };
                """));

        Assert.Equal(2, exitCode);
        Assert.Equal(
            Normalize("usage.ts(1,45): error TS1453: `resolution-mode` should be either `require` or `import`."),
            FormatDiagnostics(diagnostics));
    }

    [Fact]
    public void TripleSlashTypesMarkerOutsideLeadingCommentsIsIgnored()
    {
        var config = CreateConfig("nodenext", """["usage.ts"]""");
        var (diagnostics, exitCode, files) = CompileProject(
            config,
            ("node_modules/pkg/package.json", """
                {
                    "name": "pkg",
                    "version": "0.0.1",
                    "types": "index.d.ts"
                }
                """),
            ("node_modules/pkg/index.d.ts", "interface GlobalThing { a: number }\n"),
            ("usage.ts", """
                export const marker = "/// <reference types=\"pkg\" />";
                const a: GlobalThing = { a: 0 };
                """));

        Assert.Equal(2, exitCode);
        Assert.Equal(
            Normalize("usage.ts(2,10): error TS2304: Cannot find name 'GlobalThing'."),
            FormatDiagnostics(diagnostics));
        Assert.DoesNotContain("node_modules/pkg/index.d.ts", files);
    }

    [Fact]
    public void EsmDeclarationWithoutDefaultReports1192InsteadOfSuggestion()
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "preserve",
                "moduleResolution": "bundler",
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """;
        var (diagnostics, exitCode, _) = CompileProject(
            config,
            ("node_modules/mdast-util-to-string/package.json", "{\"type\":\"module\"}"),
            ("node_modules/mdast-util-to-string/index.d.ts", "export function toString(): string;\n"),
            ("index.ts", "import mdast from 'mdast-util-to-string';\nmdast;\n"));

        Assert.Equal(2, exitCode);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("index.ts", 1, 8, 1192), (diagnostic.File, diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("has no default export.", diagnostic.Message, StringComparison.Ordinal);
    }

    private static string CreateConfig(string moduleKind, string filesJson) => $$"""
        {
          "compilerOptions": {
            "target": "es2022",
            "module": "{{moduleKind}}",
            "declaration": true,
            "noEmit": true,
            "noErrorTruncation": true,
            "skipDefaultLibCheck": true
          },
          "files": {{filesJson}}
        }
        """;

    private static string Normalize(string value) => value.Replace("\r\n", "\n").Trim();

    private static string FormatDiagnostics(IReadOnlyList<CompiledDiagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(static diagnostic =>
        {
            var category = diagnostic.Severity switch
            {
                DiagnosticSeverity.Error => "error",
                DiagnosticSeverity.Warning => "warning",
                _ => "message",
            };
            return $"{diagnostic.File}({diagnostic.Line},{diagnostic.Column}): {category} TS{diagnostic.Code}: {diagnostic.Message}";
        }));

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
                "typescriptcs-heldout-v8-nodenext-rooted",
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

