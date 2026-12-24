using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV8DeclarationSerializationDiagnosticsTests
{
    [Fact]
    public void ReportsTs4118ForMappedTypeKeyedByTypeofUniqueSymbol()
    {
        const string declaration = """
            export declare const timestampSymbol: unique symbol;

            export declare const Timestamp: {
                [TKey in typeof timestampSymbol]: true;
            };

            export declare function now(): typeof Timestamp;
            """;

        var diagnostics = CompileCheck(
            ("a.d.ts", declaration),
            ("b.ts", """
                import * as x from "./a";
                export const timestamp = x.now();
                """),
            ("c.ts", """
                import { now } from "./a";

                export const timestamp = now();
                """));

        const string message =
            "The type of this node cannot be serialized because its property '[timestampSymbol]' cannot be serialized.";
        Assert.Equal(
            new (string File, int Line, int Column, int Code, string Message)[]
            {
                ("b.ts", 2, 14, 4118, message),
                ("c.ts", 3, 14, 4118, message),
            },
            diagnostics);
    }

    [Fact]
    public void MappedTypeKeyedByLiteralDoesNotReportSerializationDiagnostic()
    {
        const string declaration = """
            export declare const Timestamp: {
                [TKey in "timestamp"]: true;
            };

            export declare function now(): typeof Timestamp;
            """;

        var diagnostics = CompileCheck(
            ("a.d.ts", declaration),
            ("b.ts", """
                import * as x from "./a";
                export const timestamp = x.now();
                """),
            ("c.ts", """
                import { now } from "./a";

                export const timestamp = now();
                """));

        Assert.Empty(diagnostics);
    }

    private static (string File, int Line, int Column, int Code, string Message)[] CompileCheck(
        params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-heldout-v8-declaration-serialization",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """
                {
                  "compilerOptions": {
                    "target": "es2015",
                    "module": "commonjs",
                    "strict": true,
                    "declaration": true,
                    "noEmit": true,
                    "noErrorTruncation": true,
                    "skipDefaultLibCheck": true
                  },
                  "files": ["a.d.ts", "b.ts", "c.ts"]
                }
                """);
            foreach (var (path, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, path), content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => Path.GetFileName(diagnostic.FilePath), StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (
                        Path.GetFileName(file.Source.FilePath),
                        position.Line + 1,
                        position.Character + 1,
                        diagnostic.Code,
                        diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
