using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ExpressionCheckerWaveTests
{
    [Fact]
    public void ChecksTaggedTemplatesInstantiationRegexAndArrayHoles()
    {
        var tagged = TestCompiler.CompileDiagnosticsWithPositions(
            "declare function returnsString(parts: TemplateStringsArray): string;\n" +
            "const wrongReturn: number = returnsString`hello`;\n" +
            "declare function expectsNumber(parts: TemplateStringsArray, value: number): void;\n" +
            "expectsNumber`${\"oops\"}`;\n");
        Assert.Equal([(2, 7, 2322), (4, 17, 2345)], tagged.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Equal("Type 'string' is not assignable to type 'number'.", tagged[0].Message);
        Assert.Equal("Argument of type 'string' is not assignable to parameter of type 'number'.", tagged[1].Message);

        var comma = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare function tag(parts: TemplateStringsArray): void;\n" +
            "const value = (tag`hello`, 1);\n"));
        Assert.Equal((2, 16, 2695), (comma.Line, comma.Column, comma.Code));
        Assert.Equal("Left side of comma operator is unused and has no side effects.", comma.Message);

        var instantiation = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "declare function identity<T>(value: T): T;\n" +
            "const asNumber = identity<number>;\n" +
            "const wrong: string = asNumber(1);\n"));
        Assert.Equal((3, 7, 2322), (instantiation.Line, instantiation.Column, instantiation.Code));
        Assert.Equal("Type 'number' is not assignable to type 'string'.", instantiation.Message);

        var regex = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("const wrong: number = /abc/;\n"));
        Assert.Equal((1, 7, 2322), (regex.Line, regex.Column, regex.Code));
        Assert.Equal("Type 'RegExp' is not assignable to type 'number'.", regex.Message);

        var omitted = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("const wrong: number[] = [,];\n"));
        Assert.Equal((1, 7, 2322), (omitted.Line, omitted.Column, omitted.Code));
        Assert.Equal(
            "Type 'undefined[]' is not assignable to type 'number[]'.\n" +
            "  Type 'undefined' is not assignable to type 'number'.",
            omitted.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "declare function tag(parts: TemplateStringsArray, value: number): string;\n" +
            "const good: string = tag`${1}`;\n" +
            "declare function identity<T>(value: T): T;\n" +
            "const asNumber = identity<number>;\n" +
            "const goodNumber: number = asNumber(1);\n" +
            "const regex: RegExp = /abc/;\n" +
            "const hole: undefined[] = [,];\n"));
    }

    [Fact]
    public void ChecksMetaPropertyGrammarAndTypes()
    {
        var outside = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("new.target;\n"));
        Assert.Equal((1, 1, 17013), (outside.Line, outside.Column, outside.Code));
        Assert.Equal(
            "Meta-property 'new.target' is only allowed in the body of a function declaration, function expression, or constructor.",
            outside.Message);

        var newTarget = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "function construct() {\n" +
            "  const wrong: number = new.target;\n" +
            "}\n"));
        Assert.Equal((2, 9, 2322), (newTarget.Line, newTarget.Column, newTarget.Code));
        Assert.Equal("Type '() => void' is not assignable to type 'number'.", newTarget.Message);

        var importMetaCommonJs = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "export {};\nimport.meta;\n",
            module: "commonjs"));
        Assert.Equal((2, 1, 1343), (importMetaCommonJs.Line, importMetaCommonJs.Column, importMetaCommonJs.Code));
        Assert.Equal(
            "The 'import.meta' meta-property is only allowed when the '--module' option is 'es2020', 'es2022', 'esnext', 'system', 'node16', 'node18', 'node20', or 'nodenext'.",
            importMetaCommonJs.Message);

        var importMetaType = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "export {};\nconst wrong: number = import.meta;\n",
            module: "esnext"));
        Assert.Equal((2, 7, 2322), (importMetaType.Line, importMetaType.Column, importMetaType.Code));
        Assert.Equal("Type 'ImportMeta' is not assignable to type 'number'.", importMetaType.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "function construct() { return new.target; }\n",
            module: "esnext"));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "export {};\nimport.meta.url;\n",
            module: "esnext"));
    }

    [Fact]
    public void EmitsTrailingCommaForOmittedArrayHole()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("const good = [,];\n", "index.ts"),
            diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        Assert.Equal(
            "\"use strict\";\nconst good = [,];\n",
            new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2022")).Emit(file));
    }

    [Fact]
    public void ReportsUnknownOperandsAcrossAccessOperatorsCallsAndDelete()
    {
        const string source =
            "declare const value: unknown;\n" +
            "const property = value.property;\n" +
            "const element = value[0];\n" +
            "const sum = value + 1;\n" +
            "const negated = -value;\n" +
            "value();\n" +
            "new value();\n" +
            "delete value.prop;\n" +
            "delete value[0];\n";

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [(2, 18, 18046), (3, 17, 18046), (4, 13, 18046), (5, 18, 18046), (6, 1, 18046), (7, 5, 18046), (8, 8, 18046), (9, 8, 18046)],
            diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.All(diagnostics, static item =>
            Assert.Equal("'value' is of type 'unknown'.", item.Message));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "declare const value: unknown;\n" +
            "if (typeof value === \"object\" && value !== null) {\n" +
            "  void value;\n" +
            "}\n"));
    }

    [Fact]
    public void ReportsAwaitAndForAwaitOutsideAsyncAndModuleContexts()
    {
        var awaitDiagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "function read() {\n" +
            "  return await 1;\n" +
            "}\n"));
        Assert.Equal((2, 10, 1308), (awaitDiagnostic.Line, awaitDiagnostic.Column, awaitDiagnostic.Code));
        Assert.Equal(
            "'await' expressions are only allowed within async functions and at the top levels of modules.",
            awaitDiagnostic.Message);

        var forAwaitDiagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "function read() {\n" +
            "  for await (const value of []) { void value; }\n" +
            "}\n"));
        Assert.Equal((2, 7, 1103), (forAwaitDiagnostic.Line, forAwaitDiagnostic.Column, forAwaitDiagnostic.Code));
        Assert.Equal(
            "'for await' loops are only allowed within async functions and at the top levels of modules.",
            forAwaitDiagnostic.Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "async function read() {\n" +
            "  await 1;\n" +
            "  for await (const value of []) { void value; }\n" +
            "}\n"));
    }

    [Fact]
    public void ChecksExplicitGeneratorYieldTypes()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            "function* values(): Generator<number, void, unknown> {\n" +
            "  yield \"bad\";\n" +
            "  yield* [true];\n" +
            "}\n");
        Assert.Equal([(2, 9, 2322), (3, 10, 2322)], diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostics[0].Message);
        Assert.Equal("Type 'boolean' is not assignable to type 'number'.", diagnostics[1].Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "function* values(): Generator<number, void, unknown> {\n" +
            "  yield 1;\n" +
            "  yield* [2];\n" +
            "}\n"));
    }

    [Fact]
    public void ReportsThisWithoutContextAndInNamespaceBody()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            "function readThis() {\n" +
            "  return this;\n" +
            "}\n" +
            "namespace N {\n" +
            "  export const value = this;\n" +
            "}\n");
        Assert.Equal(
            [(2, 10, 2683), (5, 24, 2331), (5, 24, 2683)],
            diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Equal("'this' implicitly has type 'any' because it does not have a type annotation.", diagnostics[0].Message);
        Assert.Equal("'this' cannot be referenced in a module or namespace body.", diagnostics[1].Message);

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "class Box {\n" +
            "  value = 1;\n" +
            "  read() { return this.value; }\n" +
            "}\n"));

        var namespaceFunction = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            "namespace N {\n" +
            "  export function f() { return this; }\n" +
            "}\n"));
        Assert.Equal((2, 32, 2683), (namespaceFunction.Line, namespaceFunction.Column, namespaceFunction.Code));
    }
}
