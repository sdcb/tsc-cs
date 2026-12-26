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

    [Fact]
    public void IgnoresCommentsWhenCollectingReservedIdentifiers()
    {
        const string source =
            "// button_1 should not force a suffix\n" +
            "import { x } from './button';\n" +
            "export const y = x;\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var emitted = new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", "es2020")).Emit(syntax);
        Assert.Contains("const button_1 = require(\"./button\");", emitted);
        Assert.DoesNotContain("button_2", emitted);
    }

    [Fact]
    public void KeepsDirectivePrologueBeforeAutomaticJsxRuntimeImport()
    {
        const string source =
            "\"use client\";\n" +
            "export const x = <div />;\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "file.tsx"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var emitted = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2015")
        {
            Jsx = "react-jsx",
        }).Emit(syntax);
        Assert.StartsWith(
            "\"use client\";\nimport { jsx as _jsx } from \"react/jsx-runtime\";\n",
            emitted);
    }

    [Fact]
    public void PreservesStandaloneBlockCommentsBeforeStatements()
    {
        const string source = "/** doc */\nconst x = 1;\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "\"use strict\";\n" +
            "/** doc */\n" +
            "const x = 1;\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax));
    }

    [Fact]
    public void NormalizesCrLfInsideLeadingBlockComments()
    {
        const string source = "/**\r\n * doc\r\n */\r\nconst x = 1;\r\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "\"use strict\";\n" +
            "/**\n" +
            " * doc\n" +
            " */\n" +
            "const x = 1;\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax));
    }

    [Fact]
    public void PreservesTrailingCommaInMultilineArrayLiteral()
    {
        const string source = "const xs = [\n  1,\n  2,\n];\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "\"use strict\";\n" +
            "const xs = [\n" +
            "    1,\n" +
            "    2,\n" +
            "];\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax));
    }

    [Fact]
    public void PreservesTrailingCommaAfterMultilineObjectLiteralMethod()
    {
        const string source = "const o = {\n  run() {\n    return 1;\n  },\n};\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "\"use strict\";\n" +
            "const o = {\n" +
            "    run() {\n" +
            "        return 1;\n" +
            "    },\n" +
            "};\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax));
    }

    [Fact]
    public void KeepsElseIfOnOneLine()
    {
        const string source = "if (a) { b(); }\nelse if (c) { d(); }\nelse { e(); }\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "\"use strict\";\n" +
            "if (a) {\n" +
            "    b();\n" +
            "}\n" +
            "else if (c) {\n" +
            "    d();\n" +
            "}\n" +
            "else {\n" +
            "    e();\n" +
            "}\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax));
    }

    [Fact]
    public void PreservesTrailingCommaInSingleLineObjectLiteral()
    {
        const string source = "const o = { a: 1, b: 2, };\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "\"use strict\";\nconst o = { a: 1, b: 2, };\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax));
    }

    [Fact]
    public void PreservesBindingPatternTrailingCommasAndTriviaComments()
    {
        static string EmitSource(string source)
        {
            var diagnostics = new DiagnosticBag();
            var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
            return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax);
        }

        Assert.Equal(
            "\"use strict\";\nconst [...a,] = [1];\n",
            EmitSource("const [...a,] = [1];\n"));
        Assert.Equal(
            "\"use strict\";\nconst [...a /*c*/,] = [];\n",
            EmitSource("const [...a /*c*/,] = [];\n"));
        Assert.Equal(
            "\"use strict\";\nconst [a /* tail */] = [1];\n",
            EmitSource("const [a /* tail */] = [1];\n"));
        Assert.Equal(
            "\"use strict\";\nconst { x: y, /* tail */ } = { x: 1 };\n",
            EmitSource("const { x: y, /* tail */ } = { x: 1 };\n"));
        Assert.Equal(
            "\"use strict\";\nconst { x: y /* mid */, } = { x: 1 };\n",
            EmitSource("const { x: y /* mid */, } = { x: 1 };\n"));
        Assert.Equal(
            "\"use strict\";\nconst { x: [...a,] } = { x: [1] };\n",
            EmitSource("const { x: [...a,] } = { x: [1] };\n"));
        Assert.Equal(
            "\"use strict\";\nconst [...b // c\n = []] = [];\n",
            EmitSource("const [...b // c\n = []] = [];\n"));
        Assert.Equal(
            "\"use strict\";\nconst { x: d // c\n = 1 } = {};\n",
            EmitSource("const { x: d // c\n = 1 } = {};\n"));
        Assert.Equal(
            "\"use strict\";\nconst [...a /*c*/ = []] = [];\n",
            EmitSource("const [...a /*c*/ = []] = [];\n"));
    }

    [Fact]
    public void PreservesTrailingCommaOnlyWhenLastNamedImportIsEmitted()
    {
        const string source = "import { util, type T } from './m';\nimport { a, b, } from './n';\nexport { util, type T, };\nexport { a, b };\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "import { util } from './m';\n" +
            "import { a, b, } from './n';\n" +
            "export { util };\n" +
            "export { a, b };\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax));
    }

    [Fact]
    public void EmitsAsyncModifierOnAsyncFunctionExpression()
    {
        const string source = "const f = async function (x: number) { return await Promise.resolve(x); };\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var output = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax);
        Assert.Contains("const f = async function (x) {", output);
    }

    [Fact]
    public void ScopesNullishAssignmentTemporariesToEnclosingFunction()
    {
        const string source = "function f(curr: any, el: string) {\n  curr.properties[el] ??= { errors: [] };\n  return curr;\n}\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var output = new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", "es2020")).Emit(syntax);
        Assert.Contains("function f(curr, el) {\n    var _a;\n", output);
        Assert.DoesNotContain("var _a;\nfunction f", output);
    }

    [Fact]
    public void PreservesPureAnnotationsOnExpressions()
    {
        const string source = "const x = /* @__PURE__ */ make();\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "\"use strict\";\nconst x = /* @__PURE__ */ make();\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax));
    }

    [Fact]
    public void ElidesParenthesesAroundChainedAssertionsBeforePropertyAccess()
    {
        const string source = "const x = (value as unknown as { value: number }).value;\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "\"use strict\";\nconst x = value.value;\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax));
    }

    [Fact]
    public void DropsDecorativeTripleSlashCommentsBeforeErasedDeclarations()
    {
        const string source = """
            export interface First { value: string; }
            ////////////////////////////
            //// decorative separator ////
            ////////////////////////////
            export interface Second { value: number; }
            export const x = 1;
            """;
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "export const x = 1;\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2020")).Emit(syntax));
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
