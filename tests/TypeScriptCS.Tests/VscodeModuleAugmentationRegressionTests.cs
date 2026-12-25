using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class VscodeModuleAugmentationRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MergedAmbientModuleAugmentationsResolveGenericAndMergedTypes(bool skipLibCheck)
    {
        using var project = TemporaryProject.Create(
            CreateConfig(
                skipLibCheck,
                "src/base.d.ts",
                "src/proposed-a.d.ts",
                "src/proposed-b.d.ts",
                "src/extension.ts"),
            ("src/base.d.ts", """
                declare module 'vscode' {
                    export interface Disposable { dispose(): void; }
                    export interface Event<T> {
                        (listener: (e: T) => void): Disposable;
                    }
                    export interface Terminal { readonly name: string; }
                    export namespace window {
                        export const onDidChange: Event<string>;
                    }
                }
                """),
            ("src/proposed-a.d.ts", """
                declare module 'vscode' {
                    export interface TerminalDataWriteEvent {
                        readonly terminal: Terminal;
                    }
                    namespace window {
                        export const onDidWriteTerminalData: Event<TerminalDataWriteEvent>;
                    }
                }
                """),
            ("src/proposed-b.d.ts", """
                declare module 'vscode' {
                    export interface TerminalDataWriteEvent {
                        readonly data: string;
                    }
                    export interface Terminal {
                        readonly id: number;
                    }
                    namespace window {
                        export const onDidCloseTerminal: Event<Terminal>;
                    }
                }
                """),
            ("src/extension.ts", """
                import * as vscode from 'vscode';

                vscode.window.onDidWriteTerminalData((e) => {
                    const name: string = e.terminal.name;
                    const id: number = e.terminal.id;
                    const data: string = e.data;
                    void name;
                    void id;
                    void data;
                });
                vscode.window.onDidChange((e) => { const value: string = e; void value; });
                vscode.window.onDidCloseTerminal((e) => { const id: number = e.id; void id; });

                type WriteEvent = typeof vscode.window.onDidWriteTerminalData;
                declare const writeEvent: WriteEvent;
                writeEvent((e) => { const data: string = e.data; void data; });

                const event: vscode.Event<vscode.TerminalDataWriteEvent> = vscode.window.onDidWriteTerminalData;
                void event;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ExternalModuleAugmentationResolvesTargetModuleScopedAnnotations()
    {
        using var project = TemporaryProject.Create(
            CreateConfig(false, "src/pkg.ts", "src/augment.ts", "src/consumer.ts"),
            ("src/pkg.ts", """
                export interface Disposable { dispose(): void; }
                export interface Event<T> {
                    (listener: (e: T) => void): Disposable;
                }
                export interface Terminal { readonly name: string; }
                export declare namespace window {
                    const onDidChange: Event<string>;
                }
                """),
            ("src/augment.ts", """
                import * as pkg from './pkg';

                declare module './pkg' {
                    export interface TerminalDataWriteEvent {
                        readonly data: string;
                    }
                    namespace window {
                        export const onDidWriteTerminalData: Event<TerminalDataWriteEvent>;
                    }
                }

                export const useAugmented = pkg.window.onDidWriteTerminalData;
                """),
            ("src/consumer.ts", """
                import * as pkg from './pkg';
                import './augment';

                pkg.window.onDidWriteTerminalData((e) => { const data: string = e.data; void data; });
                pkg.window.onDidChange((e) => { const value: string = e; void value; });
                const event: pkg.Event<pkg.TerminalDataWriteEvent> = pkg.window.onDidWriteTerminalData;
                void event;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void UmdNamespaceAndExportedEventRemainResolvable()
    {
        using var project = TemporaryProject.Create(
            CreateConfig(false, "src/umd.d.ts", "src/script.ts"),
            ("src/umd.d.ts", """
                export as namespace Widgets;
                export interface Event<T> { (listener: (e: T) => void): void; }
                export declare namespace UI {
                    const ready: Event<number>;
                }
                """),
            ("src/script.ts", """
                Widgets.UI.ready((e) => { const value: number = e; void value; });
                const event: Widgets.Event<string> | undefined = undefined;
                void event;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void GlobalNamespaceAugmentationResolvesSiblingTypesInAnnotatedMembers()
    {
        using var project = TemporaryProject.Create(
            CreateConfig(false, "src/augment.d.ts", "src/index.ts"),
            ("src/augment.d.ts", """
                export {};
                declare global {
                    namespace GlobalBox {
                        interface Box<T> { value: T; }
                        const text: Box<string>;
                    }
                }
                """),
            ("src/index.ts", """
                export {};
                const text: string = GlobalBox.text.value;
                const box: GlobalBox.Box<number> = { value: 1 };
                void text;
                void box;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void NamespaceAnnotationDiagnosticsStayInAugmentationFile(bool skipLibCheck, int expectedCount)
    {
        using var project = TemporaryProject.Create(
            CreateConfig(skipLibCheck, "src/base.d.ts", "src/bad-augment.d.ts", "src/consumer.ts"),
            ("src/base.d.ts", """
                declare module 'vscode' {
                    export interface Event<T> { (listener: (e: T) => void): void; }
                    export interface Terminal { readonly name: string; }
                }
                """),
            ("src/bad-augment.d.ts", """
                declare module 'vscode' {
                    export interface TerminalDataWriteEvent {
                        readonly terminal: MissingTerminal;
                    }
                    namespace window {
                        export const onDidWriteTerminalData: Event<TerminalDataWriteEvent>;
                    }
                }
                """),
            ("src/consumer.ts", """
                import * as vscode from 'vscode';
                vscode.window.onDidWriteTerminalData((e) => {
                    const terminal = e.terminal;
                    void terminal;
                });
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        if (expectedCount == 0)
        {
            Assert.Empty(result.Diagnostics);
            return;
        }

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2304, diagnostic.Code);
        Assert.EndsWith("bad-augment.d.ts", diagnostic.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MissingTerminal", diagnostic.Message, StringComparison.Ordinal);
        var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
        var position = file.Source.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal((3, 28), (position.Line + 1, position.Character + 1));
    }

    private static string CreateConfig(bool skipLibCheck, params string[] files)
    {
        var fileList = string.Join(",\n", files.Select(static file => $"      \"{file}\""));
        return $$"""
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "commonjs",
                "strict": true,
                "skipLibCheck": {{(skipLibCheck ? "true" : "false")}},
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

