using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ContextualArrowReturnWave11Tests
{
    [Fact]
    public void InfersUnannotatedArrowReturnInsteadOfBranchCheckingContextualReturn()
    {
        const string source = """
            interface Foo<T = unknown> { value: T }
            interface Bar<T> { foo: Foo<T> }
            declare const Foo: new () => Foo;
            const f: <T>(x: T) => Bar<T> = (x) => {
              return true ? { foo: new Foo() } : ({} as any);
            };
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void RejectsUnannotatedArrowWhenInferredReturnMismatchesAssignment()
    {
        const string source = """
            const f: () => number = () => { return "hello"; };
            """;

        var diagnostic = Assert.Single(CompileCheck(source, strict: true));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("() => string", diagnostic.Message);
    }

    [Fact]
    public void PreservesPromiseChainingAfterInferredAsyncArrowReturn()
    {
        const string source = """
            const result = Promise.resolve()
              .then(async () => {
                const syncPairs: any[] = [];
                return syncPairs;
              })
              .then((syncPairs) => syncPairs.length);
            const checked: Promise<number> = result;
            const blockResult = Promise.resolve(1).then((value) => {
              return value + 1;
            });
            const checkedBlock: Promise<number> = blockResult;
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void DefersConditionalObjectLiteralMismatchToWholeExpression()
    {
        const string source = """
            declare const cond: boolean;
            const x: { a: number } = cond ? { a: "wrong" } : { a: 1 };
            """;

        var diagnostic = Assert.Single(CompileCheck(source, strict: true));
        Assert.Equal(2322, diagnostic.Code);
        Assert.StartsWith("Type '{ a: string; } | { a: number; }' is not assignable to type '{ a: number; }'.", diagnostic.Message);
    }

    [Fact]
    public void ChecksAnnotatedConditionalReturnBranchesWithoutDuplicateReturnError()
    {
        const string source = """
            function f(): { a: number } {
              return true ? { a: "wrong" } : { a: 1 };
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source, strict: true));
        Assert.Equal((2, 19, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void ReportsConditionalArgumentMismatchAtTheArgumentExpression()
    {
        const string source = """
            declare const cond: boolean;
            declare function take(value: { a: number }): void;
            take(cond ? { a: "wrong" } : { a: 1 });
            """;

        var diagnostic = Assert.Single(CompileCheck(source, strict: true));
        Assert.Equal((3, 6, 2345), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.StartsWith("Argument of type '{ a: string; } | { a: number; }'", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source, bool strict)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
                ["strict"] = strict,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-arrow-return-wave11", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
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
}
