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
    public void CommaComputedNamesDoNotLeakToBindingsFieldsOrSignatures()
    {
        var bindingVariable = Compile("""
            declare function key(): number;
            const { [key(), 2]: x } = {};
            """);
        Assert.DoesNotContain(bindingVariable, static item => item.Code == 1171);
        Assert.Contains(bindingVariable, static item => item.Code == 2339);

        Assert.Empty(Compile("""
            declare function key(): number;
            function f({ [key(), 2]: x }: any): void {}
            """));
        Assert.Empty(Compile("""
            declare function key(): number;
            const { a: { [key(), 2]: x } } = { a: {} } as any;
            """));
        Assert.Empty(Compile("""
            declare function key(): number;
            let x = 0;
            ({ [key(), 2]: x } = {} as any);
            """));
        Assert.Equal(
            [(2, 15, 1054)],
            Compile("""
                declare function side(): number;
                class C { get [side(), "x"](v: number) { return 1; } }
                """));

        foreach (var source in new[]
        {
            "declare function key(): number; class C { [key(), 2] = 3; }",
            "declare function key(): number; interface I { [key(), 2]: number; }",
            "declare function key(): number; type T = { [key(), 2]: number };",
        })
        {
            Assert.DoesNotContain(Compile(source), static item => item.Code == 1171);
        }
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
        Assert.Empty(CompileProject("case.MTS", "export const f = <T>(x: T) => x;", "nodenext"));
    }

    [Fact]
    public void UseStrictPrologueWithNonSimpleParametersReportsTs1346AndTs1347()
    {
        Assert.Equal(
            [(1, 12, 1346), (1, 21, 1347)],
            Compile("function f(a = 1) { \"use strict\"; }"));

        foreach (var source in new[]
        {
            "function f({ a }: { a: number }) { \"use strict\"; }",
            "function f(...xs: number[]) { \"use strict\"; }",
            "const f = (a = 1) => { \"use strict\"; };",
            "const f = function (a = 1) { \"use strict\"; };",
            "class C { m(a = 1) { \"use strict\"; } }",
            "class C { constructor(public a = 1) { \"use strict\"; } }",
        })
        {
            Assert.Equal([1346, 1347], Compile(source).Select(static item => item.Code).ToArray());
        }

        Assert.Empty(Compile("function f(a: number) { \"use strict\"; }"));
        Assert.Equal(
            [1346, 1347],
            Compile("function f(a = 1) { \"other\"; \"use strict\"; }")
                .Select(static item => item.Code)
                .ToArray());
        Assert.Empty(Compile("declare function useStrict(): void; function f(a = 1) { useStrict(); \"use strict\"; }"));
        Assert.Empty(Compile("function f(a = 1) { \"strict-ish\"; }"));
        Assert.Empty(
            TestCompiler.CompileDiagnosticsWithPositions("function f(a = 1) { \"use strict\"; }", target: "es2015"));
    }

    [Fact]
    public void ParameterPropertyConstructorNameOnlyReportsTs2398OnRealConstructors()
    {
        Assert.Equal(
            [(1, 27, 2369)],
            Compile("export interface I { new (public constructor: any): I; }"));
        Assert.Equal(
            [(1, 22, 2369)],
            Compile("export type T = new (public constructor: any) => object;"));
        Assert.Equal(
            [(1, 37, 2398)],
            Compile("export class C { constructor(public constructor: any) {} }"));
        Assert.Empty(Compile("export class C { constructor(public value: any) {} }"));
    }

    [Fact]
    public void UseStrictFailureSuppressesInvalidSetterParameterDiagnostic()
    {
        Assert.Equal(
            [(1, 15, 7032), (1, 17, 1346), (1, 26, 1347)],
            Compile("class C { set x(v = 1) { \"use strict\"; } }"));
        Assert.Equal(
            [(1, 15, 1052), (1, 15, 7032)],
            Compile("class C { set x(v = 1) {} }"));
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
