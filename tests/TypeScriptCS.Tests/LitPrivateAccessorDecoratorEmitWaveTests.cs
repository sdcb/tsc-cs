using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

// Regression coverage for the r5 lit standard-decorator downlevel emit.
// Expected snippets are pinned to the oracle at artifacts/tools/tsgo.exe
// (typescript-go 7.1.0-dev, target es2021) for the equivalent minimal sources.
public sealed class LitPrivateAccessorDecoratorEmitWaveTests
{
    [Fact]
    public void DecoratedPrivateAccessorUsesWeakSetDescriptorsAndValidAccesses()
    {
        const string source = """
            declare var dec: any;

            class A {
              @dec accessor #a = 1;
              read() { return this.#a; }
              write(v: number) { this.#a = v; }
            }
            """;

        var output = Emit(source);

        Assert.Contains("var _A_instances, _a, _A_a_accessor_storage, _A_a_get, _A_a_set;", output);
        Assert.Contains("read() { return __classPrivateFieldGet(this, _A_instances, \"a\", _A_a_get); }", output);
        Assert.Contains("write(v) { __classPrivateFieldSet(this, _A_instances, v, \"a\", _A_a_set); }", output);
        Assert.Contains("_A_a_get = function _A_a_get() { return _private_a_descriptor.get.call(this); },", output);
        Assert.Contains("_A_a_set = function _A_a_set(value) { return _private_a_descriptor.set.call(this, value); },", output);
        Assert.Contains("get: __setFunctionName(function () { return __classPrivateFieldGet(this, _A_a_accessor_storage, \"f\"); }, \"#a\", \"get\")", output);
        Assert.Contains("set: __setFunctionName(function (value) { __classPrivateFieldSet(this, _A_a_accessor_storage, value, \"f\"); }, \"#a\", \"set\")", output);
        Assert.DoesNotContain("this.;", output);
        Assert.DoesNotContain("this. =", output);
        Assert.DoesNotContain("this.#", output);
    }

    [Fact]
    public void DecoratedPrivateSetterSynthesizesGetterHelperAndLowersDescriptorBody()
    {
        const string source = """
            declare var dec: any;

            class B {
              #v = 1;
              @dec set #s(v: number) { this.#v = v; }
              get #s() { return this.#v; }
              read() { return this.#s; }
              write(v: number) { this.#s = v; }
            }
            """;

        var output = Emit(source);

        Assert.Contains("var _B_instances, _a, _B_v, _B_s_set, _B_s_get;", output);
        Assert.Contains("read() { return __classPrivateFieldGet(this, _B_instances, \"a\", _B_s_get); }", output);
        Assert.Contains("write(v) { __classPrivateFieldSet(this, _B_instances, v, \"a\", _B_s_set); }", output);
        Assert.Contains("_B_s_set = function _B_s_set(value) { return _private_set_s_descriptor.set.call(this, value); },", output);
        Assert.Contains("_B_s_get = function _B_s_get() { return __classPrivateFieldGet(this, _B_v, \"f\"); },", output);
        Assert.Contains("set: __setFunctionName(function (v) { __classPrivateFieldSet(this, _B_v, v, \"f\"); }, \"#s\", \"set\")", output);
        Assert.DoesNotContain("this.;", output);
        Assert.DoesNotContain("this. =", output);
        Assert.DoesNotContain("this.#", output);
    }

    [Fact]
    public void DecoratedPrivateGetterSynthesizesSetterHelperAndLowersDescriptorBody()
    {
        const string source = """
            declare var dec: any;

            class C {
              #v = 1;
              @dec get #g() { return this.#v; }
              set #g(v: number) { this.#v = v; }
              read() { return this.#g; }
              write(v: number) { this.#g = v; }
            }
            """;

        var output = Emit(source);

        Assert.Contains("var _C_instances, _a, _C_v, _C_g_get, _C_g_set;", output);
        Assert.Contains("read() { return __classPrivateFieldGet(this, _C_instances, \"a\", _C_g_get); }", output);
        Assert.Contains("write(v) { __classPrivateFieldSet(this, _C_instances, v, \"a\", _C_g_set); }", output);
        Assert.Contains("_C_g_get = function _C_g_get() { return _private_get_g_descriptor.get.call(this); },", output);
        Assert.Contains("_C_g_set = function _C_g_set(v) { __classPrivateFieldSet(this, _C_v, v, \"f\"); },", output);
        Assert.Contains("get: __setFunctionName(function () { return __classPrivateFieldGet(this, _C_v, \"f\"); }, \"#g\", \"get\")", output);
        Assert.DoesNotContain("this.;", output);
        Assert.DoesNotContain("this. =", output);
        Assert.DoesNotContain("this.#", output);
    }

    [Fact]
    public void LitShapedMultilinePrivateSetterKeepsOracleHelperAndDescriptorIndentation()
    {
        const string source = """
            declare var dec: any;

            class D {
              #v: string | undefined = undefined;
              @dec
              set #s(v: string | undefined) {
                this.#v = v;
              }
              get #s() {
                return this.#v;
              }
              set s(v: string | undefined) {
                this.#s = v;
              }
              get s() {
                return this.#s;
              }
            }
            """;

        var output = Emit(source);

        Assert.Contains(
            "set s(v) {\n                __classPrivateFieldSet(this, _D_instances, v, \"a\", _D_s_set);\n            }\n" +
            "            get s() {\n                return __classPrivateFieldGet(this, _D_instances, \"a\", _D_s_get);\n            }",
            output);
        Assert.Contains(
            "_D_s_get = function _D_s_get() {\n            return __classPrivateFieldGet(this, _D_v, \"f\");\n        },",
            output);
        Assert.Contains(
            "__esDecorate(_a, _private_set_s_descriptor = { set: __setFunctionName(function (v) {\n" +
            "                    __classPrivateFieldSet(this, _D_v, v, \"f\");\n" +
            "                }, \"#s\", \"set\") }",
            output);
        Assert.DoesNotContain("this.;", output);
        Assert.DoesNotContain("this. =", output);
        Assert.DoesNotContain("this.#", output);
    }

    private static string Emit(string text)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2021")).Emit(file);
    }
}
