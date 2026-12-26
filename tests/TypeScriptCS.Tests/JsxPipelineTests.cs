using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class JsxPipelineTests
{
    private const string JsxTypes =
        "declare namespace JSX { interface IntrinsicElements { [name: string]: any; } }\n";

    // These fixtures are external modules. JSX namespace lookup for an implicit
    // `JSX` fallback is global-only in the pinned oracle; a module-local namespace
    // declaration must not supply IntrinsicElements (verified by SDW3-02).
    private const string JsxModuleTypes =
        "declare global { namespace JSX { interface IntrinsicElements { [name: string]: any; } } }\n";

    private const string PreactRuntimeTypes =
        "declare module \"preact/jsx-runtime\" { " +
        "export const jsx: any; export const jsxs: any; export const jsxDEV: any; export const Fragment: any; " +
        "export namespace JSX { interface IntrinsicElements { [name: string]: any; } } }\n";

    [Fact]
    public void DiscoversTsxWithDefaultIncludeAndExcludesGeneratedAndPackageFiles()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"outDir":"out"}}""",
            ("src/index.ts", "export const value = 1;\n"),
            ("src/components/App.tsx", "export const App = <div />;\n"),
            ("src/legacy/View.TSX", "export const View = <div />;\n"),
            ("src/types.d.ts", "export interface Item { name: string }\n"),
            ("node_modules/pkg/index.tsx", "export const pkg = <div />;\n"),
            ("out/stale.tsx", "export const stale = <div />;\n"));

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Equal(
            ["src/components/App.tsx", "src/index.ts", "src/types.d.ts"],
            loaded.SourceFiles.Select(path => Relative(project, path)).ToArray());
    }

    [Fact]
    public void HonorsTsxIncludeAndExcludePatterns()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": { "noEmit": true },
              "include": ["src/**/*.tsx"],
              "exclude": ["src/**/*.spec.tsx"]
            }
            """,
            ("src/index.ts", "export const value = 1;\n"),
            ("src/components/App.tsx", "export const App = <div />;\n"),
            ("src/components/App.spec.tsx", "export const spec = <div />;\n"));

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Equal(["src/components/App.tsx"], loaded.SourceFiles.Select(path => Relative(project, path)).ToArray());
    }

    [Fact]
    public void FlowsPreserveModeOptionsAndWritesJsxWithSourceMap()
    {
        const string source =
            JsxModuleTypes +
            "declare const name: string;\n" +
            "export const el = <div id=\"main\">Hello {name}</div>;\n";
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "jsx": "preserve",
                "jsxFactory": "h",
                "jsxFragmentFactory": "Frag",
                "jsxImportSource": "preact",
                "module": "esnext",
                "target": "es2022",
                "rootDir": "src",
                "outDir": "out",
                "sourceMap": true,
                "inlineSources": true
              },
              "files": ["src/components/App.tsx", "src/preact.d.ts"]
            }
            """,
            ("src/components/App.tsx", source),
            ("src/preact.d.ts", PreactRuntimeTypes));

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.Equal("preserve", loaded.Options.Jsx);
        Assert.True(loaded.Options.HasExplicitJsx);
        Assert.Equal("h", loaded.Options.JsxFactory);
        Assert.Equal("Frag", loaded.Options.JsxFragmentFactory);
        Assert.Equal("preact", loaded.Options.JsxImportSource);

        var result = Compiler.CompileProject(loaded);

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(
            ["out/components/App.jsx", "out/components/App.jsx.map"],
            result.EmittedFiles.Select(path => Relative(project, path)).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            "export const el = <div id=\"main\">Hello {name}</div>;\n//# sourceMappingURL=App.jsx.map",
            ReadText(project, "out/components/App.jsx"));

        using var map = ReadMap(project, "out/components/App.jsx.map");
        Assert.Equal(3, map.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("App.jsx", map.RootElement.GetProperty("file").GetString());
        Assert.Equal("../../src/components/App.tsx", map.RootElement.GetProperty("sources")[0].GetString());
        Assert.Equal(source, map.RootElement.GetProperty("sourcesContent")[0].GetString());
        Assert.False(string.IsNullOrEmpty(map.RootElement.GetProperty("mappings").GetString()));
    }

    [Fact]
    public void FlowsClassicFactoryAndFragmentFactoryIntoJavaScriptOutput()
    {
        // Fragment body mirrors tests/cases/compiler/jsxFactoryAndJsxFragmentFactory.tsx.
        const string source =
            JsxTypes +
            "declare var h: any;\n" +
            "declare var Frag: any;\n" +
            "const el = <><span>1</span><><span>2.1</span><span>2.2</span></></>;\n";
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "jsx": "react",
                "jsxFactory": "h",
                "jsxFragmentFactory": "Frag",
                "module": "esnext",
                "target": "es2022",
                "rootDir": "src",
                "outDir": "out",
                "sourceMap": true
              },
              "files": ["src/App.tsx", "src/preact.d.ts"]
            }
            """,
            ("src/App.tsx", source),
            ("src/preact.d.ts", PreactRuntimeTypes));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(
            ["out/App.js", "out/App.js.map"],
            result.EmittedFiles.Select(path => Relative(project, path)).Order(StringComparer.Ordinal).ToArray());
        Assert.False(File.Exists(Path.Combine(project.Directory, "out", "App.jsx")));
        Assert.Equal(
            "\"use strict\";\n" +
            "const el = h(Frag, null,\n" +
            "    h(\"span\", null, \"1\"),\n" +
            "    h(Frag, null,\n" +
            "        h(\"span\", null, \"2.1\"),\n" +
            "        h(\"span\", null, \"2.2\")));\n" +
            "//# sourceMappingURL=App.js.map",
            ReadText(project, "out/App.js"));

        using var map = ReadMap(project, "out/App.js.map");
        Assert.Equal("App.js", map.RootElement.GetProperty("file").GetString());
        Assert.Equal("../src/App.tsx", map.RootElement.GetProperty("sources")[0].GetString());
        Assert.False(string.IsNullOrEmpty(map.RootElement.GetProperty("mappings").GetString()));
    }

    [Fact]
    public void FlowsAutomaticModeAndImportSourceIntoJavaScriptOutput()
    {
        const string source =
            JsxModuleTypes +
            "declare const items: any[];\n" +
            "export const el = <><span />{items.map(x => <li key={x.id}>{x.name}</li>)}</>;\n";
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "jsx": "react-jsx",
                "jsxImportSource": "preact",
                "module": "esnext",
                "target": "es2022",
                "rootDir": "src",
                "outDir": "out",
                "sourceMap": true
              },
              "files": ["src/App.tsx", "src/preact.d.ts"]
            }
            """,
            ("src/App.tsx", source),
            ("src/preact.d.ts", PreactRuntimeTypes));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(
            ["out/App.js", "out/App.js.map"],
            result.EmittedFiles.Select(path => Relative(project, path)).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            "import { Fragment as _Fragment, jsx as _jsx, jsxs as _jsxs } from \"preact/jsx-runtime\";\n" +
            "export const el = _jsxs(_Fragment, { children: [_jsx(\"span\", {}), items.map(x => _jsx(\"li\", { children: x.name }, x.id))] });\n" +
            "//# sourceMappingURL=App.js.map",
            ReadText(project, "out/App.js"));

        using var map = ReadMap(project, "out/App.js.map");
        Assert.Equal("App.js", map.RootElement.GetProperty("file").GetString());
        Assert.Equal("../src/App.tsx", map.RootElement.GetProperty("sources")[0].GetString());
        Assert.False(string.IsNullOrEmpty(map.RootElement.GetProperty("mappings").GetString()));
    }

    [Fact]
    public void ReactNativeModePreservesJsxSyntaxInJsOutput()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "jsx": "react-native",
                "module": "esnext",
                "target": "es2022",
                "rootDir": "src",
                "outDir": "out",
                "sourceMap": true
              }
            }
            """,
            ("src/App.tsx", "export const el = <div>Hello</div>;\n"),
            ("src/jsx.d.ts", JsxTypes));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(
            ["out/App.js", "out/App.js.map"],
            result.EmittedFiles.Select(path => Relative(project, path)).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            "export const el = <div>Hello</div>;\n//# sourceMappingURL=App.js.map",
            ReadText(project, "out/App.js"));
        using var map = ReadMap(project, "out/App.js.map");
        Assert.Equal("App.js", map.RootElement.GetProperty("file").GetString());
    }

    [Fact]
    public void OmittedJsxOptionPreservesSyntaxInJsOutputLikeOracle()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "module": "esnext",
                "target": "es2022",
                "rootDir": "src",
                "outDir": "out",
                "sourceMap": true
              },
              "files": ["src/App.tsx"]
            }
            """,
            ("src/App.tsx", JsxModuleTypes + "export const el = <div>Hello</div>;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.Equal("preserve", loaded.Options.Jsx);
        Assert.False(loaded.Options.HasExplicitJsx);

        var result = Compiler.CompileProject(loaded);

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 17004);
        Assert.Equal(
            ["out/App.js", "out/App.js.map"],
            result.EmittedFiles.Select(path => Relative(project, path)).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            "export const el = <div>Hello</div>;\n//# sourceMappingURL=App.js.map",
            ReadText(project, "out/App.js"));
    }

    [Fact]
    public void PreservesTsOutputBehaviorInMixedTsAndTsxProject()
    {
        const string tsSource =
            "import { Widget } from './Widget';\n" +
            "export const value = Widget;\n";
        const string tsxSource = JsxModuleTypes + "export const Widget = <div>Hello</div>;\n";
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "jsx": "preserve",
                "module": "esnext",
                "target": "es2022",
                "rootDir": "src",
                "outDir": "out",
                "sourceMap": true
              }
            }
            """,
            ("src/index.ts", tsSource),
            ("src/Widget.tsx", tsxSource));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(
            ["out/Widget.jsx", "out/Widget.jsx.map", "out/index.js", "out/index.js.map"],
            result.EmittedFiles.Select(path => Relative(project, path)).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            "import { Widget } from './Widget';\nexport const value = Widget;\n//# sourceMappingURL=index.js.map",
            ReadText(project, "out/index.js"));
        Assert.Equal(
            "export const Widget = <div>Hello</div>;\n//# sourceMappingURL=Widget.jsx.map",
            ReadText(project, "out/Widget.jsx"));

        using var tsMap = ReadMap(project, "out/index.js.map");
        Assert.Equal("index.js", tsMap.RootElement.GetProperty("file").GetString());
        Assert.Equal("../src/index.ts", tsMap.RootElement.GetProperty("sources")[0].GetString());
        using var tsxMap = ReadMap(project, "out/Widget.jsx.map");
        Assert.Equal("Widget.jsx", tsxMap.RootElement.GetProperty("file").GetString());
        Assert.Equal("../src/Widget.tsx", tsxMap.RootElement.GetProperty("sources")[0].GetString());
    }

    [Fact]
    public void FlowsProgrammaticCompilerOptionsForCliStyleCompile()
    {
        using var project = TemporaryProject.Create(
            "{}",
            ("src/App.tsx", JsxModuleTypes + "export const el = <div>Hello</div>;\n"),
            ("src/preact.d.ts", PreactRuntimeTypes));
        var sourcePath = Path.Combine(project.Directory, "src", "App.tsx");
        var runtimeTypesPath = Path.Combine(project.Directory, "src", "preact.d.ts");
        var compilerProject = new CompilerProject
        {
            ConfigPath = string.Empty,
            Directory = project.Directory,
            Options = new CompilerOptions
            {
                Module = "esnext",
                Target = "es2022",
                Jsx = "react-jsx",
                JsxImportSource = "preact",
                RootDir = Path.Combine(project.Directory, "src"),
                OutDir = Path.Combine(project.Directory, "out"),
                SourceMap = true,
            },
            SourceFiles = [sourcePath, runtimeTypesPath],
        };

        var result = Compiler.CompileProject(compilerProject);

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.True(compilerProject.Options.HasExplicitJsx);
        Assert.Equal(
            "import { jsx as _jsx } from \"preact/jsx-runtime\";\n" +
            "export const el = _jsx(\"div\", { children: \"Hello\" });\n" +
            "//# sourceMappingURL=App.js.map",
            ReadText(project, "out/App.js"));
    }

    [Fact]
    public void WritesDeclarationMapsAlongsideTsxJavaScriptAndSourceMaps()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "jsx": "preserve",
                "module": "esnext",
                "target": "es2022",
                "rootDir": "src",
                "outDir": "out",
                "declaration": true,
                "declarationMap": true,
                "sourceMap": true
              }
            }
            """,
            ("src/App.tsx", "export const el = <div>Hello</div>;\n"),
            ("src/jsx.d.ts", JsxTypes));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(
            ["out/App.d.ts", "out/App.d.ts.map", "out/App.jsx", "out/App.jsx.map"],
            result.EmittedFiles.Select(path => Relative(project, path)).Order(StringComparer.Ordinal).ToArray());
        Assert.StartsWith("export declare const el: any;", ReadText(project, "out/App.d.ts"));
        Assert.EndsWith("//# sourceMappingURL=App.d.ts.map", ReadText(project, "out/App.d.ts"));
        using var declarationMap = ReadMap(project, "out/App.d.ts.map");
        Assert.Equal("App.d.ts", declarationMap.RootElement.GetProperty("file").GetString());
        Assert.Equal("../src/App.tsx", declarationMap.RootElement.GetProperty("sources")[0].GetString());
        using var javascriptMap = ReadMap(project, "out/App.jsx.map");
        Assert.Equal("App.jsx", javascriptMap.RootElement.GetProperty("file").GetString());
        Assert.Equal("../src/App.tsx", javascriptMap.RootElement.GetProperty("sources")[0].GetString());
    }

    private static string Relative(TemporaryProject project, string path) =>
        Path.GetRelativePath(project.Directory, path).Replace('\\', '/');

    private static string ReadText(TemporaryProject project, string relativePath) =>
        File.ReadAllText(Path.Combine(project.Directory, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static JsonDocument ReadMap(TemporaryProject project, string relativePath) =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(project.Directory, relativePath.Replace('/', Path.DirectorySeparatorChar))));

    private static string FormatDiagnostics(CompilationResult result) =>
        string.Join("\n", result.Diagnostics.Select(diagnostic => $"TS{diagnostic.Code}: {diagnostic.Message}"));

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
                var fullPath = Path.Combine(directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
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
