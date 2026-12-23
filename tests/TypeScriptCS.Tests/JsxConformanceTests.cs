using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

// JSX/TSX emission cases cross-checked byte-for-byte against the pinned typescript-go
// (89d5d5b2849a0db0957065889ca58536fa6d2e4a) oracle and the official TypeScript baselines.
public sealed class JsxConformanceTests
{
    [Fact]
    public void PreserveSpacingAndTypeArgumentEraseMatchesOfficialTsxEmit1()
    {
        const string source = """"
            declare namespace JSX {
                interface Element { }
                interface IntrinsicElements {
                    [s: string]: any;
                }
            }

            var p;
            var selfClosed1 = <div />;
            var selfClosed2 = <div x="1" />;
            var selfClosed3 = <div x='1' />;
            var selfClosed4 = <div x="1" y='0' />;
            var selfClosed5 = <div x={0} y='0' />;
            var selfClosed6 = <div x={"1"} y='0' />;
            var selfClosed7 = <div x={p} y='p' />;

            var openClosed1 = <div></div>;
            var openClosed2 = <div n='m'>foo</div>;
            var openClosed3 = <div n='m'>{p}</div>;
            var openClosed4 = <div n='m'>{p < p}</div>;
            var openClosed5 = <div n='m'>{p > p}</div>;

            class SomeClass {
                f() {
                    var rewrites1 = <div>{() => this}</div>;
                    var rewrites2 = <div>{[p, ...p, p]}</div>;
                    var rewrites3 = <div>{{p}}</div>;

                    var rewrites4 = <div a={() => this}></div>;
                    var rewrites5 = <div a={[p, ...p, p]}></div>;
                    var rewrites6 = <div a={{p}}></div>;
                }
            }

            var whitespace1 = <div>      </div>;
            var whitespace2 = <div>  {p}    </div>;
            var whitespace3 = <div>  
                  {p}    
                  </div>;
            """" + "\n";

        const string expected = """"
            "use strict";
            var p;
            var selfClosed1 = <div />;
            var selfClosed2 = <div x="1"/>;
            var selfClosed3 = <div x='1'/>;
            var selfClosed4 = <div x="1" y='0'/>;
            var selfClosed5 = <div x={0} y='0'/>;
            var selfClosed6 = <div x={"1"} y='0'/>;
            var selfClosed7 = <div x={p} y='p'/>;
            var openClosed1 = <div></div>;
            var openClosed2 = <div n='m'>foo</div>;
            var openClosed3 = <div n='m'>{p}</div>;
            var openClosed4 = <div n='m'>{p < p}</div>;
            var openClosed5 = <div n='m'>{p > p}</div>;
            class SomeClass {
                f() {
                    var rewrites1 = <div>{() => this}</div>;
                    var rewrites2 = <div>{[p, ...p, p]}</div>;
                    var rewrites3 = <div>{{ p }}</div>;
                    var rewrites4 = <div a={() => this}></div>;
                    var rewrites5 = <div a={[p, ...p, p]}></div>;
                    var rewrites6 = <div a={{ p }}></div>;
                }
            }
            var whitespace1 = <div>      </div>;
            var whitespace2 = <div>  {p}    </div>;
            var whitespace3 = <div>  
                  {p}    
                  </div>;
            """" + "\n";

        Assert.Equal(expected, Emit(source, "preserve", target: "es2015"));
    }

    [Fact]
    public void PreserveErasesTypeArgumentsAndKeepsSpacing()
    {
        const string source = """"
            declare namespace JSX { interface Element { } interface IntrinsicElements { [s: string]: any; } }
            function Foo<T>() { return null; }
            const a = <Foo<unknown> />;
            const b = <Foo<string>></Foo>;
            const c = <Foo<{ x: number }> value={1} />;
            const d = <></>;
            """" + "\n";
        const string expected = """"
            "use strict";
            function Foo() { return null; }
            const a = <Foo />;
            const b = <Foo></Foo>;
            const c = <Foo value={1}/>;
            const d = <></>;
            """" + "\n";

        Assert.Equal(expected, Emit(source, "preserve", target: "es2015"));
    }

    [Fact]
    public void ReactEntitiesAndQuotesMatchOfficialTsxReactEmitEntities()
    {
        const string source = """"
            declare namespace JSX {
                interface Element { }
                interface IntrinsicElements {
                    [s: string]: any;
                }
            }
            declare var React: any;

            <div>Dot goes here: &middot; &notAnEntity; </div>;
            <div>Be careful of &quot;-ed strings!</div>;
            <div>&#0123;&#123;braces&#x7d;&#x7D;</div>;
            // Escapes do nothing
            <div>\n</div>;

            // Also works in string literal attributes
            <div attr="&#0123;&hellip;&#x7D;\"></div>;
            // Does not happen for a string literal that happens to be inside an attribute (and escapes then work)
            <div attr={"&#0123;&hellip;&#x7D;\""}></div>;
            // Preserves single quotes
            <div attr='"'></div>;
            // https://github.com/microsoft/TypeScript/issues/35732
            <div>&#x1F408;&#x1F415;&#128007;&#128017;</div>;
            """" + "\n";
        const string expected = """"
            "use strict";
            React.createElement("div", null, "Dot goes here: \u00B7 &notAnEntity; ");
            React.createElement("div", null, "Be careful of \"-ed strings!");
            React.createElement("div", null, "{{braces}}");
            // Escapes do nothing
            React.createElement("div", null, "\\n");
            // Also works in string literal attributes
            React.createElement("div", { attr: "{\u2026}\\" });
            // Does not happen for a string literal that happens to be inside an attribute (and escapes then work)
            React.createElement("div", { attr: "&#0123;&hellip;&#x7D;\"" });
            // Preserves single quotes
            React.createElement("div", { attr: '"' });
            // https://github.com/microsoft/TypeScript/issues/35732
            React.createElement("div", null, "\uD83D\uDC08\uD83D\uDC15\uD83D\uDC07\uD83D\uDC11");
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react", target: "es2015"));
    }

    [Fact]
    public void JsxEntityDecodingEdgeCasesMatchPinnedOracle()
    {
        const string source = """"
            declare var React: any;
            export const a = <div>&amp; &amp;amp; &x &amp; &; && &notreal; &middot; &#x110000; &#xD800; &#0; &#X7D; &#x7d; &#0123;</div>;
            export const b = <div a="&#x110000;&#xD800;&#0;&#X7D;\n" />;
            export const c = <div>tab	in
            newline</div>;
            """" + "\n";
        const string expected = """"
            export const a = React.createElement("div", null, "& &amp; &x & &; && &notreal; \u00B7 \uFFFD \uD800 \0 &#X7D; } {");
            export const b = React.createElement("div", { a: "\uFFFD\uD800\0&#X7D;\\n" });
            export const c = React.createElement("div", null, "tab\tin newline");
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react", target: "es2015"));
    }

    [Fact]
    public void ReactSpreadAttributesLowerToObjectAssignBelowEs2018()
    {
        const string source = """"
            declare var React: any;
            var p1: any, p2: any, p3: any;
            var spreads1 = <div {...p1}>{p2}</div>;
            var spreads2 = <div {...p1}>{p2}</div>;
            var spreads3 = <div x={p3} {...p1}>{p2}</div>;
            var spreads4 = <div {...p1} x={p3} >{p2}</div>;
            var spreads5 = <div x={p2} {...p1} y={p3}>{p2}</div>;
            """" + "\n";
        const string expected = """"
            "use strict";
            var p1, p2, p3;
            var spreads1 = React.createElement("div", Object.assign({}, p1), p2);
            var spreads2 = React.createElement("div", Object.assign({}, p1), p2);
            var spreads3 = React.createElement("div", Object.assign({ x: p3 }, p1), p2);
            var spreads4 = React.createElement("div", Object.assign({}, p1, { x: p3 }), p2);
            var spreads5 = React.createElement("div", Object.assign({ x: p2 }, p1, { y: p3 }), p2);
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react", target: "es2015"));
    }

    [Fact]
    public void AutomaticSpreadAttributeFlatteningProtoAndNestedAssignMatchOfficialBaseline()
    {
        // Mirrors tests/cases/conformance/jsx/tsxReactEmitSpreadAttribute.tsx (without the
        // harness-only triple-slash reference directive).
        const string source = """"
            export function T1(a: any) {
                return <div className={"T1"} { ...a }>T1</div>;
            }
            export function T2(a: any, b: any) {
                return <div className={"T2"} { ...a } { ...b }>T2</div>;
            }
            export function T3(a: any, b: any) {
                return <div { ...a } className={"T3"} { ...b }>T3</div>;
            }
            export function T4(a: any, b: any) {
                return <div className={"T4"} { ...{ ...a, ...b } }>T4</div>;
            }
            export function T5(a: any, b: any, c: any, d: any) {
                return <div className={"T5"} { ...{ ...a, ...b, ...{ c, d } } }>T5</div>;
            }
            export function T6(a: any, b: any, c: any, d: any) {
                return <div className={"T6"} { ...{ ...a, ...b, ...{ ...c, ...d } } }>T6</div>;
            }
            export function T7(a: any, b: any, c: any, d: any) {
                return <div>T7</div>;
            }
            export function T8(a: any, b: any, c: any, d: any) {
                return <div className={"T8"} { ...{ __proto__: null, dir: 'rtl' } }>T8</div>;
            }
            export function T9(a: any, b: any, c: any, d: any) {
                return <div className={"T9"} { ...{ "__proto__": null } }>T9</div>;
            }
            declare const __proto__: string;
            export function T10(a: any, b: any, c: any, d: any) {
                return <div className={"T10"} { ...{ [__proto__]: null } }>T10</div>;
            }
            export function T11(a: any, b: any, c: any, d: any) {
                return <div className={"T11"} { ...{ ["__proto__"]: null } }>T11</div>;
            }
            export function T12(a: any, b: any, c: any, d: any) {
                return <div className={"T12"} { ...{ __proto__ } }>T12</div>;
            }
            """" + "\n";
        const string expected = """"
            import { jsx as _jsx } from "react/jsx-runtime";
            export function T1(a) {
                return _jsx("div", Object.assign({ className: "T1" }, a, { children: "T1" }));
            }
            export function T2(a, b) {
                return _jsx("div", Object.assign({ className: "T2" }, a, b, { children: "T2" }));
            }
            export function T3(a, b) {
                return _jsx("div", Object.assign({}, a, { className: "T3" }, b, { children: "T3" }));
            }
            export function T4(a, b) {
                return _jsx("div", Object.assign({ className: "T4" }, a, b, { children: "T4" }));
            }
            export function T5(a, b, c, d) {
                return _jsx("div", Object.assign({ className: "T5" }, a, b, { c, d }, { children: "T5" }));
            }
            export function T6(a, b, c, d) {
                return _jsx("div", Object.assign({ className: "T6" }, a, b, Object.assign(Object.assign({}, c), d), { children: "T6" }));
            }
            export function T7(a, b, c, d) {
                return _jsx("div", { children: "T7" });
            }
            export function T8(a, b, c, d) {
                return _jsx("div", Object.assign({ className: "T8" }, { __proto__: null, dir: 'rtl' }, { children: "T8" }));
            }
            export function T9(a, b, c, d) {
                return _jsx("div", Object.assign({ className: "T9" }, { "__proto__": null }, { children: "T9" }));
            }
            export function T10(a, b, c, d) {
                return _jsx("div", { className: "T10", [__proto__]: null, children: "T10" });
            }
            export function T11(a, b, c, d) {
                return _jsx("div", { className: "T11", ["__proto__"]: null, children: "T11" });
            }
            export function T12(a, b, c, d) {
                return _jsx("div", { className: "T12", __proto__, children: "T12" });
            }
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react-jsx", target: "es2015"));
    }

    [Fact]
    public void ClassicReactWhitespaceFixupMatchesOfficialBaselines()
    {
        const string source = """"
            declare var React: any;
            var p = 0;
            // Emit "   "
            <div>   </div>;
            // Emit "  ", p, "   "
            <div>  {p}    </div>;
            // Emit only p
            <div>  
                  {p}    
                  </div>;
            // Emit "  3"
            <div>  3  
              </div>;
            // Emit "  3  "
            <div>  3  </div>;
            // Emit "3"
            <div>   
               3    
               </div>;
            // Emit no args
            <div>   
               </div>;
            // Emit "foo bar"
            <div>  

               foo

             bar   

              </div>;
            // Emit "hello\\ world"
            <div>

                hello\

            world
            </div>;
            // Emit "  a b  c d  "
            <div>  a
                b  c
                d  </div>;
            // Emit ' word' in the last string
            <div>word <code>code</code> word</div>;
            <div><code>code</code> word</div>;
            <div><code /> word</div>;
            """" + "\n";
        const string expected = """"
            "use strict";
            var p = 0;
            // Emit "   "
            React.createElement("div", null, "   ");
            // Emit "  ", p, "   "
            React.createElement("div", null,
                "  ",
                p,
                "    ");
            // Emit only p
            React.createElement("div", null, p);
            // Emit "  3"
            React.createElement("div", null, "  3");
            // Emit "  3  "
            React.createElement("div", null, "  3  ");
            // Emit "3"
            React.createElement("div", null, "3");
            // Emit no args
            React.createElement("div", null);
            // Emit "foo bar"
            React.createElement("div", null, "foo bar");
            // Emit "hello\\ world"
            React.createElement("div", null, "hello\\ world");
            // Emit "  a b  c d  "
            React.createElement("div", null, "  a b  c d  ");
            // Emit ' word' in the last string
            React.createElement("div", null,
                "word ",
                React.createElement("code", null, "code"),
                " word");
            React.createElement("div", null,
                React.createElement("code", null, "code"),
                " word");
            React.createElement("div", null,
                React.createElement("code", null),
                " word");
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react", target: "es2015"));
    }

    [Fact]
    public void InvalidFragmentFactoryFallsBackToReactFragment()
    {
        const string source = """"
            declare var h: any;

            <></>;
            <><span>1</span><><span>2.1</span><span>2.2</span></></>;
            """" + "\n";
        const string expected = """"
            "use strict";
            h(React.Fragment, null);
            h(React.Fragment, null,
                h("span", null, "1"),
                h(React.Fragment, null,
                    h("span", null, "2.1"),
                    h("span", null, "2.2")));
            """" + "\n";

        Assert.Equal(
            expected,
            Emit(source, "react", target: "es2015", factory: "h", fragmentFactory: "234"));
    }

    [Fact]
    public void AutomaticRuntimeDevShapeMatchesPinnedOracle()
    {
        const string source = """"
            export const a = <div>1</div>;
            export const b = <div key={"key-attr"}>2</div>;
            """" + "\n";
        const string expected = """"
            import { jsxDEV as _jsxDEV } from "react/jsx-dev-runtime";
            const _jsxFileName = "file.tsx";
            export const a = _jsxDEV("div", { children: "1" }, void 0, false, { fileName: _jsxFileName, lineNumber: 1, columnNumber: 18 }, this);
            export const b = _jsxDEV("div", { children: "2" }, "key-attr", false, { fileName: _jsxFileName, lineNumber: 2, columnNumber: 18 }, this);
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react-jsxdev", target: "es2015", fileName: "file.tsx"));
    }

    [Fact]
    public void AutomaticRuntimeStaticChildrenAndFragmentsUseJsxs()
    {
        const string source = """"
            export const el = <><span />text{items.map(x => <li key={x.id}>{x.name}</li>)}</>;
            """" + "\n";
        const string expected = """"
            import { Fragment as _Fragment, jsx as _jsx, jsxs as _jsxs } from "react/jsx-runtime";
            export const el = _jsxs(_Fragment, { children: [_jsx("span", {}), "text", items.map(x => _jsx("li", { children: x.name }, x.id))] });
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react-jsx", target: "es2015"));
    }

    [Fact]
    public void AutomaticRuntimeSingleSpreadChildUsesJsxsAndArray()
    {
        const string source = """"
            export const a = <div>{...items}</div>;
            export const b = <>{...items}</>;
            """" + "\n";
        const string expected = """"
            import { Fragment as _Fragment, jsxs as _jsxs } from "react/jsx-runtime";
            export const a = _jsxs("div", { children: [...items] });
            export const b = _jsxs(_Fragment, { children: [...items] });
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react-jsx", target: "es2015"));
    }

    [Fact]
    public void AutomaticRuntimeKeyAfterSpreadFallsBackToCreateElementAndImportOrderMatchesOracle()
    {
        const string source = """"
            const props = {};
            export const a = <div key="foo" {...props}>text</div>;
            export const b = <div {...props} key="bar">text</div>;
            export const c = <><span /></>;
            """" + "\n";
        const string expected = """"
            import { createElement as _createElement } from "react";
            import { Fragment as _Fragment, jsx as _jsx } from "react/jsx-runtime";
            const props = {};
            export const a = _jsx("div", Object.assign({}, props, { children: "text" }), "foo");
            export const b = _createElement("div", Object.assign({}, props, { key: "bar" }), "text");
            export const c = _jsx(_Fragment, { children: _jsx("span", {}) });
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react-jsx", target: "es2015"));
    }

    [Fact]
    public void AutomaticRuntimeFallbackFirstReversesImportOrderLikeOracle()
    {
        const string source = """"
            const props = {};
            export const b = <div {...props} key="bar">text</div>;
            export const a = <div key="foo" {...props}>text</div>;
            """" + "\n";
        const string expected = """"
            import { jsx as _jsx } from "react/jsx-runtime";
            import { createElement as _createElement } from "react";
            const props = {};
            export const b = _createElement("div", Object.assign({}, props, { key: "bar" }), "text");
            export const a = _jsx("div", Object.assign({}, props, { children: "text" }), "foo");
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react-jsx", target: "es2015"));
    }

    [Fact]
    public void AutomaticRuntimeDevOnlyFallbackOmitsJsxFileNameAndUsesCreateElement()
    {
        const string source = """"
            const props = {};
            export const b = <div {...props} key="bar" />;
            """" + "\n";
        const string expected = """"
            import { createElement as _createElement } from "react";
            const props = {};
            export const b = _createElement("div", Object.assign({}, props, { key: "bar" }));
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react-jsxdev", target: "es2015"));
    }

    [Fact]
    public void AutomaticRuntimeCommonJsShapeMatchesPinnedOracle()
    {
        const string source = """"
            export const el = <div><span /></div>;
            """" + "\n";
        const string expected = """"
            "use strict";
            Object.defineProperty(exports, "__esModule", { value: true });
            exports.el = void 0;
            const jsx_runtime_1 = require("react/jsx-runtime");
            exports.el = (0, jsx_runtime_1.jsx)("div", { children: (0, jsx_runtime_1.jsx)("span", {}) });
            """" + "\n";

        Assert.Equal(
            expected,
            Emit(source, "react-jsx", target: "es2015", moduleKind: "commonjs"));
    }

    [Fact]
    public void ClassicCommonJsCustomFactoryAndNamespaceImportMatchPinnedOracle()
    {
        const string source = """"
            import { dom } from "./renderer";
            export const x = <h />;
            """" + "\n";
        const string expected = """"
            "use strict";
            Object.defineProperty(exports, "__esModule", { value: true });
            exports.x = void 0;
            const renderer_1 = require("./renderer");
            exports.x = (0, renderer_1.dom)("h", null);
            """" + "\n";

        Assert.Equal(
            expected,
            Emit(source, "react", target: "es2015", moduleKind: "commonjs", factory: "dom"));
    }

    [Fact]
    public void PreserveEmptyExpressionsAndSpreadChildrenMatchPinnedOracle()
    {
        const string source = """"
            export const a = <div>{}</div>;
            export const b = <div>{ }</div>;
            export const c = <div>{/* c */}</div>;
            export const d = <div a={} b={0} />;
            export const e = <div>{...[1, 2]}{...x}</div>;
            export const f = <><div /></>;
            """" + "\n";
        const string expected = """"
            export const a = <div></div>;
            export const b = <div></div>;
            export const c = <div>{/* c */}</div>;
            export const d = <div a= b={0}/>;
            export const e = <div>{...[1, 2]}{...x}</div>;
            export const f = <><div /></>;
            """" + "\n";

        Assert.Equal(expected, Emit(source, "preserve", target: "es2015"));
    }

    [Fact]
    public void ReactEmptyAttributesAndSpreadChildrenMatchPinnedOracle()
    {
        const string source = """"
            export const a = <div>{}</div>;
            export const c = <div>{/* c */}</div>;
            export const d = <div a={} b={0} />;
            export const e = <div>{...[1, 2]}{...x}</div>;
            """" + "\n";
        const string expected = """"
            export const a = React.createElement("div", null);
            export const c = React.createElement("div", null);
            export const d = React.createElement("div", { a: true, b: 0 });
            export const e = React.createElement("div", null,
                ...[1, 2],
                ...x);
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react", target: "es2015"));
        var automatic = """"
            import { jsx as _jsx, jsxs as _jsxs } from "react/jsx-runtime";
            export const a = _jsx("div", {});
            export const c = _jsx("div", {});
            export const d = _jsx("div", { a: true, b: 0 });
            export const e = _jsxs("div", { children: [...[1, 2], ...x] });
            """" + "\n";
        Assert.Equal(automatic, Emit(source, "react-jsx", target: "es2015"));
    }

    [Fact]
    public void JsxConditionalChildrenPreserveSourceLineLayoutLikeOracle()
    {
        const string source = """"
            declare var React: any;
            declare var x: any;
            const a = <div>{x ?
                <span />
                : null
            }</div>;
            const b = <div>{x ? <span /> : null}</div>;
            """" + "\n";
        const string expected = """"
            "use strict";
            const a = React.createElement("div", null, x ?
                React.createElement("span", null)
                : null);
            const b = React.createElement("div", null, x ? React.createElement("span", null) : null);
            """" + "\n";

        Assert.Equal(expected, Emit(source, "react", target: "es2015"));
    }

    [Fact]
    public void PreserveCjsTagNamesFollowImportAliases()
    {
        const string source = """"
            import { Panel, UI } from "./b";
            export const el = <Panel><UI.Button /></Panel>;
            export const x = <img />;
            """" + "\n";
        var actual = Emit(source, "preserve", target: "es2015", moduleKind: "commonjs");

        Assert.Contains("const b_1 = require(\"./b\");", actual);
        Assert.Contains("exports.el = <b_1.Panel><b_1.UI.Button /></b_1.Panel>;", actual);
        Assert.Contains("exports.x = <img />;", actual);
    }

    [Fact]
    public void PragmasOverrideRuntimeImportSourceAndRuntimeMode()
    {
        var importSource = Emit(
            "/* @jsxImportSource preact */\nexport const el = <div/>;\n",
            "react-jsx",
            target: "es2015");
        Assert.Contains("import { jsx as _jsx } from \"preact/jsx-runtime\";", importSource);
        Assert.Contains("export const el = _jsx(\"div\", {});", importSource);

        var classic = Emit(
            "/* @jsxRuntime classic */\nexport const el = <div/>;\n",
            "react-jsx",
            target: "es2015");
        Assert.DoesNotContain("import {", classic);
        Assert.Contains("export const el = React.createElement(\"div\", null);", classic);

        var automatic = Emit(
            "/* @jsxRuntime automatic */\nexport const el = <div/>;\n",
            "react",
            target: "es2015");
        Assert.Contains("import { jsx as _jsx } from \"react/jsx-runtime\";", automatic);
        Assert.Contains("export const el = _jsx(\"div\", {});", automatic);

        var customFactory = Emit(
            "/** @jsx h */\n/** @jsxFrag F */\nexport const el = <><span /></>;\n",
            "react",
            target: "es2015",
            factory: "p",
            fragmentFactory: "Frag");
        Assert.DoesNotContain("p(", customFactory);
        Assert.Contains("export const el = h(F, null,", customFactory);
        Assert.Contains("h(\"span\", null)", customFactory);
    }

    [Fact]
    public void JsxImportSourceOptionSelectsAutomaticRuntimeEvenWithClassicJsxOption()
    {
        var actual = Emit(
            "export const el = <div/>;\n",
            "react",
            target: "es2015",
            importSource: "preact");

        Assert.Contains("import { jsx as _jsx } from \"preact/jsx-runtime\";", actual);
        Assert.Contains("export const el = _jsx(\"div\", {});", actual);
    }

    private static string Emit(
        string text,
        string jsx,
        string target = "es2022",
        string moduleKind = "esnext",
        string? factory = null,
        string? fragmentFactory = null,
        string? importSource = null,
        string fileName = "file.tsx")
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, fileName), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions(moduleKind, target)
        {
            Jsx = jsx,
            JsxFactory = factory ?? "React.createElement",
            JsxFragmentFactory = fragmentFactory ?? "React.Fragment",
            JsxImportSource = importSource ?? "react",
        };
        return new JavaScriptEmitter(options).Emit(file);
    }
}
