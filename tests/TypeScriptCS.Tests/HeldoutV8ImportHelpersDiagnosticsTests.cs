using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV8ImportHelpersDiagnosticsTests
{
    [Fact]
    public void CommonJsExportHelpersMissingFromAmbientTslibReportExactErrors()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "importHelpers": true,
                "declaration": true,
                "noEmit": true,
                "strict": false,
                "types": [],
                "skipDefaultLibCheck": true
              },
              "include": ["**/*.ts"]
            }
            """,
            ("package.json", "{\"name\":\"package\",\"private\":true,\"type\":\"module\"}"),
            ("subfolder/package.json", "{\"type\":\"commonjs\"}"),
            ("types.d.ts",
                """
                declare module "fs";
                declare module "tslib" {
                    export {};
                }
                """),
            ("subfolder/index.ts",
                """
                // cjs format file
                export * from "fs";
                export * as fs from "fs";
                """),
            ("index.ts",
                """
                // esm format file
                export * from "fs";
                export * as fs from "fs";
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        var diagnostics = result.Diagnostics.ToArray();
        Assert.Equal(2, diagnostics.Length);
        var exportStar = diagnostics[0];
        var importStar = diagnostics[1];
        AssertDiagnostic(
            project.Directory,
            result,
            exportStar,
            expectedRelativePath: "subfolder/index.ts",
            expectedLine: 2,
            expectedColumn: 1,
            expectedSpanLength: 19,
            expectedCode: 2343,
            expectedMessage: "This syntax requires an imported helper named '__exportStar' which does not exist in 'tslib'. Consider upgrading your version of 'tslib'.");
        AssertDiagnostic(
            project.Directory,
            result,
            importStar,
            expectedRelativePath: "subfolder/index.ts",
            expectedLine: 3,
            expectedColumn: 1,
            expectedSpanLength: 25,
            expectedCode: 2343,
            expectedMessage: "This syntax requires an imported helper named '__importStar' which does not exist in 'tslib'. Consider upgrading your version of 'tslib'.");
    }

    [Fact]
    public void EsModuleExportSyntaxDoesNotReportCommonJsHelperErrors()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "node16",
                "importHelpers": true,
                "declaration": true,
                "noEmit": true,
                "strict": false,
                "types": [],
                "skipDefaultLibCheck": true
              },
              "include": ["**/*.ts"]
            }
            """,
            ("package.json", "{\"name\":\"package\",\"private\":true,\"type\":\"module\"}"),
            ("types.d.ts",
                """
                declare module "fs";
                declare module "tslib" {
                    export {};
                }
                """),
            ("index.ts",
                """
                // esm format file
                export * from "fs";
                export * as fs from "fs";
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void AmbientTslibExportingHelpersAvoidsErrors()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "commonjs",
                "importHelpers": true,
                "declaration": true,
                "noEmit": true,
                "strict": false,
                "types": [],
                "skipDefaultLibCheck": true
              },
              "include": ["**/*.ts"]
            }
            """,
            ("types.d.ts",
                """
                declare module "fs" {
                    const value: unknown;
                    export default value;
                }
                declare module "tslib" {
                    export declare function __exportStar(m: any, exports: any): void;
                    export declare function __importStar(m: any): any;
                    export declare function __importDefault(m: any): any;
                }
                """),
            ("index.ts",
                """
                export * from "fs";
                export * as fs from "fs";
                export { default } from "fs";
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void MissingTslibReportsTs2354OncePerFileAtFirstExportHelperSite()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "commonjs",
                "importHelpers": true,
                "noEmit": true,
                "strict": false,
                "types": [],
                "skipDefaultLibCheck": true
              },
              "include": ["**/*.ts"]
            }
            """,
            ("types.d.ts", "declare module \"fs\";"),
            ("index.ts",
                """
                export * from "fs";
                export * as fs from "fs";
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        var diagnostic = Assert.Single(result.Diagnostics);
        AssertDiagnostic(
            project.Directory,
            result,
            diagnostic,
            expectedRelativePath: "index.ts",
            expectedLine: 1,
            expectedColumn: 1,
            expectedSpanLength: 19,
            expectedCode: 2354,
            expectedMessage: "This syntax requires an imported helper but module 'tslib' cannot be found.");
    }

    [Fact]
    public void MissingTslibTraversesParameterDefaultsYieldJsxAndInstantiationExpressions()
    {
        var cases = new (string File, string Source, int Line, int Column)[]
        {
            ("main.ts", "export {};\nfunction outer(callback = async () => 1) { return callback; }\n", 2, 27),
            ("main.ts", "export {};\nconst outer = (callback = async () => 1) => callback;\n", 2, 27),
            ("main.ts", "export {};\nfunction* generator() { yield async () => 1; }\n", 2, 31),
            ("main.tsx", "declare global { namespace JSX { interface Element {} interface IntrinsicElements { div: {}; } } }\nexport const element = <div>{async () => 1}</div>;\n", 2, 30),
            ("main.ts", "export {};\nconst callback = (async <T>(value: T) => value)<number>;\n", 2, 19),
        };

        foreach (var (file, source, line, column) in cases)
        {
            var jsx = file.EndsWith(".tsx", StringComparison.Ordinal);
            var config = $$"""
                {
                  "compilerOptions": {
                    "target": "es2015",
                    "module": "es2015",
                    {{(jsx ? "\"jsx\": \"preserve\"," : string.Empty)}}
                    "importHelpers": true,
                    "noEmit": true,
                    "skipDefaultLibCheck": true
                  },
                  "files": ["{{file}}"]
                }
                """;
            using var project = TemporaryProject.Create(config, (file, source));
            var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
            var diagnostic = Assert.Single(result.Diagnostics);
            var parsedFile = Assert.Single(result.Files, candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = parsedFile.Source.GetLinePosition(diagnostic.Span.Start);

            Assert.Equal((line, column, 2354), (position.Line + 1, position.Character + 1, diagnostic.Code));
            Assert.Equal(
                "This syntax requires an imported helper but module 'tslib' cannot be found.",
                diagnostic.Message);
        }
    }

    private static void AssertDiagnostic(
        string projectDirectory,
        CompilationResult result,
        TypeScriptCS.Diagnostics.Diagnostic diagnostic,
        string expectedRelativePath,
        int expectedLine,
        int expectedColumn,
        int expectedSpanLength,
        int expectedCode,
        string expectedMessage)
    {
        var file = Assert.Single(result.Files, candidate => candidate.Source.FilePath == diagnostic.FilePath);
        var position = file.Source.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal(expectedRelativePath, Path.GetRelativePath(projectDirectory, diagnostic.FilePath).Replace('\\', '/'));
        Assert.Equal((expectedLine, expectedColumn, expectedSpanLength, expectedCode), (
            position.Line + 1,
            position.Character + 1,
            diagnostic.Span.Length,
            diagnostic.Code));
        Assert.Equal(expectedMessage, diagnostic.Message);
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory) => Directory = directory;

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

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
