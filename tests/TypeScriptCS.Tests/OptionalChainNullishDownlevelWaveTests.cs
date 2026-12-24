using System.Text.Json;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class OptionalChainNullishDownlevelWaveTests
{
    [Fact]
    public void LowersBelowEs2020AndPreservesNativeSyntaxFromEs2020()
    {
        const string source =
            "declare const a: any, b: any;\n" +
            "const x = a ?? b;\n" +
            "const y = a?.b;\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "const x = a !== null && a !== void 0 ? a : b;\n" +
            "const y = a === null || a === void 0 ? void 0 : a.b;\n",
            Emit(source, "es2019"));

        Assert.Equal(
            "\"use strict\";\n" +
            "const x = a ?? b;\n" +
            "const y = a?.b;\n",
            Emit(source, "es2020"));

        Assert.Equal(Emit(source, "es2020"), Emit(source, "esnext"));
    }

    [Fact]
    public void LowersNullishCoalescingHonoringShortCircuitPrecedenceAndParentheses()
    {
        const string source =
            "declare const a: any, b: any, c: any, d: any;\n" +
            "declare function f(x: any, y?: any): any;\n" +
            "const p1 = a ?? b ?? c;\n" +
            "const p2 = a ?? (b ?? c);\n" +
            "const p3 = f() ?? b;\n" +
            "const p4 = a ?? b ? c : d;\n" +
            "const p5 = f(a ?? b, c ?? d);\n" +
            "const p6 = [a ?? b, ...(c ?? d)];\n" +
            "const p7 = (a ?? b, c);\n" +
            "const p8 = (a ?? b) + c;\n" +
            "const p9 = a + (b ?? c);\n" +
            "const p10 = f() ?? g() ?? h();\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "var _a, _b, _c, _d;\n" +
            "const p1 = (_a = a !== null && a !== void 0 ? a : b) !== null && _a !== void 0 ? _a : c;\n" +
            "const p2 = a !== null && a !== void 0 ? a : (b !== null && b !== void 0 ? b : c);\n" +
            "const p3 = (_b = f()) !== null && _b !== void 0 ? _b : b;\n" +
            "const p4 = (a !== null && a !== void 0 ? a : b) ? c : d;\n" +
            "const p5 = f(a !== null && a !== void 0 ? a : b, c !== null && c !== void 0 ? c : d);\n" +
            "const p6 = [a !== null && a !== void 0 ? a : b, ...(c !== null && c !== void 0 ? c : d)];\n" +
            "const p7 = (a !== null && a !== void 0 ? a : b, c);\n" +
            "const p8 = (a !== null && a !== void 0 ? a : b) + c;\n" +
            "const p9 = a + (b !== null && b !== void 0 ? b : c);\n" +
            "const p10 = (_d = (_c = f()) !== null && _c !== void 0 ? _c : g()) !== null && _d !== void 0 ? _d : h();\n",
            Emit(source, "es2019"));
    }

    [Fact]
    public void LowersOptionalPropertyElementCallAndDeleteChains()
    {
        const string source =
            "declare const a: any, b: any, c: any, d: any;\n" +
            "declare function f(...args: any[]): any;\n" +
            "const x1 = a?.b;\n" +
            "const x2 = a?.b.c;\n" +
            "const x3 = a.b?.c.d;\n" +
            "const x4 = a?.b?.c;\n" +
            "const x5 = a?.[b];\n" +
            "const x6 = a?.[b].c;\n" +
            "const x7 = a.b?.[c];\n" +
            "const x8 = a?.b[c];\n" +
            "const x9 = f()?.x;\n" +
            "const x10 = f().x?.y;\n" +
            "const c1 = a?.(b);\n" +
            "const c2 = a.b?.(b);\n" +
            "const c3 = a?.b();\n" +
            "const c4 = a?.b?.(c);\n" +
            "const c5 = a?.[b]?.();\n" +
            "const c6 = (a?.b)();\n" +
            "const c7 = (a.b)?.();\n" +
            "const c8 = (a?.b.c)();\n" +
            "const c9 = delete a?.b;\n" +
            "const c10 = delete a?.[b].c;\n" +
            "const c11 = delete (a?.b);\n" +
            "const c12 = delete a?.b?.[c];\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "var _a, _b, _c, _d, _e, _f, _g, _h, _j, _k, _l;\n" +
            "const x1 = a === null || a === void 0 ? void 0 : a.b;\n" +
            "const x2 = a === null || a === void 0 ? void 0 : a.b.c;\n" +
            "const x3 = (_a = a.b) === null || _a === void 0 ? void 0 : _a.c.d;\n" +
            "const x4 = (_b = a === null || a === void 0 ? void 0 : a.b) === null || _b === void 0 ? void 0 : _b.c;\n" +
            "const x5 = a === null || a === void 0 ? void 0 : a[b];\n" +
            "const x6 = a === null || a === void 0 ? void 0 : a[b].c;\n" +
            "const x7 = (_c = a.b) === null || _c === void 0 ? void 0 : _c[c];\n" +
            "const x8 = a === null || a === void 0 ? void 0 : a.b[c];\n" +
            "const x9 = (_d = f()) === null || _d === void 0 ? void 0 : _d.x;\n" +
            "const x10 = (_e = f().x) === null || _e === void 0 ? void 0 : _e.y;\n" +
            "const c1 = a === null || a === void 0 ? void 0 : a(b);\n" +
            "const c2 = (_f = a.b) === null || _f === void 0 ? void 0 : _f.call(a, b);\n" +
            "const c3 = a === null || a === void 0 ? void 0 : a.b();\n" +
            "const c4 = (_g = a === null || a === void 0 ? void 0 : a.b) === null || _g === void 0 ? void 0 : _g.call(a, c);\n" +
            "const c5 = (_h = a === null || a === void 0 ? void 0 : a[b]) === null || _h === void 0 ? void 0 : _h.call(a);\n" +
            "const c6 = (a === null || a === void 0 ? void 0 : a.b).call(a);\n" +
            "const c7 = (_j = (a.b)) === null || _j === void 0 ? void 0 : _j.call(a);\n" +
            "const c8 = (a === null || a === void 0 ? void 0 : (_k = a.b).c).call(_k);\n" +
            "const c9 = a === null || a === void 0 ? true : delete a.b;\n" +
            "const c10 = a === null || a === void 0 ? true : delete a[b].c;\n" +
            "const c11 = (a === null || a === void 0 ? true : delete a.b);\n" +
            "const c12 = (_l = a === null || a === void 0 ? void 0 : a.b) === null || _l === void 0 ? true : delete _l[c];\n",
            Emit(source, "es2019"));

        var output = Emit(source, "es2019");
        Assert.DoesNotContain("?.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("_optionalReceiver", output, StringComparison.Ordinal);
    }

    [Fact]
    public void PreservesEvaluationOrderThisArgumentsAndReservedTempNames()
    {
        const string source =
            "declare const _a: any, _b: any, _i: any, _n: any, a: any, b: any;\n" +
            "declare function f(...args: any[]): any;\n" +
            "const e1 = f()?.a?.[f()]?.(f());\n" +
            "const e2 = (f()?.x)?.y;\n" +
            "const e3 = a?.[f()?.x]?.(f()?.y);\n" +
            "function scope1() { return f()?.x ?? f()?.y; }\n" +
            "function scope2() { return f()?.z; }\n" +
            "const e4 = _a ?? _b;\n" +
            "const e5 = f()?.x ?? _a;\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "var _c, _d, _e, _f, _g, _h, _j, _k, _l;\n" +
            "var _m;\n" +
            "const e1 = (_e = (_d = (_c = f()) === null || _c === void 0 ? void 0 : _c.a) === null || _d === void 0 ? void 0 : _d[f()]) === null || _e === void 0 ? void 0 : _e.call(_d, f());\n" +
            "const e2 = (_g = ((_f = f()) === null || _f === void 0 ? void 0 : _f.x)) === null || _g === void 0 ? void 0 : _g.y;\n" +
            "const e3 = (_j = a === null || a === void 0 ? void 0 : a[(_h = f()) === null || _h === void 0 ? void 0 : _h.x]) === null || _j === void 0 ? void 0 : _j.call(a, (_k = f()) === null || _k === void 0 ? void 0 : _k.y);\n" +
            "function scope1() { var _c, _d; var _e; return (_e = (_c = f()) === null || _c === void 0 ? void 0 : _c.x) !== null && _e !== void 0 ? _e : (_d = f()) === null || _d === void 0 ? void 0 : _d.y; }\n" +
            "function scope2() { var _c; return (_c = f()) === null || _c === void 0 ? void 0 : _c.z; }\n" +
            "const e4 = _a !== null && _a !== void 0 ? _a : _b;\n" +
            "const e5 = (_m = (_l = f()) === null || _l === void 0 ? void 0 : _l.x) !== null && _m !== void 0 ? _m : _a;\n",
            Emit(source, "es2019"));
    }

    [Fact]
    public void HandlesAssertionsNonNullWrappersAndParenthesizedReferences()
    {
        const string source =
            "declare const a: any, b: any;\n" +
            "const t1 = a?.b!.c;\n" +
            "const t2 = a?.b!();\n" +
            "const t3 = (a?.b)!.c;\n" +
            "const t4 = a?.b as any;\n" +
            "const t5 = (a?.b as any).c;\n" +
            "const t6 = a?.b!?.();\n" +
            "const t7 = (a?.b!)?.();\n" +
            "const t8 = (<any>a)?.b.c;\n" +
            "const t9 = (a!)?.b;\n" +
            "const t10 = (a?.b)!();\n" +
            "const t11 = ((a?.b) as any).c;\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "var _a, _b, _c;\n" +
            "const t1 = a === null || a === void 0 ? void 0 : a.b.c;\n" +
            "const t2 = a === null || a === void 0 ? void 0 : a.b();\n" +
            "const t3 = (a === null || a === void 0 ? void 0 : a.b).c;\n" +
            "const t4 = a === null || a === void 0 ? void 0 : a.b;\n" +
            "const t5 = (a === null || a === void 0 ? void 0 : a.b).c;\n" +
            "const t6 = (_a = a === null || a === void 0 ? void 0 : a.b) === null || _a === void 0 ? void 0 : _a.call(a);\n" +
            "const t7 = (_b = (a === null || a === void 0 ? void 0 : a.b)) === null || _b === void 0 ? void 0 : _b();\n" +
            "const t8 = a === null || a === void 0 ? void 0 : a.b.c;\n" +
            "const t9 = (_c = (a)) === null || _c === void 0 ? void 0 : _c.b;\n" +
            "const t10 = (a === null || a === void 0 ? void 0 : a.b)();\n" +
            "const t11 = (a === null || a === void 0 ? void 0 : a.b).c;\n",
            Emit(source, "es2019"));
    }

    [Fact]
    public void HoistsTempsFromParametersConciseArrowsAndClassMembers()
    {
        const string source =
            "declare const a: any, b: any;\n" +
            "declare function f(): any;\n" +
            "const arrow1 = () => f()?.x ?? f()?.y;\n" +
            "const arrow2 = () =>\n    f()?.x;\n" +
            "function fn(x = f()?.x, y = f() ?? a) { return x ?? y; }\n" +
            "function pattern({ x = f()?.z } = {}) { return x; }\n" +
            "class C {\n" +
            "    field = f()?.x ?? a;\n" +
            "    static sfield = f()?.x;\n" +
            "    method() { return f()?.x ?? a; }\n" +
            "    constructor(p = f()?.x) { f()?.x; }\n" +
            "}\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "var _a;\n" +
            "const arrow1 = () => { var _a, _b; var _c; return (_c = (_a = f()) === null || _a === void 0 ? void 0 : _a.x) !== null && _c !== void 0 ? _c : (_b = f()) === null || _b === void 0 ? void 0 : _b.y; };\n" +
            "const arrow2 = () => { var _a; return (_a = f()) === null || _a === void 0 ? void 0 : _a.x; };\n" +
            "function fn(x, y) { var _a; var _b; if (x === void 0) { x = (_a = f()) === null || _a === void 0 ? void 0 : _a.x; } if (y === void 0) { y = (_b = f()) !== null && _b !== void 0 ? _b : a; } return x !== null && x !== void 0 ? x : y; }\n" +
            "function pattern(_a) { var _b; var { x = (_b = f()) === null || _b === void 0 ? void 0 : _b.z } = _a === void 0 ? {} : _a; return x; }\n" +
            "class C {\n" +
            "    method() { var _a; var _b; return (_b = (_a = f()) === null || _a === void 0 ? void 0 : _a.x) !== null && _b !== void 0 ? _b : a; }\n" +
            "    constructor(p) {\n" +
            "        var _a, _b, _c;\n" +
            "        var _d;\n" +
            "        if (p === void 0) { p = (_a = f()) === null || _a === void 0 ? void 0 : _a.x; }\n" +
            "        this.field = (_d = (_b = f()) === null || _b === void 0 ? void 0 : _b.x) !== null && _d !== void 0 ? _d : a;\n" +
            "        (_c = f()) === null || _c === void 0 ? void 0 : _c.x;\n" +
            "    }\n" +
            "}\n" +
            "C.sfield = (_a = f()) === null || _a === void 0 ? void 0 : _a.x;\n",
            Emit(source, "es2019"));
    }

    [Fact]
    public void EmitsValidSourceMapAndPreservesCommentsAndMultilineBodies()
    {
        const string source =
            "// lead\n\n" +
            "declare function get(): any;\n" +
            "declare const b: any;\n" +
            "// inside function\n" +
            "function f() {\n" +
            "    // inner\n" +
            "    return get() ?? b;\n" +
            "}\n" +
            "const arrow = () =>\n" +
            "    get()?.x;\n" +
            "// tail\n";

        var result = EmitWithMap(source, "optionalNullish", "source/optionalNullish.ts", "es2019");
        Assert.Contains("// lead\n", result.JavaScript, StringComparison.Ordinal);
        Assert.Contains("// inside function\n", result.JavaScript, StringComparison.Ordinal);
        Assert.Contains("// inner\n", result.JavaScript, StringComparison.Ordinal);
        Assert.Contains("function f() {\n    var _a;\n    // inner\n    return (_a = get()) !== null", result.JavaScript, StringComparison.Ordinal);
        Assert.Contains("const arrow = () => { var _a; return (_a = get()) === null || _a === void 0 ? void 0 : _a.x; };", result.JavaScript, StringComparison.Ordinal);
        Assert.Contains("// tail\n", result.JavaScript, StringComparison.Ordinal);
        Assert.EndsWith("//# sourceMappingURL=optionalNullish.js.map", result.JavaScript, StringComparison.Ordinal);
        Assert.Equal("optionalNullish.js.map", result.SourceMapFileName);

        using var document = JsonDocument.Parse(result.SourceMap);
        var root = document.RootElement;
        Assert.Equal(3, root.GetProperty("version").GetInt32());
        Assert.Equal("optionalNullish.js", root.GetProperty("file").GetString());
        Assert.Equal("source/optionalNullish.ts", root.GetProperty("sources")[0].GetString());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("mappings").GetString()));
    }

    [Fact]
    public void LoweringKeepsSemanticBranchesAndOmitsUnneededCallHelper()
    {
        const string source =
            "declare const a: any, b: any;\n" +
            "const direct = a?.(b);\n" +
            "const removed = delete a?.b;\n";
        var output = Emit(source, "es2019");
        Assert.Equal(
            "\"use strict\";\n" +
            "const direct = a === null || a === void 0 ? void 0 : a(b);\n" +
            "const removed = a === null || a === void 0 ? true : delete a.b;\n",
            output);
        Assert.DoesNotContain(".call(", output, StringComparison.Ordinal);
        Assert.DoesNotContain("var _", output, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsOptionalNullishAndLogicalAssignmentTempGroupsOrdered()
    {
        const string source =
            "declare let a: any, b: any, c: any;\n" +
            "declare function f(): any;\n" +
            "export function g() {\n" +
            "    f().x ??= b;\n" +
            "    const q = f()?.x ?? b;\n" +
            "    const r = f() ?? b;\n" +
            "    return [q, r];\n" +
            "}\n";

        Assert.Equal(
            "export function g() {\n" +
            "    var _a;\n" +
            "    var _b, _c, _d;\n" +
            "    var _e;\n" +
            "    (_b = (_e = f()).x) !== null && _b !== void 0 ? _b : (_e.x = b);\n" +
            "    const q = (_c = (_a = f()) === null || _a === void 0 ? void 0 : _a.x) !== null && _c !== void 0 ? _c : b;\n" +
            "    const r = (_d = f()) !== null && _d !== void 0 ? _d : b;\n" +
            "    return [q, r];\n" +
            "}\n",
            Emit(source, "es2019"));
    }

    [Fact]
    public void DownlevelsAsyncArrowExpressionTempsInsideGeneratorBody()
    {
        const string source =
            "declare function f(): any;\n" +
            "const h = async () => f()?.x;\n" +
            "const j = async (x = f()?.x) => x;\n";

        var output = Emit(source, "es2015");
        Assert.Contains(
            "const h = () => __awaiter(void 0, void 0, void 0, function* () { var _a; return (_a = f()) === null || _a === void 0 ? void 0 : _a.x; });",
            output,
            StringComparison.Ordinal);
        Assert.Contains(
            "const j = (x) => __awaiter(void 0, void 0, void 0, function* () { var _a; if (x === void 0) { x = (_a = f()) === null || _a === void 0 ? void 0 : _a.x; } return x; });",
            output,
            StringComparison.Ordinal);
        Assert.DoesNotContain("async () =>", output, StringComparison.Ordinal);
    }

    private static string Emit(string text, string target)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", target)).Emit(file);
    }

    private static JavaScriptEmitResult EmitWithMap(string text, string fileName, string sourceFile, string target)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "input.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", target))
            .EmitWithSourceMap(file, fileName + ".js", sourceFile);
    }
}
