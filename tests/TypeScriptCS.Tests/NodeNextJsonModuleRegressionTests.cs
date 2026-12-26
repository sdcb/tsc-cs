using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Text;
using System.Text;

namespace TypeScriptCS.Tests;

public sealed class NodeNextJsonModuleRegressionTests
{
    private const string Ts2823 =
        "Import attributes are only supported when the '--module' option is set to 'esnext', 'node18', 'node20', 'nodenext', or 'preserve'.";

    private const string Ts2856 =
        "Import attributes are not allowed on statements that compile to CommonJS 'require' calls.";

    private const string Ts2857 =
        "Import attributes cannot be used with type-only imports or exports.";

    private const string DoubleQuotesExpected =
        "String literal with double quotes expected.";

    private const string UnterminatedStringLiteral =
        "Unterminated string literal.";

    private const string PropertyValueExpected =
        "Property value can only be string literal, numeric literal, 'true', 'false', 'null', object literal or array literal.";

    private const string ConfigJson = """
        {
          "version": 1
        }
        """;

    private const string MainMts =
        "import { oops } from \"not.json\"; // Ok\n" +
        "import moreOops from \"actually-json\"; // Error in nodenext\n" +
        "import typed from \"actually-json/typed\"; // Error in nodenext\n" +
        "\n" +
        "import config from \"./config.json\" with { type: \"json\" }; // Ok\n" +
        "import { default as config1 } from \"./config.json\" with { type: \"json\" }; // Ok\n" +
        "import config2 from \"./config.json\"; // Error in nodenext, no attribute\n" +
        "import type config2Type from \"./config.json\"; // Ok, type-only\n" +
        "import type config2Type2 from \"./config.json\" with { type: \"json\" }; // Error, import attributes not allowed on type-only imports\n" +
        "import { version } from \"./config.json\" with { type: \"json\" }; // Error, named import\n" +
        "import * as config3 from \"./config.json\" with { type: \"json\" };\n" +
        "config3.version; // Error\n" +
        "config3.default; // Ok\n";

    private const string LooseyCts =
        "import config from \"./config.json\" with { type: \"json\" }; // Error\n" +
        "import config2 from \"./config.json\"; // Ok\n" +
        "import { version } from \"./config.json\"; // Ok\n" +
        "import * as config3 from \"./config.json\";\n" +
        "config3.version; // Ok\n" +
        "config3.default; // Error\n";

    [Theory]
    [InlineData("node16")]
    [InlineData("node18")]
    [InlineData("node20")]
    [InlineData("nodenext")]
    public void NodeModulesJsonDiagnosticsMatchOracle(string moduleKind)
    {
        var diagnostics = CompileNodeModulesJson(moduleKind);

        if (moduleKind == "node16")
        {
            Assert.Equal(
                ExpectedDiagnostics(
                    ("loosey.cts", 1, 36, 2823, Ts2823),
                    ("loosey.cts", 6, 9, 2339, "Property 'default' does not exist on type '{ version: number; }'."),
                    ("main.mts", 5, 36, 2823, Ts2823),
                    ("main.mts", 6, 52, 2823, Ts2823),
                    ("main.mts", 9, 47, 2823, Ts2823),
                    ("main.mts", 10, 10, 1544, "Named imports from a JSON file into an ECMAScript module are not allowed when 'module' is set to 'Node16'."),
                    ("main.mts", 10, 41, 2823, Ts2823),
                    ("main.mts", 11, 42, 2823, Ts2823),
                    ("main.mts", 12, 9, 2339, "Property 'version' does not exist on type '{ default: { version: number; }; }'.")),
                FormatDiagnostics(diagnostics));
            return;
        }

        var displayName = moduleKind switch
        {
            "node18" => "Node18",
            "node20" => "Node20",
            _ => "NodeNext",
        };
        var missingAttribute = $"Importing a JSON file into an ECMAScript module requires a 'type: \"json\"' import attribute when 'module' is set to '{displayName}'.";
        var namedImport = $"Named imports from a JSON file into an ECMAScript module are not allowed when 'module' is set to '{displayName}'.";
        Assert.Equal(
            ExpectedDiagnostics(
                ("loosey.cts", 1, 36, 2856, Ts2856),
                ("loosey.cts", 6, 9, 2339, "Property 'default' does not exist on type '{ version: number; }'."),
                ("main.mts", 2, 22, 1543, missingAttribute),
                ("main.mts", 3, 19, 1543, missingAttribute),
                ("main.mts", 7, 21, 1543, missingAttribute),
                ("main.mts", 9, 47, 2857, Ts2857),
                ("main.mts", 10, 10, 1544, namedImport),
                ("main.mts", 12, 9, 2339, "Property 'version' does not exist on type '{ default: { version: number; }; }'.")),
            FormatDiagnostics(diagnostics));
    }

    [Theory]
    [InlineData("node16")]
    [InlineData("node18")]
    [InlineData("node20")]
    [InlineData("nodenext")]
    public void DefaultAndNamedJsonImportsKeepJsonValueShape(string moduleKind)
    {
        const string esmSource =
            "import config from \"./config.json\" with { type: \"json\" };\n" +
            "import { default as config1 } from \"./config.json\" with { type: \"json\" };\n" +
            "import { version } from \"./config.json\" with { type: \"json\" };\n" +
            "const a: number = config.version;\n" +
            "const b: number = config1.version;\n" +
            "const c: number = version;\n" +
            "void [a, b, c];\n";
        const string cjsSource =
            "import config from \"./config.json\" with { type: \"json\" };\n" +
            "import config2 from \"./config.json\";\n" +
            "import { version } from \"./config.json\";\n" +
            "const a: number = config.version;\n" +
            "const b: number = config2.version;\n" +
            "const c: number = version;\n" +
            "void [a, b, c];\n";

        var diagnostics = CompileProject(
            CreateConfig(moduleKind, """["main.mts", "loosey.cts"]"""),
            ("config.json", ConfigJson),
            ("main.mts", esmSource),
            ("loosey.cts", cjsSource));

        if (moduleKind == "node16")
        {
            Assert.Equal(
                ExpectedDiagnostics(
                    ("loosey.cts", 1, 36, 2823, Ts2823),
                    ("main.mts", 1, 36, 2823, Ts2823),
                    ("main.mts", 2, 52, 2823, Ts2823),
                    ("main.mts", 3, 10, 1544, "Named imports from a JSON file into an ECMAScript module are not allowed when 'module' is set to 'Node16'."),
                    ("main.mts", 3, 41, 2823, Ts2823)),
                FormatDiagnostics(diagnostics));
            return;
        }

        var displayName = moduleKind switch
        {
            "node18" => "Node18",
            "node20" => "Node20",
            _ => "NodeNext",
        };
        Assert.Equal(
            ExpectedDiagnostics(
                ("loosey.cts", 1, 36, 2856, Ts2856),
                ("main.mts", 3, 10, 1544, $"Named imports from a JSON file into an ECMAScript module are not allowed when 'module' is set to '{displayName}'.")),
            FormatDiagnostics(diagnostics));
    }

    [Theory]
    [InlineData("node16")]
    [InlineData("node18")]
    [InlineData("node20")]
    [InlineData("nodenext")]
    public void JsonNamespaceDefaultPropertyShapesMatchOracle(string moduleKind)
    {
        const string esmSource =
            "import pkg from \"./data.json\" with { type: \"json\" };\n" +
            "export const name = pkg.name;\n" +
            "import * as ns from \"./data.json\" with { type: \"json\" };\n" +
            "export const thing = ns;\n" +
            "export const name2 = ns.default.name;\n";
        const string cjsSource =
            "import pkg from \"./data.json\";\n" +
            "export const name = pkg.name;\n" +
            "import * as ns from \"./data.json\";\n" +
            "export const thing = ns;\n" +
            "export const name2 = ns.default.name;\n";

        var diagnostics = CompileProject(
            CreateConfig(moduleKind, """["index.mts", "index.cts"]"""),
            ("data.json", """
                {
                  "name": "pkg",
                  "version": "0.0.1",
                  "default": "misedirection"
                }
                """),
            ("index.mts", esmSource),
            ("index.cts", cjsSource));

        if (moduleKind == "node16")
        {
            Assert.Equal(2, diagnostics.Length);
            Assert.All(diagnostics, static diagnostic => Assert.Equal(2823, diagnostic.Code));
            return;
        }

        Assert.Empty(diagnostics);
    }

    private static CompiledDiagnostic[] CompileNodeModulesJson(string moduleKind)
    {
        return CompileProject(
            CreateConfig(
                moduleKind,
                """["node_modules/not.json/index.d.ts", "node_modules/actually-json/typed.d.json.ts", "main.mts", "loosey.cts"]"""),
            ("node_modules/not.json/package.json", """
                {
                  "name": "not.json",
                  "version": "1.0.0",
                  "type": "module",
                  "exports": "./index.js"
                }
                """),
            ("node_modules/not.json/index.d.ts", "export function oops(json: string): any;\n"),
            ("node_modules/actually-json/package.json", """
                {
                  "name": "actually-json",
                  "version": "1.0.0",
                  "type": "module",
                  "exports": {
                    ".": "./index.json",
                    "./typed": "./typed.d.json.ts"
                  }
                }
                """),
            ("node_modules/actually-json/index.json", "{}"),
            ("node_modules/actually-json/typed.d.json.ts", "declare const _default: {};\nexport default _default;\n"),
            ("config.json", ConfigJson),
            ("main.mts", MainMts),
            ("loosey.cts", LooseyCts));
    }

    [Fact]
    public void InvalidJsonUsesTs1327AndTs1328DiagnosticCodes()
    {
        const string config = """
            { "compilerOptions": { "resolveJsonModule": true, "noEmit": true }, "files": ["data.json"] }
            """;

        Assert.Equal(
            [new CompiledDiagnostic("data.json", 1, 2, 1327, "String literal with double quotes expected.")],
            CompileProject(config, ("data.json", "{a:1}")));
        Assert.Equal(
            [new CompiledDiagnostic(
                "data.json",
                1,
                4,
                1328,
                "Property value can only be string literal, numeric literal, 'true', 'false', 'null', object literal or array literal.")],
            CompileProject(config, ("data.json", "[1,,2]")));

        Assert.Equal(
            [new CompiledDiagnostic("data.json", 1, 6, 1327, "String literal with double quotes expected.")],
            CompileProject(config, ("data.json", "{\"a\":'b'}")));
        Assert.Equal(
            [
                new CompiledDiagnostic("data.json", 1, 2, 1327, "String literal with double quotes expected."),
                new CompiledDiagnostic("data.json", 1, 6, 1327, "String literal with double quotes expected."),
            ],
            CompileProject(config, ("data.json", "['a','b']")));
        Assert.Equal(
            [
                new CompiledDiagnostic("data.json", 1, 6, 1327, "String literal with double quotes expected."),
                new CompiledDiagnostic("data.json", 1, 9, 1002, "Unterminated string literal."),
            ],
            CompileProject(config, ("data.json", "{\"a\":'b}")));
    }

    [Fact]
    public void SingleQuotedJsonKeysAndValuesReportEachString()
    {
        const string config = """
            { "compilerOptions": { "resolveJsonModule": true, "noEmit": true }, "files": ["data.json"] }
            """;

        Assert.Equal(
            [
                new CompiledDiagnostic("data.json", 1, 2, 1327, DoubleQuotesExpected),
                new CompiledDiagnostic("data.json", 1, 6, 1327, DoubleQuotesExpected),
            ],
            CompileProject(config, ("data.json", "{'a':'b'}")));
        Assert.Equal(
            [
                new CompiledDiagnostic("data.json", 1, 2, 1327, DoubleQuotesExpected),
                new CompiledDiagnostic("data.json", 1, 6, 1327, DoubleQuotesExpected),
                new CompiledDiagnostic("data.json", 1, 10, 1327, DoubleQuotesExpected),
                new CompiledDiagnostic("data.json", 1, 14, 1327, DoubleQuotesExpected),
            ],
            CompileProject(config, ("data.json", "{'a':'b','c':'d'}")));
        Assert.Equal(
            [
                new CompiledDiagnostic("data.json", 1, 2, 1327, DoubleQuotesExpected),
                new CompiledDiagnostic("data.json", 1, 8, 1327, DoubleQuotesExpected),
            ],
            CompileProject(config, ("data.json", "{'a':1,'b':2}")));
        Assert.Equal(
            [new CompiledDiagnostic("data.json", 1, 2, 1327, DoubleQuotesExpected)],
            CompileProject(config, ("data.json", "{'a\\'b':1}")));
    }

    [Fact]
    public void UnterminatedSingleQuotedJsonRecoveryMatchesOracle()
    {
        const string config = """
            { "compilerOptions": { "resolveJsonModule": true, "noEmit": true }, "files": ["data.json"] }
            """;

        Assert.Equal(
            [
                new CompiledDiagnostic("data.json", 1, 2, 1327, DoubleQuotesExpected),
                new CompiledDiagnostic("data.json", 1, 6, 1327, DoubleQuotesExpected),
                new CompiledDiagnostic("data.json", 1, 9, 1002, UnterminatedStringLiteral),
            ],
            CompileProject(config, ("data.json", "['a','b]")));
        Assert.Equal(
            [
                new CompiledDiagnostic("data.json", 1, 6, 1327, DoubleQuotesExpected),
                new CompiledDiagnostic("data.json", 1, 8, 1002, UnterminatedStringLiteral),
                new CompiledDiagnostic("data.json", 2, 1, 1005, "',' expected."),
                new CompiledDiagnostic("data.json", 2, 3, 1002, UnterminatedStringLiteral),
                new CompiledDiagnostic("data.json", 2, 3, 1005, "':' expected."),
                new CompiledDiagnostic("data.json", 2, 3, 1328, PropertyValueExpected),
            ],
            CompileProject(config, ("data.json", "{\"a\":'b\n\"}")));
        Assert.Equal(
            [
                new CompiledDiagnostic("data.json", 1, 6, 1327, DoubleQuotesExpected),
                new CompiledDiagnostic("data.json", 1, 8, 1002, UnterminatedStringLiteral),
                new CompiledDiagnostic("data.json", 2, 1, 1005, "',' expected."),
                new CompiledDiagnostic("data.json", 2, 3, 1002, UnterminatedStringLiteral),
                new CompiledDiagnostic("data.json", 2, 3, 1005, "':' expected."),
                new CompiledDiagnostic("data.json", 2, 3, 1328, PropertyValueExpected),
            ],
            CompileProject(config, ("data.json", "{\"a\":'b\r\n\"}")));
        Assert.Equal(
            [
                new CompiledDiagnostic("data.json", 1, 6, 1327, DoubleQuotesExpected),
                new CompiledDiagnostic("data.json", 1, 9, 1126, "Unexpected end of text."),
            ],
            CompileProject(config, ("data.json", "{\"a\":'b\\")));
        Assert.Equal(
            [
                new CompiledDiagnostic("data.json", 1, 2, 1327, DoubleQuotesExpected),
                new CompiledDiagnostic("data.json", 1, 7, 1002, UnterminatedStringLiteral),
                new CompiledDiagnostic("data.json", 1, 7, 1328, PropertyValueExpected),
            ],
            CompileProject(config, ("data.json", "{'a:1}")));
    }

    [Fact]
    public void BomPrefixedJsonModulePreservesTypeChecking()
    {
        const string config = """
            { "compilerOptions": { "module": "esnext", "moduleResolution": "bundler", "resolveJsonModule": true, "strict": true, "noEmit": true }, "files": ["main.ts"] }
            """;
        using var project = TemporaryProject.Create(
            config,
            ("main.ts", "import data from \"./data.json\"; export const n: number = data.x;\n"),
            ("data.json", "{\"x\":\"bad\"}"));
        byte[] payload = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{\"x\":\"bad\"}")];
        File.WriteAllBytes(Path.Combine(project.Directory, "data.json"), payload);

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    private static string CreateConfig(string moduleKind, string filesJson) => $$"""
        {
          "compilerOptions": {
            "target": "es2022",
            "module": "{{moduleKind}}",
            "resolveJsonModule": true,
            "noEmit": true,
            "noErrorTruncation": true,
            "skipDefaultLibCheck": true
          },
          "files": {{filesJson}}
        }
        """;

    private static string ExpectedDiagnostics(params (string File, int Line, int Column, int Code, string Message)[] records) =>
        string.Join("\n", records.Select(static record => $"{record.File}({record.Line},{record.Column}): error TS{record.Code}: {record.Message}"));

    private static string FormatDiagnostics(IReadOnlyList<CompiledDiagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(static diagnostic => $"{diagnostic.File}({diagnostic.Line},{diagnostic.Column}): error TS{diagnostic.Code}: {diagnostic.Message}"));

    private static CompiledDiagnostic[] CompileProject(
        string config,
        params (string Path, string Content)[] files)
    {
        using var project = TemporaryProject.Create(config, files);
        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);
        return result.Diagnostics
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
                    diagnostic.Code,
                    diagnostic.Message);
            })
            .OrderBy(static diagnostic => diagnostic.File, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Line)
            .ThenBy(static diagnostic => diagnostic.Column)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ThenBy(static diagnostic => diagnostic.Message, StringComparer.Ordinal)
            .ToArray();
    }

    private sealed record CompiledDiagnostic(string File, int Line, int Column, int Code, string Message);

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "typescriptcs-nodenext-json-module",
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

