using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class JsxSemanticWaveTests
{
    [Fact]
    public void DynamicImportCallReturnsAnyAndReportsMissingModuleWithout2304()
    {
        const string source = "async function f() { return await import(\"inner\"); }\n";
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["index.ts"] = source },
            new Dictionary<string, object?> { ["module"] = "esnext" });

        var diagnostic = Assert.Single(Describe(result, diagnostics));
        Assert.Equal(
            ("index.ts", 1, 42, 2307, "Cannot find module 'inner' or its corresponding type declarations."),
            diagnostic);
    }

    [Fact]
    public void ReportsIntrinsicAttributeMismatchAndSpreadMismatch()
    {
        const string source = """
            declare namespace JSX {
                interface Element { }
                interface IntrinsicElements {
                    div: {
                        text?: string;
                        width?: number;
                    }
                    span: any;
                }
            }
            <div text={42} />;
            <div width={'foo'} />;
            var attribs = { text: 100 };
            <div {...attribs} />;
            <span foo='bar' bar={'foo'} />;
            """;
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["index.tsx"] = source },
            new Dictionary<string, object?> { ["jsx"] = "preserve" });

        var described = Describe(result, diagnostics);
        Assert.Equal(
            [(11, 6, 2322), (12, 6, 2322), (14, 2, 2322)],
            described.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.Contains("Type 'number' is not assignable to type 'string'", described[0].Message);
        Assert.Contains("Type 'string' is not assignable to type 'number'", described[1].Message);
        Assert.Contains("Types of property 'text' are incompatible", described[2].Message);
    }

    [Fact]
    public void ReportsMissingIntrinsicElements7026()
    {
        const string source = "export const el = <div />;\n";
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["index.tsx"] = source },
            new Dictionary<string, object?> { ["jsx"] = "preserve" });

        var diagnostic = Assert.Single(Describe(result, diagnostics));
        Assert.Equal((1, 19, 7026), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists.", diagnostic.Message);
    }

    [Fact]
    public void DynamicStringTagAvoidsComponentErrorWhileUnknownIntrinsicReports2339()
    {
        const string source = """
            declare namespace JSX {
                interface Element { }
                interface IntrinsicElements { h1: { title?: string }; }
            }
            var CustomTag = "h1";
            <CustomTag>Hello</CustomTag>;
            <nope />;
            """;
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["index.tsx"] = source },
            new Dictionary<string, object?> { ["jsx"] = "preserve" });

        var diagnostic = Assert.Single(Describe(result, diagnostics));
        Assert.Equal((7, 1, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'nope' does not exist on type 'JSX.IntrinsicElements'.", diagnostic.Message);
    }

    [Fact]
    public void ReportsComponentTypeErrors2786And2604()
    {
        const string source = """
            declare namespace JSX {
                interface Element { kind: "element"; }
                interface ElementClass { kind: "element-class"; }
                interface IntrinsicElements { [name: string]: any; }
            }
            function BadFunction() { return { kind: "other" }; }
            const a = <BadFunction />;
            const NotAComponent = 42;
            const b = <NotAComponent />;
            """;
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["index.tsx"] = source },
            new Dictionary<string, object?> { ["jsx"] = "preserve" });

        var described = Describe(result, diagnostics);
        Assert.Equal(
            [(7, 12, 2786), (9, 12, 2604)],
            described.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.Contains("'BadFunction' cannot be used as a JSX component.", described[0].Message);
        Assert.Contains("is not a valid JSX element.", described[0].Message);
        Assert.Contains("does not have any construct or call signatures", described[1].Message);
    }

    [Fact]
    public void ReportsLibraryManagedAttributesDefaultProps()
    {
        const string source = """
            type Defaultize<TProps, TDefaults> =
                & { [K in Extract<keyof TProps, keyof TDefaults>]?: TProps[K] }
                & { [K in Exclude<keyof TProps, keyof TDefaults>]: TProps[K] }
                & Partial<TDefaults>;
            declare namespace JSX {
                interface Element { }
                interface ElementClass { }
                interface IntrinsicElements { }
                type LibraryManagedAttributes<TComponent, TProps> =
                    TComponent extends { defaultProps: infer D }
                        ? Defaultize<TProps, D>
                        : TProps;
            }
            class Card {
                static defaultProps = { title: "t", count: 0 };
                constructor(props: { title: string; count?: number }) {}
            }
            const ok = <Card />;
            const bad = <Card count="no" />;
            const extra = <Card count={1} extra={true} />;
            """;
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["index.tsx"] = source },
            new Dictionary<string, object?> { ["jsx"] = "preserve" });

        var described = Describe(result, diagnostics);
        Assert.Equal(
            [(19, 19, 2322), (20, 31, 2322)],
            described.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.Equal("Type 'string' is not assignable to type 'number'.", described[0].Message);
        Assert.Contains("Defaultize<{ title: string; count?: number | undefined; }, { title: string; count: number; }>", described[1].Message);
        Assert.Contains("Property 'extra' does not exist", described[1].Message);
    }

    [Fact]
    public void ReportsStrictModeImplicitAnyNullishAndMissingReturnDiagnostics()
    {
        const string source = """
            function f(a) { return a; }
            declare const maybe: string | undefined;
            maybe.length;
            function g(flag: boolean): number { if (flag) return 1; }
            var outer;
            function h() { return outer; }
            """;
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["index.ts"] = source },
            new Dictionary<string, object?> { ["strict"] = true });

        var described = Describe(result, diagnostics);
        Assert.Equal(
            [(1, 12, 7006), (3, 1, 18048), (4, 28, 2366), (5, 5, 7034), (6, 23, 7005)],
            described.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.Contains("implicitly has an 'any' type", described[0].Message);
        Assert.Contains("'maybe' is possibly 'undefined'", described[1].Message);
        Assert.Contains("Function lacks ending return statement", described[2].Message);
    }

    [Fact]
    public void ReportsJsxCommaOperatorDiagnostics()
    {
        const string source = """
            declare namespace JSX { interface Element {} interface IntrinsicElements { div: any } }
            declare const value: number;
            const b = <div title={0, value} />;
            const c = <div>{0, value}</div>;
            """;
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["index.tsx"] = source },
            new Dictionary<string, object?> { ["jsx"] = "preserve" });

        var described = Describe(result, diagnostics);
        Assert.Equal(
            [(3, 23, 2695), (3, 23, 18007), (4, 17, 2695), (4, 17, 18007)],
            described.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.Contains("JSX expressions may not use the comma operator", described[1].Message);
    }

    [Fact]
    public void ReportsJsxPragmaAndRuntimeModuleDiagnostics()
    {
        const string baseDeclarations = "declare namespace JSX { interface Element {} interface IntrinsicElements { div: any; } }\n";

        var (factoryResult, factoryDiagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["file.tsx"] = "/** @jsx Preact.h */\n" + baseDeclarations + "const el = <div />;\n",
            },
            new Dictionary<string, object?> { ["jsx"] = "react" });
        var factory = Assert.Single(Describe(factoryResult, factoryDiagnostics));
        Assert.Equal((3, 13, 2874), (factory.Line, factory.Column, factory.Code));
        Assert.Equal("This JSX tag requires 'Preact' to be in scope, but it could not be found.", factory.Message);

        var (runtimeResult, runtimeDiagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["file.tsx"] = "/** @jsxImportSource preact */\n" + baseDeclarations + "const el = <div />;\n",
            },
            new Dictionary<string, object?> { ["jsx"] = "preserve" });
        var runtime = Assert.Single(Describe(runtimeResult, runtimeDiagnostics));
        Assert.Equal((3, 12, 2875), (runtime.Line, runtime.Column, runtime.Code));
        Assert.Contains("preact/jsx-runtime", runtime.Message);

        const string fragmentSource = """
            declare var React: any;
            declare namespace JSX { interface Element {} interface IntrinsicElements { div: any } }
            const el = <>x</>;
            """;
        var (fragmentResult, fragmentDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["file.tsx"] = fragmentSource },
            new Dictionary<string, object?>
            {
                ["jsx"] = "react",
                ["jsxFactory"] = "React.createElement",
                ["jsxFragmentFactory"] = "Missing.Frag",
            });
        var fragment = Describe(fragmentResult, fragmentDiagnostics);
        Assert.Equal(
            [(3, 12, 2874), (3, 12, 2879)],
            fragment.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.Contains("fragment factory 'Missing'", fragment[1].Message);
    }

    [Fact]
    public void ReportsTs17004WhenJsxOptionIsOmitted()
    {
        const string source = """
            declare global {
                namespace JSX {
                    interface Element { }
                    interface IntrinsicElements { div: any; }
                }
            }
            export const el = <div />;
            """;
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["index.tsx"] = source });

        var diagnostic = Assert.Single(Describe(result, diagnostics));
        Assert.Equal((7, 19, 17004), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Cannot use JSX unless the '--jsx' flag is provided.", diagnostic.Message);
    }

    private static (CompilationResult Result, IReadOnlyList<Diagnostic> Diagnostics) CompileCheck(
        IReadOnlyDictionary<string, string> files,
        Dictionary<string, object?>? extraOptions = null)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (extraOptions is not null)
        {
            foreach (var pair in extraOptions)
            {
                compilerOptions[pair.Key] = pair.Value;
            }
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files.Keys.ToArray(),
        });
        using var project = TemporaryProject.Create(config, files.Select(static pair => (pair.Key, pair.Value)).ToArray());
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        var diagnostics = result.Diagnostics
            .OrderBy(static diagnostic => Path.GetFileName(diagnostic.FilePath), StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
        return (result, diagnostics);
    }

    private static (string File, int Line, int Column, int Code, string Message)[] Describe(
        CompilationResult result,
        IReadOnlyList<Diagnostic> diagnostics)
    {
        return diagnostics.Select(diagnostic =>
        {
            var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            return (Path.GetFileName(diagnostic.FilePath), position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
        }).ToArray();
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-jsx-wave-tests", Guid.NewGuid().ToString("N"));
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
