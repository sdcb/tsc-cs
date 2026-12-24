using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5MappedTypeRelationsRegressionTests
{
    [Fact]
    public void GenericIndexedAccessesMatchOracleDiagnostics()
    {
        const string source = """
            function f1<T>(x: T, k: keyof T) {
                return x[k];
            }
            
            function f2<T, K extends keyof T>(x: T, k: K) {
                return x[k];
            }
            
            function f3<T, U extends T>(x: T, y: U, k: keyof T) {
                x[k] = y[k];
                y[k] = x[k];
            }
            
            function f4<T, U extends T, K extends keyof T>(x: T, y: U, k: K) {
                x[k] = y[k];
                y[k] = x[k];
            }
            
            function f5<T, U extends T>(x: T, y: U, k: keyof U) {
                x[k] = y[k];
                y[k] = x[k];
            }
            
            function f6<T, U extends T, K extends keyof U>(x: T, y: U, k: K) {
                x[k] = y[k];
                y[k] = x[k];
            }
            
            function f10<T>(x: T, y: Partial<T>, k: keyof T) {
                x[k] = y[k];
                y[k] = x[k];
            }
            
            function f11<T, K extends keyof T>(x: T, y: Partial<T>, k: K) {
                x[k] = y[k];
                y[k] = x[k];
            }
            
            function f12<T, U extends T>(x: T, y: Partial<U>, k: keyof T) {
                x[k] = y[k];
                y[k] = x[k];
            }
            
            function f13<T, U extends T, K extends keyof T>(x: T, y: Partial<U>, k: K) {
                x[k] = y[k];
                y[k] = x[k];
            }
            
            function f20<T>(x: T, y: Readonly<T>, k: keyof T) {
                x[k] = y[k];
                y[k] = x[k];
            }
            
            function f21<T, K extends keyof T>(x: T, y: Readonly<T>, k: K) {
                x[k] = y[k];
                y[k] = x[k];
            }
            
            function f22<T, U extends T>(x: T, y: Readonly<U>, k: keyof T) {
                x[k] = y[k];
                y[k] = x[k];
            }
            
            function f23<T, U extends T, K extends keyof T>(x: T, y: Readonly<U>, k: K) {
                x[k] = y[k];
                y[k] = x[k];
            }
            """;

        Assert.Equal(
            [
                (11, 5, 2322, "Type 'T[keyof T]' is not assignable to type 'U[keyof T]'.\n  Type 'T' is not assignable to type 'U'.\n    'U' could be instantiated with an arbitrary type which could be unrelated to 'T'."),
                (16, 5, 2322, "Type 'T[K]' is not assignable to type 'U[K]'.\n  Type 'T' is not assignable to type 'U'.\n    'U' could be instantiated with an arbitrary type which could be unrelated to 'T'."),
                (20, 5, 2536, "Type 'keyof U' cannot be used to index type 'T'."),
                (21, 12, 2536, "Type 'keyof U' cannot be used to index type 'T'."),
                (25, 5, 2536, "Type 'K' cannot be used to index type 'T'."),
                (26, 12, 2536, "Type 'K' cannot be used to index type 'T'."),
                (30, 5, 2322, "Type 'T[keyof T] | undefined' is not assignable to type 'T[keyof T]'.\n  'T[keyof T]' could be instantiated with an arbitrary type which could be unrelated to 'T[keyof T] | undefined'."),
                (35, 5, 2322, "Type 'T[K] | undefined' is not assignable to type 'T[K]'.\n  'T[K]' could be instantiated with an arbitrary type which could be unrelated to 'T[K] | undefined'."),
                (40, 5, 2322, "Type 'U[keyof T] | undefined' is not assignable to type 'T[keyof T]'.\n  'T[keyof T]' could be instantiated with an arbitrary type which could be unrelated to 'U[keyof T] | undefined'."),
                (41, 5, 2322, "Type 'T[keyof T]' is not assignable to type 'U[keyof T] | undefined'.\n  Type 'T[string] | T[number] | T[symbol]' is not assignable to type 'U[keyof T] | undefined'.\n    Type 'T[string]' is not assignable to type 'U[keyof T] | undefined'."),
                (45, 5, 2322, "Type 'U[K] | undefined' is not assignable to type 'T[K]'.\n  'T[K]' could be instantiated with an arbitrary type which could be unrelated to 'U[K] | undefined'."),
                (46, 5, 2322, "Type 'T[K]' is not assignable to type 'U[K] | undefined'.\n  Type 'T[keyof T]' is not assignable to type 'U[K] | undefined'.\n    Type 'T[string] | T[number] | T[symbol]' is not assignable to type 'U[K] | undefined'.\n      Type 'T[string]' is not assignable to type 'U[K] | undefined'."),
                (51, 5, 2542, "Index signature in type 'Readonly<T>' only permits reading."),
                (56, 5, 2542, "Index signature in type 'Readonly<T>' only permits reading."),
                (61, 5, 2322, "Type 'T[keyof T]' is not assignable to type 'U[keyof T]'.\n  Type 'T' is not assignable to type 'U'.\n    'U' could be instantiated with an arbitrary type which could be unrelated to 'T'."),
                (61, 5, 2542, "Index signature in type 'Readonly<U>' only permits reading."),
                (66, 5, 2322, "Type 'T[K]' is not assignable to type 'U[K]'.\n  Type 'T' is not assignable to type 'U'.\n    'U' could be instantiated with an arbitrary type which could be unrelated to 'T'."),
                (66, 5, 2542, "Index signature in type 'Readonly<U>' only permits reading."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void ValidGenericIndexedAndHomomorphicMappedAccessesRemainAccepted()
    {
        const string source = """
            function f1<T>(x: T, k: keyof T) {
                return x[k];
            }
            
            function f2<T, K extends keyof T>(x: T, k: K) {
                return x[k];
            }
            
            function f10<T>(x: T, y: Partial<T>, k: keyof T) {
                y[k] = x[k];
            }
            
            function f20<T>(x: T, y: Readonly<T>, k: keyof T) {
                x[k] = y[k];
            }
            
            type Item = { name: string; };
            type ItemMap = { [x: string]: Item; };
            
            function f50<T extends ItemMap>(obj: T, key: keyof T) {
                let item: Item = obj[key];
                return obj[key].name;
            }
            
            function f51<T extends ItemMap, K extends keyof T>(obj: T, key: K) {
                let item: Item = obj[key];
                return obj[key].name;
            }
            
            function f81<T, K extends keyof T>(t: T, k: K): Partial<T[K]> {
                return t[k];
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strictNullChecks"] = true,
                ["declaration"] = true,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-mapped-relations", Guid.NewGuid().ToString("N"));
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
                    var prefix = source[..Math.Clamp(diagnostic.Span.Start, 0, source.Length)];
                    var line = 1;
                    var lastLineStart = 0;
                    for (var i = 0; i < prefix.Length; i++)
                    {
                        if (prefix[i] == '\n')
                        {
                            line++;
                            lastLineStart = i + 1;
                        }
                    }

                    return (line, prefix.Length - lastLineStart + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}


