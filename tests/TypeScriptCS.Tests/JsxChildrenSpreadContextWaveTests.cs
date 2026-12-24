using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class JsxChildrenSpreadContextWaveTests
{
    [Fact]
    public void JsxChildrenSatisfyRequiredPropertyAndMissingChildrenStillReports2741()
    {
        const string source = """
            declare namespace React {
              interface ReactElement { type: string; props: unknown; key: string | null; }
              type ReactNode = string | number | boolean | null | undefined | ReactElement | ReactNode[];
            }
            declare namespace JSX {
              interface Element extends React.ReactElement {}
              interface ElementChildrenAttribute { children: {}; }
              interface IntrinsicElements { span: {}; }
            }
            interface Props { children: React.ReactNode; elementsRef: {current: number}; }
            declare function List(props: Props): JSX.Element;
            const okText = <List elementsRef={{current: 1}}>{'hello'}</List>;
            const okElement = <List elementsRef={{current: 1}}><span /></List>;
            const bad = <List elementsRef={{current: 1}} />;
            void [okText, okElement, bad];
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal((14, 14, 2741), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("Property 'children' is missing", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void JsxChildrenUseConfiguredElementChildrenAttributeName()
    {
        const string source = """
            declare namespace JSX {
              interface Element {}
              interface ElementChildrenAttribute { content: {} }
              interface IntrinsicElements {}
            }
            interface Props { content: string }
            declare function Box(props: Props): JSX.Element;
            const ok = <Box>{'hello'}</Box>;
            const missing = <Box />;
            void [ok, missing];
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal((9, 18, 2741), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("Property 'content' is missing", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AutomaticJsxRuntimeSynthesizesChildrenWithoutJsxNamespace()
    {
        const string source = """
            interface Props { children: string; label?: string; }
            declare function Component(props: Props): any;
            const ok = <Component label="x">hello</Component>;
            const bad = <Component label="x" />;
            void [ok, bad];
            """;

        var diagnostics = CompileCheck(source, jsx: "react-jsx");
        Assert.Equal(
            [(3, 2875), (4, 2741)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
        Assert.Contains("Property 'children' is missing", diagnostics[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PreserveModeWithoutElementChildrenAttributeReportsArityThenMissingChildren()
    {
        const string source = """
            interface Props { children: string; label?: string; }
            declare function Component(props: Props): any;
            const withChild = <Component label="x">hello</Component>;
            const withoutChild = <Component label="x" />;
            void [withChild, withoutChild];
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            [(3, 2745), (4, 2741)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
        Assert.Contains("expects type 'string' which requires multiple children", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("Property 'children' is missing", diagnostics[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void JsxChildrenWithTupleTargetUseContextualTupleType()
    {
        const string source = """
            declare namespace JSX {
              interface Element {}
              interface ElementChildrenAttribute { children: {} }
              interface IntrinsicElements {}
            }
            interface TupleProps { children: [string, number] }
            declare function TupleComponent(props: TupleProps): JSX.Element;
            const ok = <TupleComponent>{'a'}{42}</TupleComponent>;
            void ok;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void JsxChildrenArityTextAndElementwiseMismatchesMatchOracle()
    {
        const string source = """
            declare namespace JSX {
              interface Element {}
              interface ElementChildrenAttribute { children: {} }
              interface IntrinsicElements { span: {} }
            }
            interface Props { children: string; label?: string }
            interface NumProps { children: number }
            interface NodeProps { children: string | number }
            declare function Component(props: Props): JSX.Element;
            declare function NumComponent(props: NumProps): JSX.Element;
            declare function NodeComponent(props: NodeProps): JSX.Element;
            const singleMismatch = <Component label="x"><span /></Component>;
            const textMismatch = <NumComponent>hello</NumComponent>;
            const multipleMismatch = <NumComponent>{'a'}{'b'}</NumComponent>;
            const elementwise = <NodeComponent>{'a'}{42}</NodeComponent>;
            void [singleMismatch, textMismatch, multipleMismatch, elementwise];
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            [(12, 2745), (13, 2747), (14, 2746), (15, 2322)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
        Assert.Contains("expects type 'string' which requires multiple children", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("don't accept text as child elements", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.Contains("expects a single child of type 'number'", diagnostics[2].Message, StringComparison.Ordinal);
        Assert.Equal("Type 'number' is not assignable to type 'string'.", diagnostics[3].Message);
    }

    [Fact]
    public void DuplicateChildrenAttributeAndJsxBodyReport2710()
    {
        const string source = """
            declare namespace JSX {
              interface Element {}
              interface ElementChildrenAttribute { children: {} }
              interface IntrinsicElements {}
            }
            interface Props { children: string; }
            declare function Component(props: Props): JSX.Element;
            const dup = <Component children="a">b</Component>;
            void dup;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal((8, 24, 2710), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    [Fact]
    public void AnySpreadMakesContextualObjectLiteralAny()
    {
        const string source = """
            interface Base { id?: string; }
            interface Extra { ref?: unknown; }
            interface Target { id?: string; }
            interface Two { id?: string; label?: string; }
            declare const domProps: Base & Extra;
            declare const anyProps: any;
            const computed: Target = { ...domProps, ...anyProps, 'data-active': 'yes' };
            const computedTwo: Two = { ...domProps, ...anyProps, 'data-active': 'yes' };
            const inferred = { ...anyProps, id: 'x' };
            const asAny: Two = inferred;
            void [computed, computedTwo, asAny];
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NonAnySpreadStillReportsExplicitExcessProperty()
    {
        const string source = """
            interface Base { id?: string; }
            interface Extra { ref?: unknown; }
            interface Target { id?: string; }
            declare const domProps: Base & Extra;
            declare const spreadWithData: {'data-active': string; id?: string};
            const spreadOnly: Target = { ...domProps };
            const computed: Target = { ...domProps, ref: 'x', 'data-active': 'yes' };
            const overwritten: Target = { 'data-active': 'yes', ...spreadWithData };
            void [spreadOnly, computed, overwritten];
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            [(7, 2353), (8, 2783)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
        Assert.Equal(41, diagnostics[0].Column);
        Assert.Contains("'ref' does not exist in type 'Target'", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("'data-active' is specified more than once", diagnostics[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnySpreadStillChecksContextualCallbacksAndExpressions()
    {
        const string source = """
            interface CallbackProps { f: (x: string) => void; }
            declare const anyProps: any;
            const callback: CallbackProps = { ...anyProps, f: (x) => { const n: number = x; } };
            const missingName: CallbackProps = { ...anyProps, f: missingIdent };
            void [callback, missingName];
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            [(3, 2322), (4, 2304)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostics[0].Message);
        Assert.Equal("Cannot find name 'missingIdent'.", diagnostics[1].Message);
    }

    [Fact]
    public void KnownPropertyMismatchSuppressesExcessPropertyReport()
    {
        const string source = """
            interface One { a: string; }
            const mismatch: One = { a: 123, extra: true };
            void mismatch;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal((2, 25, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'number' is not assignable to type 'string'.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        string jsx = "preserve")
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["module"] = "esnext",
                ["jsx"] = jsx,
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
            },
            ["files"] = new[] { "index.tsx" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-jsx-children-spread-wave",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.tsx"), source);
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
