using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TsdocResidualWaveTests
{
    [Fact]
    public void StringEnumEqualityNarrowsOwnBranchAndAllowsReassignment()
    {
        Assert.Empty(CompileCheck("""
            enum Navigation {
              Exports = '.',
              Members = '#',
              Locals = '~'
            }

            function normalizeNavigation(
              navigation: Navigation
            ): Navigation.Locals | Navigation.Exports | undefined {
              if (navigation === Navigation.Members) {
                navigation = Navigation.Exports;
              } else if (navigation === Navigation['Locals']) {
                navigation = Navigation['Exports'];
              }
              return navigation;
            }

            function normalizeNegatedNavigation(
              navigation: Navigation
            ): Navigation.Locals | Navigation.Exports | undefined {
              if (navigation !== Navigation.Members) {
                return navigation;
              }
              return Navigation.Exports;
            }
            """));
    }

    [Fact]
    public void StringEnumEqualityStillRejectsAnUncoveredMember()
    {
        var diagnostics = CompileCheck("""
            enum Navigation {
              Exports = '.',
              Members = '#',
              Locals = '~'
            }

            function rejectUnnarrowedNavigation(
              navigation: Navigation
            ): Navigation.Exports | undefined {
              if (navigation === Navigation.Members) {
                navigation = Navigation.Exports;
              }
              return navigation;
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((13, 3, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("Navigation.Exports", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ImportedStringEnumEqualityNarrowsOwnBranch()
    {
        Assert.Empty(CompileCheck(
            """
            import { Navigation } from './navigation';

            export function normalizeImported(
              navigation: Navigation
            ): Navigation.Locals | Navigation.Exports | undefined {
              if (navigation === Navigation.Members) {
                navigation = Navigation.Exports;
              }
              return navigation;
            }
            """,
            ("navigation.ts", """
            export enum Navigation {
              Exports = '.',
              Members = '#',
              Locals = '~'
            }
            """)));
    }

    [Fact]
    public void ImpossiblePropertyGuardAllowsLaterAssignmentToDeclaredType()
    {
        Assert.Empty(CompileCheck("""
            class Tokenizer {
              private static _charCodeMap: { [charCode: number]: number | undefined };
              private static _punctuationTokens: { [tokenKind: number]: boolean };

              private static ensure(): void {
                if (Tokenizer._charCodeMap) {
                  return;
                }
                Tokenizer._charCodeMap = {};
                Tokenizer._punctuationTokens = {};
              }
            }

            interface Holder {
              value: { a: number };
              other: string;
            }

            function assignHolder(holder: Holder): string {
              if (holder.value) {
                return holder.other;
              }
              holder.value = { a: 1 };
              return holder.other;
            }

            interface Nested {
              inner: { value: { a: number }; sibling: string };
            }

            function assignNested(nested: Nested): string {
              if (nested.inner.value) {
                return nested.inner.sibling;
              }
              nested.inner.value = { a: 1 };
              return nested.inner.sibling;
            }

            function assignNarrowedHolder(holder: Holder | undefined): string {
              if (!holder) {
                return 'missing';
              }
              if (holder.value) {
                return holder.other;
              }
              holder.value = { a: 1 };
              return holder.other;
            }
            """));
    }

    [Fact]
    public void ExhaustiveDiscriminantEliminationStillNarrowsRootToNever()
    {
        Assert.Empty(CompileCheck("""
            interface A {
              code: 'a';
              other: string;
            }
            interface B {
              code: 'b';
              value: number;
            }
            type AB = A | B;

            declare function assertNever(value: never): never;

            function exhaustiveSwitch(value: AB): string {
              switch (value.code) {
                case 'a':
                  return value.other;
                case 'b':
                  return String(value.value);
                default:
                  return assertNever(value);
              }
            }

            function impossibleDiscriminant(value: AB): string {
              if (value.code === 'a') {
                if (typeof value.code === 'string') {
                  return value.other;
                }
                return assertNever(value);
              }
              return String(value.value);
            }
            """));
    }

    [Fact]
    public void ImpossiblePropertyReadsStayNeverAndAssignmentsUseDeclaredType()
    {
        var diagnostics = CompileCheck("""
            interface Holder {
              value: { a: number };
            }

            function readImpossible(holder: Holder): number {
              if (holder.value) {
                return 1;
              }
              return holder.value.a;
            }

            function rejectBadAssignment(holder: Holder): void {
              if (holder.value) {
                return;
              }
              holder.value = { a: 'bad' };
            }

            class StaticHolder {
              static value: { a: number };

              static assign(): void {
                if (StaticHolder.value) {
                  return;
                }
                StaticHolder.value = { a: 'bad' };
              }
            }
            """);

        Assert.Equal(
            [
                (9, 23, 2339, "Property 'a' does not exist on type 'never'."),
                (16, 20, 2322, "Type 'string' is not assignable to type 'number'."),
                (26, 28, 2322, "Type 'string' is not assignable to type 'number'."),
            ],
            diagnostics.Select(static diagnostic =>
                (diagnostic.Line, diagnostic.Column, diagnostic.Code, diagnostic.Message)).ToArray());
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        params (string Path, string Content)[] additionalFiles)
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
            ["files"] = new[] { "index.ts" }.Concat(additionalFiles.Select(static file => file.Path)).ToArray(),
        });
        using var project = TemporaryProject.Create(config, [("index.ts", source), .. additionalFiles]);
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tsdoc-residual-wave", Guid.NewGuid().ToString("N"));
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
