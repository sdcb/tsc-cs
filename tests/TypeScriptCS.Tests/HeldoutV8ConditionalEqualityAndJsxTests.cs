using System.Text;
using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV8ConditionalEqualityAndJsxTests
{
    [Fact]
    public void ConditionalEqualityOnLiteralObjectsReportsTs2839()
    {
        const string source = """
            const a = { a: 1 }
            const b = [1]

            if ({ a: 1 } === { a: 1 }) {
            }
            if ([1] === [1]) {
            }
            if (a === { a: 1 }) {
            }
            if (b === [1]) {
            }
            if ({ a: 1 } === a) {
            }
            if ([1] === b) {
            }

            if ({ a: 1 } !== { a: 1 }) {
            }
            if ([1] !== [1]) {
            }
            if (a !== { a: 1 }) {
            }
            if (b !== [1]) {
            }
            if ({ a: 1 } !== a) {
            }
            if ([1] !== b) {
            }

            if ({ a: 1 } == { a: 1 }) {
            }
            if ([1] == [1]) {
            }
            if (a == { a: 1 }) {
            }
            if (b == [1]) {
            }
            if ({ a: 1 } == a) {
            }
            if ([1] == b) {
            }

            if ({ a: 1 } != { a: 1 }) {
            }
            if ([1] != [1]) {
            }
            if (a != { a: 1 }) {
            }
            if (b != [1]) {
            }
            if ({ a: 1 } != a) {
            }
            if ([1] != b) {
            }
            """;

        var diagnostics = CompileCheck(source, target: "es2015", strict: false);
        Assert.Equal(
            [4, 6, 8, 10, 12, 14, 17, 19, 21, 23, 25, 27, 30, 32, 34, 36, 38, 40, 43, 45, 47, 49, 51, 53],
            diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal((5, 2839), (diagnostic.Column, diagnostic.Code)));
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal(
                diagnostic.Line is 17 or 19 or 21 or 23 or 25 or 27 or 43 or 45 or 47 or 49 or 51 or 53
                    ? "This condition will always return 'true' since JavaScript compares objects by reference, not value."
                    : "This condition will always return 'false' since JavaScript compares objects by reference, not value.",
                diagnostic.Message));
    }

    [Fact]
    public void ConditionalEqualityIncludesOtherLiteralObjectKindsAndJsRestriction()
    {
        const string source = """
            declare const a: any;
            if ({ x: 1 } == a) {}
            if ([1] != a) {}
            if (/a/ === a) {}
            if (function () {} !== a) {}
            if (class {} == a) {}
            """;

        var diagnostics = CompileCheck(source, target: "es2015", strict: false);
        Assert.Equal([2, 3, 4, 5, 6], diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal((5, 2839), (diagnostic.Column, diagnostic.Code)));
        Assert.Equal(
            [false, true, false, true, false],
            diagnostics.Select(static diagnostic => diagnostic.Message.Contains("'true'", StringComparison.Ordinal)).ToArray());

        const string javaScript = """
            if ({ a: 1 } === { a: 1 }) {}
            if ({ a: 1 } == { a: 1 }) {}
            if ([1] !== [1]) {}
            if ([1] != [1]) {}
            """;
        var javaScriptDiagnostics = CompileRaw(javaScript, "probe.js");
        Assert.Equal(
            [(1, 5, 2839), (3, 5, 2839)],
            javaScriptDiagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            [
                "This condition will always return 'false' since JavaScript compares objects by reference, not value.",
                "This condition will always return 'true' since JavaScript compares objects by reference, not value.",
            ],
            javaScriptDiagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
    }

    [Fact]
    public void TsxElementResolution12MatchesOracleDiagnostics()
    {
        const string source = """
            declare namespace JSX {
                interface Element { }
                interface ElementAttributesProperty { pr: any; }
                interface IntrinsicElements { }
            }

            interface Obj1type {
                new(n: string): any;
            }
            declare var Obj1: Obj1type;
            <Obj1 x={10} />; // OK

            interface Obj2type {
                new(n: string): { q?: number; pr: any };
            }
            declare var Obj2: Obj2type;
            <Obj2 x={10} />; // OK

            interface Obj3type {
                new(n: string): { x: number; };
            }
            declare var Obj3: Obj3type;
            <Obj3 x={10} />; // Error
            var attributes: any;
            <Obj3 {...attributes} />; // Error
            <Obj3 {...{}} />; // OK

            interface Obj4type {
                new(n: string): { x: number; pr: { x: number; } };
            }
            declare var Obj4: Obj4type;
            <Obj4 x={10} />; // OK
            <Obj4 x={'10'} />; // Error
            """;

        var diagnostics = CompileCheck(source, target: "es2015", strict: false, jsx: "preserve", fileName: "file.tsx");
        Assert.Equal(
            [
                (23, 1, 2607, "JSX element class does not support attributes because it does not have a 'pr' property."),
                (25, 1, 2607, "JSX element class does not support attributes because it does not have a 'pr' property."),
                (26, 1, 2607, "JSX element class does not support attributes because it does not have a 'pr' property."),
                (33, 7, 2322, "Type 'string' is not assignable to type 'number'."),
            ],
            diagnostics);
    }

    [Fact]
    public void MappedTypeWithCombinedTypeMappersReports2322OnDeclarationName()
    {
        const string source = """
            // Repro from #13351

            type Meta<T, A> = {
                readonly[P in keyof T]: {
                    value: T[P];
                    also: A;
                    readonly children: Meta<T[P], A>;
                };
            }

            interface Input {
                x: string;
                y: number;
            }

            declare const output: Meta<Input, boolean>;

            const shouldFail: { important: boolean } = output.x.children;
            """;

        var diagnostic = Assert.Single(CompileCheck(source, target: "es2015", strict: false));
        Assert.Equal(
            (18, 7, 2322, "Type 'string' is not assignable to type '{ important: boolean; }'."),
            diagnostic);
    }

    [Fact]
    public void TopLevelInitializerMismatchUsesDeclarationNameSpan()
    {
        const string source = """
            const value: string = 42;
            let other: string = 42;
            """;

        var diagnostics = CompileCheck(source, target: "es2022", strict: false);
        Assert.Equal(
            [
                (1, 7, 2322, "Type 'number' is not assignable to type 'string'."),
                (2, 5, 2322, "Type 'number' is not assignable to type 'string'."),
            ],
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        string target,
        bool? strict,
        string? jsx = null,
        string fileName = "index.ts")
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = target,
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (strict.HasValue)
        {
            compilerOptions["strict"] = strict.Value;
        }

        if (jsx is not null)
        {
            compilerOptions["jsx"] = jsx;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { fileName },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v8-equality-jsx", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, fileName), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (int Line, int Column, int Code, string Message)[] CompileRaw(string source, string path)
    {
        var text = SourceText.FromUtf8(Encoding.UTF8.GetBytes(source), path);
        var syntaxDiagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(text, syntaxDiagnostics);
        Assert.Empty(syntaxDiagnostics.Diagnostics);
        var checkerDiagnostics = new DiagnosticBag();
        _ = new Checker(syntax, checkerDiagnostics).Check();
        return checkerDiagnostics.Diagnostics
            .OrderBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .Select(diagnostic =>
            {
                var position = text.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }
}
