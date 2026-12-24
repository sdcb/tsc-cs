using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6ControlFlowResidualRegressionTests
{
    [Fact]
    public void MultipleDiscriminantsFilterUnionBranchesBeforeExcessPropertyCheck()
    {
        const string source = """
            // Repro from #32657

            interface Base<T> {
                value: T;
            }

            interface Int extends Base<number> {
                type: "integer";
                multipleOf?: number;
            }

            interface Float extends Base<number> {
                type: "number";
            }

            interface Str extends Base<string> {
                type: "string";
                format?: string;
            }

            interface Bool extends Base<boolean> {
                type: "boolean";
            }

            type Primitive = Int | Float | Str | Bool;

            const foo: Primitive = {
                type: "number",
                value: 10,
                multipleOf: 5, // excess property
                format: "what?"
            }


            type DisjointDiscriminants = { p1: 'left'; p2: true; p3: number } | { p1: 'right'; p2: false; p4: string } | { p1: 'left'; p2: boolean };

            // This has excess error because variant three is the only applicable case.
            const a: DisjointDiscriminants = {
                p1: 'left',
                p2: false,
                p3: 42,
                p4: "hello"
            };

            // This has excess error because variant two is not applicable.
            const b: DisjointDiscriminants = {
                p1: 'left',
                p2: true,
                p3: 42,
                p4: "hello"
            };

            // This has excess error because variant two is the only applicable case
            const c: DisjointDiscriminants = {
                p1: 'right',
                p2: false,
                p3: 42,
                p4: "hello"
            };

            // Repro from #51873

            interface Common {
                type: "A" | "B" | "C" | "D";
                n: number;
            }
            interface A {
                type: "A";
                a?: number;
            }
            interface B {
                type: "B";
                b?: number;
            }

            type CommonWithOverlappingOptionals = Common | (Common & A) | (Common & B);

            // Should reject { b } because reduced to Common | (Common & A)
            const c1: CommonWithOverlappingOptionals = {
                type: "A",
                n: 1,
                a: 1,
                b: 1  // excess property
            }

            type CommonWithDisjointOverlappingOptionals = Common | A | B;

            // Should still reject { b } because reduced to Common | A, even though these are now disjoint
            const c2: CommonWithDisjointOverlappingOptionals = {
                type: "A",
                n: 1,
                a: 1,
                b: 1  // excess property
            }

            // Repro from https://github.com/microsoft/TypeScript/pull/51884#issuecomment-1472736068

            export type BaseAttribute<T> = {
                type?: string | undefined;
                required?: boolean | undefined;
                defaultsTo?: T | undefined;
            };

            export type Attribute =
                | string
                | StringAttribute
                | NumberAttribute
                | OneToOneAttribute

            export type Attribute2 =
                | string
                | StringAttribute
                | NumberAttribute

            export type StringAttribute = BaseAttribute<string> & {
                type: 'string';
            };

            export type NumberAttribute = BaseAttribute<number> & {
                type: 'number';
                autoIncrement?: boolean | undefined;
            };

            export type OneToOneAttribute = BaseAttribute<any> & {
                model: string;
            };

            // both should error due to excess properties
            const attributes: Attribute = {
                type: 'string',
                autoIncrement: true,
                required: true,
            };

            const attributes2: Attribute2 = {
                type: 'string',
                autoIncrement: true,
                required: true,
            };
            """;

        var diagnostics = CompileCheck(source, strict: false);

        Assert.Equal(
            [
                (30, 5, 2353, "Object literal may only specify known properties, and 'multipleOf' does not exist in type 'Float'."),
                (41, 5, 2353, "Object literal may only specify known properties, and 'p3' does not exist in type '{ p1: \"left\"; p2: boolean; }'."),
                (50, 5, 2353, "Object literal may only specify known properties, and 'p4' does not exist in type '{ p1: \"left\"; p2: true; p3: number; } | { p1: \"left\"; p2: boolean; }'."),
                (57, 5, 2353, "Object literal may only specify known properties, and 'p3' does not exist in type '{ p1: \"right\"; p2: false; p4: string; }'."),
                (83, 5, 2353, "Object literal may only specify known properties, and 'b' does not exist in type 'Common | (Common & A)'."),
                (93, 5, 2353, "Object literal may only specify known properties, and 'b' does not exist in type 'A | Common'."),
                (131, 5, 2353, "Object literal may only specify known properties, and 'autoIncrement' does not exist in type 'OneToOneAttribute | StringAttribute'."),
                (137, 5, 2353, "Object literal may only specify known properties, and 'autoIncrement' does not exist in type 'StringAttribute'."),
            ],
            diagnostics);
    }

    [Fact]
    public void ExhaustiveConstEnumSwitchOnPartialUnionNarrowsRemainingBranchesToNever()
    {
        const string source = """
            declare function never(value: never): never;

            const enum BarEnum {
                bar1 = 1,
                bar2 = 2,
            }

            type UnionOfBar = TypeBar1 | TypeBar2;
            type TypeBar1 = { type: BarEnum.bar1 };
            type TypeBar2 = { type: BarEnum.bar2 };

            function func3(value: Partial<UnionOfBar>) {
                if (value.type !== undefined) {
                    switch (value.type) {
                        case BarEnum.bar1:
                            break;
                        case BarEnum.bar2:
                            break;
                        default:
                            never(value.type);
                    }
                }
            }

            function sequentialGuards(value: Partial<UnionOfBar>) {
                if (value.type !== undefined &&
                    value.type !== BarEnum.bar1 &&
                    value.type !== BarEnum.bar2) {
                    never(value.type);
                }
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void ReassigningLoopIteratorClearsStalePropertyNarrowing()
    {
        const string source = """
            declare function next(): { done: false; value: number } | { done: true; value?: undefined };
            let e: ReturnType<typeof next>;
            while (!(e = next()).done) {
                const first: number = e.value;
            }
            while (!(e = next()).done) {
                const second: number = e.value;
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source, bool strict)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = strict,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v6-control-flow-residual", Guid.NewGuid().ToString("N"));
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

