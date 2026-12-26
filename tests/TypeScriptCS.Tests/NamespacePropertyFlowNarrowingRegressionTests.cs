using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NamespacePropertyFlowNarrowingRegressionTests
{
    private const string VscodeDeclarations = """
        declare module 'vscode' {
            export interface ModeEditorA {
                readonly kind: 'a';
                readonly aValue: number;
            }
            export interface ModeEditorB {
                readonly kind: 'b';
                readonly bValue: string;
            }
            export type ModeEditor = ModeEditorA | ModeEditorB;
            export interface TextDocument {
                readonly uri: string;
                readonly languageId: string;
            }
            export interface TextEditor {
                readonly document: TextDocument;
                readonly selection: { readonly active: number };
            }
            export interface WorkspaceFolder {
                readonly name: string;
                readonly uri: string;
            }
            export namespace window {
                export const activeTextEditor: TextEditor | undefined;
                export const modeEditor: ModeEditor | undefined;
                export namespace inner {
                    export const maybeNumber: number | undefined;
                }
            }
            export namespace workspace {
                export const workspaceFolders: readonly WorkspaceFolder[] | undefined;
            }
        }

        declare module 'inner-lib' {
            export namespace win {
                export const maybeNumber: number | undefined;
            }
        }

        declare module 'barrel-lib' {
            export * from 'inner-lib';
        }

        declare namespace GlobalNs {
            namespace inner {
                const maybeNumber: number | undefined;
            }
        }
        """;

    [Fact]
    public void NarrowsImportedNamespacePropertyPathsForTruthyGuardsAndRepeatedAccesses()
    {
        const string source = """
            import * as vscode from 'vscode';

            export function activeEditor() {
              if (vscode.window.activeTextEditor) {
                const mismatch: string = vscode.window['activeTextEditor'];
                const active: number = vscode.window['activeTextEditor'].selection.active;
                const uri: string = vscode.window['activeTextEditor'].document.uri;
                void mismatch;
                void active;
                void uri;
              }
            }

            export function workspaceFolders() {
              if (vscode.workspace.workspaceFolders) {
                const filtered = vscode.workspace['workspaceFolders'].filter(folder => folder.name === 'x');
                const names = vscode.workspace['workspaceFolders'].map(folder => folder.name);
                const count = vscode.workspace['workspaceFolders'].length;
                void filtered;
                void names;
                void count;
              }
            }
            """;

        var diagnostics = Compile(source);

        var mismatch = Assert.Single(diagnostics);
        Assert.Equal(2322, mismatch.Code);
        Assert.Contains("Type 'TextEditor' is not assignable to type 'string'", mismatch.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NarrowsNestedNamespacesElementKeysNamedImportsReexportsAndGlobals()
    {
        const string source = """
            import * as vscode from 'vscode';
            import { window as win } from 'vscode';
            import { win as barrelWin } from 'barrel-lib';

            const foldersKey = 'workspaceFolders' as const;
            let mutableFoldersKey = 'workspaceFolders' as const;

            export function nestedNamespace() {
              if (vscode.window.inner.maybeNumber) {
                const mismatch: string = vscode.window.inner['maybeNumber'];
                void mismatch;
              }
            }

            export function constElementKey() {
              if (vscode.workspace[foldersKey]) {
                const filtered = vscode.workspace[foldersKey].filter(folder => folder.name === 'x');
                void filtered;
              }
            }

            export function mutableElementKey() {
              if (vscode.workspace[mutableFoldersKey]) {
                const filtered = vscode.workspace[mutableFoldersKey].filter(folder => folder.name === 'x');
                void filtered;
              }
            }

            export function namedAndReexportedNamespaces() {
              if (win.activeTextEditor) {
                const mismatch: string = win['activeTextEditor'];
                void mismatch;
              }
              if (barrelWin.maybeNumber) {
                const mismatch: string = barrelWin['maybeNumber'];
                void mismatch;
              }
            }

            export function globalNamespace() {
              if (GlobalNs.inner.maybeNumber) {
                const mismatch: string = GlobalNs.inner['maybeNumber'];
                void mismatch;
              }
            }
            """;

        var diagnostics = Compile(source);

        Assert.Equal(4, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal(2322, diagnostic.Code);
            Assert.Contains("is not assignable to type 'string'", diagnostic.Message, StringComparison.Ordinal);
        });
        Assert.Equal(3, diagnostics.Count(static diagnostic => diagnostic.Message.Contains("'number'", StringComparison.Ordinal)));
        Assert.Single(diagnostics, static diagnostic => diagnostic.Message.Contains("'TextEditor'", StringComparison.Ordinal));
    }

    [Fact]
    public void NarrowsOptionalChainGuardsAndOptionalReadsOnImportedNamespacePaths()
    {
        const string source = """
            import * as vscode from 'vscode';

            export function optionalChainGuard() {
              if (vscode.window.activeTextEditor?.selection) {
                const mismatch: string = vscode.window['activeTextEditor'].selection.active;
                void mismatch;
              }
            }

            export function optionalReadAfterGuard() {
              if (vscode.window.activeTextEditor) {
                const mismatch: string = vscode.window['activeTextEditor']?.selection.active;
                void mismatch;
              }
            }
            """;

        var diagnostics = Compile(source);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal(2322, diagnostic.Code);
            Assert.Contains("Type 'number' is not assignable to type 'string'", diagnostic.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void KeepsNamespacePathNarrowingScopedToTrueBranchAndIndependentChains()
    {
        const string source = """
            import * as vscode from 'vscode';

            export function branches() {
              if (vscode.workspace.workspaceFolders) {
                const filtered = vscode.workspace['workspaceFolders'].filter(folder => folder.name === 'a');
                void filtered;
              } else {
                const count = vscode.workspace['workspaceFolders'].length;
                void count;
              }
              const after = vscode.workspace['workspaceFolders'].filter(folder => folder.name === 'a');
              void after;
            }

            export function independentChain() {
              if (vscode.window.activeTextEditor) {
                const mismatch: string = vscode.window['activeTextEditor'];
                const folders = vscode.workspace['workspaceFolders'].filter(folder => folder.name === 'a');
                void mismatch;
                void folders;
              }
            }
            """;

        var diagnostics = Compile(source);

        Assert.Equal(4, diagnostics.Length);
        var mismatch = Assert.Single(diagnostics, static diagnostic => diagnostic.Code == 2322);
        Assert.Contains("Type 'TextEditor' is not assignable to type 'string'", mismatch.Message, StringComparison.Ordinal);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Message.Contains("possibly 'undefined'", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code == 7006);
    }

    [Fact]
    public void NarrowsImportedNamespacePathsForEqualityAndEarlyReturnGuards()
    {
        const string source = """
            import * as vscode from 'vscode';

            export function equalityGuard() {
              if (vscode.window.activeTextEditor !== undefined) {
                const mismatch: string = vscode.window['activeTextEditor'];
                void mismatch;
              }
            }

            export function earlyReturnGuard() {
              if (!vscode.workspace.workspaceFolders) {
                return;
              }
              const filtered = vscode.workspace['workspaceFolders'].filter(folder => folder.name === 'a');
              void filtered;
            }
            """;

        var diagnostics = Compile(source);

        var mismatch = Assert.Single(diagnostics);
        Assert.Equal(2322, mismatch.Code);
        Assert.Contains("Type 'TextEditor' is not assignable to type 'string'", mismatch.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NarrowsDottedNamespacePathsAndDiscriminatedUnionDescendants()
    {
        const string source = """
            import * as vscode from 'vscode';

            export function dottedGuard() {
              if (vscode.window.activeTextEditor) {
                const mismatch: string = vscode.window.activeTextEditor;
                const active: number = vscode.window.activeTextEditor.selection.active;
                void mismatch;
                void active;
              }
            }

            export function descendantGuard() {
              if (vscode.window.modeEditor && vscode.window.modeEditor.kind === 'a') {
                const mismatch: string = vscode.window.modeEditor.aValue;
                void mismatch;
              }
            }

            export function optionalDescendantGuard() {
              if (vscode.window.modeEditor?.kind === 'a') {
                const mismatch: string = vscode.window.modeEditor.aValue;
                void mismatch;
              }
            }
            """;

        var diagnostics = Compile(source);

        Assert.Equal(3, diagnostics.Length);
        var dotted = Assert.Single(diagnostics, static diagnostic => diagnostic.Message.Contains("'TextEditor'", StringComparison.Ordinal));
        Assert.Equal(2322, dotted.Code);
        Assert.Equal(2, diagnostics.Count(static diagnostic => diagnostic.Message.Contains("'number'", StringComparison.Ordinal)));
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source)
    {
        using var project = TemporaryProject.Create(
            CreateConfig("src/vscode.d.ts", "src/index.ts"),
            ("src/vscode.d.ts", VscodeDeclarations),
            ("src/index.ts", source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        var diagnostics = new List<(int Line, int Column, int Code, string Message)>();
        foreach (var diagnostic in result.Diagnostics)
        {
            var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            diagnostics.Add((position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message));
        }

        return diagnostics
            .OrderBy(static diagnostic => diagnostic.Line)
            .ThenBy(static diagnostic => diagnostic.Column)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
    }

    private static string CreateConfig(params string[] files)
    {
        var fileList = string.Join(",\n", files.Select(static file => $"      \"{file}\""));
        return $$"""
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "skipLibCheck": true,
                "noEmit": true,
                "types": []
              },
              "files": [
            {{fileList}}
              ]
            }
            """;
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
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
