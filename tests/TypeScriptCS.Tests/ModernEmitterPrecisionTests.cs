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

    [Fact]
    public void EmitsInstantiationExpressionBoundaryAndOptionalChain()
    {
        const string source = "a?.b<c>.d;\na?.b.d;\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        var diagnostic = Assert.Single(diagnostics.Diagnostics);
        Assert.Equal(1477, diagnostic.Code);
        Assert.Equal(4, diagnostic.Span.Start);

        Assert.Equal(
            "\"use strict\";\n" +
            "(a?.b).d;\n" +
            "a?.b.d;\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax));
        Assert.Equal(
            "\"use strict\";\n" +
            "(a === null || a === void 0 ? void 0 : a.b).d;\n" +
            "a === null || a === void 0 ? void 0 : a.b.d;\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2019")).Emit(syntax));
    }

    [Fact]
    public void LowersSimpleOptionalElementAndCallChainsOnEs2019()
    {
        const string source = "a?.[b];\na?.(b);\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "\"use strict\";\n" +
            "a === null || a === void 0 ? void 0 : a[b];\n" +
            "a === null || a === void 0 ? void 0 : a(b);\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2019")).Emit(syntax));
    }

    [Fact]
    public void EmitsLegacyDecoratorMetadataForCommonJsAndEsm()
    {
        const string source =
            "import { Observable } from './observable';\n" +
            "function whatever(a: any, b: any, c: any) {}\n" +
            "class Test {\n" +
            "    foo(\n" +
            "        @whatever arg1: string,\n" +
            "        @whatever arg2: number\n" +
            "    ): Observable<string> {\n" +
            "        return null!;\n" +
            "    }\n" +
            "}\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var commonJs = new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", "es2020")
        {
            ExperimentalDecorators = true,
            EmitDecoratorMetadata = true,
        }).Emit(syntax);
        Assert.Contains("const observable_1 = require(\"./observable\");", commonJs);
        Assert.Contains("foo(arg1, arg2) {\n        return null;\n    }", commonJs);
        Assert.Contains(
            "__param(0, whatever),\n    __param(1, whatever),\n" +
            "    __metadata(\"design:type\", Function),\n" +
            "    __metadata(\"design:paramtypes\", [String, Number]),\n" +
            "    __metadata(\"design:returntype\", observable_1.Observable)",
            commonJs);

        var esm = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")
        {
            ExperimentalDecorators = true,
            EmitDecoratorMetadata = true,
        }).Emit(syntax);
        Assert.Contains("import { Observable } from './observable';", esm);
        Assert.Contains("__metadata(\"design:returntype\", Observable)", esm);
    }

    [Fact]
    public void AppliesSourceRootAndMapRootToJavaScriptMaps()
    {
        const string source = "var a = 10;";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var sourceRootResult = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2015")
        {
            SourceRoot = "local",
        }).EmitWithSourceMap(syntax, "options.js", "options.ts", source, includeSourcesContent: true);
        Assert.Contains("\"sourceRoot\":\"local/\"", sourceRootResult.SourceMap);

        var mapRootResult = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2015")
        {
            MapRoot = "local",
        }).EmitWithSourceMap(syntax, "options.js", "options.ts", source, includeSourcesContent: true);
        Assert.EndsWith("//# sourceMappingURL=local/options.js.map", mapRootResult.JavaScript);
        Assert.Contains("\"sourceRoot\":\"\"", mapRootResult.SourceMap);
        Assert.Contains("\"sources\":[\"../options.ts\"]", mapRootResult.SourceMap);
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
