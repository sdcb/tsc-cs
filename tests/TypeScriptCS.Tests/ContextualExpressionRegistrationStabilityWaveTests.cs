using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ContextualExpressionRegistrationStabilityWaveTests
{
    [Fact]
    public void PreservesContextualTypesAcrossNestedFunctionsArraysAndConditionals()
    {
        const string source = """
            interface Settings {
              transform: (value: string) => number;
              format: (value: string) => string;
              items: Array<{
                enabled: boolean;
                render: (value: number) => string;
              }>;
              choose: (flag: boolean) => (value: string) => number;
              fallback: ((value: number) => string) | null;
            }
            const settings: Settings = {
              transform: (value) => value.length,
              format: function (value) { return value.trim(); },
              items: [
                { enabled: true, render: (value) => value.toFixed() },
                { enabled: false, render: (value) => `${value}` },
              ],
              choose: (flag) =>
                flag
                  ? (value) => value.length
                  : (value) => value.trim().length,
              fallback: null ?? ((value) => value.toFixed(2)),
            };
            const length: number = settings.transform("ok");
            const formatted: string = settings.format("ok");
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ReportsErrorsFromNestedContextualFunctionsArraysAndConditionals()
    {
        const string source = """
            interface Settings {
              transform: (value: string) => number;
              format: (value: string) => string;
              items: Array<{
                enabled: boolean;
                render: (value: number) => string;
              }>;
              choose: (flag: boolean) => (value: string) => number;
              fallback: ((value: number) => string) | null;
            }
            const broken: Settings = {
              transform: (value) => value.missing,
              format: function (value) { return value.missing; },
              items: [
                { enabled: true, render: (value) => value.missing },
              ],
              choose: (flag) =>
                flag
                  ? (value) => value.missing
                  : (value) => value.trim().length,
              fallback: null ?? ((value) => value.missing),
            };
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            new[]
            {
                (12, 31, 2339, "Property 'missing' does not exist on type 'string'."),
                (13, 43, 2339, "Property 'missing' does not exist on type 'string'."),
                (15, 47, 2339, "Property 'missing' does not exist on type 'number'."),
                (19, 26, 2339, "Property 'missing' does not exist on type 'string'."),
                (21, 39, 2339, "Property 'missing' does not exist on type 'number'."),
            },
            diagnostics);
    }

    [Fact]
    public void AggregateArgumentsKeepDescendantContextsWhileRemovingRootRegistration()
    {
        const string source = """
            interface Box<T> { value: T; fixed: string }
            interface CallbackBox<T> { callback: (value: T) => T }
            declare function unbox<T>(box: Box<T>): T;
            declare function identityBox<T, B extends Box<T>>(box: B): B;
            declare function resolve<T>(box: CallbackBox<T>): T;
            declare function mapFirst<T>(items: Array<(value: T) => T>): T;
            declare const ArrayBox: new <T>(items: Array<(value: T) => T>) => T;

            const withExtra = unbox({ value: "ok", fixed: "yes", extra: true });
            const inferred: string = withExtra;
            const narrowedFixed: "yes" = identityBox({ value: "ok", fixed: "yes" }).fixed;
            const mismatched = unbox({ value: "ok", fixed: 1 });
            const resolved = resolve({ callback: (value) => value });
            const mapped = mapFirst([(value) => value, (value) => value]);
            const constructed = new ArrayBox([(value) => value, (value) => value]);
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            new[]
            {
                (9, 54, 2353),
                (12, 41, 2322),
            },
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            new[]
            {
                "Object literal may only specify known properties, and 'extra' does not exist in type 'Box<string>'.",
                "Type '1' is not assignable to type 'string'.",
            },
            diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
    }

    [Fact]
    public void RepeatedTopLevelChecksKeepContextualDiagnosticsStable()
    {
        const string source = """
            interface Config {
              handler: (value: string) => number;
              nested: { next: (value: number) => string };
            }
            const config: Config = {
              handler: (value) => value.missing,
              nested: { next: (value) => value.missing },
            };
            """;

        var first = CompileCheck(source);
        var second = CompileCheck(source);
        Assert.Equal(
            new[]
            {
                (6, 29, 2339, "Property 'missing' does not exist on type 'string'."),
                (7, 36, 2339, "Property 'missing' does not exist on type 'number'."),
            },
            first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void OverwrittenReduceCallbackContextUsesLatestOverloadRegistration()
    {
        const string validSource = """
            interface NonEmptyArray<A> extends Array<A> { 0: A }
            declare const values: NonEmptyArray<string>;
            const first = values.reduce((acc, value) => acc + value);
            const checked: string = first;
            """;

        Assert.Empty(CompileCheck(validSource));

        const string invalidSource = """
            interface NonEmptyArray<A> extends Array<A> { 0: A }
            declare const values: NonEmptyArray<string>;
            const first = values.reduce((acc, value) => acc.missing);
            """;

        Assert.Equal(
            new[]
            {
                (3, 49, 2339, "Property 'missing' does not exist on type 'string'."),
            },
            CompileCheck(invalidSource));
    }

    [Fact]
    public void ParserRecoveryNodesInContextualLiteralsPreserveDiagnostics()
    {
        const string source = """
            interface Broken {
              choose: (flag: boolean) => string;
              list: number[];
            }
            const broken: Broken = {
              choose: (flag) => flag ? "ok",
              list: [1, ,],
            };
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            new[]
            {
                (6, 32, 1005, "':' expected."),
            },
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-contextual-registration-stability",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Span.Length)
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
}
