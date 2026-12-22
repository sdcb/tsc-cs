using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ModernUsingAndDecoratorEmitterTests
{
    [Fact]
    public void DownlevelsUsingInsideFunctionAndKeepsNativeSyntaxOnEsNext()
    {
        const string source =
            "function f() {\n" +
            "  using r = open();\n" +
            "  console.log(r);\n" +
            "}\n";

        var downleveled = Emit(source, "es2015");

        Assert.Contains("var __addDisposableResource =", downleveled);
        Assert.Contains("var __disposeResources =", downleveled);
        Assert.EndsWith(
            "function f() {\n" +
            "    const env_1 = { stack: [], error: void 0, hasError: false };\n" +
            "    try {\n" +
            "        const r = __addDisposableResource(env_1, open(), false);\n" +
            "        console.log(r);\n" +
            "    }\n" +
            "    catch (e_1) {\n" +
            "        env_1.error = e_1;\n" +
            "        env_1.hasError = true;\n" +
            "    }\n" +
            "    finally {\n" +
            "        __disposeResources(env_1);\n" +
            "    }\n" +
            "}\n",
            downleveled);

        Assert.Equal(
            "\"use strict\";\n" +
            "function f() {\n" +
            "    using r = open();\n" +
            "    console.log(r);\n" +
            "}\n",
            Emit(source, "esnext"));
    }

    [Fact]
    public void DownlevelsTopLevelUsingWithHoistedBinding()
    {
        const string source = "using r = open();\nconsole.log(r);\n";

        Assert.EndsWith(
            "var r;\n" +
            "const env_1 = { stack: [], error: void 0, hasError: false };\n" +
            "try {\n" +
            "    r = __addDisposableResource(env_1, open(), false);\n" +
            "    console.log(r);\n" +
            "}\n" +
            "catch (e_1) {\n" +
            "    env_1.error = e_1;\n" +
            "    env_1.hasError = true;\n" +
            "}\n" +
            "finally {\n" +
            "    __disposeResources(env_1);\n" +
            "}\n",
            Emit(source, "es2015"));
    }

    [Fact]
    public void DownlevelsForOfUsingDeclarations()
    {
        const string source = "for (using x of xs) { consume(x); }\n";

        Assert.EndsWith(
            "for (const x_1 of xs) {\n" +
            "    const env_1 = { stack: [], error: void 0, hasError: false };\n" +
            "    try {\n" +
            "        const x = __addDisposableResource(env_1, x_1, false);\n" +
            "        consume(x);\n" +
            "    }\n" +
            "    catch (e_1) {\n" +
            "        env_1.error = e_1;\n" +
            "        env_1.hasError = true;\n" +
            "    }\n" +
            "    finally {\n" +
            "        __disposeResources(env_1);\n" +
            "    }\n" +
            "}\n",
            Emit(source, "es2015"));
    }

    [Fact]
    public void EmitsLegacyDecoratorsForMembersParametersAndClass()
    {
        const string source =
            "@sealed\n" +
            "export class Service {\n" +
            "  @field value = 1;\n" +
            "  @log()\n" +
            "  @memo\n" +
            "  load(@inject(\"x\") source: string) { return source; }\n" +
            "  @dec get current() { return this.value; }\n" +
            "  constructor(@inject(\"a\") private x: number) {}\n" +
            "}\n";

        var output = Emit(source, "es2015", experimentalDecorators: true);

        Assert.Contains("var __decorate =", output);
        Assert.Contains("var __param =", output);
        Assert.EndsWith(
            "let Service = class Service {\n" +
            "    load(source) { return source; }\n" +
            "    get current() { return this.value; }\n" +
            "    constructor(x) {\n" +
            "        this.x = x;\n" +
            "        this.value = 1;\n" +
            "    }\n" +
            "};\n" +
            "__decorate([\n" +
            "    field\n" +
            "], Service.prototype, \"value\", void 0);\n" +
            "__decorate([\n" +
            "    log(),\n" +
            "    memo,\n" +
            "    __param(0, inject(\"x\"))\n" +
            "], Service.prototype, \"load\", null);\n" +
            "__decorate([\n" +
            "    dec\n" +
            "], Service.prototype, \"current\", null);\n" +
            "Service = __decorate([\n" +
            "    sealed,\n" +
            "    __param(0, inject(\"a\"))\n" +
            "], Service);\n" +
            "export { Service };\n",
            output);
    }

    [Fact]
    public void PreservesStandardDecoratorsOnEsNext()
    {
        const string source =
            "@sealed\n" +
            "export class Service {\n" +
            "    @field value = 1;\n" +
            "    @log load(@inject(\"x\") source: string) { return source; }\n" +
            "}\n";

        Assert.Equal(
            "@sealed\n" +
            "export class Service {\n" +
            "    @field\n" +
            "    value = 1;\n" +
            "    @log\n" +
            "    load(\n" +
            "    @inject(\"x\")\n" +
            "    source) { return source; }\n" +
            "}\n",
            Emit(source, "esnext"));
    }

    private static string Emit(string text, string target, bool experimentalDecorators = false)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions("esnext", target) { ExperimentalDecorators = experimentalDecorators };
        return new JavaScriptEmitter(options).Emit(file);
    }
}
