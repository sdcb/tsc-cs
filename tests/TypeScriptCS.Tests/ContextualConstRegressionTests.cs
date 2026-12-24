using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ContextualConstRegressionTests
{
    [Fact]
    public void AsConstObjectAndDirectLiteralSatisfyJsxContextualProp()
    {
        const string source = """
            interface CSSProperties {
              position?: "absolute" | "relative" | "fixed" | "static" | "sticky";
              width?: string | number;
            }

            declare namespace JSX {
              interface IntrinsicElements {
                div: { style?: CSSProperties };
              }
            }

            const srOnlyStyles = {
              position: "absolute",
              width: "1px",
            } as const;
            const okConst = <div style={srOnlyStyles} />;
            const okDirect = <div style={{ position: "absolute", width: "1px" }} />;
            """;

        Assert.Empty(CompileCheck(source, jsx: "preserve"));
    }

    [Fact]
    public void WidenedObjectLiteralStillReportsJsxContextualMismatch()
    {
        const string source = """
            interface CSSProperties {
              position?: "absolute" | "relative";
              width?: string | number;
            }
            declare namespace JSX {
              interface IntrinsicElements {
                div: { style?: CSSProperties };
              }
            }
            const widened = {
              position: "absolute",
              width: "1px",
            };
            const bad = <div style={widened} />;
            """;

        var diagnostic = Assert.Single(CompileCheck(source, jsx: "preserve"));
        Assert.Equal((14, 18, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("Type '{ position: string; width: string; }' is not assignable to type 'CSSProperties'.", diagnostic.Message);
        Assert.Contains("Type 'string' is not assignable to type '\"absolute\" | \"relative\" | undefined'.", diagnostic.Message);
    }

    [Fact]
    public void MutableObjectPropertiesWidenWhileConstAssertedMembersStayLiteral()
    {
        const string source = """
            const constString = "absolute";
            const widened = {
              position: "absolute",
              nested: { position: "absolute" },
              constString,
            };
            const kept = {
              position: "absolute" as const,
              nested: { position: "absolute" as const },
            };
            const okPosition: "absolute" = kept.position;
            const okNested: "absolute" = kept.nested.position;
            const badPosition: "absolute" = widened.position;
            const badNested: "absolute" = widened.nested.position;
            const badShorthand: "absolute" = widened.constString;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            [(13, 2322), (14, 2322), (15, 2322)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal(
                "Type 'string' is not assignable to type '\"absolute\"'.",
                diagnostic.Message));
    }

    [Fact]
    public void AwaitSpreadKeepsDeclaredLiteralUnionProperty()
    {
        const string source = """
            interface State {
              strategy: "absolute" | "fixed";
            }
            declare const state: State;
            declare function getPartial(): Promise<Partial<State>>;
            export async function build() {
              const next = { ...state, ...(await getPartial()) };
              const strategy: "absolute" | "fixed" | undefined = next.strategy;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        string? jsx = null)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "esnext",
            ["module"] = "esnext",
            ["strict"] = true,
            ["noEmit"] = true,
            ["skipLibCheck"] = true,
        };
        if (jsx is not null)
        {
            compilerOptions["jsx"] = jsx;
        }

        var fileName = jsx is null ? "index.ts" : "index.tsx";
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { fileName },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-contextual-const-regression",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, fileName), source);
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

