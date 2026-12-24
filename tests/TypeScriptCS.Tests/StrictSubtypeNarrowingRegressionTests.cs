using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class StrictSubtypeNarrowingRegressionTests
{
    [Fact]
    public void PreservesAssignmentFreshnessThroughChainsAndReturnContext()
    {
        const string source = """
            let obj1: { x?: number };
            let obj2: { x?: number, y?: number };
            obj1 = obj2 = { x: 1, y: 2 };
            obj2 = obj1 = { x: 1, y: 2 };
            function fx(obj: { x?: number, y?: number }): { x?: number } {
                return obj = { x: 1, y: 2 };
            }
            """;

        var diagnostics = CompileCheck(source);

        Assert.Equal(
            [
                (3, 23, 2353, "Object literal may only specify known properties, and 'y' does not exist in type '{ x?: number | undefined; }'."),
                (4, 23, 2353, "Object literal may only specify known properties, and 'y' does not exist in type '{ x?: number | undefined; }'."),
                (6, 26, 2353, "Object literal may only specify known properties, and 'y' does not exist in type '{ x?: number | undefined; }'."),
            ],
            diagnostics);
    }

    [Fact]
    public void NarrowsAssertedGenericDeepPathPredicates()
    {
        const string source = """
            type DistributedKeyOf<T> = T extends unknown ? keyof T : never;

            type NarrowByKeyValue<ObjT, KeyT extends PropertyKey, ValueT> = ObjT extends unknown
                ? KeyT extends keyof ObjT
                    ? ValueT extends ObjT[KeyT]
                        ? ObjT & Readonly<Record<KeyT, ValueT>>
                        : never
                    : never
                : never;

            type NarrowByDeepValue<ObjT, DeepPathT, ValueT> = DeepPathT extends readonly [
                infer Head extends DistributedKeyOf<ObjT>,
            ]
                ? NarrowByKeyValue<ObjT, Head, ValueT>
                : DeepPathT extends readonly [infer Head extends DistributedKeyOf<ObjT>, ...infer Rest]
                ? NarrowByKeyValue<ObjT, Head, NarrowByDeepValue<NonNullable<ObjT[Head]>, Rest, ValueT>>
                : never;

            declare function doesValueAtDeepPathSatisfy<
                ObjT extends object,
                const DeepPathT extends ReadonlyArray<number | string>,
                ValueT,
            >(
                obj: ObjT,
                deepPath: DeepPathT,
                predicate: (arg: unknown) => arg is ValueT,
            ): obj is NarrowByDeepValue<ObjT, DeepPathT, ValueT>;

            type A = { value: { type: 'A' }; a?: number };
            type B = { value: { type: 'B' }; b?: number };
            type Foo = A | B;

            declare function isA(arg: unknown): arg is 'A';
            declare function isB(arg: unknown): arg is 'B';
            declare function assert(condition: boolean): asserts condition;

            function narrowA(foo: Foo): A {
                assert(doesValueAtDeepPathSatisfy(foo, ['value', 'type'], isA));
                return foo;
            }

            function notB(foo: Foo): A {
                assert(!doesValueAtDeepPathSatisfy(foo, ['value', 'type'], isB));
                return foo;
            }

            function checkLiteral(foo: Foo) {
                assert(doesValueAtDeepPathSatisfy(foo, ['value', 'type'], isA));
                const wrong: 'B' = foo.value.type;
            }
            """;

        var diagnostics = CompileCheck(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(49, diagnostic.Line);
        Assert.Equal(11, diagnostic.Column);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type '\"A\"' is not assignable to type '\"B\"'.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-strict-subtype-narrowing", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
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
