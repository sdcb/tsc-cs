using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class CrossModuleClassMethodOverloadRegressionTests
{
    private const string Declarations = """
        declare module 'vscode' {
            export class Position {
                constructor(line: number, character: number);
                with(line?: number, character?: number): Position;
                with(change: { line?: number; character?: number }): Position;
            }
            export class Range {
                constructor(start: Position, end: Position);
                constructor(startLine: number, startCharacter: number, endLine: number, endCharacter: number);
                with(start?: Position, end?: Position): Range;
                with(change: { start?: Position; end?: Position }): Range;
            }
        }
        """;

    [Fact]
    public void ResolvesAllOverloadsForImportedModuleClassMethods()
    {
        const string source = """
            import * as vscode from 'vscode';

            declare const range: vscode.Range;
            declare const position: vscode.Position;

            const a = range.with(undefined, position);
            const b = position.with(undefined, 2);
            const c = position.with({ line: 2 });
            const d = new vscode.Range(0, 0, 1, 1).with(undefined, position);
            void a; void b; void c; void d;
            """;

        Assert.Empty(Compile(source));
    }

    [Fact]
    public void KeepsImportedClassMethodOverloadsTypeSafe()
    {
        const string source = """
            import * as vscode from 'vscode';

            declare const range: vscode.Range;
            range.with(undefined, 1);
            """;

        var diagnostic = Assert.Single(Compile(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("Argument of type 'number' is not assignable to parameter of type 'Position'", diagnostic.Message, StringComparison.Ordinal);
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """
                {
                  "compilerOptions": {
                    "target": "es2022",
                    "module": "esnext",
                    "strict": true,
                    "noEmit": true,
                    "skipLibCheck": true,
                    "types": []
                  },
                  "files": ["src/vscode.d.ts", "src/index.ts"]
                }
                """);
            Directory.CreateDirectory(Path.Combine(directory, "src"));
            File.WriteAllText(Path.Combine(directory, "src", "vscode.d.ts"), Declarations);
            File.WriteAllText(Path.Combine(directory, "src", "index.ts"), source);

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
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
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
