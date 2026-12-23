using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ModernClassFeatureEmitterTests
{
    [Fact]
    public void EmitsNativePrivateStaticFieldsAndBlocksOnEs2022()
    {
        const string source =
            "class C {\n" +
            "  static #x = 123;\n" +
            "  static {\n" +
            "    console.log(C.#x)\n" +
            "  }\n" +
            "  foo () {\n" +
            "    return C.#x;\n" +
            "  }\n" +
            "}\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "class C {\n" +
            "    static #x = 123;\n" +
            "    static {\n" +
            "        console.log(C.#x);\n" +
            "    }\n" +
            "    foo() {\n" +
            "        return C.#x;\n" +
            "    }\n" +
            "}\n",
            Emit(source, "es2022"));
    }

    [Fact]
    public void DownlevelsPrivateStaticFieldsAndBlocksOnEs2015()
    {
        const string source =
            "class C {\n" +
            "  static #x = 1;\n" +
            "  static {\n" +
            "    C.#x;\n" +
            "  }\n" +
            "}\n";

        var output = Emit(source, "es2015");

        Assert.StartsWith("\"use strict\";\nvar __classPrivateFieldGet = (this && this.__classPrivateFieldGet) || function (receiver, state, kind, f) {\n", output);
        Assert.EndsWith(
            "var _a, _C_x;\n" +
            "class C {\n" +
            "}\n" +
            "_a = C;\n" +
            "_C_x = { value: 1 };\n" +
            "(() => {\n" +
            "    __classPrivateFieldGet(_a, _a, \"f\", _C_x);\n" +
            "})();\n",
            output);
    }

    [Fact]
    public void EmitsStaticBlocksAsArrowIifeWithoutClassTempWhenUnreferenced()
    {
        const string source =
            "let foo: number;\n" +
            "class C {\n" +
            "    static {\n" +
            "        foo = 1\n" +
            "    }\n" +
            "}\n" +
            "console.log(foo)\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "let foo;\n" +
            "class C {\n" +
            "}\n" +
            "(() => {\n" +
            "    foo = 1;\n" +
            "})();\n" +
            "console.log(foo);\n",
            Emit(source, "es2015"));
    }

    [Fact]
    public void UsesDefinePropertyForFieldsWhenUseDefineIsTrueOnEs2015()
    {
        const string source =
            "class C {\n" +
            "  x = 1;\n" +
            "  static y = 2;\n" +
            "}\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "class C {\n" +
            "    constructor() {\n" +
            "        Object.defineProperty(this, \"x\", {\n" +
            "            enumerable: true,\n" +
            "            configurable: true,\n" +
            "            writable: true,\n" +
            "            value: 1\n" +
            "        });\n" +
            "    }\n" +
            "}\n" +
            "Object.defineProperty(C, \"y\", {\n" +
            "    enumerable: true,\n" +
            "    configurable: true,\n" +
            "    writable: true,\n" +
            "    value: 2\n" +
            "});\n",
            Emit(source, "es2015", useDefineForClassFields: true));
    }

    [Fact]
    public void UsesSuperArgumentsInSyntheticDerivedConstructors()
    {
        const string source = "let C = class extends class { a = 1 } { b = 2 };\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "let C = class extends class {\n" +
            "    constructor() {\n" +
            "        this.a = 1;\n" +
            "    }\n" +
            "} {\n" +
            "    constructor() {\n" +
            "        super(...arguments);\n" +
            "        this.b = 2;\n" +
            "    }\n" +
            "};\n",
            Emit(source, "es2015"));
    }

    [Fact]
    public void InitializesParameterPropertiesImmediatelyAfterLateSuperCall()
    {
        const string source = """
            class C extends Base {
              constructor(public value: number) {
                let x = 1;
                super();
                console.log(x);
              }
            }
            """;

        Assert.Equal(
            "\"use strict\";\n" +
            "class C extends Base {\n" +
            "    value;\n" +
            "    constructor(value) {\n" +
            "        let x = 1;\n" +
            "        super();\n" +
            "        this.value = value;\n" +
            "        console.log(x);\n" +
            "    }\n" +
            "}\n",
            Emit(source, "esnext"));
    }

    [Fact]
    public void DownlevelsPrivateInstanceFieldsToWeakMaps()
    {
        const string source =
            "class C {\n" +
            "  #x = 1;\n" +
            "  getX() { return this.#x; }\n" +
            "  setX(v) { this.#x = v; }\n" +
            "}\n";

        var output = Emit(source, "es2015");

        Assert.Contains("var __classPrivateFieldGet =", output);
        Assert.Contains("var __classPrivateFieldSet =", output);
        Assert.EndsWith(
            "var _C_x;\n" +
            "class C {\n" +
            "    constructor() {\n" +
            "        _C_x.set(this, 1);\n" +
            "    }\n" +
            "    getX() { return __classPrivateFieldGet(this, _C_x, \"f\"); }\n" +
            "    setX(v) { __classPrivateFieldSet(this, _C_x, v, \"f\"); }\n" +
            "}\n" +
            "_C_x = new WeakMap();\n",
            output);
    }

    private static string Emit(string text, string target, bool? useDefineForClassFields = null)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions("esnext", target) { UseDefineForClassFields = useDefineForClassFields };
        return new JavaScriptEmitter(options).Emit(file);
    }
}
