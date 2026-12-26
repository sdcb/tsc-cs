using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AmbientGrammarResidualRegressionTests
{
    [Fact]
    public void AbstractAsyncGeneratorMethodDoesNotAddOverloadGeneratorDiagnostic()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            abstract class C {
              abstract async *m(): Iterable<number>;
            }
            """,
            target: "esnext",
            strict: true));

        Assert.Equal((2, 12, 1243), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    [Fact]
    public void AmbientAsyncGeneratorReportsModifierAndGeneratorWithoutPromiseReturnError()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare async function* g(): AsyncIterable<number>;
            """,
            target: "esnext",
            strict: true);

        Assert.Equal(
            [(1, 9, 1040), (1, 23, 1221)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)));
    }

    [Fact]
    public void AsyncGeneratorReturningAsyncIterableIsAccepted()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            class C { async *m(): AsyncIterable<number> { yield 1; } }
            """,
            target: "esnext",
            strict: true));
    }

    [Fact]
    public void ReturnlessAbstractAndOverloadClassMethodsReportTs7010()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            abstract class C {
              abstract async *m();
            }
            abstract class D {
              abstract m();
            }
            """,
            target: "esnext",
            strict: true);

        Assert.Equal(
            [(2, 12, 1243), (2, 19, 7010), (5, 12, 7010)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)));
    }

    [Fact]
    public void AmbientPrivateMethodIsExemptFromTs7010ButPublicAndProtectedAreNot()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            declare class Ambient {
              public pub();
              protected prot();
              private priv();
            }
            """,
            target: "esnext",
            strict: true);

        Assert.Equal(
            [(2, 10, 7010), (3, 13, 7010)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)));
    }

    private const string AmbientInitializer = "Initializers are not allowed in ambient contexts.";
    private const string AmbientImplementation = "An implementation cannot be declared in ambient contexts.";
    private const string AmbientStatement = "Statements are not allowed in ambient contexts.";
    private const string AmbientConstInitializer =
        "A 'const' initializer in an ambient context must be a string or numeric literal or literal enum reference.";
    private const string ParameterInitializer =
        "A parameter initializer is only allowed in a function or constructor implementation.";
    private const string RedundantDeclare = "A 'declare' modifier cannot be used in an already ambient context.";
    private const string MissingTopLevelDeclare =
        "Top-level declarations in .d.ts files must start with either a 'declare' or 'export' modifier.";
    private const string RestTrailingComma =
        "A rest parameter or binding pattern may not have a trailing comma.";
    private const string AmbientAsync = "'async' modifier cannot be used in an ambient context.";
    private const string AsyncReturnPromise =
        "The return type of an async function or method must be the global Promise<T> type. Did you mean to write 'Promise<void>'?";

    [Fact]
    public void AmbientInitializersSuppressOuterRestCommaAndReportNestedImplementation()
    {
        Assert.Equal(
            [
                (1, 15, 1039, AmbientInitializer),
                (1, 50, 1183, AmbientImplementation),
            ],
            Compile(
                "a1.ts",
                "declare const x: any = function(...a: number[],) {};"));
        Assert.Equal(
            [
                (1, 23, 1039, AmbientInitializer),
                (1, 49, 1183, AmbientImplementation),
            ],
            Compile(
                "a2.ts",
                "declare class C { p = function(...a: number[],) {}; }"));
        Assert.Equal(
            [
                (1, 24, 1039, AmbientInitializer),
                (1, 45, 1183, AmbientImplementation),
            ],
            Compile(
                "a3.ts",
                "declare const x: any = (...a: number[],) => {};"));
        Assert.Equal(
            [
                (1, 32, 1039, AmbientInitializer),
                (1, 35, 1183, AmbientImplementation),
            ],
            Compile("a4.ts", "declare const x:any = function f(){};"));
        Assert.Equal(
            [(1, 29, 1039, AmbientInitializer)],
            Compile("a5.ts", "declare const x:any = class C {};"));
    }

    [Fact]
    public void AmbientStaticBlocksReportFirstStatementWithoutTs1183()
    {
        Assert.Empty(
            Compile(
                "b1.ts",
                "declare class C { static {} m(...a: number[],): void; }"));
        Assert.Equal(
            [(1, 28, 1036, AmbientStatement)],
            Compile(
                "b2.ts",
                "declare class C { static { 0; } m(...a: number[],): void; }"));
        Assert.Equal(
            [
                (1, 28, 1036, AmbientStatement),
                (1, 30, 1036, AmbientStatement),
            ],
            Compile("b3.ts", "declare class C { static { { 0; 1; } } }"));
        Assert.Equal(
            [(1, 23, 1036, AmbientStatement)],
            Compile("b5.ts", "declare namespace N { 0; 1; }"));
    }

    [Fact]
    public void AmbientBodiesStillCheckNestedDeclarationsAndInitializers()
    {
        Assert.Equal(
            [
                (1, 15, 1039, AmbientInitializer),
                (1, 35, 1183, AmbientImplementation),
                (1, 39, 1036, AmbientStatement),
            ],
            Compile("b4.ts", "declare const x: any = function() { { 0; 1; } };"));
        Assert.Equal(
            [
                (1, 15, 1039, AmbientInitializer),
                (1, 34, 1183, AmbientImplementation),
                (1, 42, 1254, AmbientConstInitializer),
                (1, 56, 1183, AmbientImplementation),
            ],
            Compile(
                "c1.ts",
                "declare const x:any = function() { const y = function(){}; };"));
        Assert.Equal(
            [
                (1, 24, 1039, AmbientInitializer),
                (1, 39, 1183, AmbientImplementation),
                (1, 46, 1183, AmbientImplementation),
            ],
            Compile("c3.ts", "declare const x: any = (a = function(){}) => {};"));
        Assert.Equal(
            [(1, 20, 2371, ParameterInitializer)],
            Compile("c2.ts", "declare function f(x = function(){}): void;"));
    }

    [Fact]
    public void DeclarationFilesRequireTopLevelDeclareOrExportModifier()
    {
        foreach (var (fileName, source) in new[]
                 {
                     ("d1.d.ts", "let x: number;"),
                     ("d2.d.ts", "const x = 1;"),
                     ("d3.d.ts", "enum E { A }"),
                     ("d4.d.ts", "namespace N { interface I {} }"),
                     ("d9.d.ts", "class C { x: number; }"),
                     ("d10.d.ts", "function f(): void;"),
                 })
        {
            Assert.Equal(
                [(1, 1, 1046, MissingTopLevelDeclare)],
                Compile(fileName, source));
        }

        Assert.Empty(Compile("d5.d.ts", "interface I {}"));
        Assert.Empty(Compile("d6.d.ts", "type T = number;"));
        Assert.Empty(Compile("d7.d.ts", "export declare class C {}"));
        Assert.Empty(Compile("d8.d.ts", "export default function f(): void;"));
        Assert.Equal(
            [(1, 1, 1046, MissingTopLevelDeclare)],
            Compile("d11.d.ts", "class C {} class D {}"));
    }

    [Fact]
    public void RedundantDeclareInAmbientNamespacesReportsTs1038()
    {
        Assert.Equal(
            [(1, 23, 1038, RedundantDeclare)],
            Compile(
                "e1.d.ts",
                "declare namespace N { declare interface I { m(...a: number[],): void; } }"));
        Assert.Equal(
            [(1, 22, 1038, RedundantDeclare)],
            Compile("e2.d.ts", """declare module "p" { declare const x: number; }"""));
        Assert.Equal(
            [(1, 22, 1038, RedundantDeclare)],
            Compile("e3.ts", """declare module "p" { declare const x: number; }"""));
        Assert.Equal(
            [(1, 29, 1038, RedundantDeclare)],
            Compile(
                "e5.d.ts",
                """declare module "p" { export declare function f(): void; }"""));
        Assert.Empty(
            Compile(
                "e4.ts",
                "namespace N { declare interface I { m(...a: number[],): void; } }"));
    }

    [Fact]
    public void NonAmbientRestCommaControlsRemainUntouched()
    {
        Assert.Equal(
            [(1, 26, 1013, RestTrailingComma)],
            Compile("f1.ts", "const f = (...a: number[],) => {};"));
        Assert.Equal(
            [(1, 26, 1013, RestTrailingComma)],
            Compile("f2.ts", "function f(...a: number[],) {}"));
        Assert.Equal(
            [(1, 25, 1013, RestTrailingComma)],
            Compile("f3.ts", "declare function f([...a,]: number[]): void;"));
        Assert.Empty(
            Compile(
                "f4.ts",
                "declare namespace N { interface I { m(...a: number[],): void; } }"));
    }

    [Fact]
    public void CombinedDeclareAndAsyncInAmbientModulesUseFirstModifierError()
    {
        Assert.Equal(
            [(1, 22, 1038, RedundantDeclare), (1, 50, 1064, AsyncReturnPromise)],
            Compile("r1.ts", """declare module "p" { declare async function f(): void; }"""));
        Assert.Equal(
            [(1, 22, 1038, RedundantDeclare)],
            Compile("r2.ts", """declare module "p" { declare async function f(): Promise<void>; }"""));
        Assert.Equal(
            [(1, 29, 1038, RedundantDeclare)],
            Compile("r3.ts", """declare module "p" { export declare async function f(): Promise<void>; }"""));
        Assert.Equal(
            [(1, 22, 1040, AmbientAsync), (1, 50, 1064, AsyncReturnPromise)],
            Compile("r4.ts", """declare module "p" { async declare function f(): void; }"""));
        Assert.Equal(
            [(1, 22, 1040, AmbientAsync)],
            Compile("r5.ts", """declare module "p" { async declare function f(): Promise<void>; }"""));
        Assert.Equal(
            [(1, 22, 1038, RedundantDeclare)],
            Compile("r6.ts", """declare module "p" { declare async class C {} }"""));
        Assert.Equal(
            [(1, 29, 1038, RedundantDeclare)],
            Compile("r7.ts", """declare module "p" { export declare async class C {} }"""));
        Assert.Equal(
            [(1, 22, 1040, AmbientAsync)],
            Compile("r8.ts", """declare module "p" { async declare class C {} }"""));

        Assert.Equal(
            [(1, 22, 1040, AmbientAsync), (1, 42, 1064, AsyncReturnPromise)],
            Compile("c4.ts", """declare module "p" { async function f(): void; }"""));
        Assert.Equal(
            [(1, 16, 1040, AmbientAsync)],
            Compile("c9.d.ts", "export declare async function f(): Promise<void>;"));
    }

    [Fact]
    public void NonAmbientCombinedDeclareAsyncModifiersReportOracleSelectedToken()
    {
        Assert.Equal(
            [
                (1, 7, 1040, AmbientAsync),
                (2, 14, 1040, AmbientAsync),
                (3, 7, 1040, AmbientAsync),
                (4, 21, 1040, AmbientAsync),
            ],
            Compile(
                "n1.ts",
                "async declare function f(): Promise<void>;\nexport async declare function g(): Promise<void>;\nasync declare class C {}\nnamespace N { async declare function h(): Promise<void>; }"));
        Assert.Equal(
            [
                (1, 9, 1040, AmbientAsync),
                (2, 16, 1040, AmbientAsync),
                (3, 9, 1040, AmbientAsync),
                (4, 23, 1040, AmbientAsync),
            ],
            Compile(
                "n2.ts",
                "declare async function f(): Promise<void>;\nexport declare async function g(): Promise<void>;\ndeclare async class C {}\nnamespace N { declare async function h(): Promise<void>; }"));
    }

    [Fact]
    public void CommentsBetweenCombinedModifiersDoNotBecomeDiagnosticSpans()
    {
        Assert.Equal(
            [
                (1, 21, 1040, AmbientAsync),
                (2, 21, 1040, AmbientAsync),
                (3, 28, 1040, AmbientAsync),
                (4, 35, 1040, AmbientAsync),
            ],
            Compile(
                "m1.ts",
                "async /* declare */ declare function f(): Promise<void>;\ndeclare /* async */ async function g(): Promise<void>;\nexport async /* declare */ declare function h(): Promise<void>;\nnamespace N { declare /* async */ async function i(): Promise<void>; }"));
        Assert.Equal(
            [
                (2, 22, 1038, RedundantDeclare),
                (3, 10, 1040, AmbientAsync),
                (4, 10, 1038, RedundantDeclare),
            ],
            Compile(
                "m2.ts",
                "declare module \"fmt\" {\n  export /* async */ declare async function f(): Promise<void>;\n  export async /* declare */ declare function g(): Promise<void>;\n  export declare /* async */ async function h(): Promise<void>;\n}"));
    }

    [Fact]
    public void AmbientModuleCombinedModifierPositiveControlsStayAligned()
    {
        Assert.Equal(
            [(1, 24, 1038, RedundantDeclare)],
            Compile(
                "p1.ts",
                """declare module "fmt" { declare async function f(): Promise<void>; }"""));
        Assert.Equal(
            [(1, 24, 1040, AmbientAsync)],
            Compile(
                "p2.ts",
                """declare module "fmt" { async declare function f(): Promise<void>; }"""));
        Assert.Equal(
            [(1, 1, 1040, AmbientAsync)],
            Compile("p3.d.ts", "async declare function f(): Promise<void>;"));
        Assert.Equal(
            [(1, 9, 1040, AmbientAsync)],
            Compile("p4.d.ts", "declare async function f(): Promise<void>;"));
    }

    [Fact]
    public void CommentTextDoesNotShadowModifierKeywordSpans()
    {
        Assert.Equal(
            [(5, 3, 1040, AmbientAsync)],
            Compile(
                "k01.ts",
                """
                declare namespace N {
                  export
                  /* async
                     note */
                  async function f(): Promise<void>;
                }
                """));
        Assert.Equal(
            [(5, 3, 1038, RedundantDeclare)],
            Compile(
                "k02.ts",
                """
                declare namespace N {
                  export
                  /* declare
                     note */
                  declare function f(): void;
                }
                """));
        Assert.Equal(
            [(1, 42, 1040, AmbientAsync)],
            Compile(
                "k12.ts",
                """declare namespace N { export /* async */ async function f(): Promise<void>; }"""));

        Assert.Equal(
            [(5, 3, 1040, AmbientAsync)],
            Compile(
                "k03.ts",
                """
                declare namespace N {
                  export
                  // @ts-ignore
                  /* async */
                  async function f(): Promise<void>;
                }
                """));
        Assert.Empty(Compile(
            "k07.ts",
            """
            declare namespace N {
              export
              /* async */
              // @ts-ignore
              async function f(): Promise<void>;
            }
            """));
        Assert.Empty(Compile(
            "k08.ts",
            """
            declare namespace N {
              export
              /* async */
              // @ts-expect-error
              async function f(): Promise<void>;
            }
            """));
    }

    [Fact]
    public void AmbientAndOverloadGeneratorsReportTs1221AndTs1222()
    {
        const string ambientGenerator = "Generators are not allowed in an ambient context.";
        const string overloadGenerator = "An overload signature cannot be declared as a generator.";

        Assert.Equal(
            [(1, 17, 1221, ambientGenerator)],
            Compile("g01.ts", "declare function* g(): Iterable<number>;"));
        Assert.Equal(
            [(1, 19, 1221, ambientGenerator)],
            Compile("g02.ts", "declare class C { *m(): Iterable<number>; }"));
        Assert.Equal(
            [(1, 37, 1221, ambientGenerator)],
            Compile("g03.ts", """declare module "m" { export function* g(): Iterable<number>; }"""));
        Assert.Equal(
            [(1, 9, 1222, overloadGenerator)],
            Compile("g04.ts", "function* g(): Iterable<number>;\nfunction* g() { yield 1; }"));
        Assert.Equal(
            [(2, 3, 1222, overloadGenerator)],
            Compile("g05.ts", "class C {\n  *m(): Iterable<number>;\n  *m() { yield 1; }\n}"));
        Assert.Equal(
            [(1, 29, 1222, overloadGenerator)],
            Compile("g06.ts", "abstract class C { abstract *m(): Iterable<number>; }"));

        Assert.Empty(Compile("g07.ts", "function* g() { yield 1; }"));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(
        string fileName,
        string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { fileName },
        });
        using var project = TemporaryProject.Create(config, (fileName, source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        return result.Diagnostics
            .Where(diagnostic => Path.GetFileName(diagnostic.FilePath) == fileName)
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
            var directory = Path.Combine(
                Path.GetTempPath(),
                "typescriptcs-ambient-grammar-residual",
                Guid.NewGuid().ToString("N"));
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

