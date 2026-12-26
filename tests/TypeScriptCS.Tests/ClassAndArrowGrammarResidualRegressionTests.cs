using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ClassAndArrowGrammarResidualRegressionTests
{
    [Fact]
    public void QuotedConstructorFieldReportsTs18006()
    {
        Assert.Equal(
            [(1, 11, 18006)],
            Compile("class C { \"constructor\" = 1; }"));
        Assert.Equal(
            [(1, 11, 18006)],
            Compile("class C { 'constructor' = 1; }"));
        Assert.Equal(
            [(1, 18, 18006)],
            Compile("class C { static \"constructor\" = 1; }"));
        Assert.Equal(
            [(1, 11, 18006)],
            Compile("class C { \"\\u0063onstructor\" = 1; }"));

        Assert.Empty(Compile("class C { constructor() {} [\"constructor\"] = 1; \"other\" = 2; }"));
    }

    [Fact]
    public void CommaExpressionInComputedNamesReportsTs1171()
    {
        Assert.Equal(
            [(2, 14, 1171)],
            Compile("""
                declare function key(): number;
                const o = { [key(), 2]: 3 };
                """));
        Assert.Equal(
            [(2, 14, 1171)],
            Compile("""
                declare function key(): number;
                const o = { [key(), 2]() { return 3; } };
                """));
        Assert.Equal(
            [(2, 12, 1171)],
            Compile("""
                declare function key(): number;
                class C { [key(), 2]() {} }
                """));
        Assert.Equal(
            [(2, 16, 1171)],
            Compile("""
                declare function side(): number;
                class C { get [side(), "x"]() { return 1; } }
                """));

        Assert.Empty(Compile("""
            declare function key(): number;
            const o = { [key()]: 1, [key()]() {} };
            class C { [key()]() {} }
            """));
    }

    [Fact]
    public void MtsAndCtsSingleGenericArrowReportsTs7060()
    {
        var mts = CompileProject("case.mts", "export const f = <T>(x: T) => x;", "nodenext");
        Assert.Equal([(1, 19, 7060)], mts);

        var cts = CompileProject("case.cts", "export const f = <T>(x: T) => x;", "nodenext");
        Assert.Equal([(1, 19, 7060)], cts);

        var asyncMts = CompileProject("case.mts", "export const f = async <T>(x: T) => x;", "nodenext");
        Assert.Equal([(1, 25, 7060)], asyncMts);

        Assert.Empty(CompileProject("case.mts", "export const f = <T,>(x: T) => x;", "nodenext"));
        Assert.Empty(CompileProject("case.mts", "export const f = <T extends unknown>(x: T) => x;", "nodenext"));
        Assert.Empty(CompileProject("case.mts", "export const f = <T, U>(x: T, y: U) => x;", "nodenext"));
        Assert.Empty(CompileProject("case.mts", "export function f<T>(x: T) { return x; }", "nodenext"));
        Assert.Empty(CompileProject("case.ts", "export const f = <T>(x: T) => x;", "esnext"));
    }

    [Fact]
    public void AmbientAndOverloadGeneratorsReportTs1221OrTs1222()
    {
        Assert.Equal(
            [(1, 17, 1221)],
            Compile("declare function* g(): Iterable<number>;"));
        Assert.Equal(
            [(1, 19, 1221)],
            Compile("declare class C { *m(): Iterable<number>; }"));
        Assert.Equal(
            [(1, 9, 1222)],
            Compile("""
                function* g(): Iterable<number>;
                function* g() { yield 1; }
                """));
        Assert.Equal(
            [(2, 3, 1222)],
            Compile("""
                class C {
                  *m(): Iterable<number>;
                  *m() { yield 1; }
                }
                """));

        Assert.Empty(Compile("""
            declare function g(): Iterable<number>;
            function g(): Iterable<number>;
            function* g() { yield 1; }
            declare class C { m(): Iterable<number>; }
            class D { *m() { yield 1; } }
            """));
    }

    [Fact]
    public void AmbientModifierSpansSkipCommentsAndPreserveDirectives()
    {
        Assert.Equal(
            [(5, 3, 1040)],
            Compile("""
                declare namespace N {
                  export
                  /* async
                     note */
                  async function f(): Promise<void>;
                }
                """));
        Assert.Equal(
            [(5, 3, 1038)],
            Compile("""
                declare namespace N {
                  export
                  /* declare
                     note */
                  declare const x: number;
                }
                """));
        Assert.Equal(
            [(6, 3, 1040)],
            Compile("""
                declare namespace N {
                  export
                  // @ts-ignore
                  /* async
                     note */
                  async function f(): Promise<void>;
                }
                """));
        Assert.Empty(Compile("""
            declare namespace N {
              export
              /* async */
              // @ts-ignore
              async function f(): Promise<void>;
            }
            """));
    }

    private static (int Line, int Column, int Code)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "esnext", module: "esnext")
            .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
            .ToArray();

    private static (int Line, int Column, int Code)[] CompileProject(
        string fileName,
        string source,
        string moduleKind)
    {
        using var project = TemporaryProject.Create(
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = new Dictionary<string, object?>
                {
                    ["strict"] = true,
                    ["noEmit"] = true,
                    ["target"] = "esnext",
                    ["module"] = moduleKind,
                    ["moduleResolution"] = moduleKind == "esnext" ? "bundler" : moduleKind,
                    ["skipLibCheck"] = true,
                },
                ["files"] = new[] { fileName },
            }),
            (fileName, source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        return result.Diagnostics
            .OrderBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .Select(diagnostic =>
            {
                var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code);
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
                "typescriptcs-class-arrow-grammar",
                Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var path = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
    }
}
