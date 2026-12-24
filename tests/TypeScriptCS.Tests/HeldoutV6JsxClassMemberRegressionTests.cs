using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6JsxClassMemberRegressionTests
{
    [Fact]
    public void ReportsJsxAndUseBeforeDeclarationInStaticFieldInitializers()
    {
        var diagnostics = CompileCheck(
            """
            namespace JSX {
                export interface Element {}
            }

            class C {
                static a = <C.z></C.z>;
                static b = <C.z/>;
                static c = <span {...C.x}></span>;
                static d = <span id={C.y}></span>;
                static e = <span>{C.y}</span>;
                static x = {};
                static y = '';
                static z = () => <b></b>;
            }
            """,
            target: "es6",
            jsx: "preserve");

        Assert.Equal(
            [
                (6, 19, 2729, "Property 'z' is used before its initialization."),
                (7, 19, 2729, "Property 'z' is used before its initialization."),
                (8, 16, 7026, "JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists."),
                (8, 28, 2729, "Property 'x' is used before its initialization."),
                (8, 31, 7026, "JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists."),
                (9, 16, 7026, "JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists."),
                (9, 28, 2729, "Property 'y' is used before its initialization."),
                (9, 31, 7026, "JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists."),
                (10, 16, 7026, "JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists."),
                (10, 25, 2729, "Property 'y' is used before its initialization."),
                (10, 27, 7026, "JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists."),
                (13, 22, 7026, "JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists."),
                (13, 25, 7026, "JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsJsxDiagnosticsInClassExpressionMethodBodies()
    {
        var diagnostics = CompileCheck(
            """
            declare namespace React {
              interface ComponentClass<P> { new (): Component<P, {}>; }
              class Component<A, B> {}
            }
            declare function createComponentClass<P>(factory: () => React.ComponentClass<P>): React.ComponentClass<P>;
            class Foo extends createComponentClass(() => class extends React.Component<{}, {}> {
              render() {
                return <span>Hello, world!</span>;
              }
            }) {}
            """,
            target: "es2015",
            jsx: "react");

        Assert.Equal(
            [
                (8, 12, 7026, "JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists."),
                (8, 31, 7026, "JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsImplicitAnyClassMembersInJsxSpreadIntersection()
    {
        var diagnostics = CompileCheck(
            """
            const React: any = null;
            class A { a; }
            class C { c; }
            let intersected: A & C;
            let element = <div { ...intersected } />;
            """,
            target: "es2015",
            jsx: "react");

        Assert.Equal(
            [
                (2, 11, 7008, "Member 'a' implicitly has an 'any' type."),
                (3, 11, 7008, "Member 'c' implicitly has an 'any' type."),
                (5, 15, 7026, "JSX element implicitly has type 'any' because no interface 'JSX.IntrinsicElements' exists."),
                (5, 25, 2454, "Variable 'intersected' is used before being assigned."),
            ],
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        string target,
        string jsx)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = target,
                ["jsx"] = jsx,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.tsx" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v6-jsx-class", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.tsx"), source);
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
