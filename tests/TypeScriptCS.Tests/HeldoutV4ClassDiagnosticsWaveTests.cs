using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV4ClassDiagnosticsWaveTests
{
    [Fact]
    public void ReportsMissingConstructorAndMethodImplementations()
    {
        const string source = """
            class C {
               constructor();
               foo();
            }
            """;

        var diagnostics = Compile(source);
        Assert.Collection(
            diagnostics,
            constructor =>
            {
                Assert.Equal((2, 4, 2390), (constructor.Line, constructor.Column, constructor.Code));
                Assert.Equal("Constructor implementation is missing.", constructor.Message);
            },
            method =>
            {
                Assert.Equal((3, 4, 2391), (method.Line, method.Column, method.Code));
                Assert.Equal("Function implementation is missing or not immediately following the declaration.", method.Message);
            });
    }

    [Fact]
    public void AllowsImplementedOverloadsAmbientAbstractAndOptionalMembers()
    {
        const string source = """
            class Implemented {
                constructor();
                constructor(value: number) { }
                foo(): void;
                foo(value?: number): void { }
                optional?(): void;
            }
            declare class Ambient {
                constructor();
                foo();
            }
            abstract class AbstractClass {
                abstract foo(): void;
            }
            """;

        Assert.Empty(Compile(source));
    }

    [Fact]
    public void ReportsDuplicateClassPropertyAndMethodIdentifiers()
    {
        const string source = """
            class C {
                x: number;
                x() {
                    return 1;
                }
            }

            class D {
                x: number;
                x(v) { }
            }
            """;

        var diagnostics = Compile(source);
        Assert.Collection(
            diagnostics,
            first => Assert.Equal((2, 5, 2300, "Duplicate identifier 'x'."), (first.Line, first.Column, first.Code, first.Message)),
            second => Assert.Equal((3, 5, 2300, "Duplicate identifier 'x'."), (second.Line, second.Column, second.Code, second.Message)),
            third => Assert.Equal((9, 5, 2300, "Duplicate identifier 'x'."), (third.Line, third.Column, third.Code, third.Message)),
            fourth => Assert.Equal((10, 5, 2300, "Duplicate identifier 'x'."), (fourth.Line, fourth.Column, fourth.Code, fourth.Message)));
    }

    [Fact]
    public void AllowsClassMethodOverloadsAccessorPairsAndStaticInstanceNames()
    {
        const string source = """
            class Valid {
                static x: number;
                x: number;
                foo(): void;
                foo(value: number): void { }
                get value(): number { return 1; }
                set value(input: number) { }
            }
            """;

        Assert.Empty(Compile(source));
    }

    [Fact]
    public void ReportsDuplicateTypeLiteralPropertyIdentifiers()
    {
        const string source = """
            let x = {} as {a: number; a: number};
            """;

        var diagnostics = Compile(source, declaration: true);
        Assert.Collection(
            diagnostics,
            first => Assert.Equal((1, 16, 2300, "Duplicate identifier 'a'."), (first.Line, first.Column, first.Code, first.Message)),
            second => Assert.Equal((1, 27, 2300, "Duplicate identifier 'a'."), (second.Line, second.Column, second.Code, second.Message)));
    }

    [Fact]
    public void AllowsTypeLiteralMethodOverloads()
    {
        const string source = """
            let value = {} as { a: number; b: string; run(x: string): number; run(x: number): string; };
            """;

        Assert.Empty(Compile(source));
    }

    [Fact]
    public void ReportsPrivatePropertyMismatchForClassImplements()
    {
        const string source = """
            class C {
                public foo(x: any) { return x; }
                private x = 1;
            }

            interface I extends C {
                other(x: any): any;
            }

            class D2 implements I {
                public foo(x: any) { return x }
                private x = 3;
                other(x: any) { return x }
            }
            """;

        var diagnostic = Assert.Single(Compile(source));
        Assert.Equal((10, 7, 2420), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Class 'D2' incorrectly implements interface 'I'.\n  Types have separate declarations of a private property 'x'.",
            diagnostic.Message);
    }

    [Fact]
    public void AllowsSharedPrivatePropertyWhenClassInheritsInterfaceBase()
    {
        const string source = """
            class C {
                private x = 1;
            }
            interface I extends C {
            }
            class D extends C implements I {
            }
            """;

        Assert.Empty(Compile(source));
    }

    [Fact]
    public void ReportsStaticReadonlyIndexSignatureWrites()
    {
        const string source = """

            class B {
                static readonly [s: string]: number;
                static readonly [s: number]: 42 | 233
            }

            class D {
                static [s: string]: number;
                static [s: number]: 42 | 233
            }

            interface IB {
                static [s: string]: number;
                static [s: number]: 42 | 233;
            }

            declare const v: number
            declare const i: IB
            if (v === 0) {
                B.a = D.a
                B[2] = D[2]
            } else if (v === 1) {
                D.a = B.a
                D[2] = B[2]
            } else if (v === 2) {
                B.a = i.a
                B[2] = i[2]
                D.a = i.a
                D[2] = i [2]
            } else if (v === 3) {
                i.a = B.a
                i[2] = B[2]
            } else if (v === 4) {
                i.a = D.a
                i[2] = B[2]
            }
            """;

        var diagnostics = Compile(source, strict: true);
        Assert.Collection(
            diagnostics,
            first => Assert.Equal((13, 5, 1071), (first.Line, first.Column, first.Code)),
            second => Assert.Equal((14, 5, 1071), (second.Line, second.Column, second.Code)),
            third => Assert.Equal((20, 5, 2542, "Index signature in type 'typeof B' only permits reading."), (third.Line, third.Column, third.Code, third.Message)),
            fourth => Assert.Equal((21, 5, 2542, "Index signature in type 'typeof B' only permits reading."), (fourth.Line, fourth.Column, fourth.Code, fourth.Message)),
            fifth => Assert.Equal((26, 5, 2542, "Index signature in type 'typeof B' only permits reading."), (fifth.Line, fifth.Column, fifth.Code, fifth.Message)),
            sixth => Assert.Equal((27, 5, 2542, "Index signature in type 'typeof B' only permits reading."), (sixth.Line, sixth.Column, sixth.Code, sixth.Message)));
    }

    [Fact]
    public void AllowsMutableStaticIndexSignatureWritesAndReads()
    {
        const string source = """
            class B {
                static readonly [s: string]: number;
                static readonly [s: number]: 42 | 233;
            }
            class D {
                static [s: string]: number;
                static [s: number]: 42 | 233;
            }
            D.a = B.a;
            D[2] = B[2];
            const readProperty = B.a;
            const readElement = B[2];
            """;

        Assert.Empty(Compile(source, strict: true));
    }

    [Fact]
    public void DoesNotTreatSameOffsetPrivatePropertiesInDifferentFilesAsSameDeclaration()
    {
        const string secondFile = "import { I } from \"./a\";\n" +
            "class D2 implements I {\n" +
            "    private x = 3;\n" +
            "}\n";
        var secondXOffset = secondFile.IndexOf("private x", StringComparison.Ordinal) + "private ".Length;
        var firstPrefix = "export class C {\n    private ";
        var firstPadding = new string(' ', secondXOffset - firstPrefix.Length);
        var firstFile = firstPadding + firstPrefix + "x = 1;\n}\n" +
            "export interface I extends C {}\n";
        Assert.Equal(
            firstFile.IndexOf("private x", StringComparison.Ordinal) + "private ".Length,
            secondXOffset);

        var diagnostics = CompileFiles(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["a.ts"] = firstFile,
            ["b.ts"] = secondFile,
        });
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("b.ts", 2, 7, 2420), (diagnostic.File, diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Class 'D2' incorrectly implements interface 'I'.\n  Types have separate declarations of a private property 'x'.",
            diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(
        string source,
        bool strict = false,
        bool declaration = false) =>
        CompileFiles(
                new Dictionary<string, string>(StringComparer.Ordinal) { ["index.ts"] = source },
                strict,
                declaration)
            .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code, diagnostic.Message))
            .ToArray();

    private static (string File, int Line, int Column, int Code, string Message)[] CompileFiles(
        IReadOnlyDictionary<string, string> files,
        bool strict = false,
        bool declaration = false)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["strict"] = strict,
            ["noEmit"] = true,
            ["noErrorTruncation"] = true,
            ["skipDefaultLibCheck"] = true,
            ["types"] = Array.Empty<string>(),
        };
        if (declaration)
        {
            compilerOptions["declaration"] = true;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files.Keys.OrderBy(static name => name, StringComparer.Ordinal).ToArray(),
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v4-class-diagnostics", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (name, source) in files)
            {
                var path = Path.Combine(directory, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, source);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    var relativePath = Path.GetRelativePath(directory, diagnostic.FilePath).Replace('\\', '/');
                    return (relativePath, position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}


