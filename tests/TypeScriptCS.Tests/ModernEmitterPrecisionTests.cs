using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ModernEmitterPrecisionTests
{
    [Fact]
    public void PreservesCommentsInsideEmptyTryFinallyBlocks()
    {
        const string source = "try {\n // ...\n} finally {\n // N.B. No 'catch' block\n}\n";
        var result = EmitWithMap(source, "noCatchBlock", "noCatchBlock.ts");

        Assert.Equal(
            "\"use strict\";\n" +
            "try {\n" +
            "    // ...\n" +
            "}\n" +
            "finally {\n" +
            "    // N.B. No 'catch' block\n" +
            "}\n" +
            "//# sourceMappingURL=noCatchBlock.js.map",
            result.JavaScript);
        Assert.Equal(
            "{\"version\":3,\"file\":\"noCatchBlock.js\",\"sourceRoot\":\"\",\"sources\":[\"noCatchBlock.ts\"],\"names\":[],\"mappings\":\";AAAA,IAAI,CAAC;IACJ,MAAM;AACP,CAAC;QAAS,CAAC;IACV,wBAAwB;AACzB,CAAC\"}",
            result.SourceMap);
    }

    [Fact]
    public void EmitsComputedMethodsAndAccessorsInsideObjectLiterals()
    {
        const string source =
            "var v = {\n" +
            "    [\"hello\"]() {\n" +
            "        debugger;\n" +
            "\t},\n" +
            "\tget [\"goodbye\"]() {\n" +
            "\t\treturn 0;\n" +
            "\t}\n" +
            "}";
        var result = EmitWithMap(source, "computedPropertyNamesSourceMap2_ES6", "computedPropertyNamesSourceMap2_ES6.ts");

        Assert.Equal(
            "\"use strict\";\n" +
            "var v = {\n" +
            "    [\"hello\"]() {\n" +
            "        debugger;\n" +
            "    },\n" +
            "    get [\"goodbye\"]() {\n" +
            "        return 0;\n" +
            "    }\n" +
            "};\n" +
            "//# sourceMappingURL=computedPropertyNamesSourceMap2_ES6.js.map",
            result.JavaScript);
        Assert.Equal(
            "{\"version\":3,\"file\":\"computedPropertyNamesSourceMap2_ES6.js\",\"sourceRoot\":\"\",\"sources\":[\"computedPropertyNamesSourceMap2_ES6.ts\"],\"names\":[],\"mappings\":\";AAAA,IAAI,CAAC,GAAG;IACJ,CAAC,OAAO,CAAC;QACL,SAAS;IAChB,CAAC;IACD,IAAI,CAAC,SAAS,CAAC;QACd,OAAO,CAAC,CAAC;IACV,CAAC;CACD,CAAA\"}",
            result.SourceMap);
    }

    private static JavaScriptEmitResult EmitWithMap(string source, string fileName, string sourceFileNameInMap)
    {
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "input.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions("esnext", "es2015");
        return new JavaScriptEmitter(options).EmitWithSourceMap(syntax, fileName + ".js", sourceFileNameInMap);
    }
}
