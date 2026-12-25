using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class V5ParameterAndClassGrammarRegressionTests
{
    [Fact]
    public void ReportsParameterInitializerOutsideImplementation()
    {
        var diagnostics = CompileCheck("""
            function overloaded(x = 1): void;
            function overloaded(x = 1) {}
            class C {
                constructor(x = 1);
                constructor() {}
            }
            interface I {
                m(x = 1): void;
                (x = 1): void;
            }
            type Fn = (x = 1) => void;
            function impl(x = 1) {}
            const arrow = (x = 1) => x;
            const obj = { m(x = 1) {} };
            """);

        Assert.Equal(
            new (int, int, int, string)[]
            {
                (1, 21, 2371, "A parameter initializer is only allowed in a function or constructor implementation."),
                (4, 17, 2371, "A parameter initializer is only allowed in a function or constructor implementation."),
                (8, 7, 2371, "A parameter initializer is only allowed in a function or constructor implementation."),
                (9, 6, 2371, "A parameter initializer is only allowed in a function or constructor implementation."),
                (11, 12, 2371, "A parameter initializer is only allowed in a function or constructor implementation."),
            },
            diagnostics);
    }

    [Fact]
    public void ReportsNonArrayRestParametersAndNonLastRestParameters()
    {
        var diagnostics = CompileCheck("""
            function fn(...x: string) {}
            const arrow = (...x: number) => {};
            class C {
                method(...x: C) {}
            }
            interface I {
                (...x: string): void;
                method(...x: number, ...y: boolean): void;
            }
            var literal: {
                (...x: string): void;
                method(...x: number): void;
            };
            var obj = {
                method(...x: string) {},
                fn: function (...x: number, ...y: Date) {},
                arrow: (...x: string) => {},
            };
            """);

        Assert.Equal(
            new (int, int, int, string)[]
            {
                (1, 13, 2370, "A rest parameter must be of an array type."),
                (2, 16, 2370, "A rest parameter must be of an array type."),
                (4, 12, 2370, "A rest parameter must be of an array type."),
                (7, 6, 2370, "A rest parameter must be of an array type."),
                (8, 12, 1014, "A rest parameter must be last in a parameter list."),
                (8, 12, 2370, "A rest parameter must be of an array type."),
                (8, 26, 2370, "A rest parameter must be of an array type."),
                (11, 6, 2370, "A rest parameter must be of an array type."),
                (12, 12, 2370, "A rest parameter must be of an array type."),
                (15, 12, 2370, "A rest parameter must be of an array type."),
                (16, 19, 1014, "A rest parameter must be last in a parameter list."),
                (16, 19, 2370, "A rest parameter must be of an array type."),
                (16, 33, 2370, "A rest parameter must be of an array type."),
                (17, 13, 2370, "A rest parameter must be of an array type."),
            },
            diagnostics);
    }

    [Fact]
    public void ReportsRestNotLastOncePerParameterList()
    {
        var diagnostics = CompileCheck("""
            function f(...x: string[], y: boolean) {}
            function g(...x: any[], ...y: any[]) {}
            """);

        Assert.Equal(
            new (int, int, int, string)[]
            {
                (1, 12, 1014, "A rest parameter must be last in a parameter list."),
                (2, 12, 1014, "A rest parameter must be last in a parameter list."),
            },
            diagnostics);
    }

    [Fact]
    public void AcceptsArrayCompatibleRestParameterTypesWhenStrictNullChecksAreOff()
    {
        var diagnostics = CompileCheck("""
            function h(...x: null) {}
            function i(...x: undefined) {}
            function a(...x: any) {}
            function g(...x: never) {}
            function arr(...x: any[]) {}
            function ro(...x: readonly number[]) {}
            function roRef(...x: ReadonlyArray<string>) {}
            function tuple(...x: [string, number]) {}
            function constrained<T extends any[]>(...x: T) {}
            function constrainedReadonly<T extends readonly any[]>(...x: T) {}
            function unannotated(...x) {}
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AcceptsRestParameterNarrowedInConditionalTrueBranch()
    {
        var diagnostics = CompileCheck("""
            type F<Options = any[]> = Options extends unknown[]
              ? (app: object, ...options: Options) => any
              : (app: object, options: Options) => any;
            declare const f: F<[string, number]>;
            f({}, 'x', 1);
            """, strict: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsNullishRestParametersUnderStrictNullChecks()
    {
        var diagnostics = CompileCheck("""
            function h(...x: null) {}
            function i(...x: undefined) {}
            function a(...x: any) {}
            function g(...x: never) {}
            """, strict: true);

        Assert.Equal(
            new (int, int, int, string)[]
            {
                (1, 12, 2370, "A rest parameter must be of an array type."),
                (2, 12, 2370, "A rest parameter must be of an array type."),
            },
            diagnostics);
    }

    [Fact]
    public void ReportsPrimitiveClassNamesAndClassExpressions()
    {
        var diagnostics = CompileCheck("""
            class any {}
            class unknown {}
            class never {}
            class number {}
            class string {}
            class boolean {}
            class symbol {}
            class bigint {}
            class object {}
            class undefined {}
            const exprAny = class any {};
            const exprString = class string {};
            """);

        Assert.Equal(
            new (int, int, int, string)[]
            {
                (1, 7, 2414, "Class name cannot be 'any'."),
                (2, 7, 2414, "Class name cannot be 'unknown'."),
                (3, 7, 2414, "Class name cannot be 'never'."),
                (4, 7, 2414, "Class name cannot be 'number'."),
                (5, 7, 2414, "Class name cannot be 'string'."),
                (6, 7, 2414, "Class name cannot be 'boolean'."),
                (7, 7, 2414, "Class name cannot be 'symbol'."),
                (8, 7, 2414, "Class name cannot be 'bigint'."),
                (9, 7, 2414, "Class name cannot be 'object'."),
                (10, 7, 2414, "Class name cannot be 'undefined'."),
                (11, 23, 2414, "Class name cannot be 'any'."),
                (12, 26, 2414, "Class name cannot be 'string'."),
            },
            diagnostics);
    }

    [Fact]
    public void AcceptsMappedTupleRestParameterInsideConditionalInfer()
    {
        var diagnostics = CompileCheck("""
            type Replace<Meta, S> = Meta extends (...args: infer P) => infer R
                ? (...args: { [K in keyof P]: Replace<P[K], S> }) => Replace<R, S>
                : Meta;
            """, strict: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsReservedPrimitiveTypeDeclarationNames()
    {
        var diagnostics = CompileCheck("""
            interface unknown {}
            type never = string;
            enum bigint { A }
            function fn<symbol>() {}
            type Mapped = { [bigint in string]: unknown };
            type InferAny<T> = T extends infer any ? any : never;
            """);

        Assert.Equal(
            new (int, int, int, string)[]
            {
                (1, 11, 2427, "Interface name cannot be 'unknown'."),
                (2, 6, 2457, "Type alias name cannot be 'never'."),
                (3, 6, 2431, "Enum name cannot be 'bigint'."),
                (4, 13, 2368, "Type parameter name cannot be 'symbol'."),
                (5, 18, 2368, "Type parameter name cannot be 'bigint'."),
                (6, 36, 2368, "Type parameter name cannot be 'any'."),
            },
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool strict = false)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = strict,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
                ["noEmit"] = true,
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-v5-parameter-class-grammar", Guid.NewGuid().ToString("N"));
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
