using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ClassStaticBlockWaveTests
{
    [Fact]
    public void LowersStaticBlocksWithLeadingCommentsAndWeakMapOrdering()
    {
        const string source = """
            let getX: (c: C) => number;
            class C {
              #x = 1;
              /* block comment */
              static {
                // inner
                getX = (obj: C) => obj.#x;
              }
            }
            """;

        var output = Emit(source, "es2015");
        Assert.Contains("_C_x = new WeakMap();\n/* block comment */\n(() => {", output);
        Assert.Contains("    // inner\n    getX = (obj) => __classPrivateFieldGet(obj, _C_x, \"f\");\n})();", output);
    }

    [Fact]
    public void IgnoresDecoratorsOnStaticBlocksAndLowersEmptyBlockComments()
    {
        const string source = """
            class C {
                @decorator
                static {
                    // something
                }
            }
            """;

        Assert.Equal(
            "\"use strict\";\n" +
            "class C {\n" +
            "}\n" +
            "(() => {\n" +
            "    // something\n" +
            "})();\n",
            Emit(source, "es2015"));
    }

    [Fact]
    public void LowersClassExpressionStaticFieldsAndBlocksAsCommaExpression()
    {
        const string source = """
            // header

            void class Foo {
                static prop = 1
                static {
                    console.log(Foo.prop);
                }
            }
            """;

        Assert.Equal(
            "\"use strict\";\n" +
            "// header\n" +
            "var _a;\n" +
            "void (_a = class Foo {\n" +
            "    },\n" +
            "    _a.prop = 1,\n" +
            "    (() => {\n" +
            "        console.log(_a.prop);\n" +
            "    })(),\n" +
            "    _a);\n",
            Emit(source, "es2015"));
    }

    [Fact]
    public void DownlevelsAwaitAndAsyncFunctionsIncludingStaticBlocks()
    {
        const string source = """
            class C {
                static {
                    await 1;
                    yield 1;
                    return 1;
                }
            }
            async function f() {
                class C {
                    static {
                        await 1;
                        async function ff() {
                            arguments;
                            await;
                        }
                    }
                }
            }
            """;

        var output = Emit(source, "es2015");
        Assert.Contains("var __awaiter = (this && this.__awaiter)", output);
        Assert.Contains("(() => {\n    yield 1;\n    yield 1;\n    return 1;\n})();", output);
        Assert.Contains("function f() {\n    return __awaiter(this, void 0, void 0, function* () {", output);
        Assert.Contains("function ff() {\n                var arguments_1 = arguments;", output);
        Assert.Contains("arguments_1;\n                    yield ;", output);
        Assert.DoesNotContain("async function", output);
    }

    [Fact]
    public void FormatsLabeledEmbeddedAndInlineSwitchStatements()
    {
        const string source = """
            function f(v: number) {
                label: while (v) {
                    if (v === 1)
                        break label;
                    if (v === 2)
                        continue label;
                }
                switch (v) {
                    default: break; // valid
                }
            }
            """;

        Assert.Equal(
            "\"use strict\";\n" +
            "function f(v) {\n" +
            "    label: while (v) {\n" +
            "        if (v === 1)\n" +
            "            break label;\n" +
            "        if (v === 2)\n" +
            "            continue label;\n" +
            "    }\n" +
            "    switch (v) {\n" +
            "        default: break; // valid\n" +
            "    }\n" +
            "}\n",
            Emit(source, "es2015"));
    }

    [Fact]
    public void PreservesCommentsInsideStaticBlockClassesAndAwaitComputedNames()
    {
        const string source = """
            class C {
                static {
                    let { await } = {} as any; // illegal binding
                }
                static {
                    class D {
                        await = 1; // legal
                        [await] = 2; // computed field
                    }
                }
                static {
                    ({ [await]: 1 }); // computed key
                }
            }
            """;

        var output = Emit(source, "es2022");
        Assert.Contains("        let { await } = {}; // illegal binding", output);
        Assert.Contains("            await = 1; // legal", output);
        Assert.Contains("            [await ] = 2; // computed field", output);
        Assert.Contains("        ({ [await ]: 1 }); // computed key", output);
    }

    [Fact]
    public void ScopesDeferredClassTempsInConstructorAndCapturesSuperClass()
    {
        const string source = """
            class B {}
            class C extends B {
                static { super(); }
            }
            class CC {
                constructor() {
                    class C extends B {
                        static { super(); }
                    }
                }
            }
            class foo2 {
                static b = 1;
                static { this.b; }
            }
            """;

        var output = Emit(source, "es2015");
        Assert.Contains("var _a, _b, _c;", output);
        Assert.Contains("class C extends (_b = B) {", output);
        Assert.Contains("    constructor() {\n        var _d, _e;\n        class C extends (_e = B) {", output);
        Assert.Contains("        _d = C;", output);
        Assert.Contains("_c = foo2;", output);
    }

    private static string Emit(string text, string target)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", target)).Emit(file);
    }
}
