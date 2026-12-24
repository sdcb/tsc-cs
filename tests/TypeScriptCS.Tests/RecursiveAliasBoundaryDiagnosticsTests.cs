using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class RecursiveAliasBoundaryDiagnosticsTests
{
    [Fact]
    public void AllowsImportedRecursiveAliasesAcrossDeferredBoundaries()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "nodenext",
                "moduleResolution": "nodenext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["a.ts", "hooks.ts", "options.ts"]
            }
            """,
            ("a.ts", "import type {Hooks} from './hooks.js';\nexport declare const h: Hooks;\n"),
            ("hooks.ts", """
                import type {InitOptions, Options} from './options.js';

                export type InitHook = (options: InitOptions) => void;
                export type Hooks = { init?: readonly InitHook[] | undefined };
                export type NormalizedHooks = {[Key in keyof Hooks]-?: Array<NonNullable<Hooks[Key]>[number]>};
                """),
            ("options.ts", """
                import type {Hooks, NormalizedHooks} from './hooks.js';

                export type KyOptions = { hooks?: Hooks | undefined };
                export interface Options extends KyOptions {}
                export type InitOptions = Omit<Options, 'retry' | 'hooks'> & {
                    retry?: number | undefined;
                    hooks?: {[Key in keyof Hooks]?: NormalizedHooks[Key] | undefined} | undefined;
                };
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void StillReportsGenuineDirectAndMappedAliasCycles()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["index.ts"]
            }
            """,
            ("index.ts", """
                type Self = Self;
                type Ping = Pong;
                type Pong = Ping;
                type Recurse = { [K in keyof Recurse]: Recurse[K] };
                type LinkedNode = { value: string; next?: LinkedNode };
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        var diagnostics = result.Diagnostics
            .OrderBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .Select(diagnostic => Describe(result, diagnostic))
            .ToArray();

        Assert.Equal(
            new[]
            {
                (1, 6, 2456, "Type alias 'Self' circularly references itself."),
                (2, 6, 2456, "Type alias 'Ping' circularly references itself."),
                (3, 6, 2456, "Type alias 'Pong' circularly references itself."),
                (4, 6, 2456, "Type alias 'Recurse' circularly references itself."),
                (4, 24, 2313, "Type parameter 'K' has a circular constraint."),
            },
            diagnostics);
    }

    [Fact]
    public void ReportsCrossModuleDirectAliasCycleInDeclaringFiles()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "nodenext",
                "moduleResolution": "nodenext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["a.ts", "b.ts"]
            }
            """,
            ("a.ts", "import type {B} from './b.js';\nexport type A = B;\n"),
            ("b.ts", "import type {A} from './a.js';\nexport type B = A;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        var diagnostics = result.Diagnostics
            .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .Select(diagnostic => DescribeInFile(result, diagnostic))
            .ToArray();

        Assert.Equal(
            new[]
            {
                ("a.ts", 2, 13, 2456, "Type alias 'A' circularly references itself."),
                ("b.ts", 2, 13, 2456, "Type alias 'B' circularly references itself."),
            },
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message) Describe(CompilationResult result, Diagnostic diagnostic)
    {
        var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
        var position = file.Source.GetLinePosition(diagnostic.Span.Start);
        return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
    }

    private static (string FileName, int Line, int Column, int Code, string Message) DescribeInFile(
        CompilationResult result,
        Diagnostic diagnostic)
    {
        var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
        var position = file.Source.GetLinePosition(diagnostic.Span.Start);
        return (Path.GetFileName(diagnostic.FilePath), position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory) => Directory = directory;

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-recursive-alias-regression", Guid.NewGuid().ToString("N"));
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

