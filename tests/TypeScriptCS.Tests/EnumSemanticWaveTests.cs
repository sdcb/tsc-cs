using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class EnumSemanticWaveTests
{
    [Fact]
    public void ReportsConstEnumNonFiniteInitializers()
    {
        var diagnostics = CompileCheck("""
            const enum E {
                A = 1 / 0,
                B = 2 / 0.0,
                C = 0.0 / 0.0,
                D = NaN,
                E = Infinity,
                F = -Infinity,
            }
            """);

        Assert.Equal(
            [(2, 9, 2477), (3, 9, 2477), (4, 9, 2478), (5, 9, 2478), (6, 9, 2477), (7, 9, 2477)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal("'const' enum member initializer was evaluated to a non-finite value.", diagnostics[0].Message);
        Assert.Equal("'const' enum member initializer was evaluated to disallowed value 'NaN'.", diagnostics[2].Message);
    }

    [Fact]
    public void ReportsComputedEnumMemberTypeForShadowedGlobalNumbers()
    {
        var diagnostics = CompileCheck("""
            {
              let Infinity = {};
              enum En {
                X = Infinity
              }
            }
            {
              let NaN = {};
              enum En {
                X = NaN
              }
            }
            """);

        Assert.Equal([(4, 9, 18033), (10, 9, 18033)], diagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal(
                "Type '{}' is not assignable to type 'number' as required for computed enum member values.",
                diagnostic.Message));
    }

    [Fact]
    public void MergesEnumDeclarationsAndReportsRepeatedMissingInitializers()
    {
        var diagnostics = CompileCheck("""
            export enum Animals { Cat = 1 }
            export enum Animals { Dog = 2 }
            export enum Animals { CatDog = Cat | Dog }

            namespace M {
                export enum E1 { A = 0 }
                export enum E1 { B }
                export enum E1 { C }
                export enum E2 { A }
                export enum E2 { B = 0 }
                export enum E2 { C }
            }
            """);

        Assert.Equal([(8, 22, 2432), (11, 22, 2432)], diagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal(
                "In an enum with multiple declarations, only one declaration can omit an initializer for its first enum element.",
                diagnostic.Message));
    }

    [Fact]
    public void ReportsArithmeticOperandErrorsInEnumInitializers()
    {
        var diagnostics = CompileCheck("""
            enum E {
                a = "a" - "b",
                b = `a` - `b`,
                c = "a" + "b",
                d = `a` + 1,
            }
            """);

        Assert.Equal(
            [(2, 9, 2362), (2, 15, 2363), (3, 9, 2362), (3, 15, 2363)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "The left-hand side of an arithmetic operation must be of type 'any', 'number', 'bigint' or an enum type.",
            diagnostics[0].Message);
        Assert.Equal(
            "The right-hand side of an arithmetic operation must be of type 'any', 'number', 'bigint' or an enum type.",
            diagnostics[1].Message);
    }

    [Fact]
    public void ReportsEnumInitializerTypeFromDestructuredBinding()
    {
        var diagnostics = CompileCheck("""
            type Thing = {
              value?: string | number;
            };

            declare const thing: Thing;
            const { value = "123" } = thing;

            enum E {
              test = value,
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((9, 10, 18033), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Type 'string | number' is not assignable to type 'number' as required for computed enum member values.\n" +
            "  Type 'string' is not assignable to type 'number'.",
            diagnostic.Message);
    }

    [Fact]
    public void ReportsAwaitAndYieldRestrictionsInEnumInitializers()
    {
        var diagnostics = CompileCheck("""
            async function* test(x: Promise<number>) {
                enum E {
                    foo = await x,
                    baz = yield 1,
                }
            }
            """);

        Assert.Equal(
            [(3, 15, 1308), (4, 15, 1163)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "'await' expressions are only allowed within async functions and at the top levels of modules.",
            diagnostics[0].Message);
        Assert.Equal("A 'yield' expression is only allowed in a generator body.", diagnostics[1].Message);
    }

    [Fact]
    public void ReportsStaticBlockPropertyUseBeforeInitialization()
    {
        var diagnostics = CompileCheck("""
            class C {
                static s1 = 1;
                static {
                    this.s1;
                    C.s1;
                    this.s2;
                    C.s2;
                }
                static s2 = 2;
            }
            """);

        Assert.Equal([(6, 14, 2729), (7, 11, 2729)], diagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal("Property 's2' is used before its initialization.", diagnostic.Message));
    }

    [Fact]
    public void ReportsStaticBlockJumpsCrossingFunctionBoundary()
    {
        var diagnostics = CompileCheck("""
            function foo(v: number) {
                label: while (v) {
                    class C {
                        static {
                            if (v === 1) {
                                break label;
                            }
                            if (v === 2) {
                                continue label;
                            }
                            if (v === 3) {
                                break;
                            }
                            if (v === 4) {
                                continue;
                            }
                        }
                    }

                    if (v === 5) {
                        break label;
                    }
                    if (v === 6) {
                        continue label;
                    }
                    if (v === 7) {
                        break;
                    }
                    if (v === 8) {
                        continue;
                    }
                }
            }
            """);

        Assert.Equal(
            [(6, 21, 1107), (9, 21, 1107), (12, 21, 1107), (15, 21, 1107)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal("Jump target cannot cross function boundary.", diagnostic.Message));
    }

    [Fact]
    public void AcceptsJumpsTargetedWithinStaticBlock()
    {
        var diagnostics = CompileCheck("""
            function foo(v: number) {
                class C {
                    static {
                        outer: break outer;
                        loop: while (v) {
                            if (v === 1) break loop;
                            if (v === 2) continue loop;
                            if (v === 3) break;
                            if (v === 4) continue;
                        }
                        switch (v) {
                            default: break;
                        }
                    }
                }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsRestrictedStaticBlockStatementsInNestedClasses()
    {
        var diagnostics = CompileCheck("""
            async function outer() {
                class Inner {
                    static {
                        for await (const value of []) {
                        }
                        yield 1;
                        await 1;
                        return 1;
                    }
                }
            }
            """);

        Assert.Equal(
            [(4, 17, 18038), (6, 13, 1163), (7, 13, 18037), (8, 13, 18041)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
    }

    [Fact]
    public void ReportsStaticBlockPrivateIdentifierAndDeclarationOrderErrors()
    {
        var diagnostics = CompileCheck("""
            let getX: (c: C) => number;
            class C {
                #x = 1;
                static {
                    getY = (obj: D) => obj.#y;
                }
            }
            let getY: (c: D) => number;
            class D {
                #y = 1;
                static {
                    getX = (obj: C) => obj.#x;
                }
            }
            """);

        Assert.Equal(
            [(5, 9, 2448), (5, 32, 18013), (12, 32, 18013)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal("Block-scoped variable 'getY' used before its declaration.", diagnostics[0].Message);
        Assert.Equal(
            "Property '#y' is not accessible outside class 'D' because it has a private identifier.",
            diagnostics[1].Message);
        Assert.Equal(
            "Property '#x' is not accessible outside class 'C' because it has a private identifier.",
            diagnostics[2].Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        using var project = TemporaryProject.Create(config, ("index.ts", source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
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

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-enum-semantic-wave", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
