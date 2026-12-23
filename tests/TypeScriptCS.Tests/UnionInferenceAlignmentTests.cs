using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class UnionInferenceAlignmentTests
{
    [Fact]
    public void InfersFlatMapElementFromStructuralReadonlyArrayMember()
    {
        const string source = """
            declare function flatMap<T, U>(
              values: readonly T[],
              callback: (value: T) => U | readonly U[]
            ): U[];
            declare function toText(value: number): string;
            declare const values: number[];
            const inferred = flatMap(values, (value) => [toText(value)]);
            const strings: string[] = inferred;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void RejectsWrongFlatMapElementType()
    {
        const string source = """
            declare function flatMap<T, U>(
              values: readonly T[],
              callback: (value: T) => U | readonly U[]
            ): U[];
            declare function toText(value: number): string;
            declare const values: number[];
            const inferred = flatMap(values, (value) => [toText(value)]);
            const wrong: number[] = inferred;
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("string[]", diagnostic.Message);
    }

    [Fact]
    public void StructuralUnionMemberMatchesBeforeNakedTypeVariableAcrossSourceUnion()
    {
        const string source = """
            declare function choose<U>(value: U | readonly U[]): U;
            declare const input: string | string[];
            const inferred = choose(input);
            const chosen: string = inferred;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NakedUnionVariableReceivesOnlyUnmatchedSourceConstituents()
    {
        const string source = """
            declare function choose<U>(value: U | readonly U[]): U;
            declare const input: string | string[];
            const inferred = choose(input);
            const wrong: number = inferred;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = """
            {
              "compilerOptions": {
                "target": "es2019",
                "strict": true,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["index.ts"]
            }
            """;
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-union-inference", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
