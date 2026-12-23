using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutDecoratorGrammarWaveTests
{
    [Fact]
    public void ReportsLegacyPropertyDecoratorArityMismatch()
    {
        var diagnostics = CompileCheck("""
            declare function dec(target: Function): void;

            class C {
                @dec prop;
            }
            """, experimentalDecorators: true);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 6, 1240), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Unable to resolve signature of property decorator when called as an expression.\n" +
            "  The runtime will invoke the decorator with 2 arguments, but the decorator expects 1.",
            diagnostic.Message);
    }

    [Fact]
    public void ReportsLegacyPropertyDecoratorArityMismatchForAnyTypedImplementation()
    {
        var diagnostics = CompileCheck("""
            function dec(value: any): any { return value; }

            class C {
                @dec prop = 1;
            }
            """, experimentalDecorators: true);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 6, 1240), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("but the decorator expects 1.", diagnostic.Message);
    }

    [Fact]
    public void ReportsLegacyPropertyDecoratorArityInBothDirections()
    {
        var diagnostics = CompileCheck("""
            declare function one(target: any): void;
            declare function three(target: any, key: any, descriptor: any): void;

            class C {
                @one a;
                @three b;
            }
            """, experimentalDecorators: true);

        Assert.Equal(
            [(5, 6, 1240), (6, 5, 1240)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Contains("but the decorator expects 1.", diagnostics[0].Message);
        Assert.Contains("but the decorator expects 3.", diagnostics[1].Message);
    }

    [Fact]
    public void AcceptsLegacyPropertyDecoratorsWithCompatibleSignatures()
    {
        var diagnostics = CompileCheck("""
            declare function field(target: any, key: any): void;
            declare function rest(...args: any[]): void;
            declare function optional(target: any, key?: any): void;
            declare function overloaded(target: any): void;
            declare function overloaded(target: any, key: any): void;

            class C {
                @field a;
                @rest b;
                @optional c;
                @overloaded d;
            }
            """, experimentalDecorators: true);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsLegacyDecoratorsOnPrivateNames()
    {
        var diagnostics = CompileCheck("""
            declare function dec<T>(target: T): T;

            class A {
                @dec                // Error
                #foo = 1;
                @dec                // Error
                #bar(): void { }
            }
            """, experimentalDecorators: true);

        Assert.Equal(
            [(4, 5, 1206), (6, 5, 1206)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(diagnostics, static diagnostic => Assert.Equal("Decorators are not valid here.", diagnostic.Message));
    }

    [Fact]
    public void AcceptsPrivateNameDecoratorsInStandardDecoratorMode()
    {
        var diagnostics = CompileCheck("""
            declare function dec(value: any, context: any): void;

            class A {
                @dec #foo = 1;
                @dec #bar(): void { }
                @dec prop = 1;
                @dec method() {}
            }
            """, experimentalDecorators: false);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ReportsVariableDeclarationExpectedForDecoratedMalformedUsing()
    {
        var diagnostics = CompileCheck("""
            declare function dec<T>(target: T): T;

            @dec
            using 1

            @dec
            using x
            """, target: "esnext");

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 7, 1134), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Variable declaration expected.", diagnostic.Message);
    }

    [Fact]
    public void AcceptsValidUsingDeclarations()
    {
        var diagnostics = CompileCheck("""
            declare function acquire(): any;
            using resource = acquire();
            """, target: "esnext");

        Assert.Empty(diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool experimentalDecorators = false,
        string target = "es2015")
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = target,
                ["strict"] = false,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
                ["noEmit"] = true,
                ["experimentalDecorators"] = experimentalDecorators,
            },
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
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-decorator-grammar", Guid.NewGuid().ToString("N"));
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
