using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TypeRelationsWave3Tests
{
    [Fact]
    public void ReportsExactMappedTemplateIndexDiagnostics()
    {
        const string source = """
            type Mapped2<K extends string> = { [P in K as `get${P}`]: { a: P } };
            function f2<K extends string>(obj: Mapped2<K>, key: `get${K}`) {
                const x: { a: K } = obj[key];
            }
            type Mapped3<K extends string> = { [P in K as Uppercase<P>]: { a: P } };
            function f3<K extends string>(obj: Mapped3<K>, key: Uppercase<K>) {
                const x: { a: K } = obj[key];
            }
            type Mapped6<K extends string> = { [P in K as `_${P}`]: P };
            function f6<K extends string>(obj: Mapped6<K>, key: keyof Mapped6<K>) {
                let s: `_${string}` = obj[key];
            }
            type Foo<T extends string> = { [RemappedT in T as `get${RemappedT}`]: RemappedT };
            const get = <T extends string>(t: T, foo: Foo<T>): T => foo[`get${t}`];
            type ObjectWithUnderscoredKeys<K extends string> = { [k in K as `_${k}`]: true };
            function genericTest<K extends string>(objectWithUnderscoredKeys: ObjectWithUnderscoredKeys<K>, key: K) {
                const shouldBeTrue: true = objectWithUnderscoredKeys[`_${key}`];
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322, 2322, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            [
                "Type 'Mapped2<K>[`get${K}`]' is not assignable to type '{ a: K; }'.\n" +
                "  Type 'Mapped2<K>[`get${string}`]' is not assignable to type '{ a: K; }'.",
                "Type 'Mapped3<K>[Uppercase<K>]' is not assignable to type '{ a: K; }'.\n" +
                "  Type 'Mapped3<K>[Uppercase<string>]' is not assignable to type '{ a: K; }'.\n" +
                "    Type 'Mapped3<K>[string]' is not assignable to type '{ a: K; }'.",
                "Type 'Mapped6<K>[keyof Mapped6<K>]' is not assignable to type '`_${string}`'.\n" +
                "  Type 'Mapped6<K>[`_${string}`]' is not assignable to type '`_${string}`'.",
                "Type 'Foo<T>[`get${T}`]' is not assignable to type 'T'.\n" +
                "  'T' could be instantiated with an arbitrary type which could be unrelated to 'Foo<T>[`get${T}`]'.",
                "Type 'ObjectWithUnderscoredKeys<K>[`_${K}`]' is not assignable to type 'true'.\n" +
                "  Type 'ObjectWithUnderscoredKeys<K>[`_${string}`]' is not assignable to type 'true'.",
            ],
            diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
    }

    [Fact]
    public void ReportsExactApparentMappedTypeRelationChain()
    {
        const string source = """
            type Obj = { [s: string]: number };
            type foo = <T>(target: { [K in keyof T]: T[K] }) => void;
            type bar = <U extends string[]>(source: { [K in keyof U]: Obj[K] }) => void;
            declare let f: foo;
            declare let b: bar;
            b = f;
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal(
            "Type 'foo' is not assignable to type 'bar'.\n" +
            "  Types of parameters 'target' and 'source' are incompatible.\n" +
            "    Type '{ [K in keyof U]: Obj[K]; }' is not assignable to type '{ [K in keyof U]: U[K]; }'.\n" +
            "      Type 'Obj[K]' is not assignable to type 'U[K]'.\n" +
            "        Type 'Obj' is not assignable to type 'U'.\n" +
            "          'U' could be instantiated with an arbitrary type which could be unrelated to 'Obj'.",
            diagnostic.Message);
    }

    [Fact]
    public void RelatesFunctionAndConstructableTypesToBuiltinFunctionOnly()
    {
        const string source = """
            declare const generic: <T extends readonly any[]>(...args: T) => T;
            declare const regular: (...args: readonly unknown[]) => any;
            export const a: Function = generic;
            export const b: Function = regular;
            export const bad: Function = 1;
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'number' is not assignable to type 'Function'.", diagnostic.Message);
    }

    [Fact]
    public void RelatesInputSignaturesToRestAnyConstructor()
    {
        const string source = """
            abstract class Empty { constructor(...args: any[]) {} }
            abstract class Marked { marker!: string; constructor(...args: any[]) {} }
            interface ErrorLike { new (message?: string): Error; }
            interface BadConstructor { new (): { value: number }; }
            type EmptyCtor = new (...args: any[]) => Empty;
            type MarkedCtor = new (...args: any[]) => Marked;
            declare const errorCtor: ErrorLike;
            declare const badCtor: BadConstructor;
            export const ok: EmptyCtor = errorCtor;
            export const bad: MarkedCtor = badCtor;
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains(diagnostic.Code, new[] { 2322, 2741 });
    }

    [Fact]
    public void KeepsDistinctUnconstrainedTypeParametersIncompatible()
    {
        const string source = """
            export function reject<T, U>(source: T, target: U) {
                target = source;
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.StartsWith("Type 'T' is not assignable to type 'U'.", diagnostic.Message);
    }

    [Fact]
    public void KeepsShadowedUnconstrainedTypeParametersIncompatible()
    {
        const string source = """
            export function outer<T>(x: T) {
                function inner<T>(y: T) {
                    const z: T = x;
                    return z;
                }
                return inner;
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains(diagnostic.Code, new[] { 2322, 2719 });
        Assert.Contains("T", diagnostic.Message);
    }

    [Fact]
    public void AcceptsObjectForOpenRecordButRejectsConcreteMappedTarget()
    {
        const string source = """
            const accept = <K extends PropertyKey, T>(record: Record<K, T>, key: K): T => record[key];
            const value: number = accept({ a: 1 }, "a");
            declare const unknownObject: object;
            const bad: { [P in "a"]: number } = unknownObject;
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains(diagnostic.Code, new[] { 2322, 2741 });
        Assert.StartsWith("Type 'object' is not assignable to type", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["noEmit"] = true,
                ["strict"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-relations-wave3", Guid.NewGuid().ToString("N"));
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


