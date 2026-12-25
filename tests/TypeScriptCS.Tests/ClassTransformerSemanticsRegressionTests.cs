using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ClassTransformerSemanticsRegressionTests
{
    [Fact]
    public void ReportsOnlyFirstBadArgumentAndUsesFlagOrderForUnionErrors()
    {
        const string source = """
            declare function consume(a: string, b: number, c: boolean): void;
            consume(undefined, undefined, undefined);
            declare const mixed: string | number;
            const bad: boolean = mixed;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2345, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            "Argument of type 'undefined' is not assignable to parameter of type 'string'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Type 'string | number' is not assignable to type 'boolean'.\n" +
            "  Type 'string' is not assignable to type 'boolean'.",
            diagnostics[1].Message);
    }

    [Fact]
    public void EvolvingAnyAndLogicalOrPreserveUnassignedBranches()
    {
        const string source = """
            declare const flag: boolean;
            function leaf(value: number): void {}
            function evolving(values: number[]) {
              let x;
              if (flag) {
                x = values.find(value => value > 0);
                x = 1;
              }
              leaf(x);
              let y;
              if (flag) y = 1;
              else y = ("a" as any);
              leaf(y);
            }
            function logicalOr(): number[] {
              let items: number[];
              if (flag) items = [];
              const selected = items || [];
              return selected.length > 0 ? items : selected;
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2345, 2454, 2454], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            "Argument of type 'number | undefined' is not assignable to parameter of type 'number'.\n" +
            "  Type 'undefined' is not assignable to type 'number'.",
            diagnostics[0].Message);
        Assert.All(
            diagnostics.Skip(1),
            static diagnostic => Assert.Equal("Variable 'items' is used before being assigned.", diagnostic.Message));
    }

    [Fact]
    public void MapCallbackReturnOverridesProvisionalContextWhilePreservingLiterals()
    {
        const string source = """
            declare const values: { name?: string }[];
            const a: string[] = values.map(value => value.name);
            const b: "a"[] = ["a"].map(value => "a");
            const c: { a: 1 }[] = [1].map(value => ({ a: 1 }));
            const d: string[] = values.map(value => value.name ?? "");
            declare function id<T>(callback: () => T): () => T;
            const e: () => "a" = id(() => "a");
            const f: () => string = id(() => "a" as string | undefined);
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            "Type '(string | undefined)[]' is not assignable to type 'string[]'.\n" +
            "  Type 'string | undefined' is not assignable to type 'string'.\n" +
            "    Type 'undefined' is not assignable to type 'string'.",
            diagnostics[0].Message);
        Assert.Equal(
            "Type '() => string | undefined' is not assignable to type '() => string'.\n" +
            "  Type 'string | undefined' is not assignable to type 'string'.\n" +
            "    Type 'undefined' is not assignable to type 'string'.",
            diagnostics[1].Message);
    }

    [Fact]
    public void NullishDiagnosticsMatchEntityOptionalAndChainedMethodSemantics()
    {
        const string source = """
            declare let x: { a?: { b: number } };
            x.a.b;
            declare const maybe: { nested: { text: string } } | undefined;
            (maybe?.nested).text;
            declare const config: { present: number } | undefined;
            config?.missing;
            declare const map: Map<string, { f(n: number): void }>;
            map.get("k").f(undefined);
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([18048, 2532, 2339, 2532, 2345], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal("'x.a' is possibly 'undefined'.", diagnostics[0].Message);
        Assert.Equal("Object is possibly 'undefined'.", diagnostics[1].Message);
        Assert.Contains("Property 'missing' does not exist", diagnostics[2].Message);
        Assert.Equal("Object is possibly 'undefined'.", diagnostics[3].Message);
        Assert.Equal(
            "Argument of type 'undefined' is not assignable to parameter of type 'number'.",
            diagnostics[4].Message);
    }

    [Fact]
    public void GenericConstraintFallbackConstructSignaturesAndOverloadFailuresAlign()
    {
        const string source = """
            type Plain = Record<string, any>;
            type ClassConstructor<T> = { new (...args: any[]): T };
            interface Item { target: Function; propertyName?: string; options: object }
            declare class Transformer {
              convert<T extends Plain, V extends Array<any>>(cls: ClassConstructor<T>, plain: V): T[];
              convert<T extends Plain, V>(cls: ClassConstructor<T>, plain: V): T;
            }
            declare const transformer: Transformer;
            function deserialize<T>(cls: ClassConstructor<T>, value: T): T {
              return transformer.convert(cls, value);
            }
            declare function find<T extends { target: Function; propertyName: string }>(
              metadatas: Map<Function, Map<string, T>>, target: Function, propertyName: string): T;
            declare const metadatas: Map<Function, Map<string, Item>>;
            function findOne(target: Function, propertyName: string): Item {
              return find(metadatas, target, propertyName);
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2769, 2741, 2345], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Type 'Record<string, any>[]' is not assignable to type 'T'.", diagnostics[0].Message);
        Assert.Contains("Argument of type 'ClassConstructor<T>'", diagnostics[1].Message);
        Assert.Contains("Property 'options' is missing", diagnostics[2].Message);
        Assert.Contains("Argument of type 'Map<Function, Map<string, Item>>'", diagnostics[3].Message);
        Assert.Contains("Type 'Item' is not assignable to type '{ target: Function; propertyName: string; }'", diagnostics[3].Message);
    }

    [Fact]
    public void NonIterableSpreadUsesTs2488WithoutCascadingArgumentError()
    {
        const string source = """
            declare function push<T>(items: T[], ...values: T[]): void;
            declare const values: string[] | undefined;
            push([], ...values);
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2488, diagnostic.Code);
        Assert.Equal(
            "Type 'string[] | undefined' must have a '[Symbol.iterator]()' method that returns an iterator.",
            diagnostic.Message);
    }

    [Fact]
    public void MissingNodeGlobalSuggestsAddingNodeToExplicitTypesList()
    {
        var diagnostic = Assert.Single(CompileCheck("const value = Buffer;"));
        Assert.Equal(2591, diagnostic.Code);
        Assert.Equal(
            "Cannot find name 'Buffer'. Do you need to install type definitions for node? " +
            "Try `npm i --save-dev @types/node` and then add 'node' to the types field in your tsconfig.",
            diagnostic.Message);
    }

    [Fact]
    public void GenericOverloadSelfCallAcceptsTypeParameterArrayUnionWithoutStrictNullChecks()
    {
        const string source = """
            class Transformer {
              instanceToPlain<T extends Record<string, any>>(object: T): number;
              instanceToPlain<T extends Record<string, any>>(object: T[]): number[];
              instanceToPlain<T>(object: T | T[]): number | number[] {
                return this.instanceToPlain(object);
              }
            }
            void Transformer;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2018", strict: false));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2018",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-class-transformer-semantics",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}


