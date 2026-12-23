using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TypeRelationsWave2Tests
{
    [Fact]
    public void PreservesOptionalModifiersThroughPickWithExcludedKeys()
    {
        const string source = """
            interface Base { path: string[]; message?: string; }
            interface A extends Base { code: "a"; value: number; }
            type Picked = Pick<A, Exclude<keyof A, "path">>;
            export const valid: Picked = { code: "a", value: 1 };
            export const wrong: Picked = { code: "b", value: 1 };
            export const missing: Picked = { code: "a" };
            """;

        var diagnostics = CompileCheck(source, strict: true);
        Assert.Equal([2322, 2741], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void RelatesUnionValuedDiscriminantToDiscriminatedUnion()
    {
        const string source = """
            declare const code: "a" | "b";
            type U = { code: "a"; a: number } | { code: "b"; b: number };
            export const ok: U = { code, a: 1, b: 2 };
            export const bad: U = { code, a: 1 };
            """;

        var diagnostics = CompileCheck(source, strict: true);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void RelatesOverloadedCallableSourceByMatchingSignature()
    {
        const string source = """
            declare const overloads: { (x: string): void; (x: number): void };
            export const ok: (x: number) => void = overloads;
            export const bad: (x: boolean) => void = overloads;
            """;

        var diagnostics = CompileCheck(source, strict: true);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void RecursiveStructuralAliasMaterializesWithoutExcessiveInstantiation()
    {
        const string source = """
            type Node<T> = { value: T; next: Node<T> | null };
            export const valid: Node<number> = { value: 1, next: null };
            export const invalid: Node<number> = { value: "x", next: null };
            """;

        var diagnostics = CompileCheck(source, strict: true);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void MaterializesKeyOfAliasDisplayWithoutDroppingLiteralUnion()
    {
        const string source = """
            type KeysExtendedBy<T, U> = keyof { [K in keyof T as U extends T[K] ? K : never]: T[K] };
            interface M { a: boolean; b: number }
            declare function f(x: KeysExtendedBy<M, number>): void;
            f("a");
            """;

        var diagnostics = CompileCheck(source, strict: true);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2345, diagnostic.Code);
        Assert.Equal("Argument of type '\"a\"' is not assignable to parameter of type '\"b\"'.", diagnostic.Message);
    }

    [Fact]
    public void KeepsUnknownIncompatibleWithDeferredGenericConditional()
    {
        const string source = """
            type Kind<F extends "a" | "b", T> = F extends "a" ? { a: T } : { b: T };
            declare function f<F extends "a" | "b">(x: Kind<F, number>): void;
            declare const value: unknown;
            export function run<F extends "a" | "b">() { f<F>(value); }
            """;

        var diagnostics = CompileCheck(source, strict: true);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2345, diagnostic.Code);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source, bool strict)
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-relations-wave2", Guid.NewGuid().ToString("N"));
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
