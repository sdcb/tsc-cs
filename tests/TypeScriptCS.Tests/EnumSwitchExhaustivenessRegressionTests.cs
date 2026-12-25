using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class EnumSwitchExhaustivenessRegressionTests
{
    private const string MissingReturnMessage =
        "Function lacks ending return statement and return type does not include 'undefined'.";

    [Fact]
    public void ExhaustiveLocalConstAndRegularEnumSwitchesNeedNoTrailingReturn()
    {
        Assert.Empty(CompileCheck("""
            const enum CommitType { Current, Incoming, Both }
            function commitTypeToString(type: CommitType): string {
              switch (type) {
                case CommitType.Current: return 'current';
                case CommitType.Incoming: return 'incoming';
                case CommitType.Both: return 'both';
              }
            }

            enum Color { Red, Green, Blue }
            function colorName(color: Color): string {
              switch (color) {
                case Color.Red: return 'red';
                case Color.Green: return 'green';
                case Color.Blue: return 'blue';
              }
            }
            """));
    }

    [Fact]
    public void ExhaustiveEnumSwitchesThroughNamedAndNamespaceImportsNeedNoTrailingReturn()
    {
        var diagnostics = CompileProject(
            ("interfaces.ts", """
                export const enum CommitType { Current, Incoming, Both }
                export enum Direction { Up, Down }
                """),
            ("index.ts", """
                import * as interfaces from './interfaces';
                import { CommitType, Direction } from './interfaces';

                function namespaceConstEnum(type: interfaces.CommitType): string {
                  switch (type) {
                    case interfaces.CommitType.Current: return 'current';
                    case interfaces.CommitType.Incoming: return 'incoming';
                    case interfaces.CommitType.Both: return 'both';
                  }
                }

                function namedConstEnum(type: CommitType): string {
                  switch (type) {
                    case CommitType.Current: return 'current';
                    case CommitType.Incoming: return 'incoming';
                    case CommitType.Both: return 'both';
                  }
                }

                function namedRegularEnum(direction: Direction): string {
                  switch (direction) {
                    case Direction.Up: return 'up';
                    case Direction.Down: return 'down';
                  }
                }

                function namespaceRegularEnum(direction: interfaces.Direction): string {
                  switch (direction) {
                    case interfaces.Direction.Up: return 'up';
                    case interfaces.Direction.Down: return 'down';
                  }
                }
                """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void MissingEnumMemberStillReportsTs2366()
    {
        var diagnostics = CompileProject(
            ("interfaces.ts", """
                export const enum CommitType { Current, Incoming, Both }
                export enum Direction { Up, Down }
                """),
            ("index.ts", """
                import * as interfaces from './interfaces';
                import { CommitType, Direction } from './interfaces';

                function missingNamespaceMember(type: interfaces.CommitType): string {
                  switch (type) {
                    case interfaces.CommitType.Current: return 'current';
                    case interfaces.CommitType.Incoming: return 'incoming';
                  }
                }

                function missingNamedImportMember(type: CommitType): string {
                  switch (type) {
                    case CommitType.Current: return 'current';
                    case CommitType.Both: return 'both';
                  }
                }

                function missingRegularEnumMember(direction: Direction): string {
                  switch (direction) {
                    case Direction.Up: return 'up';
                  }
                }
                """));

        Assert.Equal([4, 11, 18], diagnostics.Select(static item => item.Line).ToArray());
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal(2366, diagnostic.Code);
            Assert.Equal(MissingReturnMessage, diagnostic.Message);
        });
    }

    [Fact]
    public void EnumSwitchControlFlowPreservesDefaultBreakFallthroughAndReturnRules()
    {
        var diagnostics = CompileCheck("""
            const enum CommitType { Current, Incoming, Both }

            function groupedFallthrough(type: CommitType): string {
              switch (type) {
                case CommitType.Current:
                case CommitType.Incoming:
                  return 'both';
                case CommitType.Both:
                  return 'both';
              }
            }

            function caseBreakStillFallsOut(type: CommitType): string {
              switch (type) {
                case CommitType.Current:
                  break;
                case CommitType.Incoming:
                  return 'incoming';
                case CommitType.Both:
                  return 'both';
              }
            }

            function defaultBreakStillFallsOut(type: CommitType): string {
              switch (type) {
                case CommitType.Current:
                  return 'current';
                case CommitType.Incoming:
                  return 'incoming';
                case CommitType.Both:
                  return 'both';
                default:
                  break;
              }
            }

            function defaultReturnCoversMissingCase(type: CommitType): string {
              switch (type) {
                case CommitType.Current:
                  return 'current';
                default:
                  return 'other';
              }
            }

            function finalCaseFallsOut(type: CommitType): string {
              switch (type) {
                case CommitType.Current:
                  return 'current';
                case CommitType.Incoming:
                  return 'incoming';
                case CommitType.Both:
                  break;
              }
            }
            """);

        Assert.Equal([13, 24, 46], diagnostics.Select(static item => item.Line).ToArray());
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal(2366, diagnostic.Code);
            Assert.Equal(MissingReturnMessage, diagnostic.Message);
        });
    }

    [Fact]
    public void ExplicitNumericAndMemberUnionEnumSwitchesResolveImportedMembersByValue()
    {
        var diagnostics = CompileProject(
            ("codes.ts", """
                export const enum Code { Start = 10, Middle = 4, End = 80 }
                export enum Status { Ready = 3, Busy = 9 }
                """),
            ("index.ts", """
                import * as codes from './codes';
                import { Code, Status } from './codes';

                function namespaceCode(code: codes.Code): string {
                  switch (code) {
                    case codes.Code.Start: return 'start';
                    case codes.Code.Middle: return 'middle';
                    case codes.Code.End: return 'end';
                  }
                }

                function namedStatus(status: Status): string {
                  switch (status) {
                    case Status.Ready: return 'ready';
                    case Status.Busy: return 'busy';
                  }
                }

                function memberUnion(type: codes.Code.Start | codes.Code.Middle | codes.Code.End): string {
                  switch (type) {
                    case codes.Code.Start: return 'start';
                    case codes.Code.Middle: return 'middle';
                    case codes.Code.End: return 'end';
                  }
                }

                function missingMiddle(code: Code): string {
                  switch (code) {
                    case Code.Start: return 'start';
                    case Code.End: return 'end';
                  }
                }
                """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((27, 2366, MissingReturnMessage),
            (diagnostic.Line, diagnostic.Code, diagnostic.Message));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        CompileProject(("index.ts", source));

    private static (int Line, int Column, int Code, string Message)[] CompileProject(
        params (string Path, string Content)[] files)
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
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        using var project = TemporaryProject.Create(config, files);
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        return result.Diagnostics
            .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-enum-switch", Guid.NewGuid().ToString("N"));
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
