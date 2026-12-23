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

    private static string Emit(string text, string target, bool? useDefineForClassFields = null)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions("esnext", target) { UseDefineForClassFields = useDefineForClassFields };
        return new JavaScriptEmitter(options).Emit(file);
    }
}
