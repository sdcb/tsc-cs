using System.Text;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ReferenceDirectiveDiagnosticWaveTests
{
    [Fact]
    public void MissingReferencePathReportsOracleSpanAndContinuesSemanticChecking()
    {
        const string referencePath = "missing-文件.ts";
        const string sourceText = """
            // 😀 shifts UTF-16 and UTF-8 offsets apart
            ///<reference path='missing-文件.ts' />
            const broken = missingValue;
            """;

        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "strict": false,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            ("main.ts", sourceText));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostics = result.Diagnostics.ToArray();
        Assert.Equal(2, diagnostics.Length);
        var missingReference = Assert.Single(diagnostics, static diagnostic => diagnostic.Code == 6053);
        var missingName = Assert.Single(diagnostics, static diagnostic => diagnostic.Code == 2304);
        Assert.Equal(DiagnosticSeverity.Error, missingReference.Severity);
        Assert.Equal($"File '{referencePath}' not found.", missingReference.Message);
        Assert.Equal(Path.GetFullPath(Path.Combine(project.Directory, "main.ts")), missingReference.FilePath, ignoreCase: true);

        var source = Assert.Single(
            result.Files,
            file => string.Equals(file.Source.FilePath, missingReference.FilePath, StringComparison.OrdinalIgnoreCase)).Source;
        var fullText = source.ToString(new TextSpan(0, source.Length));
        var expectedCharacter = fullText.IndexOf(referencePath, StringComparison.Ordinal);
        var expectedByteOffset = Encoding.UTF8.GetByteCount(fullText[..expectedCharacter]);
        Assert.True(expectedByteOffset > expectedCharacter, "The astral comment should separate UTF-16 and UTF-8 offsets.");
        Assert.Equal(expectedByteOffset, missingReference.Span.Start);
        Assert.Equal(Encoding.UTF8.GetByteCount(referencePath), missingReference.Span.Length);
        Assert.Equal(referencePath, source.ToString(missingReference.Span));
        Assert.Equal(new LinePosition(1, 20), source.GetLinePosition(missingReference.Span.Start));

        Assert.Equal("Cannot find name 'missingValue'.", missingName.Message);
        Assert.Equal("missingValue", source.ToString(missingName.Span));
    }

    [Fact]
    public void DuplicateMissingReferenceDirectivesEachReportAtTheirOwnSpan()
    {
        const string sourceText = """
            ///<reference path='guess.ts' />
            ///<reference path='guess.ts' />
            const broken = missingValue;
            """;

        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "strict": false,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            ("main.ts", sourceText));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var missingReferences = result.Diagnostics
            .Where(static diagnostic => diagnostic.Code == 6053)
            .OrderBy(static diagnostic => diagnostic.Span.Start)
            .ToArray();
        Assert.Equal(2, missingReferences.Length);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2304);

        var source = Assert.Single(
            result.Files,
            file => file.Source.FilePath.EndsWith("main.ts", StringComparison.OrdinalIgnoreCase)).Source;
        var fullText = source.ToString(new TextSpan(0, source.Length));
        const string pathText = "guess.ts";
        var firstCharacter = fullText.IndexOf(pathText, StringComparison.Ordinal);
        var secondCharacter = fullText.IndexOf(pathText, firstCharacter + pathText.Length, StringComparison.Ordinal);

        Assert.Equal(Encoding.UTF8.GetByteCount(fullText[..firstCharacter]), missingReferences[0].Span.Start);
        Assert.Equal(Encoding.UTF8.GetByteCount(fullText[..secondCharacter]), missingReferences[1].Span.Start);
        Assert.Equal(pathText, source.ToString(missingReferences[0].Span));
        Assert.Equal(pathText, source.ToString(missingReferences[1].Span));
        Assert.Equal($"File '{pathText}' not found.", missingReferences[0].Message);
        Assert.Equal($"File '{pathText}' not found.", missingReferences[1].Message);
    }

    [Fact]
    public void ExistingReferencePathStillLoadsWithoutMissingFileDiagnostic()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "strict": false,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            ("dep.ts", "const sharedValue: number = 42;\n"),
            ("main.ts", "/// <reference path=\"dep.ts\" />\nconst answer: number = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
        Assert.Equal(2, result.Files.Count);
        Assert.Contains(result.Files, file => file.Source.FilePath.EndsWith("dep.ts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ParserAcceptsNamespaceFunctionWithTypeAssertionWithoutSyntaxErrors()
    {
        const string source = """
            ///<reference path='typescript.ts' />
            namespace TypeScript {
                export class PrintContext {
                    constructor(public outfile: ITextWriter, public parser: Parser) {}
                }

                export function prePrintAST(ast: AST, parent: AST, walker: IAstWalker) {
                    var pc: PrintContext = <PrintContext>walker.state;
                    ast.print(pc);
                    return ast;
                }

                export function postPrintAST(ast: AST, parent: AST, walker: IAstWalker) {
                    var pc: PrintContext = <PrintContext>walker.state;
                    return ast;
                }
            }
            """;

        var diagnostics = new DiagnosticBag();
        _ = Parser.ParseSourceFile(SourceText.FromString(source, "parserRealSource5.ts"), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
    }

    [Fact]
    public void ChecksNamespaceFunctionParametersAndBodies()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "strict": false,
                "noEmit": true,
                "skipDefaultLibCheck": true
              },
              "files": ["main.ts"]
            }
            """,
            ("main.ts", """
                namespace N {
                  export function f(value: MissingType) {
                    return missingValue;
                  }
                }
                """));

        var diagnostics = Compiler.CompileProject(ProjectLoader.Load(project.Directory)).Diagnostics
            .Where(static diagnostic => diagnostic.Code == 2304)
            .ToArray();
        Assert.Equal(
            ["Cannot find name 'MissingType'.", "Cannot find name 'missingValue'."],
            diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
    }

    [Fact]
    public void ReferenceDirectivesRespectCommentDirectivesWithoutConsumingExpectError()
    {
        Assert.Empty(CompileMain("// @ts-ignore\n/// <reference path=\"./missing.ts\" />\nexport const x = 1;\n"));
        Assert.Empty(CompileMain("// @ts-ignore\n/// <reference types=\"missing\" />\nexport const x = 1;\n"));
        Assert.Empty(CompileMain("// @ts-ignore\n/// <reference lib=\"bogus\" />\nexport const x = 1;\n"));

        Assert.Equal(
            [2578],
            CompileMain("// @ts-expect-error\n/// <reference path=\"./missing.ts\" />\nexport const x = 1;\n")
                .Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            [2578],
            CompileMain("// @ts-expect-error\n/// <reference types=\"missing\" />\nexport const x = 1;\n")
                .Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(
            [2578],
            CompileMain("// @ts-expect-error\n/// <reference lib=\"bogus\" />\nexport const x = 1;\n")
                .Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void ReferenceDirectivesOutsideLeadingTriviaAreIgnored()
    {
        Assert.Empty(CompileMain("const value: number = 1;\n/// <reference path=\"missing.ts\" />\nvoid value;\n"));
        Assert.Empty(CompileMain("const text = `\n/// <reference path=\"missing.ts\" />\n`;\nvoid text;\n"));
        Assert.Empty(CompileMain("/*\n/// <reference path=\"missing.ts\" />\n*/\nconst value: number = 1;\nvoid value;\n"));
        Assert.Empty(CompileMain("const value: number = 1;\n/// <reference lib=\"bogus\" />\nvoid value;\n"));
        Assert.Empty(CompileMain("const text = `\n/// <reference lib=\"bogus\" />\n`;\nvoid text;\n"));
        Assert.Empty(CompileMain("/*\n/// <reference lib=\"bogus\" />\n*/\nconst value: number = 1;\nvoid value;\n"));
    }

    [Fact]
    public void ReferenceDirectivesInLeadingTriviaAfterCommentsAndBomStillApply()
    {
        var afterBlock = CompileMain(
            "/* license */\n/// <reference path=\"missing.ts\" />\nexport const value = 1;\n");
        Assert.Equal([6053], afterBlock.Select(static diagnostic => diagnostic.Code).ToArray());

        var afterShebang = CompileMain(
            "#!/usr/bin/env node\n/// <reference lib=\"bogus\" />\nexport const value = 1;\n");
        Assert.Equal([2726], afterShebang.Select(static diagnostic => diagnostic.Code).ToArray());

        var afterBom = CompileMain(
            "\uFEFF/// <reference path=\"missing.ts\" />\nexport const value = 1;\n");
        Assert.Equal([6053], afterBom.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    private static Diagnostic[] CompileMain(string mainText)
    {
        using var project = TemporaryProject.Create(
            """
            { "compilerOptions": { "noEmit": true }, "files": ["main.ts"] }
            """,
            ("main.ts", mainText));
        return Compiler.CompileProject(ProjectLoader.Load(project.Directory)).Diagnostics.ToArray();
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
