using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutResidualWaveTests
{
    [Fact]
    public void ReportsParserFuzzRecoveryDiagnosticsLikeOracle()
    {
        const string source = "cla <ss {\n  _ static try";

        Assert.Equal(
            [
                (1, 9, 1005, "';' expected."),
                (2, 3, 1434, "Unexpected keyword or identifier."),
                (2, 5, 1128, "Declaration or statement expected."),
                (2, 15, 1005, "'{' expected."),
            ],
            ParseDiagnostics(source));
    }

    [Fact]
    public void ReportsImplicitAnyReturnForUnannotatedInterfaceMethod()
    {
        const string source = """
            interface IFace {
                funcOfIFace();
            }
            interface IFace1 {
                f1(): any;
            }
            """;

        var diagnostics = CompileCheck(source, new Dictionary<string, object?> { ["noImplicitAny"] = true });
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 5, 7010), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "'funcOfIFace', which lacks return-type annotation, implicitly has an 'any' return type.",
            diagnostic.Message);
    }

    [Fact]
    public void MatchesControlFlowForLoopTruthinessAndDefiniteAssignment()
    {
        const string source = """
            declare let cond: boolean;
            function e() {
                let x: string | number | boolean | RegExp;
                for (x = "" || 0; typeof x !== "string"; x = "" || true) {
                    x;
                }
            }
            function f() {
                let x: string | number | boolean;
                for (; typeof x !== "string";) {
                    x;
                    if (typeof x === "number") break;
                    x = undefined;
                }
                x;
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            [
                (4, 14, 2873),
                (4, 50, 2873),
                (10, 19, 2454),
                (11, 9, 2454),
                (12, 20, 2454),
                (13, 9, 2322),
            ],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(
            diagnostics.Where(static diagnostic => diagnostic.Code == 2873),
            static diagnostic => Assert.Equal("This kind of expression is always falsy.", diagnostic.Message));
    }

    private static (int Line, int Column, int Code, string Message)[] ParseDiagnostics(string source)
    {
        var sourceText = SourceText.FromString(source, "index.ts");
        var diagnostics = new DiagnosticBag();
        _ = Parser.ParseSourceFile(sourceText, diagnostics);
        diagnostics.SortAndDeduplicate();
        return diagnostics.Diagnostics
            .Select(diagnostic =>
            {
                var position = sourceText.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }

    private static (string File, int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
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
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-residual", Guid.NewGuid().ToString("N"));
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
