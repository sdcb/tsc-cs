using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DynamicImportTypeRegressionTests
{
    [Theory]
    [InlineData("esnext")]
    [InlineData("preserve")]
    public void EsmDynamicImportHasRealNamespaceWithoutSyntheticDefault(string moduleKind)
    {
        var config = $$"""
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "{{moduleKind}}",
                "moduleResolution": "bundler",
                "noEmit": true,
                "noErrorTruncation": true,
                "skipDefaultLibCheck": true
              },
              "files": ["node_modules/only-named/index.d.ts", "index.ts"]
            }
            """;
        var (diagnostics, exitCode) = CompileProject(
            config,
            ("node_modules/only-named/package.json", "{\"type\":\"module\"}\n"),
            ("node_modules/only-named/index.d.ts", "export function toString(): string;\n"),
            ("index.ts", """
                import onlyNamed, { toString } from 'only-named';
                onlyNamed;
                toString();

                const mdast2 = await import('only-named');
                mdast2.toString();
                mdast2.default;
                """ + "\n"));

        Assert.Equal(2, exitCode);
        Assert.Equal(
            [("index.ts", 1, 8, 1192), ("index.ts", 7, 8, 2339)],
            diagnostics.Select(static diagnostic =>
                (diagnostic.File, diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());

        Assert.Contains("has no default export.", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Matches(
            "^Property 'default' does not exist on type 'typeof import\\(\".*only-named/index\"\\)'\\.$",
            diagnostics[1].Message);
    }

    [Fact]
    public void DynamicImportNamespacesFollowTargetFormats()
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "preserve",
                "moduleResolution": "bundler",
                "resolveJsonModule": true,
                "noEmit": true,
                "noErrorTruncation": true,
                "skipDefaultLibCheck": true
              },
              "files": ["main.ts", "existing.ts", "ambient.d.ts"]
            }
            """;
        const string mainSource = """
            import { existingValue } from "./existing";
            export async function run() {
              const esm = await import("./lazy-esm");
              const esmValue: number = esm.lazyValue;
              const esmFn: string = esm.lazyFn();
              const chained = import("./lazy-esm").then(ns => {
                const value: string = ns.lazyFn();
                const callbackMissing = ns.missingCallback;
                return value;
              });
              const cjs = await import("./lazy-cjs.cjs");
              const cjsProp: number = cjs.prop;
              const cjsDefaultProp: number = cjs.default.prop;
              const data = await import("./data.json");
              const dataA: number = data.a;
              const dataDefaultA: number = data.default.a;
              const ambient = await import("ambient-pkg");
              const ambientValue: string = ambient.ambientValue;
              const ambientDefaultValue: string = ambient.default.ambientValue;
              const existing = await import("./existing");
              const existingDynamicValue: boolean = existing.existingValue;
              const deferred = await import.defer("./lazy-esm");
              const deferredValue: number = deferred.lazyValue;
              const importedExistingValue: boolean = existingValue;
              const m1 = esm.missingEsm;
              const m2 = cjs.missingCjs;
              const m3 = data.missingJson;
              const m4 = ambient.missingAmbient;
              const m5 = existing.missingExisting;
              const m6 = deferred.missingDeferred;
              return {
                esmValue,
                esmFn,
                chained,
                cjsProp,
                cjsDefaultProp,
                dataA,
                dataDefaultA,
                ambientValue,
                ambientDefaultValue,
                existingDynamicValue,
                deferredValue,
                importedExistingValue,
                m1,
                m2,
                m3,
                m4,
                m5,
                m6,
              };
            }
            """ + "\n";

        using var project = TemporaryProject.Create(
            config,
            ("main.ts", mainSource),
            ("existing.ts", "export const existingValue: boolean = true;\n"),
            ("lazy-esm.ts", "export const lazyValue: number = 1;\nexport function lazyFn(): string { return \"lazy\"; }\n"),
            ("lazy-cjs.cts", "const cjs = { prop: 1 };\nexport = cjs;\n"),
            ("data.json", "{\"a\": 1}\n"),
            ("ambient.d.ts", "declare module \"ambient-pkg\" { export const ambientValue: string; }\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);
        var diagnostics = DescribeDiagnostics(project.Directory, result);

        Assert.Equal(2, CompilerExitCodes.FromResult(result, loaded.Options));
        Assert.Equal(
            [8, 25, 26, 27, 28, 29, 30],
            diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2339, diagnostic.Code));
        Assert.Matches(
            "^Property 'missingCallback' does not exist on type 'typeof import\\(\".*/lazy-esm\"\\)'\\.$",
            diagnostics[0].Message);
        Assert.Matches(
            "^Property 'missingEsm' does not exist on type 'typeof import\\(\".*/lazy-esm\"\\)'\\.$",
            diagnostics[1].Message);
        Assert.Equal(
            "Property 'missingCjs' does not exist on type '{ prop: number; default: { prop: number; }; }'.",
            diagnostics[2].Message);
        Assert.Equal(
            "Property 'missingJson' does not exist on type '{ a: number; default: { a: number; }; }'.",
            diagnostics[3].Message);
        Assert.Equal(
            "Property 'missingAmbient' does not exist on type '{ ambientValue: string; default: typeof import(\"ambient-pkg\"); }'.",
            diagnostics[4].Message);
        Assert.Matches(
            "^Property 'missingExisting' does not exist on type 'typeof import\\(\".*/existing\"\\)'\\.$",
            diagnostics[5].Message);
        Assert.Matches(
            "^Property 'missingDeferred' does not exist on type 'typeof import\\(\".*/lazy-esm\"\\)'\\.$",
            diagnostics[6].Message);

        var relativeFiles = result.Files
            .Select(file => Path.GetRelativePath(project.Directory, file.Source.FilePath).Replace('\\', '/'))
            .ToArray();
        Assert.Contains("lazy-esm.ts", relativeFiles);
        Assert.Contains("lazy-cjs.cts", relativeFiles);
        Assert.Contains("data.json", relativeFiles);
    }

    [Fact]
    public void MissingDynamicImportReportsTs2307WhileNonLiteralSpecifierKeepsAny()
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """;
        const string source = """
            declare const specifier: string;
            export const missing = import("./not-present");
            export const dynamicSpecifier = import(specifier);
            export async function consume() {
              const missingValue: number = (await missing).anything;
              const dynamicValue: string = (await dynamicSpecifier).other;
              return [missingValue, dynamicValue];
            }
            """ + "\n";

        var (diagnostics, exitCode) = CompileProject(config, ("index.ts", source));

        Assert.Equal(2, exitCode);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(
            new CompiledDiagnostic(
                "index.ts",
                2,
                31,
                2307,
                "Cannot find module './not-present' or its corresponding type declarations."),
            diagnostic);
    }

    [Fact]
    public void DynamicImportUnderNoResolveReportsTs2307()
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "noResolve": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """;

        var (diagnostics, exitCode) = CompileProject(
            config,
            ("index.ts", "export async function load() { return import(\"./dep\"); }\n"),
            ("dep.ts", "export const value = 1;\n"));

        Assert.Equal(2, exitCode);
        Assert.Equal(
            new CompiledDiagnostic(
                "index.ts",
                1,
                46,
                2307,
                "Cannot find module './dep' or its corresponding type declarations."),
            Assert.Single(diagnostics));
    }

    [Fact]
    public void DynamicImportOfScriptFileReportsTs2306()
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """;
        const string source = "export async function load() { return import(\"./dep\"); }\n";

        using var project = TemporaryProject.Create(
            config,
            ("index.ts", source),
            ("dep.ts", "const value = 1;\n"));
        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);
        var diagnostic = Assert.Single(result.Diagnostics);
        var file = Assert.Single(result.Files, candidate => candidate.Source.FilePath == diagnostic.FilePath);
        var position = file.Source.GetLinePosition(diagnostic.Span.Start);

        Assert.Equal(2, CompilerExitCodes.FromResult(result, loaded.Options));
        Assert.Equal((1, 46, 2306), (position.Line + 1, position.Character + 1, diagnostic.Code));
        Assert.Equal(
            $"File '{Path.Combine(project.Directory, "dep.ts").Replace('\\', '/')}' is not a module.",
            diagnostic.Message);
    }

    private static (CompiledDiagnostic[] Diagnostics, int ExitCode) CompileProject(
        string config,
        params (string Path, string Content)[] files)
    {
        using var project = TemporaryProject.Create(config, files);
        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);
        return (DescribeDiagnostics(project.Directory, result), CompilerExitCodes.FromResult(result, loaded.Options));
    }

    private static CompiledDiagnostic[] DescribeDiagnostics(string projectDirectory, CompilationResult result) =>
        result.Diagnostics
            .Select(diagnostic =>
            {
                var source = result.Files
                    .FirstOrDefault(file => string.Equals(
                        file.Source.FilePath,
                        diagnostic.FilePath,
                        StringComparison.OrdinalIgnoreCase))?.Source
                    ?? TypeScriptCS.Text.SourceText.FromFile(diagnostic.FilePath);
                var position = source.GetLinePosition(diagnostic.Span.Start);
                return new CompiledDiagnostic(
                    Path.GetRelativePath(projectDirectory, diagnostic.FilePath).Replace('\\', '/'),
                    position.Line + 1,
                    position.Character + 1,
                    diagnostic.Code,
                    diagnostic.Message);
            })
            .OrderBy(static diagnostic => diagnostic.File, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Line)
            .ThenBy(static diagnostic => diagnostic.Column)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();

    private sealed record CompiledDiagnostic(string File, int Line, int Column, int Code, string Message);

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "typescriptcs-dynamic-import-regression",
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

