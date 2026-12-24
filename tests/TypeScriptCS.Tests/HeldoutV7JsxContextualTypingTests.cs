using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV7JsxContextualTypingTests
{
    [Fact]
    public void DiscriminantJsxAttributesContextuallyTypeCallbacks()
    {
        const string source = """
            namespace JSX {
                export interface Element {}
            }

            type DiscriminatorTrue = {
                disc: true;
                cb: (x: string) => void;
            };
            type DiscriminatorFalse = {
                disc?: false;
                cb: (x: number) => void;
            };
            declare function Comp(props: DiscriminatorTrue | DiscriminatorFalse): JSX.Element;

            void (<Comp disc cb={s => parseInt(s)} />);
            void (<Comp disc={false} cb={n => n.toFixed()} />);
            void (<Comp disc={undefined} cb={n => n.toFixed()} />);
            void (<Comp cb={n => n.toFixed()} />);
            """;

        Assert.Empty(CompileCheck("file.tsx", source));
    }

    [Fact]
    public void DiscriminantJsxAttributesKeepCallbackMemberDiagnostics()
    {
        const string source = """
            namespace JSX {
                export interface Element {}
            }

            type DiscriminatorTrue = {
                disc: true;
                cb: (x: string) => void;
            };
            type DiscriminatorFalse = {
                disc?: false;
                cb: (x: number) => void;
            };
            declare function Comp(props: DiscriminatorTrue | DiscriminatorFalse): JSX.Element;

            void (<Comp disc={false} cb={n => n.len} />);
            """;

        var diagnostic = Assert.Single(CompileCheck("file.tsx", source));
        Assert.Equal((15, 37, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'len' does not exist on type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void SpreadJsxAttributeObjectContextuallyTypesCallback()
    {
        const string source = """
            declare namespace JSX {
                interface Element {}
                interface IntrinsicElements {
                    test1: Attribs1;
                }
            }
            interface Attribs1 {
                x(n: string): void;
            }
            <test1 {... {x: (n) => 0} } />;
            """;

        Assert.Empty(CompileCheck("file.tsx", source));
    }

    [Fact]
    public void ComponentSpreadJsxAttributeContextuallyTypesCallback()
    {
        const string source = """
            namespace JSX {
                export interface Element {}
            }
            interface Props {
                x(n: string): void;
            }
            declare function Comp(props: Props): JSX.Element;
            <Comp {... {x: (n) => n.length} } />;
            """;

        Assert.Empty(CompileCheck("file.tsx", source));
    }

    [Fact]
    public void SpreadJsxAttributeObjectKeepsCallbackMemberDiagnostic()
    {
        const string source = """
            declare namespace JSX {
                interface Element {}
                interface IntrinsicElements {
                    test1: Attribs1;
                }
            }
            interface Attribs1 {
                x(n: string): void;
            }
            <test1 {... {x: (n) => n.len} } />;
            """;

        var diagnostic = Assert.Single(CompileCheck("file.tsx", source));
        Assert.Equal((10, 26, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'len' does not exist on type 'string'.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string path, string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
                ["jsx"] = "preserve",
            },
            ["files"] = new[] { path },
        });
        using var project = TemporaryProject.Create(config, (path, source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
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

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "typescriptcs-heldout-v7-jsx-context",
                Guid.NewGuid().ToString("N"));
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

