using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class UnusedPrivatePropertyRegressionTests
{
    [Fact]
    public void ReportsOnlyUnusedPrivateFieldsWhenKnownLiteralUnionIndexReadsSelectProperties()
    {
        var diagnostics = CompileCheck(
            """
            class C1 {
                private a = "a";
                private b = "b";

                private c = "c";
                private d = "d";

                getValue(key: "a" | "b") {
                    return this[key];
                }
            }
            """,
            noUnusedLocals: true);

        Assert.Equal(
            [
                (5, 13, 6133, "'c' is declared but its value is never read."),
                (6, 13, 6133, "'d' is declared but its value is never read."),
            ],
            diagnostics);
    }

    [Fact]
    public void ArbitraryStringIndexingDoesNotCountAsReadingEveryPrivateField()
    {
        var diagnostics = CompileCheck(
            """
            class C {
                private a = "a";
                private b = "b";

                read(key: string) {
                    return (this as any)[key];
                }
            }
            """,
            noUnusedLocals: true);

        Assert.Equal(
            [
                (2, 13, 6133, "'a' is declared but its value is never read."),
                (3, 13, 6133, "'b' is declared but its value is never read."),
            ],
            diagnostics);
    }

    [Fact]
    public void PureWritesDoNotCountAsReadsAndPublicFieldsAreNotReported()
    {
        const string source = """
            class C {
                private written = 0;
                public visible = 1;

                set(value: number) {
                    this.written = value;
                }
            }
            """;

        var enabled = CompileCheck(source, noUnusedLocals: true);
        Assert.Equal(
            [(2, 13, 6133, "'written' is declared but its value is never read.")],
            enabled);

        Assert.Empty(CompileCheck(source, noUnusedLocals: false));
    }

    [Fact]
    public void LeavesPrivateMethodsAndUnusedLocalsUnchangedAndCountsSemanticReads()
    {
        var diagnostics = CompileCheck(
            """
            class C {
                private directUsed = 1;
                private otherUsed = 2;
                private compoundUsed = 3;
                private destructuredUsed = 4;
                private static staticUsed = 5;

                private direct() { return this.directUsed; }
                private fromOther(other: C) { return other.otherUsed; }
                private compound() { this.compoundUsed += 1; }
                private destructure() {
                    const { destructuredUsed } = this;
                    return destructuredUsed;
                }
                private static readStatic() { return this.staticUsed; }
                private unusedMethod() {}
            }

            function f() {
                const unusedLocal = 1;
                return 0;
            }
            """,
            noUnusedLocals: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void CountsReadsFromFieldInitializersAndLexicalArrowInitializers()
    {
        var diagnostics = CompileCheck(
            """
            class C {
                private direct = 1;
                private fromDirect = this.direct;
                private arrow = 2;
                private fromArrow = () => this.arrow;

                read() {
                    return this.fromDirect + this.fromArrow();
                }
            }
            """,
            noUnusedLocals: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void DoesNotFalsePositiveOnPrivateFieldsUsedInsideAbstractClassMethods()
    {
        var diagnostics = CompileCheck(
            """
            abstract class Base {
                private value = 1;
                read() { return this.value; }
            }
            """,
            noUnusedLocals: true);

        Assert.Empty(diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool noUnusedLocals)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "esnext",
            ["strict"] = true,
            ["noUnusedLocals"] = noUnusedLocals,
            ["noEmit"] = true,
            ["noErrorTruncation"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-unused-private-property",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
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
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
