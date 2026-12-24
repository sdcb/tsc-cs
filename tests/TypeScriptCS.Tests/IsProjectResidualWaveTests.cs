using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class IsProjectResidualWaveTests
{
    [Fact]
    public void BigIntTypedArraysAllowOmittedDefaultTypeArgument()
    {
        const string program = """
            export function isBigInt64(value: unknown): value is BigInt64Array { return false; }
            export function isBigUint64(value: unknown): value is BigUint64Array { return false; }
            const int64: BigInt64Array = new BigInt64Array();
            const uint64: BigUint64Array = new BigUint64Array();
            """;

        var (result, diagnostics) = CompileCheck(program, GlobalArrayAugmentations);
        Assert.Empty(Describe(result, diagnostics));
    }

    [Fact]
    public void IntlNamespaceMergesTargetLibraryAugmentations()
    {
        const string program = """
            const options: Intl.ListFormatOptions = { style: 'long', type: 'conjunction' };
            const formatter: Intl.ListFormat = new Intl.ListFormat('en', options);
            const formatted: string = formatter.format(['first', 'second']);
            export { formatted };
            """;

        var (result, diagnostics) = CompileCheck(program);
        Assert.Empty(Describe(result, diagnostics));
    }

    [Fact]
    public void ArrayPrototypeSomeIsAssignableToStrictBooleanPredicateMethod()
    {
        const string program = """
            type Predicate = (value: unknown) => boolean;
            type ArrayMethod = (
                function_: (value: unknown, index: number, array: unknown[]) => boolean,
                thisArgument?: unknown,
            ) => boolean;
            declare function predicateOnArray(method: ArrayMethod, predicate: Predicate, values: unknown[]): boolean;
            export function checkSome(predicate: Predicate): boolean {
                return predicateOnArray(Array.prototype.some, predicate, []);
            }
            """;

        var (result, diagnostics) = CompileCheck(program);
        Assert.Empty(Describe(result, diagnostics));
    }

    [Fact]
    public void ConditionalReadonlyArrayMapContextuallyTypesCallback()
    {
        const string program = """
            type Predicate = (value: unknown) => boolean;
            declare function isNamed(value: unknown): value is string;
            declare const predicate: Predicate | readonly Predicate[];
            const predicates = Array.isArray(predicate)
                ? predicate as readonly Predicate[]
                : [predicate as Predicate];
            const names = predicates.map(singlePredicate => isNamed(singlePredicate.name) ? singlePredicate.name : 'predicate');
            export { names };
            """;

        var (result, diagnostics) = CompileCheck(program);
        var predicateType = result.Files[0].Semantics.Values["predicates"].Type;
        Assert.Equal("readonly Predicate[]", predicateType.DisplayName);
        Assert.Empty(Describe(result, diagnostics));
    }

    private const string GlobalArrayAugmentations = """
        interface RelativeIndexable<T> {
            at(index: number): T | undefined;
        }
        interface Array<T> extends RelativeIndexable<T> {}
        interface ReadonlyArray<T> extends RelativeIndexable<T> {}
        interface BigInt64Array extends RelativeIndexable<bigint> {}
        interface BigUint64Array extends RelativeIndexable<bigint> {}
        """;

    private static (CompilationResult Result, IReadOnlyList<Diagnostic> Diagnostics) CompileCheck(
        string program,
        string? globalDeclarations = null)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
            },
            ["files"] = globalDeclarations is null ? new[] { "index.ts" } : new[] { "index.ts", "globals.d.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-is-residual-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), program);
            if (globalDeclarations is not null)
            {
                File.WriteAllText(Path.Combine(directory, "globals.d.ts"), globalDeclarations);
            }
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var diagnostics = result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
            return (result, diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (int Line, int Column, int Code, string Message)[] Describe(
        CompilationResult result,
        IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Select(diagnostic =>
        {
            var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
        }).ToArray();
}
