using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV7ImportAttributesRegressionTests
{
    [Fact]
    public void ImportDeferInvalidNamedReportsOnlyNamedDeferDiagnostic()
    {
        var (diagnostics, exitCode) = CompileProject(
            """{"compilerOptions":{"target":"es2015","module":"esnext","noEmit":true,"noErrorTruncation":true,"skipDefaultLibCheck":true},"files":["a.ts","b.ts"]}""",
            ("a.ts", "export function foo() {\n    console.log(\"foo from a\");\n}\n"),
            ("b.ts", "import defer { foo } from \"./a\";\n\nfoo();\n"));

        Assert.Equal(2, exitCode);
        Assert.Equal(
            "b.ts(1,8): error TS18059: Named imports are not allowed in a deferred import.",
            FormatDiagnostics(diagnostics));
    }

    [Fact]
    public void DeferredNamespaceImportRequiresSupportedModuleKinds()
    {
        const string config = """{"compilerOptions":{"target":"es2015","module":"%MODULE%","noEmit":true,"noErrorTruncation":true,"skipDefaultLibCheck":true},"files":["a.ts","b.ts"]}""";
        const string sourceA = "export function foo() {\n    console.log(\"foo from a\");\n}\n";
        const string sourceB = "import defer * as ns from \"./a\";\nns.foo();\n";

        var (esnextDiagnostics, esnextExitCode) = CompileProject(
            config.Replace("%MODULE%", "esnext"),
            ("a.ts", sourceA),
            ("b.ts", sourceB));
        Assert.Empty(esnextDiagnostics);
        Assert.Equal(0, esnextExitCode);

        var (preserveDiagnostics, preserveExitCode) = CompileProject(
            config.Replace("%MODULE%", "preserve"),
            ("a.ts", sourceA),
            ("b.ts", sourceB));
        Assert.Empty(preserveDiagnostics);
        Assert.Equal(0, preserveExitCode);

        var (commonJsDiagnostics, commonJsExitCode) = CompileProject(
            config.Replace("%MODULE%", "commonjs"),
            ("a.ts", sourceA),
            ("b.ts", sourceB));
        Assert.Equal(2, commonJsExitCode);
        Assert.Equal(
            "b.ts(1,8): error TS18060: Deferred imports are only supported when the '--module' flag is set to 'esnext' or 'preserve'.",
            FormatDiagnostics(commonJsDiagnostics));
    }

    [Theory]
    [InlineData("preserve", 0)]
    [InlineData("esnext", 0)]
    [InlineData("nodenext", 2)]
    [InlineData("es2020", 2)]
    [InlineData("es2015", 2)]
    [InlineData("commonjs", 2)]
    public void DynamicImportDeferMatchesModuleKindGrammarAndContextualTypes(string moduleKind, int expectedExitCode)
    {
        var config = """{"compilerOptions":{"target":"es2020","module":"%MODULE%","noEmit":true,"noErrorTruncation":true,"skipDefaultLibCheck":true},"files":["a.ts","b.ts"]}"""
            .Replace("%MODULE%", moduleKind);
        var (diagnostics, exitCode) = CompileProject(
            config,
            ("a.ts", "export function foo() {\n  console.log(\"foo from a\");\n}\n"),
            ("b.ts", "import.defer(\"./a.js\").then(ns => {\n  ns.foo();\n});\n"));

        Assert.Equal(expectedExitCode, exitCode);
        if (expectedExitCode == 0)
        {
            Assert.Empty(diagnostics);
            return;
        }

        Assert.Equal(
            "b.ts(1,1): error TS18060: Deferred imports are only supported when the '--module' flag is set to 'esnext' or 'preserve'.",
            FormatDiagnostics(diagnostics));
    }

    [Fact]
    public void ImportAttributesAndDynamicImportGrammarMatchModuleVariants()
    {
        const string source0 = "export const a = 1;\nexport const b = 2;\n";
        const string source1 = """
            import './0' with { type: "json" }
            import { a, b } from './0' with { "type": "json" }
            import * as foo from './0' with { type: "json" }
            a;
            b;
            foo.a;
            foo.b;
            """ + "\n";
        const string source2 = """
            import { a, b } from './0' with {}
            import { a as c, b as d } from './0' with { a: "a", b: "b", c: "c" }
            a;
            b;
            c;
            d;
            """ + "\n";
        const string source3 = """
            const a = import('./0')
            const b = import('./0', { with: { type: "json" } })
            const c = import('./0', { with: { type: "json", ttype: "typo" } })
            const d = import('./0', { with: {} })
            const dd = import('./0', {})
            declare function foo(): any;
            const e = import('./0', foo())
            const f = import()
            const g = import('./0', {}, {})
            const h = import('./0', { with: { type: "json" }},)
            """ + "\n";

        const string attributeMessage = "Import attributes are only supported when the '--module' option is set to 'esnext', 'node18', 'node20', 'nodenext', or 'preserve'.";
        const string dynamicMessage = "Dynamic imports are only supported when the '--module' flag is set to 'es2020', 'es2022', 'esnext', 'commonjs', 'amd', 'system', 'umd', 'node16', 'node18', 'node20', or 'nodenext'.";
        const string secondArgumentMessage = "Dynamic imports only support a second argument when the '--module' option is set to 'esnext', 'node16', 'node18', 'node20', 'nodenext', or 'preserve'.";
        const string argumentCountMessage = "Dynamic imports can only accept a module specifier and an optional set of attributes as arguments";

        var es2015 = CompileProject(
            """{"compilerOptions":{"target":"es2015","module":"es2015","declaration":true,"noEmit":true,"noErrorTruncation":true,"skipDefaultLibCheck":true},"files":["0.ts","1.ts","2.ts","3.ts"]}""",
            ("0.ts", source0),
            ("1.ts", source1),
            ("2.ts", source2),
            ("3.ts", source3));
        Assert.Equal(2, es2015.ExitCode);
        Assert.Equal(
            Normalize($"""
                1.ts(1,14): error TS2823: {attributeMessage}
                1.ts(2,28): error TS2823: {attributeMessage}
                1.ts(3,28): error TS2823: {attributeMessage}
                2.ts(1,28): error TS2823: {attributeMessage}
                2.ts(2,38): error TS2823: {attributeMessage}
                3.ts(1,11): error TS1323: {dynamicMessage}
                3.ts(2,11): error TS1323: {dynamicMessage}
                3.ts(3,11): error TS1323: {dynamicMessage}
                3.ts(4,11): error TS1323: {dynamicMessage}
                3.ts(5,12): error TS1323: {dynamicMessage}
                3.ts(7,11): error TS1323: {dynamicMessage}
                3.ts(8,11): error TS1323: {dynamicMessage}
                3.ts(9,11): error TS1323: {dynamicMessage}
                3.ts(10,11): error TS1323: {dynamicMessage}
                """),
            FormatDiagnostics(es2015.Diagnostics));

        var commonJs = CompileProject(
            """{"compilerOptions":{"target":"es2015","module":"commonjs","declaration":true,"noEmit":true,"noErrorTruncation":true,"skipDefaultLibCheck":true},"files":["0.ts","1.ts","2.ts","3.ts"]}""",
            ("0.ts", source0),
            ("1.ts", source1),
            ("2.ts", source2),
            ("3.ts", source3));
        Assert.Equal(2, commonJs.ExitCode);
        Assert.Equal(
            Normalize($"""
                1.ts(1,14): error TS2823: {attributeMessage}
                1.ts(2,28): error TS2823: {attributeMessage}
                1.ts(3,28): error TS2823: {attributeMessage}
                2.ts(1,28): error TS2823: {attributeMessage}
                2.ts(2,38): error TS2823: {attributeMessage}
                3.ts(2,25): error TS1324: {secondArgumentMessage}
                3.ts(3,25): error TS1324: {secondArgumentMessage}
                3.ts(4,25): error TS1324: {secondArgumentMessage}
                3.ts(5,26): error TS1324: {secondArgumentMessage}
                3.ts(7,25): error TS1324: {secondArgumentMessage}
                3.ts(8,11): message TS1450: {argumentCountMessage}
                3.ts(9,25): error TS1324: {secondArgumentMessage}
                3.ts(10,25): error TS1324: {secondArgumentMessage}
                3.ts(10,50): error TS1009: Trailing comma not allowed.
                """),
            FormatDiagnostics(commonJs.Diagnostics));

        var esnext = CompileProject(
            """{"compilerOptions":{"target":"es2015","module":"esnext","declaration":true,"noEmit":true,"noErrorTruncation":true,"skipDefaultLibCheck":true},"files":["0.ts","1.ts","2.ts","3.ts"]}""",
            ("0.ts", source0),
            ("1.ts", source1),
            ("2.ts", source2),
            ("3.ts", source3));
        Assert.Equal(2, esnext.ExitCode);
        Assert.Equal(
            Normalize($"""
                3.ts(8,11): message TS1450: {argumentCountMessage}
                3.ts(9,11): message TS1450: {argumentCountMessage}
                """),
            FormatDiagnostics(esnext.Diagnostics));
    }

    [Theory]
    [InlineData("node16")]
    [InlineData("node18")]
    [InlineData("node20")]
    [InlineData("nodenext")]
    public void NodeNextCommonJsSubfolderReportsTopLevelAwait(string moduleKind)
    {
        var config = """{"compilerOptions":{"target":"es2022","module":"%MODULE%","strict":false,"declaration":true,"noEmit":true,"noErrorTruncation":true,"skipDefaultLibCheck":true},"files":["subfolder/index.ts","index.ts"]}"""
            .Replace("%MODULE%", moduleKind);
        var (diagnostics, exitCode) = CompileProject(
            config,
            ("subfolder/index.ts", "// cjs format file\nconst x = await 1;\nexport {x};\nfor await (const y of []) {}\n"),
            ("index.ts", "// esm format file\nconst x = await 1;\nexport {x};\nfor await (const y of []) {}\n"),
            ("package.json", "{\n    \"name\": \"package\",\n    \"private\": true,\n    \"type\": \"module\"\n}\n"),
            ("subfolder/package.json", "{\n    \"type\": \"commonjs\"\n}\n"));

        Assert.Equal(2, exitCode);
        Assert.Equal(
            Normalize("""
                subfolder/index.ts(2,11): error TS1309: The current file is a CommonJS module and cannot use 'await' at the top level.
                subfolder/index.ts(4,5): error TS1309: The current file is a CommonJS module and cannot use 'await' at the top level.
                """),
            FormatDiagnostics(diagnostics));
    }

    [Fact]
    public void DynamicImportPromiseContextuallyTypesThenCallback()
    {
        var (diagnostics, exitCode) = CompileProject(
            """{"compilerOptions":{"target":"es2020","module":"es2020","noEmit":true,"noErrorTruncation":true,"skipDefaultLibCheck":true},"files":["0.ts","1.ts"]}""",
            ("0.ts", "export function foo() { return \"foo\"; }\n"),
            ("1.ts", """
                import("./0");
                var p1 = import("./0");
                p1.then(zero => {
                    return zero.foo();
                })

                export var p2 = import("./0");

                function foo() {
                    const p2 = import("./0");
                }
                """ + "\n"));

        Assert.Equal(0, exitCode);
        Assert.Empty(diagnostics);
    }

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

    private static (CompiledDiagnostic[] Diagnostics, int ExitCode) CompileProject(
        string config,
        params (string Path, string Content)[] files)
    {
        using var project = TemporaryProject.Create(config, files);
        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);
        var diagnostics = result.Diagnostics
            .Select(diagnostic =>
            {
                var source = SourceText.FromFile(diagnostic.FilePath);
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
        return (diagnostics, CompilerExitCodes.FromResult(result, loaded.Options));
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v7-import-attrs", Guid.NewGuid().ToString("N"));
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
