using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class CompilationTests
{
    [Fact]
    public void EmitsByteIdenticalSmokeDeclarationsAndJavaScript()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "declaration": true,
                "rootDir": "src",
                "outDir": "out"
              },
              "include": ["src/**/*.ts"]
            }
            """,
            ("src/index.ts",
                "export interface Item { name: string; count: number; values: readonly number[] }\n" +
                "export const value: Item = { name: 'hello', count: 1, values: [1, 2, 3] };\n" +
                "export function add(a: number, b: number): number { return a + b; }\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        Assert.Equal(
            "export interface Item {\n    name: string;\n    count: number;\n    values: readonly number[];\n}\nexport declare const value: Item;\nexport declare function add(a: number, b: number): number;\n",
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.d.ts")));
        Assert.Equal(
            "export const value = { name: 'hello', count: 1, values: [1, 2, 3] };\nexport function add(a, b) {\n    return a + b;\n}\n",
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.js")));
    }

    [Fact]
    public void ReportsStructuralInitializerMismatch()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"strict":true,"noEmit":true},"files":["src/index.ts"]}""",
            ("src/index.ts", "interface Item { name: string; count: number }\nconst value: Item = { name: 'wrong', count: 'one' };\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.HasErrors);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void NoEmitOnErrorSuppressesAllOutput()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"noEmitOnError":true,"outDir":"out"},"files":["src/index.ts"]}""",
            ("src/index.ts", "export const answer: number = 'nope';\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.HasErrors);
        Assert.Empty(result.EmittedFiles);
        Assert.False(Directory.Exists(Path.Combine(project.Directory, "out")));
    }

    [Fact]
    public void SourceMapWritesV3MapAndUrlComment()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"sourceMap":true,"rootDir":"src","outDir":"out"},"files":["src/index.ts"]}""",
            ("src/index.ts", "export const answer: number = 42;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        var javaScript = File.ReadAllText(Path.Combine(project.Directory, "out", "index.js"));
        Assert.EndsWith("//# sourceMappingURL=index.js.map", javaScript);
        Assert.DoesNotContain("//# sourceMappingURL=index.js.map\n", javaScript);
        var mapPath = Path.Combine(project.Directory, "out", "index.js.map");
        Assert.True(File.Exists(mapPath));
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(mapPath));
        var root = document.RootElement;
        Assert.Equal(3, root.GetProperty("version").GetInt32());
        Assert.Equal("index.js", root.GetProperty("file").GetString());
        Assert.Equal("../src/index.ts", root.GetProperty("sources")[0].GetString());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("mappings").GetString()));
        Assert.False(root.TryGetProperty("sourcesContent", out _));
    }

    [Fact]
    public void InlineSourcesAddsOriginalUtf8TextToMap()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"sourceMap":true,"inlineSources":true,"rootDir":"src","outDir":"out"},"files":["src/index.ts"]}""",
            ("src/index.ts", "export const café: string = '世界 😀';\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(project.Directory, "out", "index.js.map")));
        Assert.Equal("export const café: string = '世界 😀';\n", document.RootElement.GetProperty("sourcesContent")[0].GetString());
    }

    [Fact]
    public void SyntaxErrorsSuppressSemanticCascadesLikeTsgo()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"strict":true,"noEmit":true},"files":["src/index.ts"]}""",
            ("src/index.ts", "const value = a.public /*"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(1010, diagnostic.Code);
    }

    [Fact]
    public void SkipLibCheckDoesNotReportUnusedExpectErrorDirectives()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "skipLibCheck": true,
                "noEmit": true
              },
              "files": ["types.d.ts"]
            }
            """,
            ("types.d.ts", "// @ts-expect-error\nexport declare const ok: number;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.False(result.HasErrors);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void MissingCoreGlobalsSuppressUnusedExpectErrorDirectives()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "noLib": true,
                "noEmit": true
              },
              "files": ["main.ts"]
            }
            """,
            ("main.ts", "// @ts-expect-error\nexport const x = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2318);
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Code == 2578);
    }

    [Fact]
    public void BundlerOutDirWithJsonAndTsAcrossDirectoriesDoesNotReportTs5011()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "outDir": "out",
                "skipLibCheck": true
              },
              "include": ["src/**/*.ts", "data/*.json"]
            }
            """,
            ("src/a.ts", "export const x = 1;\n"),
            ("data/d.json", "{ \"x\": 1 }\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        Assert.Contains(Path.Combine(project.Directory, "out", "src", "a.js"), result.EmittedFiles);
        Assert.Contains(Path.Combine(project.Directory, "out", "data", "d.json"), result.EmittedFiles);
    }

    [Fact]
    public void JsonOnlyBundlerProjectWithoutRootDirReportsTs5011()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "outDir": "out",
                "skipLibCheck": true
              },
              "include": ["data/*.json"]
            }
            """,
            ("data/d.json", "{ \"x\": 1 }\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics, static diagnostic => diagnostic.Code == 5011);
        Assert.Contains("'./data'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(project.Directory, "out", "data", "d.json"), result.EmittedFiles);
    }

    [Fact]
    public void Ts5011PrefixesDotDirectoriesAsExplicitRelativePaths()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "outDir": "out",
                "skipLibCheck": true
              },
              "include": [".src/**/*.ts"]
            }
            """,
            (".src/a.ts", "export const x = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics, static diagnostic => diagnostic.Code == 5011);
        Assert.Contains("'./.src'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NodeModulesSiblingFileWinsOverPackageDirectory()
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
                "skipLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            ("main.ts", "import { X } from \"pkg\";\nconst n: number = X;\n"),
            ("node_modules/pkg.ts", "export const X = 1;\n"),
            ("node_modules/pkg/index.d.ts", "export declare const X: string;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.False(result.HasErrors);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void AutoTypesPackageDirectoryFallsBackToIndexDeclaration()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "types": ["pkg"],
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            ("main.ts", "const value: number = FROM_PKG;\n"),
            ("node_modules/@types/pkg/package.json", "{\"name\":\"@types/pkg\",\"types\":\"./types\"}\n"),
            ("node_modules/@types/pkg/types/index.d.ts", "declare const FROM_PKG: number;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.False(result.HasErrors);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void DeclarationDirWithoutOutDirDoesNotTreatJsonAsEmittedForTs5011()
    {
        using var mixed = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "declaration": true,
                "declarationDir": "types",
                "skipLibCheck": true
              },
              "include": ["src/**/*.ts", "data/*.json"]
            }
            """,
            ("src/a.ts", "export const a: number = 1;\n"),
            ("data/d.json", "{ \"x\": 1 }\n"));
        var mixedResult = Compiler.CompileProject(ProjectLoader.Load(mixed.Directory));
        var mixedDiagnostic = Assert.Single(mixedResult.Diagnostics, static diagnostic => diagnostic.Code == 5011);
        Assert.Contains("'./src'", mixedDiagnostic.Message, StringComparison.Ordinal);

        using var jsonOnly = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "declaration": true,
                "declarationDir": "types",
                "skipLibCheck": true
              },
              "include": ["data/*.json"]
            }
            """,
            ("data/d.json", "{ \"x\": 1 }\n"));
        Assert.Empty(Compiler.CompileProject(ProjectLoader.Load(jsonOnly.Directory)).Diagnostics);
    }

    [Fact]
    public void Ts5011KeepsExactParentRelativePath()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "outDir": "out",
                "skipLibCheck": true
              },
              "files": ["../a.ts"]
            }
            """,
            ("proj/tsconfig.json", "{}"),
            ("a.ts", "export const a: number = 1;\n"));
        // Replace the placeholder config with the real one and load from the nested project.
        File.WriteAllText(
            Path.Combine(project.Directory, "proj", "tsconfig.json"),
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "outDir": "out",
                "skipLibCheck": true
              },
              "files": ["../a.ts"]
            }
            """);

        var result = Compiler.CompileProject(ProjectLoader.Load(Path.Combine(project.Directory, "proj")), emit: false);

        var diagnostic = Assert.Single(result.Diagnostics, static diagnostic => diagnostic.Code == 5011);
        Assert.Contains("'..'", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("'./..'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Ts5011CountsJsonWhenOutDirResolvesToConfigDirectory()
    {
        foreach (var outDir in new[] { ".", "./", "out/../" })
        {
            using var mixed = TemporaryProject.Create(
                $$"""
                {
                  "compilerOptions": {
                    "module": "esnext",
                    "moduleResolution": "bundler",
                    "outDir": "{{outDir}}",
                    "skipLibCheck": true
                  },
                  "files": ["src/a.ts", "data/d.json"]
                }
                """,
                ("src/a.ts", "export const a: number = 1;\n"),
                ("data/d.json", "{ \"x\": 1 }\n"));
            Assert.DoesNotContain(
                Compiler.CompileProject(ProjectLoader.Load(mixed.Directory)).Diagnostics,
                static diagnostic => diagnostic.Code == 5011);

            using var jsonOnly = TemporaryProject.Create(
                $$"""
                {
                  "compilerOptions": {
                    "module": "esnext",
                    "moduleResolution": "bundler",
                    "outDir": "{{outDir}}",
                    "skipLibCheck": true
                  },
                  "files": ["data/d.json"]
                }
                """,
                ("data/d.json", "{ \"x\": 1 }\n"));
            var diagnostic = Assert.Single(
                Compiler.CompileProject(ProjectLoader.Load(jsonOnly.Directory)).Diagnostics,
                static diagnostic => diagnostic.Code == 5011);
            Assert.Contains("'./data'", diagnostic.Message, StringComparison.Ordinal);
        }

        using var rootJson = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "module": "esnext",
                "moduleResolution": "bundler",
                "outDir": ".",
                "declaration": true,
                "declarationDir": "types",
                "skipLibCheck": true
              },
              "files": ["src/a.ts", "d.json"]
            }
            """,
            ("src/a.ts", "export const a: number = 1;\n"),
            ("d.json", "{ \"x\": 1 }\n"));
        Assert.DoesNotContain(
            Compiler.CompileProject(ProjectLoader.Load(rootJson.Directory)).Diagnostics,
            static diagnostic => diagnostic.Code == 5011);
    }

    [Fact]
    public void Ts5011CountsJsonWhenInheritedOutDirResolvesToConfigDirectory()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "extends": "./config/base.json",
              "compilerOptions": {
                "module": "esnext",
                "moduleResolution": "bundler",
                "skipLibCheck": true
              },
              "files": ["src/a.ts", "d.json"]
            }
            """,
            ("config/base.json", "{\"compilerOptions\":{\"outDir\":\"..\"}}\n"),
            ("src/a.ts", "export const a: number = 1;\n"),
            ("d.json", "{ \"x\": 1 }\n"));

        Assert.DoesNotContain(
            Compiler.CompileProject(ProjectLoader.Load(project.Directory)).Diagnostics,
            static diagnostic => diagnostic.Code == 5011);
    }

    [Fact]
    public void PackageDirectoryIndexAcceptsTsAndDtsInGoOrderButNotMtsDeclarations()
    {
        foreach (var extension in new[] { ".d.mts", ".d.cts" })
        {
            using var rejected = PackageTypesProject(
                "{\"name\":\"@types/pkg\",\"types\":\"./types\"}\n",
                ("node_modules/@types/pkg/types/index" + extension, "declare const MAGIC: number;\n"));
            var result = Compiler.CompileProject(ProjectLoader.Load(rejected.Directory), emit: false);
            Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2688);
        }

        foreach (var extension in new[] { ".ts", ".tsx" })
        {
            using var accepted = PackageTypesProject(
                "{\"name\":\"@types/pkg\",\"types\":\"./types\"}\n",
                ("node_modules/@types/pkg/types/index" + extension, "declare const MAGIC: number;\n"));
            var result = Compiler.CompileProject(ProjectLoader.Load(accepted.Directory), emit: false);
            Assert.Empty(result.Diagnostics);
        }

        using var priority = PackageTypesProject(
            "{\"name\":\"@types/pkg\",\"types\":\"./types\"}\n",
            ("node_modules/@types/pkg/types/index.d.ts", "declare const MAGIC: string;\n"),
            ("node_modules/@types/pkg/types/index.ts", "declare const MAGIC: number;\n"));
        Assert.Empty(Compiler.CompileProject(ProjectLoader.Load(priority.Directory), emit: false).Diagnostics);
    }

    [Fact]
    public void PackageExportsDirectoryTargetDoesNotFallBackToIndex()
    {
        using var rejected = PackageTypesProject(
            "{\"name\":\"@types/pkg\",\"exports\":{\".\":{\"types\":\"./types\"}}}\n",
            ("node_modules/@types/pkg/types/index.d.ts", "declare const MAGIC: number;\n"));
        var rejectedResult = Compiler.CompileProject(ProjectLoader.Load(rejected.Directory), emit: false);
        Assert.Contains(rejectedResult.Diagnostics, static diagnostic => diagnostic.Code == 2688);

        using var accepted = PackageTypesProject(
            "{\"name\":\"@types/pkg\",\"exports\":{\".\":{\"types\":\"./types.d.ts\"}}}\n",
            ("node_modules/@types/pkg/types.d.ts", "declare const MAGIC: number;\n"));
        Assert.Empty(Compiler.CompileProject(ProjectLoader.Load(accepted.Directory), emit: false).Diagnostics);
    }

    private static TemporaryProject PackageTypesProject(
        string packageJson,
        params (string Path, string Content)[] extraFiles) =>
        TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "types": ["pkg"],
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            [("main.ts", "const value: number = MAGIC;\n"),
             ("node_modules/@types/pkg/package.json", packageJson),
             .. extraFiles]);

    [Fact]
    public void RootFileDiagnosticsWithoutConfigPathSuppressSemanticChecking()
    {
        using var project = TemporaryProject.Create(
            "{}",
            ("bad.ts", "export const bad: number = \"bad\";\n"));
        var compilerProject = new CompilerProject
        {
            ConfigPath = string.Empty,
            Directory = project.Directory,
            SourceFiles = [Path.Combine(project.Directory, "bad.ts")],
            Options = new CompilerOptions { NoEmit = true },
            ConfigDiagnostics =
            [
                new Diagnostic(string.Empty, default, DiagnosticSeverity.Error, 6053, "File 'missing.ts' not found."),
            ],
        };

        var result = Compiler.CompileProject(compilerProject, emit: false);

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 6053);
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Code == 2322);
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
