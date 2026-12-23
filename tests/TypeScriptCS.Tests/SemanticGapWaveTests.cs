using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SemanticGapWaveTests
{
    [Fact]
    public void ReportsUsedBeforeAssignedForTopLevelInitializerFlow()
    {
        const string source = """
            class C { }
            let x: C;
            let y = x;
            """;
        var diagnostic = Assert.Single(CompileCheck([("index.ts", source)]));
        Assert.Equal((3, 9, 2454), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Variable 'x' is used before being assigned.", diagnostic.Message);

        const string benign = """
            let definite!: number;
            let definiteUse = definite;
            let optional: string | undefined;
            let optionalUse = optional;
            let unknownValue: unknown;
            let unknownUse = unknownValue;
            let nonNullSource: number;
            let nonNullUse = nonNullSource!;
            """;
        Assert.Empty(CompileCheck([("index.ts", benign)]));
    }

    [Fact]
    public void ReportsUsedBeforeAssignedForAugmentedModuleType()
    {
        var diagnostics = CompileCheck(
            [
                ("observable.d.ts", """
                    declare module "observable" {
                        class Observable<T> {
                            filter(pred: (e: T) => boolean): Observable<T>;
                        }
                    }
                    """),
                ("map.ts", """
                    import { Observable } from "observable";
                    declare module "observable" {
                        interface Observable<T> {
                            map<U>(proj: (e: T) => U): Observable<U>;
                        }
                    }
                    """),
                ("main.ts", """
                    import { Observable } from "observable";
                    import "./map";

                    let x: Observable<number>;
                    let y = x.map(x => x + 1);
                    """),
            ],
            new Dictionary<string, object?> { ["module"] = "commonjs" });
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(("main.ts", 5, 9, 2454), (diagnostic.File, diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Variable 'x' is used before being assigned.", diagnostic.Message);
    }

    [Fact]
    public void ChecksConstructorBodiesWithThisAndInheritedGenericProps()
    {
        const string source = """
            class C1 { y: number = 0; }
            class C2 {
                m1: C1;
                x: number = 0;
                constructor() {
                    this.m1 = new C1();
                    this.m1.y = 10;
                    this.m1.missing = 20;
                }
            }
            """;
        var diagnostic = Assert.Single(CompileCheck([("index.ts", source)]));
        Assert.Equal((8, 17, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'missing' does not exist on type 'C1'.", diagnostic.Message);

        const string inherited = """
            declare namespace React {
                class Component<P, S> { props: P; }
            }
            class Details extends React.Component<{ id: number }, {}> {
                render() { return this.props.id; }
            }
            """;
        Assert.Empty(CompileCheck([("index.ts", inherited)]));
    }

    [Fact]
    public void ContextuallyTypesFunctionExpressionsAndMethodThis()
    {
        const string source = """
            class Cell { }
            class Ship {
                isSunk: boolean = false;
            }
            class Board {
                ships: Ship[] = [];
                cells: Cell[] = [];
                private allShipsSunk() {
                    return this.ships.every(function (val) { return val.isSunk; });
                }
            }
            let typed: (x: string) => void = function (x) { x.length; };
            let arrow: (x: string) => void = (x) => x.length;
            """;
        Assert.Empty(CompileCheck([("index.ts", source)]));

        const string callbackError = """
            declare function invoke(cb: (x: string) => void): void;
            invoke(function (x) { x.leng; });
            """;
        var diagnostic = Assert.Single(CompileCheck([("index.ts", callbackError)]));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal("Property 'leng' does not exist on type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void ReportsMissingLiteralJsxIntrinsicTagDiagnostics()
    {
        const string source = """
            declare namespace JSX {
                interface Element { }
                interface IntrinsicElements {
                    div: any
                }
            }
            var CustomTag: "h1" = "h1";
            <CustomTag> Hello World </CustomTag>
            """;
        var diagnostics = CompileCheck(
            [("file.tsx", source)],
            new Dictionary<string, object?> { ["jsx"] = "preserve" });
        Assert.Equal(
            [(8, 1, 2339), (8, 2, 2604)],
            diagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.Equal("Property 'h1' does not exist on type 'JSX.IntrinsicElements'.", diagnostics[0].Message);
        Assert.Equal("JSX element type 'CustomTag' does not have any construct or call signatures.", diagnostics[1].Message);
    }

    [Fact]
    public void ContextuallyTypesInlineJsxArrowAttributes()
    {
        const string source = """
            declare namespace JSX {
                interface Element { }
                interface IntrinsicElements {
                    test1: Attribs1;
                }
            }
            interface Attribs1 {
                c1?: (x: string) => void;
            }
            <test1 c1={(x) => x.length} />;
            <test1 data-c1={(x) => x.leng} />;
            <test1 c1={(x) => x.leng} />;
            """;
        var diagnostics = CompileCheck(
            [("file.tsx", source)],
            new Dictionary<string, object?> { ["jsx"] = "preserve" });
        Assert.Equal(
            [(11, 18, 7006), (12, 21, 2339)],
            diagnostics.Select(static d => (d.Line, d.Column, d.Code)).ToArray());
        Assert.Equal("Parameter 'x' implicitly has an 'any' type.", diagnostics[0].Message);
        Assert.Equal("Property 'leng' does not exist on type 'string'.", diagnostics[1].Message);
    }

    private static (string File, int Line, int Column, int Code, string Message)[] CompileCheck(
        (string Path, string Content)[] files,
        Dictionary<string, object?>? extraOptions = null)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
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
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        using var project = TemporaryProject.Create(config, files);
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        return result.Diagnostics
            .OrderBy(static diagnostic => Path.GetFileName(diagnostic.FilePath), StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .Select(diagnostic =>
            {
                var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                return (Path.GetFileName(diagnostic.FilePath), position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-semantic-gap-wave", Guid.NewGuid().ToString("N"));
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
