using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ModernJsxEmitterTests
{
    [Fact]
    public void PreservesJsxSyntaxCommentsAndOrderWhenConfigured()
    {
        const string source =
            "const el = <div id=\"main\" disabled {...props} title={title}>" +
            "<UI.Button onClick={() => handle()}>Hello &amp; {name}</UI.Button>" +
            "{/* comment */}</div>;\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "const el = <div id=\"main\" disabled {...props} title={title}>" +
            "<UI.Button onClick={() => handle()}>Hello &amp; {name}</UI.Button>" +
            "{/* comment */}</div>;\n",
            Emit(source, "preserve"));
    }

    [Fact]
    public void ErasesJsxTypeArgumentsInPreserveMode()
    {
        const string source = "const el = <Box<string> value={1} />;\n";

        Assert.Equal(
            "\"use strict\";\nconst el = <Box value={1}/>;\n",
            Emit(source, "preserve"));
    }

    [Fact]
    public void EmitsClassicReactCreateElementCallsWithChildrenIndentation()
    {
        const string source =
            "const el = <div id=\"main\" disabled {...props} title={title}>" +
            "<UI.Button onClick={() => handle()}>Hello &amp; {name}</UI.Button></div>;\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "const el = React.createElement(\"div\", { id: \"main\", disabled: true, ...props, title: title },\n" +
            "    React.createElement(UI.Button, { onClick: () => handle() },\n" +
            "        \"Hello & \",\n" +
            "        name));\n",
            Emit(source, "react"));
    }

    [Fact]
    public void EmitsClassicReactFragmentsAndCustomFactories()
    {
        const string source = "const el = <><span /></>;\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "const el = h(Frag, null,\n" +
            "    h(\"span\", null));\n",
            Emit(source, "react", factory: "h", fragmentFactory: "Frag"));
    }

    [Fact]
    public void EmitsAutomaticRuntimeImportsAndExtractsKeys()
    {
        const string source =
            "const el = <>\n" +
            "  text\n" +
            "  {items.map(x => <li key={x.id}>{x.name}</li>)}\n" +
            "</>;\n";

        Assert.Equal(
            "import { Fragment as _Fragment, jsx as _jsx, jsxs as _jsxs } from \"react/jsx-runtime\";\n" +
            "const el = _jsxs(_Fragment, { children: [\"text\", items.map(x => _jsx(\"li\", { children: x.name }, x.id))] });\n",
            Emit(source, "react-jsx"));
    }

    [Fact]
    public void EmitsSingleAutomaticRuntimeImportWhenOnlyJsxHelperIsUsed()
    {
        const string source = "const el = <div><span /></div>;\n";

        Assert.Equal(
            "import { jsx as _jsx } from \"react/jsx-runtime\";\n" +
            "const el = _jsx(\"div\", { children: _jsx(\"span\", {}) });\n",
            Emit(source, "react-jsx"));
    }

    [Fact]
    public void AcceptsUnicodeAndEscapedJsxFactoryEntityNames()
    {
        Assert.Equal(
            "\"use strict\";\n/** @jsx ℘ */\nconst x = ℘(\"div\", null);\n",
            Emit("/** @jsx ℘ */\nconst x = <div />;\n", "react"));
        Assert.Equal(
            "\"use strict\";\n/** @jsx 𝕊 */\nconst x = 𝕊(\"div\", null);\n",
            Emit("/** @jsx 𝕊 */\nconst x = <div />;\n", "react"));
        Assert.Equal(
            "\"use strict\";\n/** @jsx h\\u0078 */\nconst x = hx(\"div\", null);\n",
            Emit("/** @jsx h\\u0078 */\nconst x = <div />;\n", "react"));
    }

    private static string Emit(
        string text,
        string jsx,
        string factory = "React.createElement",
        string fragmentFactory = "React.Fragment")
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.tsx"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions("esnext", "es2022")
        {
            Jsx = jsx,
            JsxFactory = factory,
            JsxFragmentFactory = fragmentFactory,
        };
        return new JavaScriptEmitter(options).Emit(file);
    }
}
