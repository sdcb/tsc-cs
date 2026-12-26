using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ModernLogicalAssignmentTests
{
    [Fact]
    public void LowersLogicalAssignmentsForEs2020()
    {
        const string source =
            "a &&= \"foo\";\n" +
            "b ||= \"foo\";\n" +
            "c ??= \"foo\";\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "a && (a = \"foo\");\n" +
            "b || (b = \"foo\");\n" +
            "c ?? (c = \"foo\");\n",
            Emit(source, "es2020"));
    }

    [Fact]
    public void LowersNullishLogicalAssignmentsBelowEs2020()
    {
        const string source =
            "a &&= \"foo\";\n" +
            "b ||= \"foo\";\n" +
            "c ??= \"foo\";\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "a && (a = \"foo\");\n" +
            "b || (b = \"foo\");\n" +
            "c !== null && c !== void 0 ? c : (c = \"foo\");\n",
            Emit(source, "es2015"));
    }

    [Fact]
    public void CachesComplexReceiversAndIndicesForEs2020()
    {
        const string source =
            "getObj().x &&= f();\n" +
            "getObj().x ??= f();\n" +
            "getArr()[getIndex()] ||= f();\n" +
            "getObj().x ||= f();\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "var _a, _b, _c, _d, _e;\n" +
            "(_a = getObj()).x && (_a.x = f());\n" +
            "(_b = getObj()).x ?? (_b.x = f());\n" +
            "(_c = getArr())[_d = getIndex()] || (_c[_d] = f());\n" +
            "(_e = getObj()).x || (_e.x = f());\n",
            Emit(source, "es2020"));
    }

    [Fact]
    public void CachesComplexReceiversForNullishLowering()
    {
        const string source =
            "getObj().x &&= f();\n" +
            "getObj().x ??= f();\n" +
            "getArr()[getIndex()] ||= f();\n" +
            "getObj().x ||= f();\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "var _a;\n" +
            "var _b, _c, _d, _e, _f;\n" +
            "(_b = getObj()).x && (_b.x = f());\n" +
            "(_a = (_c = getObj()).x) !== null && _a !== void 0 ? _a : (_c.x = f());\n" +
            "(_d = getArr())[_e = getIndex()] || (_d[_e] = f());\n" +
            "(_f = getObj()).x || (_f.x = f());\n",
            Emit(source, "es2015"));
    }

    [Fact]
    public void PreservesEmptyMultilineConstructorBodyLines()
    {
        const string source =
            "const x = 1;\n" +
            "class C {\n" +
            "    p = x;\n" +
            "    constructor(x) {\n" +
            "    }\n" +
            "}\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "const x = 1;\n" +
            "class C {\n" +
            "    p = x;\n" +
            "    constructor(x) {\n" +
            "    }\n" +
            "}\n",
            Emit(source, "esnext", useDefineForClassFields: true));
    }

    [Fact]
    public void PlacesConciseArrowParameterPrologueAndTempsInArrowScope()
    {
        const string nested = """
            const get = () => ({ a: 7 });
            function outer() {
              const f = (b = get().a ||= 7) => b;
              return f();
            }
            """;

        var nestedJs = Emit(nested, "es2015");
        Assert.Contains(
            "const f = (b) => { var _a; if (b === void 0) { b = (_a = get()).a || (_a.a = 7); } return b; };",
            nestedJs);
        Assert.DoesNotContain("function outer() {\n    var _a;", nestedJs.Replace("\r\n", "\n", StringComparison.Ordinal));

        const string topLevel = "const run = (b = get().a ||= 7) => b;\n";
        var topLevelJs = Emit(topLevel, "es2015");
        Assert.Contains(
            "const run = (b) => { var _a; if (b === void 0) { b = (_a = get()).a || (_a.a = 7); } return b; };",
            topLevelJs);
        Assert.DoesNotContain("var _a;\nconst run", topLevelJs.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void LowersAllLogicalAssignmentOperatorsInsideObjectLiteralMethods()
    {
        const string source = """
            const get = () => ({ a: 0, b: 1, c: null as number | null });
            const obj = {
                or() { get().a ||= 8; },
                and() { get().b &&= 9; },
                nullish() { get().c ??= 10; }
            };
            """;

        Assert.Equal("""
            "use strict";
            const get = () => ({ a: 0, b: 1, c: null });
            const obj = {
                or() { var _a; (_a = get()).a || (_a.a = 8); },
                and() { var _a; (_a = get()).b && (_a.b = 9); },
                nullish() { var _a; var _b; (_a = (_b = get()).c) !== null && _a !== void 0 ? _a : (_b.c = 10); }
            };
            """ + "\n", Emit(source, "es2015"));
    }

    [Fact]
    public void PlansReportedConciseArrowDefaultInsideObjectLiteralMethod()
    {
        const string source = """
            const get = () => ({ a: 0 });
            const obj = { m() { const f = (b = get().a ||= 8) => b; return f(); } };
            """;

        Assert.Equal("""
            "use strict";
            const get = () => ({ a: 0 });
            const obj = {
                m() { const f = (b) => { var _a; if (b === void 0) { b = (_a = get()).a || (_a.a = 8); } return b; }; return f(); }
            };
            """ + "\n", Emit(source, "es2015"));
    }

    [Fact]
    public void LowersNonSimpleReceiverKindsInsideObjectLiteralMethods()
    {
        const string source = """
            const get = () => ({ a: 0, inner: { a: 0 }, b: 0 });
            const key = () => "a";
            const obj = {
                call() { get().a ||= 1; },
                nested() { get().inner.a ||= 2; },
                paren() { (get()).b ||= 3; },
                element() { get()[key()] ||= 4; }
            };
            """;

        Assert.Equal("""
            "use strict";
            const get = () => ({ a: 0, inner: { a: 0 }, b: 0 });
            const key = () => "a";
            const obj = {
                call() { var _a; (_a = get()).a || (_a.a = 1); },
                nested() { var _a; (_a = get().inner).a || (_a.a = 2); },
                paren() { var _a; (_a = (get())).b || (_a.b = 3); },
                element() { var _a, _b; (_a = get())[_b = key()] || (_a[_b] = 4); }
            };
            """ + "\n", Emit(source, "es2015"));
    }

    [Fact]
    public void LowersValidOptionalChainReceiverInsideObjectLiteralMethod()
    {
        const string source = """
            const get = () => ({ a: { b: 0 } });
            const obj = { m() { (get()?.a).b ||= 8; } };
            """;

        Assert.Equal("""
            "use strict";
            const get = () => ({ a: { b: 0 } });
            const obj = {
                m() { var _a; var _b; (_b = ((_a = get()) === null || _a === void 0 ? void 0 : _a.a)).b || (_b.b = 8); }
            };
            """ + "\n", Emit(source, "es2015"));
    }

    [Fact]
    public void LowersOptionalLogicalAssignmentTargetsWithoutOptionalMarkers()
    {
        const string source = """
            declare let target: any;
            declare function get(): any;
            function f() {
                target?.value ||= 1;
                get()?.value &&= 2;
                target?.[get()] ??= 3;
            }
            """;

        Assert.Equal("""
            "use strict";
            function f() {
                var _a;
                var _b, _c;
                target.value || (target.value = 1);
                (_b = get()).value && (_b.value = 2);
                (_a = target[_c = get()]) !== null && _a !== void 0 ? _a : (target[_c] = 3);
            }
            """ + "\n", Emit(source, "es2015"));
    }

    [Fact]
    public void HoistsObjectLiteralMethodDefaultsAndAccessorTempsPerMemberScope()
    {
        const string source = """
            const get = () => ({ a: 0, b: 1 });
            const obj = {
                m(value = get().a ||= 8) { return value; },
                get x() { return get().a ||= 7; },
                set x(value: number) { get().b &&= value; }
            };
            """;

        Assert.Equal("""
            "use strict";
            const get = () => ({ a: 0, b: 1 });
            const obj = {
                m(value) { var _a; if (value === void 0) { value = (_a = get()).a || (_a.a = 8); } return value; },
                get x() { var _a; return (_a = get()).a || (_a.a = 7); },
                set x(value) { var _a; (_a = get()).b && (_a.b = value); }
            };
            """ + "\n", Emit(source, "es2015"));
    }

    [Fact]
    public void KeepsSimpleVariableAndPropertyTargetsFreeOfCaptureTemps()
    {
        const string source = """
            let value = 0;
            const obj = {
                x: 0,
                m() { value ||= 1; this.x &&= 2; }
            };
            """;

        Assert.Equal("""
            "use strict";
            let value = 0;
            const obj = {
                x: 0,
                m() { value || (value = 1); this.x && (this.x = 2); }
            };
            """ + "\n", Emit(source, "es2015"));
    }

    [Fact]
    public void LowersComputedObjectLiteralMethodNameInEnclosingScope()
    {
        const string source = """
            const get = () => ({ k: "" });
            const obj = {
                [get().k ||= "m"]() { return 1; }
            };
            """;

        Assert.Equal("""
            "use strict";
            var _a;
            const get = () => ({ k: "" });
            const obj = {
                [(_a = get()).k || (_a.k = "m")]() { return 1; }
            };
            """ + "\n", Emit(source, "es2015"));
    }

    [Fact]
    public void ParenthesizesCommaExpressionLogicalAssignmentRightHandSides()
    {
        const string source = """
            let value: any;
            let rhs = 0;
            const get = (): any => ({ c: null });
            get().c ??= (++rhs, 102);
            value ||= (1, 2);
            """;

        Assert.Equal("""
            "use strict";
            var _a;
            var _b;
            let value;
            let rhs = 0;
            const get = () => ({ c: null });
            (_a = (_b = get()).c) !== null && _a !== void 0 ? _a : (_b.c = (++rhs, 102));
            value || (value = (1, 2));
            """ + "\n", Emit(source, "es2015"));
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
