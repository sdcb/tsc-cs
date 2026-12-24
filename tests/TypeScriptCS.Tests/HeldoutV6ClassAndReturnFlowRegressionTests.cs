using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6ClassAndReturnFlowRegressionTests
{
    [Fact]
    public void ClassExpressionSuperCallDoesNotSatisfyEnclosingDerivedConstructor()
    {
        var diagnostics = CompileCheck("""
            class A {
            }

            class C {
            }

            class B extends A {
                constructor() {

                    var D = class extends C {
                        constructor() {
                            super();
                        }
                    }
                }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((8, 5, 2377), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Constructors for derived classes must contain a 'super' call.", diagnostic.Message);
    }

    [Fact]
    public void DerivedClassDeclarationsAndExpressionsReportOnlyMissingSuperConstructors()
    {
        var diagnostics = CompileCheck("""
            class A {}
            const MissingInExpression = class extends A {
                constructor() {}
            };
            class ValidDeclaration extends A {
                constructor() { super(); }
            }
            const ValidExpression = class extends A {
                constructor() { super(); }
            };
            class MissingInDeclaration extends A {
                constructor() {}
            }
            class ExtendsNull extends null {
                constructor() {}
            }
            class NestedClassExpression extends A {
                constructor() {
                    var Nested = class extends A {
                        constructor() { super(); }
                    };
                }
            }
            """);

        var superCallDiagnostics = diagnostics.Where(static diagnostic => diagnostic.Code == 2377).ToArray();
        Assert.Equal(
            [(3, 5, 2377), (12, 5, 2377), (18, 5, 2377)],
            superCallDiagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(
            superCallDiagnostics,
            static diagnostic => Assert.Equal(
                "Constructors for derived classes must contain a 'super' call.",
                diagnostic.Message));
    }

    [Fact]
    public void NoImplicitReturnsReportsBareReturnInPathOfNonVoidFunction()
    {
        var diagnostics = CompileCheck(
            """
            function isMissingReturnExpression(): number {
                return;
            }

            function isMissingReturnExpression2(): any {
                return;
            }

            function isMissingReturnExpression3(): number|void {
                return;
            }

            function isMissingReturnExpression4(): void {
                return;
            }

            function isMissingReturnExpression5(x) {
                if (x) {
                    return 0;
                }
                else {
                    return;
                }
            }
            """,
            ("strict", false),
            ("noImplicitReturns", true));

        Assert.Equal(
            [(2, 5, 7030), (22, 9, 7030)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal("Not all code paths return a value.", diagnostic.Message));
    }

    [Fact]
    public void NoImplicitReturnsBareReturnExcludesVoidAnyAndUndefinedContexts()
    {
        const string source = """
            function annotated(): number { return; }
            function numberOrUndefined(): number | undefined { return; }
            function numberOrVoid(): number | void { return; }
            function undefinedOnly(): undefined { return; }
            function anyReturn(): any { return; }
            function unknownReturn(): unknown { return; }
            """;

        var diagnostics = CompileCheck(
            source,
            ("strict", false),
            ("noImplicitReturns", true));

        Assert.Equal(
            [1, 2, 6],
            diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal(7030, diagnostic.Code));

        var disabled = CompileCheck(source, ("strict", false));
        Assert.Empty(disabled);

        var strictDiagnostics = CompileCheck(
            source,
            ("strict", true),
            ("noImplicitReturns", true));
        Assert.DoesNotContain(strictDiagnostics, static diagnostic => diagnostic.Code == 7030);
    }

    [Fact]
    public void NoImplicitReturnsHonorsExtendedProjectConfiguration()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-heldout-v6-class-return-flow",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "base.json"),
                """
                {
                  "compilerOptions": {
                    "target": "es2015",
                    "strict": false,
                    "noImplicitReturns": true,
                    "noEmit": true,
                    "noErrorTruncation": true,
                    "skipDefaultLibCheck": true
                  }
                }
                """);
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """
                {
                  "extends": "./base.json",
                  "files": ["index.ts"]
                }
                """);
            File.WriteAllText(
                Path.Combine(directory, "index.ts"),
                """
                function f(): number {
                    return;
                }
                """);

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            var diagnostic = Assert.Single(result.Diagnostics);
            var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
            var position = file.Source.GetLinePosition(diagnostic.Span.Start);
            Assert.Equal((2, 5, 7030), (position.Line + 1, position.Character + 1, diagnostic.Code));
            Assert.Equal("Not all code paths return a value.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        params (string Name, object? Value)[] extraOptions)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noEmit"] = true,
            ["noErrorTruncation"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        foreach (var (name, value) in extraOptions)
        {
            compilerOptions[name] = value;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-heldout-v6-class-return-flow",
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

