using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ProjectConfigValidationTests
{
    [Fact]
    public void ReportsUnknownWrongKindAndInvalidEnumCompilerOptions()
    {
        using var unknown = TemporaryProject.Create(
            """{"compilerOptions":{"bogusOption":true},"files":["index.ts"]}""",
            ("index.ts", "const x = 1;\n"));
        var unknownProject = ProjectLoader.Load(unknown.Directory);
        var unknownDiagnostic = Assert.Single(unknownProject.ConfigDiagnostics);
        Assert.Equal(5023, unknownDiagnostic.Code);
        Assert.Equal("Unknown compiler option 'bogusOption'.", unknownDiagnostic.Message);

        using var suggestion = TemporaryProject.Create(
            """{"compilerOptions":{"strictNullCheck":true},"files":["index.ts"]}""",
            ("index.ts", "const x = 1;\n"));
        var suggestionProject = ProjectLoader.Load(suggestion.Directory);
        var suggestionDiagnostic = Assert.Single(suggestionProject.ConfigDiagnostics);
        Assert.Equal(5025, suggestionDiagnostic.Code);
        Assert.Equal(
            "Unknown compiler option 'strictNullCheck'. Did you mean 'strictNullChecks'?",
            suggestionDiagnostic.Message);

        using var wrongBoolean = TemporaryProject.Create(
            """{"compilerOptions":{"strict":"yes"},"files":["index.ts"]}""",
            ("index.ts", "const x = 1;\n"));
        var wrongBooleanProject = ProjectLoader.Load(wrongBoolean.Directory);
        var wrongBooleanDiagnostic = Assert.Single(wrongBooleanProject.ConfigDiagnostics);
        Assert.Equal(5024, wrongBooleanDiagnostic.Code);
        Assert.Equal(
            "Compiler option 'strict' requires a value of type boolean.",
            wrongBooleanDiagnostic.Message);

        using var invalidTarget = TemporaryProject.Create(
            """{"compilerOptions":{"target":"bogus"},"files":["index.ts"]}""",
            ("index.ts", "const x = 1;\n"));
        var invalidTargetProject = ProjectLoader.Load(invalidTarget.Directory);
        var invalidTargetDiagnostic = Assert.Single(invalidTargetProject.ConfigDiagnostics);
        Assert.Equal(6046, invalidTargetDiagnostic.Code);
        Assert.Contains("Argument for '--target' option must be:", invalidTargetDiagnostic.Message);
        Assert.Contains("'esnext'", invalidTargetDiagnostic.Message);

        using var invalidLib = TemporaryProject.Create(
            """{"compilerOptions":{"lib":["bogus"]},"files":["index.ts"]}""",
            ("index.ts", "const x = 1;\n"));
        var invalidLibProject = ProjectLoader.Load(invalidLib.Directory);
        var invalidLibDiagnostic = Assert.Single(invalidLibProject.ConfigDiagnostics);
        Assert.Equal(6046, invalidLibDiagnostic.Code);
        Assert.Contains("Argument for '--lib' option must be:", invalidLibDiagnostic.Message);
    }

    [Fact]
    public void ReportsWrongRootPropertyTypesAndSuppressesSpuriousNoInputs()
    {
        using var filesNotArray = TemporaryProject.Create(
            """{"compilerOptions":{},"files":"index.ts"}""",
            ("index.ts", "const x = 1;\n"));
        var filesProject = ProjectLoader.Load(filesNotArray.Directory);
        var filesDiagnostic = Assert.Single(filesProject.ConfigDiagnostics);
        Assert.Equal(5024, filesDiagnostic.Code);
        Assert.Equal(
            "Compiler option 'files' requires a value of type Array.",
            filesDiagnostic.Message);

        using var optionsNotObject = TemporaryProject.Create(
            """{"compilerOptions":true,"files":["index.ts"]}""",
            ("index.ts", "const x = 1;\n"));
        var optionsProject = ProjectLoader.Load(optionsNotObject.Directory);
        var optionsDiagnostic = Assert.Single(optionsProject.ConfigDiagnostics);
        Assert.Equal(5024, optionsDiagnostic.Code);
        Assert.Equal(
            "Compiler option 'compilerOptions' requires a value of type object.",
            optionsDiagnostic.Message);
    }

    [Fact]
    public void ConfigOptionErrorsPreserveDeferredGrammarDiagnostics()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "experimentalDecorators": false,
                "noTypesAndSymbols": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", """
                declare var dec: any;
                export class C {
                    @dec x: any;
                    constructor(@dec x: any) {}
                }
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        var diagnostics = result.Diagnostics.ToArray();
        Assert.Equal(
            [5023, 1206],
            diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        var grammarDiagnostic = Assert.Single(diagnostics, static diagnostic => diagnostic.Code == 1206);
        Assert.Equal("Decorators are not valid here.", grammarDiagnostic.Message);
        Assert.EndsWith("index.ts", grammarDiagnostic.FilePath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConfigOptionErrorsDoNotSuppressSemanticOrUnusedExpectErrorDiagnostics()
    {
        using var semantic = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true,"bogusOption":true},"files":["index.ts"]}""",
            ("index.ts", "const bad: number = \"bad\";\n"));
        Assert.Equal(
            [5023, 2322],
            Compiler.CompileProject(ProjectLoader.Load(semantic.Directory), emit: false)
                .Diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());

        using var directive = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true,"bogusOption":true},"files":["index.ts"]}""",
            ("index.ts", "// @ts-expect-error\nconst ok: number = 1;\n"));
        Assert.Equal(
            [5023, 2578],
            Compiler.CompileProject(ProjectLoader.Load(directive.Directory), emit: false)
                .Diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void ProgramFileErrorsSuppressDeferredGrammarAndSemanticDiagnostics()
    {
        const string source = """
            declare var dec: any;
            export class C {
                @dec x: any;
                constructor(@dec x: any) {}
            }
            """;
        using var validConfig = TemporaryProject.Create(
            """{"compilerOptions":{"experimentalDecorators":false,"noEmit":true},"files":["index.ts","missing.ts"]}""",
            ("index.ts", source));
        Assert.Equal(
            [6053],
            Compiler.CompileProject(ProjectLoader.Load(validConfig.Directory), emit: false)
                .Diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());

        using var invalidConfig = TemporaryProject.Create(
            """{"compilerOptions":{"experimentalDecorators":false,"noEmit":true,"bogusOption":true},"files":["index.ts","missing.ts"]}""",
            ("index.ts", source));
        Assert.Equal(
            [5023, 6053],
            Compiler.CompileProject(ProjectLoader.Load(invalidConfig.Directory), emit: false)
                .Diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void UnknownOptionWithNoLibStillReportsMissingCoreGlobals()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"strict":false,"noLib":true,"noEmit":true,"bogusOption":true},"files":["index.ts"]}""",
            ("index.ts", "const bad: number = \"bad\";\n"));

        var diagnostics = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false)
            .Diagnostics.ToArray();

        Assert.Equal(8, diagnostics.Count(static diagnostic => diagnostic.Code == 2318));
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 5023);
        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void ExplicitEmptyLibSkipsDefaultLibrariesAndReportsMissingCoreGlobals()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"lib":[],"noEmit":true},"files":["index.ts"]}""",
            ("index.ts", "const value: number = 1;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.True(loaded.Options.HasExplicitLib);

        var diagnostics = Compiler.CompileProject(loaded, emit: false).Diagnostics.ToArray();
        Assert.Equal(10, diagnostics.Count(static diagnostic => diagnostic.Code == 2318));
        Assert.Equal(
            [
                "Cannot find global type 'Array'.",
                "Cannot find global type 'Boolean'.",
                "Cannot find global type 'CallableFunction'.",
                "Cannot find global type 'Function'.",
                "Cannot find global type 'IArguments'.",
                "Cannot find global type 'NewableFunction'.",
                "Cannot find global type 'Number'.",
                "Cannot find global type 'Object'.",
                "Cannot find global type 'RegExp'.",
                "Cannot find global type 'String'.",
            ],
            diagnostics.Where(static diagnostic => diagnostic.Code == 2318)
                .Select(static diagnostic => diagnostic.Message)
                .ToArray());
    }

    [Fact]
    public void ReportsMissingExplicitFilesAndEmptyDiscoveredInputs()
    {
        using var missing = TemporaryProject.Create(
            """{"compilerOptions":{},"files":["missing.ts"]}""");
        var missingProject = ProjectLoader.Load(missing.Directory);
        var missingDiagnostic = Assert.Single(missingProject.ConfigDiagnostics);
        Assert.Equal(6053, missingDiagnostic.Code);
        Assert.Contains("missing.ts' not found.", missingDiagnostic.Message);

        using var empty = TemporaryProject.Create(
            """{"compilerOptions":{},"include":["does-not-exist/**/*.ts"]}""");
        var emptyProject = ProjectLoader.Load(empty.Directory);
        var emptyDiagnostic = Assert.Single(emptyProject.ConfigDiagnostics);
        Assert.Equal(18003, emptyDiagnostic.Code);
        Assert.Contains("does-not-exist/**/*.ts", emptyDiagnostic.Message);

        using var emptyExplicit = TemporaryProject.Create(
            """{"compilerOptions":{},"files":[]}""");
        var emptyExplicitDiagnostic = Assert.Single(ProjectLoader.Load(emptyExplicit.Directory).ConfigDiagnostics);
        Assert.Equal(18002, emptyExplicitDiagnostic.Code);
        Assert.Contains("The 'files' list in config file", emptyExplicitDiagnostic.Message);
    }

    [Fact]
    public void DefaultDiscoveryIncludesAmbientDeclarationFiles()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"strict":true,"noEmit":true}}""",
            ("globals.d.ts", "declare const MAGIC: number;\n"),
            ("index.ts", "const value: number = MAGIC;\nvoid value;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.Contains(loaded.SourceFiles, static path => path.EndsWith("globals.d.ts", StringComparison.OrdinalIgnoreCase));
        var result = Compiler.CompileProject(loaded, emit: false);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void InvalidFileSpecsAreDiagnosedAndExcludedFromDiscovery()
    {
        using var invalidInclude = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true},"include":["src/**"]}""",
            ("src/a.ts", "export const a = 1;\n"));
        var includeProject = ProjectLoader.Load(invalidInclude.Directory);
        Assert.Empty(includeProject.SourceFiles);
        Assert.Equal(
            [5010, 18003],
            includeProject.ConfigDiagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains(
            "Specified 'include' paths were '[\"src/**\"]'",
            includeProject.ConfigDiagnostics[1].Message,
            StringComparison.Ordinal);

        using var invalidExclude = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true},"include":["src/**/*.ts"],"exclude":["**/../skip"]}""",
            ("src/a.ts", "export const a = 1;\n"));
        var excludeProject = ProjectLoader.Load(invalidExclude.Directory);
        Assert.Equal([Path.Combine(invalidExclude.Directory, "src", "a.ts")], excludeProject.SourceFiles);
        var excludeDiagnostic = Assert.Single(excludeProject.ConfigDiagnostics);
        Assert.Equal(5065, excludeDiagnostic.Code);
        Assert.Contains("'**/../skip'", excludeDiagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyFilesAllowsExtendsAndNonEmptyReferences()
    {
        using var extending = TemporaryProject.Create(
            """{"extends":"./base.json","files":[],"compilerOptions":{"noEmit":true}}""",
            ("base.json", """{"compilerOptions":{"strict":true}}"""));
        Assert.DoesNotContain(
            ProjectLoader.Load(extending.Directory).ConfigDiagnostics,
            static diagnostic => diagnostic.Code == 18002);

        using var referencing = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true},"files":[],"references":[{"path":"./lib"}]}""",
            ("lib/tsconfig.json", """{"compilerOptions":{"composite":true,"declaration":true,"outDir":"dist"},"files":["a.ts"]}"""),
            ("lib/a.ts", "export const a = 1;\n"));
        Assert.DoesNotContain(
            ProjectLoader.Load(referencing.Directory).ConfigDiagnostics,
            static diagnostic => diagnostic.Code == 18002);
    }

    [Fact]
    public void InheritedEmptyFilesDoesNotReport18002WhenChildOverridesDiscovery()
    {
        using var withFiles = TemporaryProject.Create(
            """{"extends":"./base.json","compilerOptions":{"noEmit":true},"files":["ok.ts"]}""",
            ("base.json", """{"files":[]}"""),
            ("ok.ts", "export const ok = 1;\n"));
        var filesProject = ProjectLoader.Load(withFiles.Directory);
        Assert.DoesNotContain(filesProject.ConfigDiagnostics, static diagnostic => diagnostic.Code == 18002);
        Assert.Contains(Path.Combine(withFiles.Directory, "ok.ts"), filesProject.SourceFiles);

        using var withInclude = TemporaryProject.Create(
            """{"extends":"./base.json","compilerOptions":{"noEmit":true},"include":["src/**/*.ts"]}""",
            ("base.json", """{"files":[]}"""),
            ("src/ok.ts", "export const ok = 1;\n"));
        var includeProject = ProjectLoader.Load(withInclude.Directory);
        Assert.DoesNotContain(includeProject.ConfigDiagnostics, static diagnostic => diagnostic.Code == 18002);
        Assert.Contains(Path.Combine(withInclude.Directory, "src", "ok.ts"), includeProject.SourceFiles);
    }

    [Fact]
    public void EmbeddedDoubleStarStaysWithinPathSegment()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true},"include":["src/**.ts","src/a**b.ts"]}""",
            ("src/ok.ts", "export const ok = 1;\n"),
            ("src/axb.ts", "export const axb = 2;\n"),
            ("src/sub/b.ts", "const bad: number = \"bad\";\n"),
            ("src/a/x/b.ts", "const bad: number = \"bad\";\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(2, loaded.SourceFiles.Count);
        Assert.DoesNotContain(loaded.SourceFiles, static path => path.Replace('\\', '/').Contains("/sub/", StringComparison.Ordinal));
        Assert.DoesNotContain(loaded.SourceFiles, static path => path.Replace('\\', '/').Contains("/a/x/", StringComparison.Ordinal));
    }

    [Fact]
    public void IncludePatternsPreserveLeadingAndTrailingWhitespace()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true},"include":[" src/**/*.ts "]}""",
            ("src/bad.ts", "const bad: number = \"bad\";\n"));

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Empty(loaded.SourceFiles);
        var diagnostic = Assert.Single(loaded.ConfigDiagnostics, static diagnostic => diagnostic.Code == 18003);
        Assert.Contains(" src/**/*.ts ", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NoInputsDiagnosticIncludesDefaultOutDirExclusion()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true,"outDir":"out"},"include":["src/**"]}""",
            ("src/a.ts", "export const a = 1;\n"));
        var loaded = ProjectLoader.Load(project.Directory);
        Assert.Equal(
            [5010, 18003],
            loaded.ConfigDiagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        var normalizedOut = Path.Combine(project.Directory, "out").Replace('\\', '/');
        Assert.Contains(
            "Specified 'include' paths were '[\"src/**\"]' and 'exclude' paths were '[\"" + normalizedOut + "\"]'",
            loaded.ConfigDiagnostics[1].Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void TripleSlashPathsProbeExtensionsAndReportNestedMissingReferences()
    {
        using var resolved = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true},"files":["main.ts"]}""",
            ("main.ts", "/// <reference path=\"./dep\" />\nexport const x = 1;\n"),
            ("dep.ts", "const bad: number = \"bad\";\n"));
        var resolvedResult = Compiler.CompileProject(ProjectLoader.Load(resolved.Directory), emit: false);
        var resolvedDiagnostic = Assert.Single(resolvedResult.Diagnostics);
        Assert.Equal(2322, resolvedDiagnostic.Code);
        Assert.EndsWith("dep.ts", resolvedDiagnostic.FilePath, StringComparison.OrdinalIgnoreCase);

        using var missing = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true},"files":["main.ts"]}""",
            ("main.ts", "/// <reference path=\"./missing\" />\nexport const x = 1;\n"));
        var missingDiagnostic = Assert.Single(
            Compiler.CompileProject(ProjectLoader.Load(missing.Directory), emit: false).Diagnostics);
        Assert.Equal(6231, missingDiagnostic.Code);
        Assert.Contains(
            "with the extensions: '.ts', '.tsx', '.d.ts', '.cts', '.d.cts', '.mts', '.d.mts'.",
            missingDiagnostic.Message,
            StringComparison.Ordinal);

        using var nested = TemporaryProject.Create(
            """{"compilerOptions":{"noEmit":true,"module":"esnext","moduleResolution":"bundler"},"files":["main.ts"]}""",
            ("main.ts", "/// <reference types=\"./types\" />\nexport const x = 1;\n"),
            ("types.d.ts", "/// <reference path=\"./missing.d.ts\" />\ndeclare const T: number;\n"));
        var nestedDiagnostic = Assert.Single(
            Compiler.CompileProject(ProjectLoader.Load(nested.Directory), emit: false).Diagnostics);
        Assert.Equal(6053, nestedDiagnostic.Code);
        Assert.EndsWith("types.d.ts", nestedDiagnostic.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("File './missing.d.ts' not found.", nestedDiagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ImportedHelperDiagnosticsUseAssignedNameSpansForAnonymousFunctionExpressions()
    {
        const string config = """{"compilerOptions":{"noEmit":true,"target":"es2016","module":"commonjs","importHelpers":true,"strict":true},"files":["a.ts"]}""";
        const string variable = "export const f = async function() { return 1; };\n";
        using var variableProject = TemporaryProject.Create(config, ("a.ts", variable));
        var variableResult = Compiler.CompileProject(ProjectLoader.Load(variableProject.Directory), emit: false);
        var variableDiagnostic = Assert.Single(variableResult.Diagnostics);
        var variablePosition = variableResult.Files
            .Single(static file => file.Source.FilePath.EndsWith("a.ts", StringComparison.OrdinalIgnoreCase))
            .Source.GetLinePosition(variableDiagnostic.Span.Start);
        Assert.Equal(variable.IndexOf("f =", StringComparison.Ordinal), variablePosition.Character);

        const string property = "export const o = { prop: async function() { return 1; } };\n";
        using var propertyProject = TemporaryProject.Create(config, ("a.ts", property));
        var propertyResult = Compiler.CompileProject(ProjectLoader.Load(propertyProject.Directory), emit: false);
        var propertyDiagnostic = Assert.Single(propertyResult.Diagnostics);
        var propertyPosition = propertyResult.Files
            .Single(static file => file.Source.FilePath.EndsWith("a.ts", StringComparison.OrdinalIgnoreCase))
            .Source.GetLinePosition(propertyDiagnostic.Span.Start);
        Assert.Equal(property.IndexOf("prop:", StringComparison.Ordinal), propertyPosition.Character);

        const string arrow = "export const arrow = async () => 1;\n";
        using var arrowProject = TemporaryProject.Create(config, ("a.ts", arrow));
        var arrowResult = Compiler.CompileProject(ProjectLoader.Load(arrowProject.Directory), emit: false);
        var arrowDiagnostic = Assert.Single(arrowResult.Diagnostics);
        var arrowPosition = arrowResult.Files
            .Single(static file => file.Source.FilePath.EndsWith("a.ts", StringComparison.OrdinalIgnoreCase))
            .Source.GetLinePosition(arrowDiagnostic.Span.Start);
        Assert.Equal(arrow.IndexOf("async", StringComparison.Ordinal), arrowPosition.Character);
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "typescriptcs-project-config",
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
