using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SemanticOptionWave6Tests
{
    [Fact]
    public void DeleteOptionalPropertyHonorsStrictNullChecks()
    {
        const string source = """
            interface Foo {
                a: number
                b: number | undefined
                c: number | null
                d?: number
                e: number | undefined | null
                f?: number | undefined | null
                g: unknown
                h: any
                i: never
            }

            interface AA {
                [s: string]: number
            }

            type BB = {
                [P in keyof any]: number
            }

            declare const f: Foo
            declare const a: AA
            declare const b: BB

            delete f.a
            delete f.b
            delete f.c
            delete f.d
            delete f.e
            delete f.f
            delete f.g
            delete f.h
            delete f.i
            delete f.j

            delete a.a
            delete a.b

            delete b.a
            delete b.b
            """;

        var (strictResult, strictDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["deleteExpressionMustBeOptional.ts"] = source },
            new Dictionary<string, object?> { ["strict"] = true });
        Assert.Equal(
            [(25, 8, 2790), (27, 8, 2790), (34, 10, 2339)],
            Describe(strictResult, strictDiagnostics).Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var (nonStrictResult, nonStrictDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["deleteExpressionMustBeOptional.ts"] = source },
            new Dictionary<string, object?> { ["strict"] = false });
        Assert.Equal(
            [(34, 10, 2339)],
            Describe(nonStrictResult, nonStrictDiagnostics).Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var (overriddenResult, overriddenDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["deleteExpressionMustBeOptional.ts"] = source },
            new Dictionary<string, object?> { ["strict"] = true, ["strictNullChecks"] = false });
        Assert.Equal(
            [(34, 10, 2339)],
            Describe(overriddenResult, overriddenDiagnostics).Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var (omittedResult, omittedDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["deleteExpressionMustBeOptional.ts"] = source },
            extraOptions: null);
        Assert.Equal(
            [(25, 8, 2790), (27, 8, 2790), (34, 10, 2339)],
            Describe(omittedResult, omittedDiagnostics).Select(static d => (d.Line, d.Column, d.Code)).ToArray());
    }

    [Fact]
    public void DeleteOptionalPropertyHonorsExactOptionalPropertyTypes()
    {
        const string source = """
            interface Foo {
                a: number
                b: number | undefined
                c: number | null
                d?: number
                e: number | undefined | null
                f?: number | undefined | null
                g: unknown
                h: any
                i: never
            }

            interface AA {
                [s: string]: number
            }

            type BB = {
                [P in keyof any]: number
            }

            declare const f: Foo
            declare const g: Partial<Foo>
            declare const a: AA
            declare const b: BB

            delete f.a
            delete f.b
            delete f.c
            delete f.d
            delete f.e
            delete f.f
            delete f.g
            delete f.h
            delete f.i
            delete f.j

            delete g.a
            delete g.b
            delete g.c
            delete g.d
            delete g.e
            delete g.f
            delete g.g
            delete g.h
            delete g.i
            delete g.j

            delete a.a
            delete a.b

            delete b.a
            delete b.b
            """;

        var (nonExactResult, nonExactDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["deleteExpressionMustBeOptional_exactOptionalPropertyTypes.ts"] = source },
            new Dictionary<string, object?> { ["strict"] = true, ["exactOptionalPropertyTypes"] = false });
        Assert.Equal(
            [(26, 8, 2790), (28, 8, 2790), (35, 10, 2339), (46, 10, 2339)],
            Describe(nonExactResult, nonExactDiagnostics).Select(static d => (d.Line, d.Column, d.Code)).ToArray());

        var (exactResult, exactDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["deleteExpressionMustBeOptional_exactOptionalPropertyTypes.ts"] = source },
            new Dictionary<string, object?> { ["strict"] = true, ["exactOptionalPropertyTypes"] = true });
        Assert.Equal(
            [(26, 8, 2790), (27, 8, 2790), (28, 8, 2790), (30, 8, 2790), (35, 10, 2339), (46, 10, 2339)],
            Describe(exactResult, exactDiagnostics).Select(static d => (d.Line, d.Column, d.Code)).ToArray());
    }

    [Fact]
    public void TargetErrorCauseMergesConstructorAndReportsTargetLibraryHints()
    {
        const string source = """
            declare const a: unknown;

            let err = new Error("foo", { cause: new Error("bar") });
            err.cause;
            let anotherErr = new Error("foo", { cause: a });
            anotherErr.cause;

            new EvalError("foo", { cause: new Error("bar") });
            new EvalError("foo", { cause: a });
            new RangeError("foo", { cause: new Error("bar") });
            new ReferenceError("foo", { cause: new Error("bar") });
            new SyntaxError("foo", { cause: new Error("bar") });
            new TypeError("foo", { cause: new Error("bar") });
            new URIError("foo", { cause: new Error("bar") });
            new AggregateError([], "foo", { cause: new Error("bar") });
            """;

        var (es2021Result, es2021Diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["errorCause.ts"] = source },
            new Dictionary<string, object?> { ["target"] = "es2021" });
        var es2021 = Describe(es2021Result, es2021Diagnostics);
        Assert.True(
            es2021.Length == 12,
            string.Join("\n", es2021.Select(static d => $"{d.Line}:{d.Column} TS{d.Code}: {d.Message}")));
        Assert.Equal(
            [3, 4, 5, 6, 8, 9, 10, 11, 12, 13, 14, 15],
            es2021.Select(static d => d.Line).ToArray());
        Assert.Equal(
            [2554, 2550, 2554, 2550, 2554, 2554, 2554, 2554, 2554, 2554, 2554, 2554],
            es2021.Select(static d => d.Code).ToArray());
        Assert.All(es2021.Where(static d => d.Code == 2554).Take(9), static d => Assert.Equal("Expected 0-1 arguments, but got 2.", d.Message));
        Assert.Equal("Expected 1-2 arguments, but got 3.", es2021[^1].Message);
        Assert.Contains("Try changing the 'lib' compiler option to 'es2022' or later.", es2021[1].Message);

        foreach (var target in new[] { "es2022", "esnext" })
        {
            var (result, diagnostics) = CompileCheck(
                new Dictionary<string, string> { ["errorCause.ts"] = source },
                new Dictionary<string, object?> { ["target"] = target });
            Assert.Empty(Describe(result, diagnostics));
        }
    }

    [Fact]
    public void FindLastUsesMergedTargetLibrariesAndReportsTargetHints()
    {
        const string source = """
            const itemNumber: number | undefined = [0].findLast((item) => item === 0);
            const itemString: string | undefined = ["string"].findLast((item) => item === "string");
            new Int8Array().findLast((item) => item === 0);
            new Uint8Array().findLast((item) => item === 0);
            new Uint8ClampedArray().findLast((item) => item === 0);
            new Int16Array().findLast((item) => item === 0);
            new Uint16Array().findLast((item) => item === 0);
            new Int32Array().findLast((item) => item === 0);
            new Uint32Array().findLast((item) => item === 0);
            new Float32Array().findLast((item) => item === 0);
            new Float64Array().findLast((item) => item === 0);
            new BigInt64Array().findLast((item) => item === BigInt(0));
            new BigUint64Array().findLast((item) => item === BigInt(0));

            const indexNumber: number = [0].findLastIndex((item) => item === 0);
            const indexString: number = ["string"].findLastIndex((item) => item === "string");
            new Int8Array().findLastIndex((item) => item === 0);
            new Uint8Array().findLastIndex((item) => item === 0);
            new Uint8ClampedArray().findLastIndex((item) => item === 0);
            new Int16Array().findLastIndex((item) => item === 0);
            new Uint16Array().findLastIndex((item) => item === 0);
            new Int32Array().findLastIndex((item) => item === 0);
            new Uint32Array().findLastIndex((item) => item === 0);
            new Float32Array().findLastIndex((item) => item === 0);
            new Float64Array().findLastIndex((item) => item === 0);
            new BigInt64Array().findLastIndex((item) => item === BigInt(0));
            new BigUint64Array().findLastIndex((item) => item === BigInt(0));
            """;

        var (es2022Result, es2022Diagnostics) = CompileCheck(
            new Dictionary<string, string> { ["findLast.ts"] = source },
            new Dictionary<string, object?> { ["target"] = "es2022", ["strict"] = false });
        var es2022 = Describe(es2022Result, es2022Diagnostics);
        Assert.Equal(26, es2022.Length);
        Assert.All(es2022, static d => Assert.Equal(2550, d.Code));
        Assert.Contains("Property 'findLast' does not exist on type 'number[]'. Do you need to change your target library? Try changing the 'lib' compiler option to 'es2023' or later.", es2022[0].Message);
        Assert.Contains("Property 'findLast' does not exist on type 'Int8Array<ArrayBuffer>'.", es2022[2].Message);
        Assert.Contains("Property 'findLast' does not exist on type 'BigInt64Array<ArrayBuffer>'.", es2022[11].Message);

        var (esnextResult, esnextDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["findLast.ts"] = source },
            new Dictionary<string, object?> { ["target"] = "esnext", ["strict"] = false });
        Assert.Empty(Describe(esnextResult, esnextDiagnostics));
    }

    [Fact]
    public void ContextuallyTypedOptionalPropertyHonorsExactOptionalPropertyTypes()
    {
        const string source = """
            // repro from https://github.com/microsoft/TypeScript/issues/55164

            declare function match<T>(cb: (value: T) => boolean): T;

            declare function foo(pos: { x?: number; y?: number }): boolean;
            foo({ y: match(y => y > 0) })

            declare function foo2(point: [number?]): boolean;
            foo2([match(y => y > 0)])
            """;

        var (nonExactResult, nonExactDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["contextuallyTypedOptionalProperty.ts"] = source },
            new Dictionary<string, object?> { ["target"] = "es2015", ["strict"] = true, ["exactOptionalPropertyTypes"] = false });
        Assert.Equal(
            [(6, 21, 18048, "'y' is possibly 'undefined'."), (9, 18, 18048, "'y' is possibly 'undefined'.")],
            Describe(nonExactResult, nonExactDiagnostics).Select(static d => (d.Line, d.Column, d.Code, d.Message)).ToArray());

        var (exactResult, exactDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["contextuallyTypedOptionalProperty.ts"] = source },
            new Dictionary<string, object?> { ["target"] = "es2015", ["strict"] = true, ["exactOptionalPropertyTypes"] = true });
        Assert.Empty(Describe(exactResult, exactDiagnostics));
    }

    [Fact]
    public void ClassFieldInitializerCannotReferenceConstructorParameter()
    {
        const string source = """
            const x = 1
            class C {
                p = x
                constructor(x: string) { }
            }
            """;

        foreach (var target in new[] { "es2017", "esnext" })
        {
            foreach (var useDefine in new[] { true, false })
            {
                var (result, diagnostics) = CompileCheck(
                    new Dictionary<string, string> { ["classMemberInitializerScoping2.ts"] = source },
                    new Dictionary<string, object?>
                    {
                        ["target"] = target,
                        ["strict"] = false,
                        ["useDefineForClassFields"] = useDefine,
                    });
                var described = Describe(result, diagnostics);
                var expectDiagnostic = target == "es2017" || !useDefine;
                if (expectDiagnostic)
                {
                    var diagnostic = Assert.Single(described);
                    Assert.Equal((3, 9, 2301), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
                    Assert.Equal(
                        "Initializer of instance member variable 'p' cannot reference identifier 'x' declared in the constructor.",
                        diagnostic.Message);
                }
                else
                {
                    Assert.Empty(described);
                }
            }
        }
    }

    [Fact]
    public void DeclareGlobalAddsNewGlobalsAndMergesBuiltinInterfaces()
    {
        const string f1 = """
            export {};

            declare namespace M.M1 {
                export let x: number;
            }
            declare global {
                interface SymbolConstructor {
                    observable: symbol;
                }
                class Cls {x}
                let [a, b]: number[];
                export import X = M.M1.x;
            }
            """;
        const string main = """
            Symbol.observable;
            new Cls().x
            let c = a + b + X;
            """;

        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["f1.d.ts"] = f1,
                ["main.ts"] = main,
            },
            new Dictionary<string, object?> { ["target"] = "es6", ["strict"] = false });
        Assert.Empty(Describe(result, diagnostics));
    }

    [Fact]
    public void StrictPropertyInitializationIsSkippedWhenStrictIsExplicitlyFalse()
    {
        var (result, diagnostics) = CompileCheck(
            new Dictionary<string, string>
            {
                ["file1.ts"] = "class A {\n    protected _f: number;\n    getF() { return this._f; }\n}\n",
                ["file2.ts"] = "interface A {\n    run();\n}\n",
            },
            new Dictionary<string, object?> { ["target"] = "es2015", ["strict"] = false });
        Assert.Empty(Describe(result, diagnostics));
    }

    [Fact]
    public void MergesNamespaceWithVariableAndFunctionValues()
    {
        const string declarationMaps = """
            namespace m2 {
                export interface connectModule {
                    (res, req, next): void;
                }
                export interface connectExport {
                    use: (mod: connectModule) => connectExport;
                    listen: (port: number) => void;
                }

            }

            var m2: {
                (): m2.connectExport;
                test1: m2.connectModule;
                test2(): m2.connectModule;
            };

            export = m2;
            """;
        var (mapResult, mapDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["declarationMaps.ts"] = declarationMaps },
            new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["module"] = "commonjs",
                ["strict"] = false,
                ["declaration"] = true,
                ["declarationMap"] = true,
            });
        Assert.Empty(Describe(mapResult, mapDiagnostics));

        const string mergedDeclarations = """
            interface Point {
                x: number;
                y: number;
            }
            function point(x: number, y: number): Point {
                return { x: x, y: y };
            }
            namespace point {
                export var origin = point(0, 0);
                export function equals(p1: Point, p2: Point) {
                    return p1.x == p2.x && p1.y == p2.y;
                }
            }
            var p1 = point(0, 0);
            var p2 = point.origin;
            var b = point.equals(p1, p2);
            """;
        var (declResult, declDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["mergedDeclarations1.ts"] = mergedDeclarations },
            new Dictionary<string, object?> { ["target"] = "es2015" });
        Assert.Empty(Describe(declResult, declDiagnostics));
    }

    [Fact]
    public void MergesBuiltinArrayAugmentationAndReportsEnumMergeErrors()
    {
        const string arrayAugment = """
            interface Array<T> {
                split: (parts: number) => T[][];
            }

            var x = [''];
            var y = x.split(4);
            var y: string[][]; // Expect no error here
            """;
        var (arrayResult, arrayDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["arrayAugment.ts"] = arrayAugment },
            new Dictionary<string, object?> { ["target"] = "es2015" });
        Assert.Empty(Describe(arrayResult, arrayDiagnostics));

        const string augmentedTypes = """
            // interface then interface

            interface i {
                foo(): void;
            }

            interface i {
                bar(): number;
            }

            // interface then class
            interface i2 {
                foo(): void;
            }

            class i2 {
                bar() {
                    return 1;
                }
            }

            // interface then enum
            interface i3 { // error
                foo(): void;
            }
            enum i3 { One }; // error

            // interface then import
            interface i4 {
                foo(): void;
            }

            //import i4 = require('');  // error
            """;
        var (augmentedResult, augmentedDiagnostics) = CompileCheck(
            new Dictionary<string, string> { ["augmentedTypesInterface.ts"] = augmentedTypes },
            new Dictionary<string, object?> { ["target"] = "es2015" });
        Assert.Equal(
            [(23, 11, 2567), (26, 6, 2567)],
            Describe(augmentedResult, augmentedDiagnostics).Select(static d => (d.Line, d.Column, d.Code)).ToArray());
    }

    private static (CompilationResult Result, IReadOnlyList<Diagnostic> Diagnostics) CompileCheck(
        IReadOnlyDictionary<string, string> files,
        Dictionary<string, object?>? extraOptions = null)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (extraOptions is not null)
        {
            foreach (var pair in extraOptions)
            {
                compilerOptions[pair.Key] = pair.Value;
            }
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files.Keys.ToArray(),
        });
        using var project = TemporaryProject.Create(
            config,
            files.Select(static pair => (pair.Key, pair.Value)).ToArray());
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        var diagnostics = result.Diagnostics
            .OrderBy(static diagnostic => Path.GetFileName(diagnostic.FilePath), StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
        return (result, diagnostics);
    }

    private static (string File, int Line, int Column, int Code, string Message)[] Describe(
        CompilationResult result,
        IReadOnlyList<Diagnostic> diagnostics)
    {
        return diagnostics.Select(diagnostic =>
        {
            var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            return (Path.GetFileName(diagnostic.FilePath), position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
        }).ToArray();
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-wave6-tests", Guid.NewGuid().ToString("N"));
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

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
