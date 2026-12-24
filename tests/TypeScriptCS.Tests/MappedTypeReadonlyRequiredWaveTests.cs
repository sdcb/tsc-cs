using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MappedTypeReadonlyRequiredWaveTests
{
    [Fact]
    public void RejectsPartialSourcesForRequiredMappedTargets()
    {
        const string source = """
            type Denullified<T> = { [P in keyof T]-?: NonNullable<T[P]> };

            function f<T>(p: Partial<T>, required: Required<T>, denullified: Denullified<T>) {
                let fromPartial: Required<T> = p;
                let fromPartialToDenullified: Denullified<T> = p;
            }
            """;

        Assert.Equal(
            [
                (4, 9, 2322, "Type 'Partial<T>' is not assignable to type 'Required<T>'."),
                (5, 9, 2322, "Type 'Partial<T>' is not assignable to type 'Denullified<T>'."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void ReportsNonAssignableRequiredTemplateLikeOracle()
    {
        const string source = """
            type Denullified<T> = { [P in keyof T]-?: NonNullable<T[P]> };
            function f<T>(required: Required<T>, denullified: Denullified<T>) {
                denullified = required;
            }
            """;

        const string expectedMessage = """
            Type 'Required<T>' is not assignable to type 'Denullified<T>'.
              Type 'T[P]' is not assignable to type 'NonNullable<T[P]>'.
                Type 'T[keyof T]' is not assignable to type 'NonNullable<T[P]>'.
                  Type 'T[string] | T[number] | T[symbol]' is not assignable to type 'NonNullable<T[P]>'.
                    Type 'T[string]' is not assignable to type 'NonNullable<T[P]>'.
                      Type 'T[string]' is not assignable to type 'T[P]'.
                        Type 'string' is not assignable to type 'P'.
                          'string' is assignable to the constraint of type 'P', but 'P' could be instantiated with a different subtype of constraint 'string | number | symbol'.
                            Type 'T[keyof T]' is not assignable to type 'T[P]'.
                              Type 'keyof T' is not assignable to type 'P'.
                                'keyof T' is assignable to the constraint of type 'P', but 'P' could be instantiated with a different subtype of constraint 'string | number | symbol'.
                                  Type 'string | number | symbol' is not assignable to type 'P'.
                                    'string | number | symbol' is assignable to the constraint of type 'P', but 'P' could be instantiated with a different subtype of constraint 'string | number | symbol'.
                                      Type 'string' is not assignable to type 'P'.
                                        'string' is assignable to the constraint of type 'P', but 'P' could be instantiated with a different subtype of constraint 'string | number | symbol'.
                                          Type 'T[P]' is not assignable to type '{}'.
                                            Type 'T[keyof T]' is not assignable to type '{}'.
                                              Type 'T[string] | T[number] | T[symbol]' is not assignable to type '{}'.
                                                Type 'T[string]' is not assignable to type '{}'.
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal((3, 5, 2322, expectedMessage), diagnostic);
    }

    [Fact]
    public void EnforcesTypeParameterAndEmptyObjectRelationsForMappedTargets()
    {
        const string source = """
            type Denullified<T> = { [P in keyof T]-?: NonNullable<T[P]> };

            function f<T>(value: T, required: Required<T>, denullified: Denullified<T>, partial: Partial<T>) {
                let a: Required<T> = value;
                let b: Denullified<T> = value;
                let c: Required<T> = {};
                let d: Denullified<T> = {};
                let e: Partial<T> = value;
                let f: Partial<T> = {};
            }
            """;

        Assert.Equal(
            [
                (4, 9, 2322, "Type 'T' is not assignable to type 'Required<T>'."),
                (5, 9, 2322, "Type 'T' is not assignable to type 'Denullified<T>'."),
                (6, 9, 2322, "Type '{}' is not assignable to type 'Required<T>'."),
                (7, 9, 2322, "Type '{}' is not assignable to type 'Denullified<T>'."),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void RejectsPartialMappedSourceForTypeParameter()
    {
        const string source = """
            function f<T>(partial: Partial<T>) {
                let value: T = partial;
            }
            """;

        Assert.Equal(
            [
                (
                    2,
                    9,
                    2322,
                    "Type 'Partial<T>' is not assignable to type 'T'.\n  'T' could be instantiated with an arbitrary type which could be unrelated to 'Partial<T>'."
                ),
            ],
            CompileCheck(source));
    }

    [Fact]
    public void PreservesAssignableRequiredAndPartialMappedRelations()
    {
        const string source = """
            type Denullified<T> = { [P in keyof T]-?: NonNullable<T[P]> };

            function f<T>(value: T, required: Required<T>, denullified: Denullified<T>, partial: Partial<T>) {
                required = denullified;
                denullified = denullified;
                const fromRequired: T = required;
                const fromDenullified: T = denullified;
                const partialFromRequired: Partial<T> = required;
                const partialFromDenullified: Partial<T> = denullified;
                const partialFromValue: Partial<T> = value;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesComplexHomomorphicMappingsOutsideDirectTemplateProjection()
    {
        const string source = """
            type Flatten<T> = { [K in keyof T]: T[K] };
            interface Eq<A> {
                readonly equals: (x: A, y: A) => boolean;
            }
            declare const tuple: <A extends readonly unknown[]>(
                ...eqs: { [K in keyof A]: Eq<A[K]> }
            ) => Eq<readonly A[]>;
            declare const getTupleEq: <T extends readonly Eq<any>[]>(
                ...eqs: T
            ) => Eq<{ [K in keyof T]: T[K] extends Eq<infer A> ? A : never }>;
            const compatible: typeof getTupleEq = tuple;
            declare const issue: { message?: string; path?: string[] } & Record<string, any>;
            function copyIssue(): Flatten<typeof issue> {
                return { ...issue };
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void EnforcesRequiredMappedModifiersForConcreteTypes()
    {
        const string source = """
            type Foo = {
                a: number;
                b: number | undefined;
                c?: number;
                d?: number | undefined;
            }

            declare let x1: Foo;
            x1 = { a: 1 };
            x1 = { a: 1, b: 1 };
            x1 = { a: 1, b: 1, c: 1 };
            x1 = { a: 1, b: 1, c: 1, d: 1 };

            declare let x2: Required<Foo>;
            x2 = { a: 1 };
            x2 = { a: 1, b: 1 };
            x2 = { a: 1, b: 1, c: 1 };
            x2 = { a: 1, b: 1, c: 1, d: 1 };
            """;

        Assert.Equal(
            [
                (9, 1, 2741, "Property 'b' is missing in type '{ a: number; }' but required in type 'Foo'."),
                (15, 1, 2739, "Type '{ a: number; }' is missing the following properties from type 'Required<Foo>': b, c, d"),
                (16, 1, 2739, "Type '{ a: number; b: number; }' is missing the following properties from type 'Required<Foo>': c, d"),
                (17, 1, 2741, "Property 'd' is missing in type '{ a: number; b: number; c: number; }' but required in type 'Required<Foo>'."),
            ],
            CompileCheck(source));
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

        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-mapped-readonly-required", Guid.NewGuid().ToString("N"));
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
