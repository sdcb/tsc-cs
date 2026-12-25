using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AmbientModuleNamespaceScopeRegressionTests
{
    [Fact]
    public void NestedNamespaceExportedMemberResolvesInNestedBinder()
    {
        var diagnostics = TestCompiler.CompileDiagnostics("""
            declare namespace D3 {
                var x: D3.Color.Color;

                namespace Color {
                    export interface Color {
                        darker: Color;
                    }
                }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AmbientModuleResolvesNamespaceFromDeclaringFile()
    {
        var diagnostics = CompileProject(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["component.d.ts"] = """
                    declare namespace JSX {
                      interface ElementAttributesProperty { props; }
                    }
                    declare namespace React {
                      class Component<T, U> { }
                    }
                    declare module "BaseComponent" {
                        var base: React.Component<any, {}>;
                        export = base;
                    }
                    """,
                ["consumer.tsx"] = """
                    /// <reference path="component.d.ts" />
                    import BaseComponent = require('BaseComponent');
                    class TestComponent extends React.Component<any, {}> {
                        render() {
                            return <BaseComponent />;
                        }
                    }
                    """,
            });

        Assert.Equal(
            [
                ("component.d.ts", 2, 41, 7008),
                ("consumer.tsx", 5, 17, 2604),
            ],
            diagnostics.Select(static diagnostic =>
                (Path.GetFileName(diagnostic.FilePath), diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
    }

    private static (string FilePath, int Line, int Column, int Code, string Message)[] CompileProject(
        IReadOnlyDictionary<string, string> files)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
                ["target"] = "es2015",
                ["module"] = "commonjs",
                ["jsx"] = "preserve",
                ["noEmit"] = true,
            },
            ["files"] = new[] { "consumer.tsx" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-ambient-namespace-scope",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var pair in files)
            {
                File.WriteAllText(Path.Combine(directory, pair.Key), pair.Value);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (diagnostic.FilePath, position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
