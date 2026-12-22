using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class DeclarationEmitterHour2Tests
{
    [Fact]
    public void AddsModuleMarkerWhenNonExportedClosureIsEmitted()
    {
        const string source = "type T = { x: number };\nexport interface I { f: T }\n";

        Assert.Equal(
            "type T = {\n" +
            "    x: number;\n" +
            "};\n" +
            "export interface I {\n" +
            "    f: T;\n" +
            "}\n" +
            "export {};\n",
            Emit(source));
    }

    [Fact]
    public void OmitsUnusedNonExportedTypesAndUnusedImportBindings()
    {
        const string source =
            "import { Used, Unused } from \"./types\";\n" +
            "interface Hidden { value: number }\n" +
            "interface Included { hidden: Hidden }\n" +
            "interface UnusedType { nope: string }\n" +
            "export interface Public { used: Used; included: Included }\n";

        Assert.Equal(
            "import { Used } from \"./types\";\n" +
            "interface Hidden {\n" +
            "    value: number;\n" +
            "}\n" +
            "interface Included {\n" +
            "    hidden: Hidden;\n" +
            "}\n" +
            "export interface Public {\n" +
            "    used: Used;\n" +
            "    included: Included;\n" +
            "}\n" +
            "export {};\n",
            Emit(source));
    }

    [Fact]
    public void PreservesReexportFormsAndTypeOnlyExportDeclarations()
    {
        const string source =
            "export type { X } from \"./x\";\n" +
            "export * from \"./y\";\n" +
            "export * as NS from \"./z\";\n";

        Assert.Equal(
            "export type { X } from \"./x\";\n" +
            "export * from \"./y\";\n" +
            "export * as NS from \"./z\";\n",
            Emit(source));
    }

    [Fact]
    public void FiltersNamespaceMembersAndAddsInnerMarkerForHiddenDependencies()
    {
        const string source =
            "namespace N {\n" +
            " interface H { x: number }\n" +
            " export interface I { h: H }\n" +
            " var hidden = 1;\n" +
            " export var a = 2;\n" +
            "}\n";

        Assert.Equal(
            "declare namespace N {\n" +
            "    interface H {\n" +
            "        x: number;\n" +
            "    }\n" +
            "    export interface I {\n" +
            "        h: H;\n" +
            "    }\n" +
            "    export var a: number;\n" +
            "    export {};\n" +
            "}\n",
            Emit(source));
    }

    [Fact]
    public void StripsRedundantNamespaceModifiersAndExpandsParameterProperties()
    {
        const string source =
            "namespace N {\n" +
            " export var a = 1;\n" +
            " export class C { constructor(public x: number) {} }\n" +
            "}\n";

        Assert.Equal(
            "declare namespace N {\n" +
            "    var a: number;\n" +
            "    class C {\n" +
            "        x: number;\n" +
            "        constructor(x: number);\n" +
            "    }\n" +
            "}\n",
            Emit(source));
    }

    [Fact]
    public void InfersVariableAndFunctionDeclarationTypes()
    {
        const string source =
            "var simpleVar;\n" +
            "var withInitial = 1;\n" +
            "var withObject = { x: 1, label: \"a\" };\n" +
            "const literal = true;\n" +
            "function f() {}\n" +
            "function g(a, b) { return a; }\n";

        Assert.Equal(
            "declare var simpleVar: any;\n" +
            "declare var withInitial: number;\n" +
            "declare var withObject: {\n" +
            "    x: number;\n" +
            "    label: string;\n" +
            "};\n" +
            "declare const literal = true;\n" +
            "declare function f(): void;\n" +
            "declare function g(a: any, b: any): any;\n",
            Emit(source));
    }

    [Fact]
    public void RenamesShadowedTypeParametersAndInferBindersInInferredReturns()
    {
        const string source =
            "function f<T>(p: T) {\n" +
            "    let g: <T>(x: T) => typeof p = null as any;\n" +
            "    return g;\n" +
            "}\n" +
            "function g<T>(x: T) {\n" +
            "    let y: typeof x extends (infer T)[] ? T : typeof x = null as any;\n" +
            "    return y;\n" +
            "}\n";

        Assert.Equal(
            "declare function f<T>(p: T): <T_1>(x: T_1) => typeof p;\n" +
            "declare function g<T>(x: T): T extends (infer T_1)[] ? T_1 : T;\n",
            Emit(source));
    }

    private static string Emit(string text)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new DeclarationEmitter().Emit(file);
    }
}
