using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class RootDirImportReasonRegressionTests
{
    private const string SharedDep =
        "export const x: number = 1;\nexport type T = string;\n";

    [Fact]
    public void RootDirReportsAllStaticImportReasonsInConfigOrder()
    {
        foreach (var reversed in new[] { false, true })
        {
            var files = reversed
                ? """["src/main2.ts","src/main1.ts"]"""
                : """["src/main1.ts","src/main2.ts"]""";
            var result = Compile(
                $$"""
                {"compilerOptions":{"rootDir":"src","noEmit":true},"files":{{files}}}
                """,
                ("src/main1.ts", "import { x } from \"../shared/dep\";\nexport const a: number = x;\n"),
                ("src/main2.ts", "import { x } from \"../shared/dep\";\nexport const b: number = x;\n"),
                ("shared/dep.ts", "export const x: number = 1;\n"));

            var diagnostic = Assert.Single(result.Diagnostics, static item => item.Code == 6059);
            var file = result.Files.Single(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            Assert.Equal((1, 19), (position.Line + 1, position.Character + 1));
            Assert.Contains(reversed ? "main2.ts" : "main1.ts", diagnostic.FilePath, StringComparison.Ordinal);
            var first = diagnostic.Message.IndexOf("main2.ts", StringComparison.Ordinal);
            var second = diagnostic.Message.LastIndexOf("main1.ts", StringComparison.Ordinal);
            if (reversed)
            {
                Assert.True(first >= 0 && second > first);
            }
            else
            {
                Assert.True(first > second && second >= 0);
            }

            Assert.Contains("The file is in the program because:", diagnostic.Message, StringComparison.Ordinal);
            Assert.Contains("Imported via \"../shared/dep\" from file", diagnostic.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RootDirLocatesImportTypeSpecifier()
    {
        var result = Compile(
            """{"compilerOptions":{"rootDir":"src","noEmit":true,"module":"esnext","moduleResolution":"bundler"},"files":["src/main.ts"]}""",
            ("src/main.ts", "export type T = import(\"../shared/dep\").T;\n"),
            ("shared/dep.ts", "export type T = string;\n"));

        var diagnostic = Assert.Single(result.Diagnostics, static item => item.Code == 6059);
        Assert.EndsWith("main.ts", diagnostic.FilePath, StringComparison.OrdinalIgnoreCase);
        var file = result.Files.Single(candidate => candidate.Source.FilePath == diagnostic.FilePath);
        var position = file.Source.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal((1, 24), (position.Line + 1, position.Character + 1));
        Assert.Contains("shared/dep.ts", diagnostic.Message.Replace('\\', '/'), StringComparison.Ordinal);
    }

    [Fact]
    public void RootDirDoesNotDuplicateRuntimeDynamicImportReasons()
    {
        const string config =
            """{"compilerOptions":{"rootDir":"src","noEmit":true,"module":"esnext"},"files":["src/main.ts"]}""";
        var single = Compile(
            config,
            ("src/main.ts", "export async function load() {\n  return import(\"../shared/dep\");\n}\n"),
            ("shared/dep.ts", SharedDep));

        var diagnostic = Assert.Single(single.Diagnostics, static item => item.Code == 6059);
        var file = single.Files.Single(candidate => candidate.Source.FilePath == diagnostic.FilePath);
        var position = file.Source.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal((2, 17), (position.Line + 1, position.Character + 1));
        Assert.DoesNotContain("The file is in the program because:", diagnostic.Message, StringComparison.Ordinal);

        foreach (var reversed in new[] { false, true })
        {
            var files = reversed
                ? """["src/main2.ts","src/main1.ts"]"""
                : """["src/main1.ts","src/main2.ts"]""";
            var result = Compile(
                $$"""
                {"compilerOptions":{"rootDir":"src","noEmit":true,"module":"esnext"},"files":{{files}}}
                """,
                ("src/main1.ts", "export async function load1() { return import(\"../shared/dep\"); }\n"),
                ("src/main2.ts", "export async function load2() { return import(\"../shared/dep\"); }\n"),
                ("shared/dep.ts", SharedDep));

            diagnostic = Assert.Single(result.Diagnostics, static item => item.Code == 6059);
            file = result.Files.Single(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            position = file.Source.GetLinePosition(diagnostic.Span.Start);
            Assert.Equal((1, 47), (position.Line + 1, position.Character + 1));
            Assert.Equal(reversed ? "main2.ts" : "main1.ts", Path.GetFileName(diagnostic.FilePath));
            Assert.Equal(
                2,
                CountOccurrences(diagnostic.Message, "Imported via \"../shared/dep\" from file"));
            Assert.DoesNotContain("Imported via ../shared/dep", diagnostic.Message, StringComparison.Ordinal);
            AssertConfigOrder(diagnostic.Message, reversed);
        }

        var mixed = Compile(
            config,
            ("src/main.ts",
                "import { x } from \"../shared/dep\";\nexport const a: number = x;\n" +
                "export async function load() { return import(\"../shared/dep\"); }\n"),
            ("shared/dep.ts", SharedDep));
        diagnostic = Assert.Single(mixed.Diagnostics, static item => item.Code == 6059);
        Assert.Equal(
            2,
            CountOccurrences(diagnostic.Message, "Imported via \"../shared/dep\" from file"));
        Assert.DoesNotContain("Imported via ../shared/dep", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RootDirPreservesQuotedReasonsForImportTypeImporters()
    {
        foreach (var reversed in new[] { false, true })
        {
            var files = reversed
                ? """["src/main2.ts","src/main1.ts"]"""
                : """["src/main1.ts","src/main2.ts"]""";
            var result = Compile(
                $$"""
                {"compilerOptions":{"rootDir":"src","noEmit":true,"module":"esnext","moduleResolution":"bundler"},"files":{{files}}}
                """,
                ("src/main1.ts", "export type T1 = import(\"../shared/dep\").T;\n"),
                ("src/main2.ts", "export type T2 = import(\"../shared/dep\").T;\n"),
                ("shared/dep.ts", "export type T = string;\n"));

            var diagnostic = Assert.Single(result.Diagnostics, static item => item.Code == 6059);
            var file = result.Files.Single(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            Assert.Equal((1, 25), (position.Line + 1, position.Character + 1));
            Assert.Equal(reversed ? "main2.ts" : "main1.ts", Path.GetFileName(diagnostic.FilePath));
            Assert.Equal(
                2,
                CountOccurrences(diagnostic.Message, "Imported via \"../shared/dep\" from file"));
            Assert.DoesNotContain("Imported via ../shared/dep", diagnostic.Message, StringComparison.Ordinal);
            AssertConfigOrder(diagnostic.Message, reversed);
        }

        const string singleQuotedLine = "export type A = import( '../shared/dep' ).T;";
        var duplicate = Compile(
            """{"compilerOptions":{"rootDir":"src","noEmit":true,"module":"esnext","moduleResolution":"bundler"},"files":["src/main.ts"]}""",
            ("src/main.ts", singleQuotedLine + "\nexport type B = import( '../shared/dep' ).T;\n"),
            ("shared/dep.ts", "export type T = string;\n"));
        var duplicateDiagnostic = Assert.Single(duplicate.Diagnostics, static item => item.Code == 6059);
        var duplicateFile = duplicate.Files.Single(candidate => candidate.Source.FilePath == duplicateDiagnostic.FilePath);
        var duplicatePosition = duplicateFile.Source.GetLinePosition(duplicateDiagnostic.Span.Start);
        Assert.Equal(
            (1, singleQuotedLine.IndexOf('\'') + 1),
            (duplicatePosition.Line + 1, duplicatePosition.Character + 1));
        Assert.Equal(
            2,
            CountOccurrences(duplicateDiagnostic.Message, "Imported via '../shared/dep' from file"));
        Assert.DoesNotContain("Imported via ../shared/dep", duplicateDiagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RootDirPreservesQuotedReasonsForMixedStaticAndImportTypeImporters()
    {
        foreach (var reversed in new[] { false, true })
        {
            var files = reversed
                ? """["src/main2.ts","src/main1.ts"]"""
                : """["src/main1.ts","src/main2.ts"]""";
            var result = Compile(
                $$"""
                {"compilerOptions":{"rootDir":"src","noEmit":true,"module":"esnext","moduleResolution":"bundler"},"files":{{files}}}
                """,
                ("src/main1.ts", "import { x } from \"../shared/dep\";\nexport const a: number = x;\n"),
                ("src/main2.ts", "export type T = import(\"../shared/dep\").T;\n"),
                ("shared/dep.ts", SharedDep));

            var diagnostic = Assert.Single(result.Diagnostics, static item => item.Code == 6059);
            var file = result.Files.Single(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            Assert.Equal(
                reversed ? (1, 24) : (1, 19),
                (position.Line + 1, position.Character + 1));
            Assert.Equal(reversed ? "main2.ts" : "main1.ts", Path.GetFileName(diagnostic.FilePath));
            Assert.Equal(
                2,
                CountOccurrences(diagnostic.Message, "Imported via \"../shared/dep\" from file"));
            Assert.DoesNotContain("Imported via ../shared/dep", diagnostic.Message, StringComparison.Ordinal);
            AssertConfigOrder(diagnostic.Message, reversed);
        }
    }

    [Fact]
    public void RootDirIgnoresImportTextOutsideImportTypeAndCallSyntax()
    {
        const string config =
            """{"compilerOptions":{"rootDir":"src","noEmit":true},"files":["src/main.ts"]}""";
        string[] sources =
        [
            "// import(\"../shared/dep\")\nexport const x = 1;\n",
            "/* import(\"../shared/dep\") */\nexport const x = 1;\n",
            "export const s = 'import(\"../shared/dep\")';\n",
        ];
        foreach (var source in sources)
        {
            var result = Compile(
                config,
                ("src/main.ts", source),
                ("shared/dep.ts", SharedDep));
            Assert.DoesNotContain(result.Diagnostics, static item => item.Code == 6059);
        }
    }

    [Fact]
    public void RootDirOrdersTypeAndRuntimeImportReferencesBySourcePosition()
    {
        const string config =
            """{"compilerOptions":{"rootDir":"src","noEmit":true,"module":"esnext","moduleResolution":"bundler"},"files":["src/main.ts"]}""";
        (string Source, int Column)[] cases =
        [
            (
                "export async function load() { return import('../shared/dep'); }\n" +
                "export type T = import('../shared/dep').T;\n",
                46),
            (
                "export type T = import('../shared/dep').T;\n" +
                "export async function load() { return import('../shared/dep'); }\n",
                24),
        ];
        foreach (var (source, column) in cases)
        {
            var result = Compile(
                config,
                ("src/main.ts", source),
                ("shared/dep.ts", SharedDep));
            var diagnostic = Assert.Single(result.Diagnostics, static item => item.Code == 6059);
            var file = result.Files.Single(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            Assert.Equal((1, column), (position.Line + 1, position.Character + 1));
            Assert.Equal(
                2,
                CountOccurrences(diagnostic.Message, "Imported via '../shared/dep' from file"));
            Assert.DoesNotContain("Imported via ../shared/dep", diagnostic.Message, StringComparison.Ordinal);
        }

        var staticAfterType = Compile(
            config,
            ("src/main.ts",
                "export type T = import('../shared/dep').T;\n" +
                "import { x } from '../shared/dep';\nexport const a: number = x;\n"),
            ("shared/dep.ts", SharedDep));
        var staticDiagnostic = Assert.Single(staticAfterType.Diagnostics, static item => item.Code == 6059);
        var staticFile = staticAfterType.Files.Single(
            candidate => candidate.Source.FilePath == staticDiagnostic.FilePath);
        var staticPosition = staticFile.Source.GetLinePosition(staticDiagnostic.Span.Start);
        Assert.Equal((2, 19), (staticPosition.Line + 1, staticPosition.Character + 1));
        Assert.Equal(
            2,
            CountOccurrences(staticDiagnostic.Message, "Imported via '../shared/dep' from file"));
    }

    [Fact]
    public void RootDirCollectsNestedImportTypesAndIgnoresSpeculativeParses()
    {
        const string config =
            """{"compilerOptions":{"rootDir":"src","noEmit":true,"module":"esnext","moduleResolution":"bundler"},"files":["src/main.ts"]}""";
        const string nestedSource =
            "export type A = Array<import(\"../shared/dep\").T>;\n" +
            "export type B = { p: import(\"../shared/dep\").T };\n" +
            "export function f(x: import(\"../shared/dep\").T): import(\"../shared/dep\").T { return x; }\n" +
            "export type C = typeof import(\"../shared/dep\");\n" +
            "export type D = { [K in \"p\"]: import(\"../shared/dep\").T };\n";
        var nested = Compile(
            config,
            ("src/main.ts", nestedSource),
            ("shared/dep.ts", SharedDep));
        var nestedDiagnostic = Assert.Single(nested.Diagnostics, static item => item.Code == 6059);
        var nestedFile = nested.Files.Single(candidate => candidate.Source.FilePath == nestedDiagnostic.FilePath);
        var nestedPosition = nestedFile.Source.GetLinePosition(nestedDiagnostic.Span.Start);
        Assert.Equal((1, 30), (nestedPosition.Line + 1, nestedPosition.Character + 1));
        Assert.Equal(
            6,
            CountOccurrences(nestedDiagnostic.Message, "Imported via \"../shared/dep\" from file"));
        Assert.DoesNotContain("Imported via ../shared/dep", nestedDiagnostic.Message, StringComparison.Ordinal);

        const string speculativeSource =
            "export declare const f: any;\n" +
            "export const result = f < import('../shared/dep') > 0;\n";
        var speculative = Compile(
            config,
            ("src/main.ts", speculativeSource),
            ("shared/dep.ts", SharedDep));
        var speculativeDiagnostic = Assert.Single(speculative.Diagnostics, static item => item.Code == 6059);
        var speculativeFile = speculative.Files.Single(
            candidate => candidate.Source.FilePath == speculativeDiagnostic.FilePath);
        var speculativePosition = speculativeFile.Source.GetLinePosition(speculativeDiagnostic.Span.Start);
        Assert.Equal((2, 34), (speculativePosition.Line + 1, speculativePosition.Character + 1));
        Assert.DoesNotContain(
            "The file is in the program because:",
            speculativeDiagnostic.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void LocatedRootDirDiagnosticDoesNotSuppressSemanticDiagnostics()
    {
        var result = Compile(
            """{"compilerOptions":{"rootDir":"src","noEmit":true,"strict":true,"module":"esnext","moduleResolution":"bundler"},"files":["src/main.ts"]}""",
            ("src/main.ts",
                "export type T = import(\"../shared/dep\").T;\n" +
                "export const bad: number = \"s\";\n" +
                "import { missing } from \"./does-not-exist\";\nexport { missing };\n"),
            ("shared/dep.ts", "export type T = string;\n"));

        Assert.Contains(result.Diagnostics, static item => item.Code == 6059);
        Assert.Contains(result.Diagnostics, static item => item.Code == 2322);
        Assert.Contains(result.Diagnostics, static item => item.Code == 2307);
    }

    private static void AssertConfigOrder(string message, bool reversed)
    {
        var first = message.IndexOf(reversed ? "main2.ts" : "main1.ts", StringComparison.Ordinal);
        var second = message.IndexOf(reversed ? "main1.ts" : "main2.ts", StringComparison.Ordinal);
        Assert.True(first >= 0 && second > first);
    }

    private static int CountOccurrences(string value, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = value.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    private static CompilationResult Compile(string config, params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-rootdir-import-reasons",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
