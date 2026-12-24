using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ReverseMappedIntersectionContextualWaveTests
{
    [Fact]
    public void HeldoutReverseMappedIntersectionInference2HasNoDiagnostics()
    {
        const string source = """
            type Results<T> = {
              [K in keyof T]: {
                data: T[K];
                onSuccess: (data: T[K]) => void;
              };
            };

            type Errors<E> = {
              [K in keyof E]: {
                error: E[K];
                onError: (data: E[K]) => void;
              };
            };

            declare function withTupleLike<T extends { 0: unknown }, E extends { 0: unknown }>(
              arg: Results<T> & Errors<E>
            ): [T, E];

            const res = withTupleLike([
              {
                data: "foo",
                onSuccess: (dataArg) => {
                  dataArg;
                },
                error: 404,
                onError: (errorArg) => {
                  errorArg;
                },
              },
              {
                data: true,
                onSuccess: (dataArg) => {
                  dataArg;
                },
                error: 500,
                onError: (errorArg) => {
                  errorArg;
                },
              },
            ]);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void HttpCallbacksInferTupleElementDataAndErrorTypes()
    {
        const string source = """
            type Results<T> = {
              [K in keyof T]: {
                data: T[K];
                onSuccess: (data: T[K]) => void;
              };
            };

            type Errors<E> = {
              [K in keyof E]: {
                error: E[K];
                onError: (data: E[K]) => void;
              };
            };

            declare function http<T extends { 0: unknown }, E extends { 0: unknown }>(
              arg: Results<T> & Errors<E>
            ): [T, E];

            const result: [[string, boolean], [number, number]] = http([
              {
                data: "ok",
                onSuccess: (dataArg) => {
                  const dataProbe: never = dataArg;
                  dataArg;
                },
                error: 503,
                onError: (errorArg) => {
                  const errorProbe: string = errorArg;
                  errorArg;
                },
              },
              {
                data: true,
                onSuccess: (dataArg) => {
                  const dataProbe: never = dataArg;
                  dataArg;
                },
                error: 500,
                onError: (errorArg) => {
                  const errorProbe: string = errorArg;
                  errorArg;
                },
              },
            ]);
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code));
        Assert.Contains("Type 'string' is not assignable to type 'never'.", diagnostics[0].Message);
        Assert.Contains("Type 'number' is not assignable to type 'string'.", diagnostics[1].Message);
        Assert.Contains("Type 'boolean' is not assignable to type 'never'.", diagnostics[2].Message);
        Assert.Contains("Type 'number' is not assignable to type 'string'.", diagnostics[3].Message);
        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code == 7006);
    }

    [Fact]
    public void ObjectLiteralReverseMappedIntersectionContextuallyTypesCallbacks()
    {
        const string source = """
            type Results<T> = {
              [K in keyof T]: {
                data: T[K];
                onSuccess: (data: T[K]) => void;
              };
            };

            type Errors<E> = {
              [K in keyof E]: {
                error: E[K];
                onError: (data: E[K]) => void;
              };
            };

            declare function withKeyedObj<T, E>(arg: Results<T> & Errors<E>): [T, E];

            const res: [{ a: string; b: boolean }, { a: number; b: number }] = withKeyedObj({
              a: {
                data: "foo",
                onSuccess: (dataArg) => {
                  dataArg;
                },
                error: 404,
                onError: (errorArg) => {
                  errorArg;
                },
              },
              b: {
                data: true,
                onSuccess: (dataArg) => {
                  dataArg;
                },
                error: 500,
                onError: (errorArg) => {
                  errorArg;
                },
              },
            });
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ConcreteMappedIntersectionArrayLiteralGetsContextualTypes()
    {
        const string source = """
            type Results<T> = {
              [K in keyof T]: {
                data: T[K];
                onSuccess: (data: T[K]) => void;
              };
            };

            type Errors<E> = {
              [K in keyof E]: {
                error: E[K];
                onError: (data: E[K]) => void;
              };
            };

            declare function takeConcrete(arg: Results<[string, boolean]> & Errors<[number, number]>): void;

            takeConcrete([
              {
                data: "foo",
                onSuccess: (dataArg) => {
                  dataArg;
                },
                error: 404,
                onError: (errorArg) => {
                  errorArg;
                },
              },
              {
                data: true,
                onSuccess: (dataArg) => {
                  dataArg;
                },
                error: 500,
                onError: (errorArg) => {
                  errorArg;
                },
              },
            ]);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void UncontextualizedCallbackStillReportsImplicitAny()
    {
        const string source = """
            const callback = (untyped) => untyped;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(7006, diagnostic.Code);
        Assert.Equal("Parameter 'untyped' implicitly has an 'any' type.", diagnostic.Message);
    }

    [Fact]
    public void AnyArgumentOverridesContextualReverseMappedReturnInference()
    {
        const string source = """
            declare function stringifyPair<T extends readonly [any, any]>(
              arr: T
            ): { -readonly [K in keyof T]: string };
            let value: [any, any] = stringifyPair(void 0 as any);
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'string[]' is not assignable to type '[any, any]'.", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2015",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true,
                "types": []
              },
              "files": ["index.ts"]
            }
            """;

        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-reverse-mapped-wave", Guid.NewGuid().ToString("N"));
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

