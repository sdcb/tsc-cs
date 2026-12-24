using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class JsxPropsIndentationWaveTests
{
    [Fact]
    public void ClassicJsxPropsKeepOracleIndentationForNestedObjectsCallbacksAndConditionals()
    {
        const string source = """
            function simpleReturn() {
                return <div title="ok" />;
            }

            function nestedObjectAndCallback() {
                return (
                    <li
                        tabIndex={0}
                        style={{
                            '--index': 1,
                            nested: {
                                value: 2,
                                deeper: {
                                    value: 3,
                                },
                            },
                        }}
                        onDragEnd={() => {
                            if (flag) {
                                handle('drag');
                            }
                        }}
                    />
                );
            }

            function conditionalProps() {
                return (
                    <div
                        title={
                            flag
                                ? 'yes'
                                : 'no'
                        }
                        content={
                            flag
                                ? (
                                    <span>
                                        yes
                                    </span>
                                )
                                : <span>no</span>
                        }
                    />
                );
            }
            """ + "\n";

        const string expected = """
            "use strict";
            function simpleReturn() {
                return React.createElement("div", { title: "ok" });
            }
            function nestedObjectAndCallback() {
                return (React.createElement("li", { tabIndex: 0, style: {
                        '--index': 1,
                        nested: {
                            value: 2,
                            deeper: {
                                value: 3,
                            },
                        },
                    }, onDragEnd: () => {
                        if (flag) {
                            handle('drag');
                        }
                    } }));
            }
            function conditionalProps() {
                return (React.createElement("div", { title: flag
                        ? 'yes'
                        : 'no', content: flag
                        ? (React.createElement("span", null, "yes"))
                        : React.createElement("span", null, "no") }));
            }
            """ + "\n";

        Assert.Equal(
            expected,
            Emit(source, target: "es2018", jsx: "react"));
    }

    [Fact]
    public void LegacyJsxPropsChunksKeepOracleIndentation()
    {
        const string source = """
            function legacyChunks() {
                return (
                    <div
                        {...props}
                        style={{
                            nested: {
                                value: 1,
                            },
                        }}
                        onClick={() => {
                            if (flag) {
                                handle('click');
                            }
                        }}
                    />
                );
            }
            """ + "\n";

        const string expected = """
            "use strict";
            function legacyChunks() {
                return (React.createElement("div", Object.assign({}, props, { style: {
                        nested: {
                            value: 1,
                        },
                    }, onClick: () => {
                        if (flag) {
                            handle('click');
                        }
                    } })));
            }
            """ + "\n";

        Assert.Equal(
            expected,
            Emit(source, target: "es2017", jsx: "react"));
    }

    [Fact]
    public void AutomaticJsxPropsAndChildrenArraysKeepOracleIndentation()
    {
        const string source = """
            function automaticChildren() {
                return (
                    <div>
                        <span
                            style={{
                                color: 'red',
                                nested: {
                                    gap: 1,
                                },
                            }}
                        />
                        text
                    </div>
                );
            }

            function automaticFragment() {
                return (
                    <>
                        <span
                            style={{
                                color: 'blue',
                            }}
                        />
                        text
                    </>
                );
            }

            function automaticAttrs() {
                return (
                    <div
                        title="ok"
                        onClick={() => {
                            return 1;
                        }}
                    >
                        <span>{'first'}</span>
                        <span>{'second'}</span>
                    </div>
                );
            }
            """ + "\n";

        const string expected = """
            import { Fragment as _Fragment, jsx as _jsx, jsxs as _jsxs } from "react/jsx-runtime";
            function automaticChildren() {
                return (_jsxs("div", { children: [_jsx("span", { style: {
                                color: 'red',
                                nested: {
                                    gap: 1,
                                },
                            } }), "text"] }));
            }
            function automaticFragment() {
                return (_jsxs(_Fragment, { children: [_jsx("span", { style: {
                                color: 'blue',
                            } }), "text"] }));
            }
            function automaticAttrs() {
                return (_jsxs("div", { title: "ok", onClick: () => {
                        return 1;
                    }, children: [_jsx("span", { children: 'first' }), _jsx("span", { children: 'second' })] }));
            }
            """ + "\n";

        Assert.Equal(
            expected,
            Emit(source, target: "es2018", jsx: "react-jsx"));
    }

    private static string Emit(string source, string target, string jsx)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.tsx"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions("esnext", target)
        {
            Jsx = jsx,
            JsxFactory = "React.createElement",
            JsxFragmentFactory = "React.Fragment",
            JsxImportSource = "react",
        };
        return new JavaScriptEmitter(options).Emit(file);
    }
}
