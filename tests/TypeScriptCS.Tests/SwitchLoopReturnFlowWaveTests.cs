using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SwitchLoopReturnFlowWaveTests
{
    private const string MissingReturnMessage =
        "Function lacks ending return statement and return type does not include 'undefined'.";

    private const string MissingValueMessage =
        "A function whose declared type is neither 'undefined', 'void', nor 'any' must return a value.";

    [Fact]
    public void SwitchGroupsDefaultsAndFallthroughReachTerminalFlow()
    {
        Assert.Empty(CompileCheck("""
            class Parser {
              token(): number { return 0; }

              isStartOfComponent(): boolean {
                switch (this.token()) {
                  case 0:
                  case 1:
                  case 2:
                    return true;
                  default:
                    return false;
                }
              }

              isSingleEscapeCharacter(ch: string): boolean {
                switch (ch) {
                  case "'":
                  case '"':
                  case '\\':
                  case 'b':
                  case 'f':
                  case 'n':
                    return true;
                  default:
                    return false;
                }
              }
            }

            function isEscapeCharacter(ch: string): boolean {
              switch (ch) {
                case 'x':
                case 'u':
                  return true;
                default:
                  return isSingleEscapeCharacter(ch) || isDecimalDigit(ch);
              }
            }

            function isSingleEscapeCharacter(ch: string): boolean {
              return ch.length === 1;
            }

            function isHexDigit(ch: string): boolean {
              switch (ch) {
                case 'a':
                case 'b':
                case 'c':
                case 'd':
                case 'e':
                case 'f':
                  return true;
                default:
                  return isDecimalDigit(ch);
              }
            }

            function isDecimalDigit(ch: string): boolean {
              switch (ch) {
                case '0':
                case '1':
                case '2':
                case '3':
                case '4':
                case '5':
                case '6':
                case '7':
                case '8':
                case '9':
                  return true;
                default:
                  return false;
              }
            }

            function groupedFallthrough(x: number): string {
              let text = '';
              switch (x) {
                case 1:
                  text += 'a';
                case 2:
                  return text;
                default:
                  return 'other';
              }
            }
            """));
    }

    [Fact]
    public void InfiniteLoopsOnlyExitThroughBreakOrReturn()
    {
        Assert.Empty(CompileCheck("""
            function parseComponentRest(): number {
              for (;;) {
                switch (1) {
                  case 1:
                    break;
                  default:
                    return 2;
                }
              }
            }

            function parseComponentCharacters(): string {
              let text = '';
              for (;;) {
                switch (1) {
                  case 1:
                    text += 'x';
                    break;
                  default:
                    return text;
                }
              }
            }

            function infiniteFor(x: number): number {
              for (;;) {
                x++;
              }
            }

            function infiniteWhile(x: number): number {
              while (true) {
                x++;
                continue;
              }
            }

            function infiniteForTrue(x: number): number {
              for (; true;) {
                x++;
              }
            }

            function infiniteDoWhile(x: number): number {
              do {
                x++;
              } while (true);
            }

            function continueOrReturn(x: number): number {
              for (;;) {
                if (x > 0) {
                  continue;
                } else {
                  return x;
                }
              }
            }
            """));
    }

    [Fact]
    public void ExhaustiveSwitchesDoNotRequireTrailingReturn()
    {
        Assert.Empty(CompileCheck("""
            const enum Token { Open, Close, Dot }
            function tokenToString(token: Token): string {
              switch (token) {
                case Token.Open:
                  return '{';
                case Token.Close:
                  return '}';
                case Token.Dot:
                  return '.';
              }
            }

            enum Color { Red, Green }
            function colorName(color: Color): string {
              switch (color) {
                case Color.Red:
                  return 'red';
                case Color.Green:
                  return 'green';
              }
            }

            type Mode = 'a' | 'b';
            function modeName(mode: Mode): string {
              switch (mode) {
                case 'a':
                  return 'A';
                case 'b':
                  return 'B';
              }
            }
            """));
    }

    [Fact]
    public void NonExhaustiveSwitchesAndLoopBreaksStillReportMissingReturn()
    {
        var diagnostics = CompileCheck("""
            const enum Token { A, B, C }
            function missingCase(token: Token): string {
              switch (token) {
                case Token.A:
                  return 'a';
                case Token.B:
                  return 'b';
              }
            }

            function missingDefault(value: number): string {
              switch (value) {
                case 1:
                  return 'one';
              }
            }

            function groupedBreak(x: number): string {
              switch (x) {
                case 1:
                case 2:
                  break;
                default:
                  return 'x';
              }
            }

            function breakFromFor(): string {
              for (;;) {
                break;
              }
            }

            function breakFromWhile(): string {
              while (true) {
                break;
              }
            }

            function conditionalBreak(flag: boolean): string {
              for (;;) {
                if (flag) {
                  break;
                }
                return 'done';
              }
            }

            function finiteWhile(flag: boolean): string {
              while (flag) {
                return 'ok';
              }
            }
            """);

        Assert.Equal(
            [
                (2, 2366, MissingReturnMessage),
                (11, 2366, MissingReturnMessage),
                (18, 2366, MissingReturnMessage),
                (28, 2355, MissingValueMessage),
                (34, 2355, MissingValueMessage),
                (40, 2366, MissingReturnMessage),
                (49, 2366, MissingReturnMessage),
            ],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code, diagnostic.Message)).ToArray());
    }

    [Fact]
    public void LoopBreakExitPreservesAssignedNarrowing()
    {
        Assert.Empty(CompileCheck("""
            declare function fetchValue(): string;
            declare const ready: boolean;
            function read(): string {
              let value: string | undefined = undefined;
              for (;;) {
                if (ready) {
                  value = fetchValue();
                  break;
                }
                return 'fallback';
              }
              return value;
            }
            """));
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-switch-loop-return-wave", Guid.NewGuid().ToString("N"));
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
