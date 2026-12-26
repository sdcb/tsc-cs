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

    [Fact]
    public void DownlevelsPrivateFieldCompoundAndUpdateWrites()
    {
        const string source =
            "class C {\n" +
            "  #x = 1;\n" +
            "  static #s = 2;\n" +
            "  inc() {\n" +
            "    this.#x++;\n" +
            "    this.#x += 3;\n" +
            "    return this.#x;\n" +
            "  }\n" +
            "  static incS() {\n" +
            "    C.#s **= 2;\n" +
            "    return C.#s;\n" +
            "  }\n" +
            "}\n" +
            "export { C };\n";

        var output = Emit(source, "es2015");

        Assert.Contains(
            "    inc() {\n" +
            "        var _b;\n" +
            "        __classPrivateFieldSet(this, _C_x, (_b = __classPrivateFieldGet(this, _C_x, \"f\"), _b++, _b), \"f\");\n" +
            "        __classPrivateFieldSet(this, _C_x, __classPrivateFieldGet(this, _C_x, \"f\") + 3, \"f\");\n" +
            "        return __classPrivateFieldGet(this, _C_x, \"f\");\n" +
            "    }",
            output);
        Assert.Contains(
            "    static incS() {\n" +
            "        var _b;\n" +
            "        __classPrivateFieldSet(_b = _a, _a, Math.pow(__classPrivateFieldGet(_b, _a, \"f\", _C_s), 2), \"f\", _C_s);\n" +
            "        return __classPrivateFieldGet(_a, _a, \"f\", _C_s);\n" +
            "    }",
            output);
        Assert.Contains(
            "_a = C, _C_x = new WeakMap();\n_C_s = { value: 2 };\nexport { C };\n",
            output);
    }

    [Fact]
    public void HoistsPrivateParameterDefaultsIntoFunctionTempPrologue()
    {
        const string source =
            "class C {\n" +
            "  #x = 5;\n" +
            "  constructor() { this.#x = 5; }\n" +
            "  method(value = this.#x++): number[] {\n" +
            "    return [value, this.#x];\n" +
            "  }\n" +
            "}\n" +
            "export { C };\n";

        var output = Emit(source, "es2015");

        Assert.True(
            output.IndexOf("var __classPrivateFieldSet", StringComparison.Ordinal) <
            output.IndexOf("var __classPrivateFieldGet", StringComparison.Ordinal));
        Assert.Contains(
            "    method(value) {\n" +
            "        var _a, _b;\n" +
            "        if (value === void 0) { value = (__classPrivateFieldSet(this, _C_x, (_b = __classPrivateFieldGet(this, _C_x, \"f\"), _a = _b++, _b), \"f\"), _a); }\n" +
            "        return [value, __classPrivateFieldGet(this, _C_x, \"f\")];\n" +
            "    }",
            output);
    }

    [Fact]
    public void OrdersStaticBlockHelpersAfterMemberPassAndMergesBlockTemps()
    {
        const string source =
            "class C {\n" +
            "  static #s = 10;\n" +
            "  static { this.#s++; this.#s += 4; }\n" +
            "  static set(value: number): void { this.#s = value; }\n" +
            "  static get value(): number { return this.#s; }\n" +
            "}\n" +
            "export { C };\n";

        var output = Emit(source, "es2015");

        Assert.True(
            output.IndexOf("var __classPrivateFieldSet", StringComparison.Ordinal) <
            output.IndexOf("var __classPrivateFieldGet", StringComparison.Ordinal));
        Assert.Contains(
            "(() => {\n" +
            "    var _b, _c, _d;\n" +
            "    __classPrivateFieldSet(_b = _a, _a, (_c = __classPrivateFieldGet(_b, _a, \"f\", _C_s), _c++, _c), \"f\", _C_s);\n" +
            "    __classPrivateFieldSet(_d = _a, _a, __classPrivateFieldGet(_d, _a, \"f\", _C_s) + 4, \"f\", _C_s);\n" +
            "})();",
            output);
    }

    [Fact]
    public void EvaluatesComputedInstanceFieldKeyOncePerClass()
    {
        const string source =
            "let calls = 0;\n" +
            "const keyObject = {\n" +
            "  get prop(): \"p1\" {\n" +
            "    calls++;\n" +
            "    return \"p1\";\n" +
            "  }\n" +
            "};\n" +
            "export class C {\n" +
            "  [keyObject.prop] = calls;\n" +
            "  normal = 3;\n" +
            "}\n" +
            "const first = new C();\n" +
            "const second = new C();\n" +
            "console.log(calls, first, second, Object.keys(first));\n";

        Assert.Equal(
            "var _a;\n" +
            "let calls = 0;\n" +
            "const keyObject = {\n" +
            "    get prop() {\n" +
            "        calls++;\n" +
            "        return \"p1\";\n" +
            "    }\n" +
            "};\n" +
            "export class C {\n" +
            "    constructor() {\n" +
            "        this[_a] = calls;\n" +
            "        this.normal = 3;\n" +
            "    }\n" +
            "}\n" +
            "_a = keyObject.prop;\n" +
            "const first = new C();\n" +
            "const second = new C();\n" +
            "console.log(calls, first, second, Object.keys(first));\n",
            Emit(source, "es2015"));
    }

    [Fact]
    public void DownlevelsAutoAccessorsBelowEsNext()
    {
        const string source =
            "const computed = \"computed\";\n" +
            "class Base {\n" +
            "  accessor inherited = 1;\n" +
            "}\n" +
            "export class C extends Base {\n" +
            "  accessor x = 2;\n" +
            "  accessor [computed] = 3;\n" +
            "  static accessor s = 4;\n" +
            "}\n" +
            "console.log(new C(), C.s);\n";

        var es2022 = Emit(source, "es2022");
        Assert.Equal(
            "var _a;\n" +
            "const computed = \"computed\";\n" +
            "class Base {\n" +
            "    #inherited_accessor_storage = 1;\n" +
            "    get inherited() { return this.#inherited_accessor_storage; }\n" +
            "    set inherited(value) { this.#inherited_accessor_storage = value; }\n" +
            "}\n" +
            "export class C extends Base {\n" +
            "    #x_accessor_storage = 2;\n" +
            "    get x() { return this.#x_accessor_storage; }\n" +
            "    set x(value) { this.#x_accessor_storage = value; }\n" +
            "    #_a_accessor_storage = 3;\n" +
            "    get [_a = computed]() { return this.#_a_accessor_storage; }\n" +
            "    set [_a](value) { this.#_a_accessor_storage = value; }\n" +
            "    static #s_accessor_storage = 4;\n" +
            "    static get s() { return C.#s_accessor_storage; }\n" +
            "    static set s(value) { C.#s_accessor_storage = value; }\n" +
            "}\n" +
            "console.log(new C(), C.s);\n",
            es2022);

        var es2015 = Emit(source, "es2015");
        Assert.Contains(
            "    get [(_C_x_accessor_storage = new WeakMap(), _C__a_accessor_storage = new WeakMap(), _b = computed)]() { return __classPrivateFieldGet(this, _C__a_accessor_storage, \"f\"); }",
            es2015);
        Assert.Contains(
            "    static get s() { return __classPrivateFieldGet(_a, _a, \"f\", _C_s_accessor_storage); }",
            es2015);
        Assert.EndsWith(
            "_a = C;\n_C_s_accessor_storage = { value: 4 };\nconsole.log(new C(), C.s);\n",
            es2015);

        var esnext = Emit(source, "esnext");
        Assert.Contains("    accessor inherited = 1;", esnext);
        Assert.Contains("    static accessor s = 4;", esnext);
    }

    [Fact]
    public void RewritesSuperInStaticFieldsAndClassExpressions()
    {
        const string source =
            "class B {\n" +
            "  static n = 1;\n" +
            "  static get v() { return 2; }\n" +
            "  static m() { return 3; }\n" +
            "}\n" +
            "export class D extends B {\n" +
            "  static a = super.v;\n" +
            "  static b = super.m();\n" +
            "  static c = super.n++;\n" +
            "  static d = ++super[\"n\"];\n" +
            "}\n" +
            "export const E = class extends B {\n" +
            "  static a = super.v;\n" +
            "  static b = super.m();\n" +
            "};\n";

        var output = Emit(source, "es2015");

        Assert.Contains("var _a, _b, _c, _d, _e, _f, _g, _h;", output);
        Assert.Contains(
            "D.c = (Reflect.set(_b, \"n\", (_d = Reflect.get(_b, \"n\", _a), _c = _d++, _d), _a), _c);",
            output);
        Assert.Contains(
            "D.d = (Reflect.set(_b, \"n\", (_f = Reflect.get(_b, \"n\", _a), _e = ++_f), _a), _e);",
            output);
        Assert.Contains("export const E = (_g = class extends (_h = B) {", output);
        Assert.Contains("_g.a = Reflect.get(_h, \"v\", _g),", output);
        Assert.Contains("_g.b = Reflect.get(_h, \"m\", _g).call(_g),", output);
    }

    [Fact]
    public void RewritesSuperUpdatesInLoweredStaticBlocks()
    {
        const string source =
            "class B { static n = 1; }\n" +
            "export class D extends B {\n" +
            "  static {\n" +
            "    super.n++;\n" +
            "    ++super.n;\n" +
            "    super[\"n\"]--;\n" +
            "    super.n ||= 5;\n" +
            "  }\n" +
            "}\n";

        Assert.Equal(
            "var _a, _b;\n" +
            "class B {\n" +
            "}\n" +
            "B.n = 1;\n" +
            "export class D extends (_b = B) {\n" +
            "}\n" +
            "_a = D;\n" +
            "(() => {\n" +
            "    var _c, _d, _e;\n" +
            "    Reflect.set(_b, \"n\", (_c = Reflect.get(_b, \"n\", _a), _c++, _c), _a);\n" +
            "    Reflect.set(_b, \"n\", (_d = Reflect.get(_b, \"n\", _a), ++_d), _a);\n" +
            "    Reflect.set(_b, \"n\", (_e = Reflect.get(_b, \"n\", _a), _e--, _e), _a);\n" +
            "    Reflect.set(_b, \"n\", Reflect.get(_b, \"n\", _a) || 5, _a);\n" +
            "})();\n",
            Emit(source, "es2015"));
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
