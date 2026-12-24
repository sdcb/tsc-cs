using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5MappedTypeRegressionTests
{
    [Fact]
    public void MappedInferenceReportsPropertyErrorAtComputedMember()
    {
        const string source = """
            // Repro from #19316

            type ComputedOf<T> = {
                [K in keyof T]: () => T[K];
            }

            declare function foo<P, C>(options: { props: P, computed: ComputedOf<C> } & ThisType<P & C>): void;

            foo({
                props: { x: 10, y: 20 },
                computed: {
                    bar(): number {
                        let z = this.bar;
                        return 42;
                    },
                    baz: 42
                }
            });
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'number' is not assignable to type '() => unknown'.", diagnostic.Message);
        Assert.Equal(source.IndexOf("baz", StringComparison.Ordinal), diagnostic.Span.Start);
        Assert.Equal(3, diagnostic.Span.Length);
    }

    [Fact]
    public void ConcreteMappedUtilitiesAreNotAssignableToTypeParameterMappedTargets()
    {
        const string source = """
            type Thing = { a: string, b: string };

            function f30<T>(x: T, y: Partial<T>) {
                x = y;
                y = x;
            }

            function f31<T extends Thing>(x: Partial<Thing>, y: Partial<T>) {
                x = y;
                y = x;
            }

            function f41<T extends Thing>(x: Readonly<Thing>, y: Readonly<T>) {
                x = y;
                y = x;
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322, 2322], diagnostics.Select(static d => d.Code).ToArray());
        Assert.Equal(
            "Type 'Partial<T>' is not assignable to type 'T'.\n  'T' could be instantiated with an arbitrary type which could be unrelated to 'Partial<T>'.",
            diagnostics[0].Message);
        Assert.Equal("Type 'Partial<Thing>' is not assignable to type 'Partial<T>'.", diagnostics[1].Message);
        Assert.Equal("Type 'Readonly<Thing>' is not assignable to type 'Readonly<T>'.", diagnostics[2].Message);

        var f30Index = source.IndexOf("function f30", StringComparison.Ordinal);
        var f31Index = source.IndexOf("function f31", StringComparison.Ordinal);
        var f41Index = source.IndexOf("function f41", StringComparison.Ordinal);
        Assert.Equal(source.IndexOf("x = y;", f30Index, StringComparison.Ordinal), diagnostics[0].Span.Start);
        Assert.Equal(source.IndexOf("y = x;", f31Index, StringComparison.Ordinal), diagnostics[1].Span.Start);
        Assert.Equal(source.IndexOf("y = x;", f41Index, StringComparison.Ordinal), diagnostics[2].Span.Start);
    }

    [Fact]
    public void MappedRelationsCompareConstraintsContravariantlyAndAlignParameters()
    {
        const string source = """
            function f71<T, U extends T>(x: { [P in keyof T]: T[P] }, y: { [P in keyof T]: U[P] }) {
                x = y;
                y = x;
            }

            function f72<T, U extends T>(x: { [P in keyof T]: T[P] }, y: { [P in keyof U]: U[P] }) {
                x = y;
                y = x;
            }

            function f73<T, K extends keyof T>(x: { [P in K]: T[P] }, y: { [P in keyof T]: T[P] }) {
                x = y;
                y = x;
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322, 2322], diagnostics.Select(static d => d.Code).ToArray());

        Assert.Equal(
            """
            Type '{ [P in keyof T]: T[P]; }' is not assignable to type '{ [P in keyof T]: U[P]; }'.
              Type 'T[P]' is not assignable to type 'U[P]'.
                Type 'T' is not assignable to type 'U'.
                  'U' could be instantiated with an arbitrary type which could be unrelated to 'T'.
            """,
            diagnostics[0].Message);

        Assert.Equal(
            """
            Type '{ [P in keyof T]: T[P]; }' is not assignable to type '{ [P in keyof U]: U[P]; }'.
              Type 'keyof U' is not assignable to type 'keyof T'.
                Type 'string | number | symbol' is not assignable to type 'keyof T'.
                  Type 'string' is not assignable to type 'keyof T'.
            """,
            diagnostics[1].Message);

        Assert.Equal(
            """
            Type '{ [P in K]: T[P]; }' is not assignable to type '{ [P in keyof T]: T[P]; }'.
              Type 'keyof T' is not assignable to type 'K'.
                'keyof T' is assignable to the constraint of type 'K', but 'K' could be instantiated with a different subtype of constraint 'string | number | symbol'.
                  Type 'string | number | symbol' is not assignable to type 'K'.
                    'string | number | symbol' is assignable to the constraint of type 'K', but 'K' could be instantiated with a different subtype of constraint 'string | number | symbol'.
                      Type 'string' is not assignable to type 'K'.
                        'string' is assignable to the constraint of type 'K', but 'K' could be instantiated with a different subtype of constraint 'string | number | symbol'.
            """,
            diagnostics[2].Message);
    }

    [Fact]
    public void OptionalNumericMappedTargetAcceptsMatchingLiteralProperty()
    {
        const string source = """
            // #31070
            type Numeric<T> = { [K in keyof T]?: number };
            function f90<T extends { x: number }>() {
                const n: Numeric<T> = { x: 1 };
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v5-mapped", Guid.NewGuid().ToString("N"));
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
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

