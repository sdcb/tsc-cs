using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class CmdkResidualWaveTests
{
    [Fact]
    public void JsxElementTypeAcceptsReactNodeReturningComponents()
    {
        const string declarations = """
            export = React;
            export as namespace React;
            declare namespace React {
              const createElement: any;
              interface ReactElement<
                P = any,
                T extends string | JSXElementConstructor<any> = string | JSXElementConstructor<any>
              > {
                type: T;
                props: P;
                key: string | null;
              }
              type ReactNode =
                | ReactElement
                | string
                | number
                | Iterable<ReactNode>
                | boolean
                | null
                | undefined;
              interface Component<P = {}, S = {}> { props: P; state: S; }
              type JSXElementConstructor<P> =
                | ((props: P, deprecatedLegacyContext?: any) => ReactNode)
                | (new (props: P, deprecatedLegacyContext?: any) => Component<any, any>);
              interface ExoticComponent<P = {}> {
                (props: P): ReactNode;
                readonly $$typeof: symbol;
              }
              interface ForwardRefExoticComponent<P> extends ExoticComponent<P> {}

              namespace JSX {
                type ElementType = GlobalJSXElementType;
                interface Element extends GlobalJSXElement {}
              }
            }
            type GlobalJSXElementType = JSX.ElementType;
            interface GlobalJSXElement extends JSX.Element {}
            declare global {
              namespace JSX {
                type ElementType = string | React.JSXElementConstructor<any>;
                interface Element extends React.ReactElement<any, any> {}
                interface ElementClass extends React.Component<any> {
                  render(): React.ReactNode;
                }
                interface IntrinsicElements { [name: string]: any; }
              }
            }
            """;
        const string source = """
            import * as React from "./react";
            declare const Fn: (props: { label?: string }) => React.ReactNode;
            declare const Exotic: React.ForwardRefExoticComponent<{ label?: string }>;
            const functionElement = <Fn label="a" />;
            const exoticElement = <Exotic label="b" />;
            const intrinsicElement = <div />;
            """;

        Assert.Empty(CompileCheck(
            new Dictionary<string, string>
            {
                ["react.d.ts"] = declarations,
                ["index.tsx"] = source,
            },
            jsx: "react"));
    }

    [Fact]
    public void JsxElementTypeReportsInvalidTagTypes()
    {
        const string declarations = """
            export = React;
            export as namespace React;
            declare namespace React {
              const createElement: any;
              interface ReactElement<P = any, T = any> { type: T; props: P; key: string | null; }
              type ReactNode = ReactElement | string | number | boolean | null | undefined;
              interface Component<P = {}, S = {}> { props: P; }
              type JSXElementConstructor<P> =
                | ((props: P) => ReactNode)
                | (new (props: P) => Component<any, any>);
            }
            declare global {
              namespace JSX {
                type ElementType = string | React.JSXElementConstructor<any>;
                interface Element extends React.ReactElement<any, any> {}
                interface ElementClass extends React.Component<any> {}
                interface IntrinsicElements { [name: string]: any; }
              }
            }
            """;
        const string source = """
            import * as React from "./react";
            declare const Bad: () => { nope: true };
            declare const Numeric: number;
            const bad = <Bad />;
            const numeric = <Numeric />;
            """;

        var diagnostics = CompileCheck(
            new Dictionary<string, string>
            {
                ["react.d.ts"] = declarations,
                ["index.tsx"] = source,
            },
            jsx: "react");
        Assert.Equal([2786, 2604, 2786], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Its type '() => { nope: true; }' is not a valid JSX element type.", diagnostics[0].Message);
        Assert.Contains("is not assignable to type '(props: any) => ReactNode'.", diagnostics[0].Message);
        Assert.Contains("Type '{ nope: true; }' is not assignable to type 'ReactNode'.", diagnostics[0].Message);
        Assert.Equal(
            "'Numeric' cannot be used as a JSX component.\n  Its type 'number' is not a valid JSX element type.",
            diagnostics[2].Message);
    }

    [Fact]
    public void ExportEqualsNamespaceSynthesizedExportsPreserveTypePredicates()
    {
        const string declarations = """
            export = React;
            export as namespace React;
            declare namespace React {
              const createElement: any;
              interface ReactElement<P = any> { props: P; }
              type ReactNode = ReactElement | string | number | boolean | null | undefined;
              function isValidElement<P>(object: {} | null | undefined): object is ReactElement<P>;
            }
            """;
        const string source = """
            import * as React from "./react";
            import { isValidElement, type ReactElement, type ReactNode } from "./react";
            declare const namespaceNode: React.ReactNode;
            if (React.isValidElement(namespaceNode)) {
              const element: React.ReactElement = namespaceNode;
              const props = namespaceNode.props;
            }
            declare const namedNode: ReactNode;
            if (isValidElement(namedNode)) {
              const element: ReactElement = namedNode;
              const props = namedNode.props;
            }
            """;

        Assert.Empty(CompileCheck(new Dictionary<string, string>
        {
            ["react.d.ts"] = declarations,
            ["index.ts"] = source,
        }));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(
        IReadOnlyDictionary<string, string> files,
        string jsx = "preserve")
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2018",
            ["module"] = "esnext",
            ["moduleResolution"] = "bundler",
            ["jsx"] = jsx,
            ["esModuleInterop"] = true,
            ["noEmit"] = true,
            ["strict"] = false,
            ["skipLibCheck"] = true,
        };
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files.Keys.Order(StringComparer.Ordinal).ToArray(),
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-cmdk-residual-wave",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var pair in files)
            {
                var path = Path.Combine(directory, pair.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, pair.Value);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

