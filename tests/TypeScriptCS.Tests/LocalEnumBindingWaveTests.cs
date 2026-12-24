using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class LocalEnumBindingWaveTests
{
    [Fact]
    public void ResolvesLocalEnumInStaticMethodAndBlock()
    {
        var diagnostics = CompileCheck("""
            class ParagraphSplitter {
              private static readonly _whitespaceRegExp: RegExp = /^\s*$/;

              public static splitParagraphs(lines: readonly boolean[]): number {
                enum SplitterState {
                  Start,
                  AwaitingTrailer,
                  ReadingTrailer,
                }

                let state: SplitterState = SplitterState.Start;
                for (const isBlankLine of lines) {
                  switch (state) {
                    case SplitterState.Start:
                      if (!isBlankLine) {
                        state = SplitterState.AwaitingTrailer;
                      }
                      break;
                    case SplitterState.AwaitingTrailer:
                      if (isBlankLine) {
                        state = SplitterState.ReadingTrailer;
                      }
                      break;
                    case SplitterState.ReadingTrailer:
                      if (!isBlankLine) {
                        state = SplitterState.AwaitingTrailer;
                      }
                      break;
                  }
                }

                return ParagraphSplitter._whitespaceRegExp.test("") ? state : 0;
              }

              private static _isWhitespace(text: string): boolean {
                return this._whitespaceRegExp.test(text);
              }
            }

            {
              enum BlockState { Ready, Done }
              const state: BlockState = BlockState.Ready;
              void state;
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ResolvesLocalEnumTypeAnnotationsAndValueComparisons()
    {
        var diagnostics = CompileCheck("""
            function numeric(): number {
              enum State { Start = 0, Awaiting = 1, Reading = 2 }
              let current: State = State.Awaiting;
              let selected: State = State.Start;
              const isAwaiting: boolean = current === State.Awaiting;
              const isNotReading: boolean = current !== State.Reading;
              selected = State.Reading;
              return isAwaiting && isNotReading ? selected : State.Start;
            }

            function text(): string {
              enum Color { Red = "red", Blue = "blue" }
              const red: Color.Red = Color.Red;
              const whole: Color = Color.Blue;
              const current: Color = Color.Red;
              const isRed: boolean = current === Color.Red;
              return isRed && whole === Color.Blue ? whole : red;
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ResolvesQualifiedLocalEnumMemberTypes()
    {
        var diagnostics = CompileCheck("""
            function numeric() {
              enum Direction { Up = 0, Down = 2 }
              const up: Direction.Up = Direction.Up;
              const wrongDirection: Direction.Up = Direction.Down;
              return [up, wrongDirection];
            }

            function text() {
              enum Color { Red = "red", Blue = "blue" }
              const red: Color.Red = Color.Red;
              const wrongColor: Color.Red = Color.Blue;
              return [red, wrongColor];
            }
            """);

        Assert.Equal(
            [
                (4, 9, 2322, "Type 'Direction.Down' is not assignable to type 'Direction.Up'."),
                (11, 9, 2322, "Type 'Color.Blue' is not assignable to type 'Color.Red'."),
            ],
            diagnostics);
    }

    [Fact]
    public void ResolvesHoistedLocalEnumReferences()
    {
        var diagnostics = CompileCheck("""
            function hoisted() {
              let pending: E;
              type Alias = E;
              interface Box { value: E; }
              function make(): E {
                return E.A;
              }
              function identity(value: E): E {
                return value;
              }
              enum E { A = 1, B = 2 }
              pending = identity(make());
              const alias: Alias = E.B;
              const box: Box = { value: pending };
              return [pending, alias, box];
            }

            function nestedHoist() {
              {
                function read(): E { return E.A; }
                enum E { A = 1 }
                return read();
              }
            }

            function typeOfEnum() {
              function first(e: typeof E): number { return e.A; }
              enum E { A = 1 }
              return first(E);
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void KeepsNestedBlockAndOuterEnumsIndependent()
    {
        var diagnostics = CompileCheck("""
            enum State { TopA = 10, TopB = 20 }

            namespace Nested {
              export enum State { NestedA = "nestedA", NestedB = "nestedB" }
            }

            function shadowed() {
              enum State { LocalA = 1, LocalB = 2 }
              let local: State = State.LocalA;
              {
                enum State { Inner = 3 }
                const inner: State = State.Inner;
                void inner;
              }
              local = State.LocalB;
              return local;
            }

            function topLevelUse(value: State): State {
              return value === State.TopA ? State.TopB : value;
            }

            const top: State = State.TopB;
            const nested: Nested.State = Nested.State.NestedB;
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsLocalEnumReferencesOutsideLexicalScope()
    {
        var diagnostics = CompileCheck("""
            function scoped() {
              enum Local { A = 1 }
              const inside: Local = Local.A;
              void inside;
            }

            {
              enum BlockOnly { Ready = 1 }
              const blockValue: BlockOnly = BlockOnly.Ready;
              void blockValue;
            }

            function leaked(): number {
              return Local.A;
            }

            function leakedBlock(): number {
              return BlockOnly.Ready;
            }
            """);

        Assert.Equal(
            [
                (14, 10, 2304, "Cannot find name 'Local'."),
                (18, 10, 2304, "Cannot find name 'BlockOnly'."),
            ],
            diagnostics);
    }

    [Fact]
    public void MergesDuplicateLocalEnumsAndReportsMissingInitializers()
    {
        var validDiagnostics = CompileCheck("""
            function merged() {
              enum E { A = 1 }
              enum E { B = 2, C = A + B }
              const all: E = E.C;
              const total: number = E.A + E.B + E.C;
              return [all, total];
            }
            """);
        Assert.Empty(validDiagnostics);

        var diagnostics = CompileCheck("""
            function f() {
              enum E1 { A }
              enum E1 { B }
              enum E2 { A = 0 }
              enum E2 { B }
              enum E2 { C }
            }
            """);

        Assert.Equal(
            [
                (3, 13, 2432, "In an enum with multiple declarations, only one declaration can omit an initializer for its first enum element."),
                (6, 13, 2432, "In an enum with multiple declarations, only one declaration can omit an initializer for its first enum element."),
            ],
            diagnostics);
    }

    [Fact]
    public void PreservesIncompatibleLocalEnumDeclarationDiagnostics()
    {
        var diagnostics = CompileCheck("""
            function conflict() {
              const enum Mode { A = 1 }
              enum Mode { B = 2 }
              interface Shape { x: number }
              enum Shape { Circle = 1 }
              let value = 1;
              enum value { One = 1 }
            }

            function bodyConflict(Param: number) {
              enum Param { A = 1 }
              var hoisted = 1;
              enum hoisted { B = 2 }
              enum Choice { C = 1 }
              function Choice() { return 1; }
            }
            """);

        Assert.Equal(
            [
                (2, 14, 2567),
                (3, 8, 2567),
                (4, 13, 2567),
                (5, 8, 2567),
                (6, 7, 2567),
                (7, 8, 2567),
                (10, 23, 2567),
                (11, 8, 2567),
                (12, 7, 2567),
                (13, 8, 2567),
                (14, 8, 2567),
                (15, 12, 2567),
            ],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal(
                "Enum declarations can only merge with namespace or other enum declarations.",
                diagnostic.Message));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-local-enum-wave", Guid.NewGuid().ToString("N"));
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
