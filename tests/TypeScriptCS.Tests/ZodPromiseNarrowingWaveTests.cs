using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ZodPromiseNarrowingWaveTests
{
    [Fact]
    public void NarrowsGlobalPromiseInBothBranches()
    {
        const string source = """
            interface ParsePayload<T> {
              value: T;
              issues: string[];
            }

            declare const result: ParsePayload<unknown> | Promise<ParsePayload<unknown>>;
            if (result instanceof Promise) {
              result.then;
              const pending: Promise<ParsePayload<unknown>> = result;
            } else {
              result.value;
              result.issues;
              const sync: ParsePayload<unknown> = result;
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void NarrowsAfterEarlyThrowAndReturn()
    {
        const string source = """
            interface ParsePayload<T> {
              value: T;
              issues: string[];
            }

            function unwrap(result: ParsePayload<unknown> | Promise<ParsePayload<unknown>>): ParsePayload<unknown> {
              if (result instanceof Promise) {
                throw new Error("unexpected async result");
              }
              result.value;
              result.issues;
              return result;
            }

            function fromBranch(result: ParsePayload<unknown> | Promise<ParsePayload<unknown>>): ParsePayload<unknown> {
              if (result instanceof Promise) {
                return { value: undefined, issues: [] };
              }
              return result;
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void NarrowsClassInstanceofAndContinuesAfterReturn()
    {
        const string source = """
            class Dog {
              bark(): string { return "woof"; }
            }
            class Cat {
              meow(): string { return "meow"; }
            }
            class Base<T> {
              read(): T | null { return null; }
            }
            class EmptyChild<T> extends Base<T> {}

            function sound(animal: Dog | Cat): string {
              if (animal instanceof Dog) {
                const dog: Dog = animal;
                return animal.bark();
              }
              const cat: Cat = animal;
              return animal.meow();
            }

            function readBase(value: Base<unknown>): unknown {
              if (value instanceof EmptyChild) {
                return value.read();
              }
              return value.read();
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void NarrowsUnknownAndConstructSignatureTargets()
    {
        const string source = """
            class Dog {
              bark(): string { return "woof"; }
            }
            class Cat {
              meow(): string { return "meow"; }
            }
            interface DogConstructor {
              new (): Dog;
            }

            declare const output: unknown;
            if (output instanceof Promise) {
              const pending: Promise<unknown> = output;
            } else {
              const stillUnknown: unknown = output;
            }

            declare const DogCtor: DogConstructor;
            declare const animal: Dog | Cat;
            if (animal instanceof DogCtor) {
              animal.bark();
            } else {
              animal.meow();
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void KeepsMissingPropertyDiagnosticsInNarrowedBranches()
    {
        const string source = """
            interface ParsePayload<T> {
              value: T;
              issues: string[];
            }

            declare const result: ParsePayload<unknown> | Promise<ParsePayload<unknown>>;
            if (result instanceof Promise) {
              result.issues;
            } else {
              result.missing;
            }
            """;

        var diagnostics = CompileCheck(source, strict: true);
        Assert.Equal([2339, 2339], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Promise<ParsePayload<unknown>>", diagnostics[0].Message);
        Assert.Contains("ParsePayload<unknown>", diagnostics[1].Message);
    }

    [Fact]
    public void ReportsMissingPropertyAfterNarrowingUnknownToPromise()
    {
        const string source = """
            declare const output: unknown;
            if (output instanceof Promise) {
              output.notAPromiseMember;
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source, strict: true));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("Promise<any>", diagnostic.Message);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source, bool strict)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2022",
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (strict)
        {
            compilerOptions["strict"] = true;
        }

        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-zod-promise-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics.OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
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
