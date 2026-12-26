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

    private static string Emit(string text, string target, bool? useDefineForClassFields = null)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions("esnext", target) { UseDefineForClassFields = useDefineForClassFields };
        return new JavaScriptEmitter(options).Emit(file);
    }
}
