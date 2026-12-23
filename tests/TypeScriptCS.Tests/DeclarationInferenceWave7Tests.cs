using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class DeclarationInferenceWave7Tests
{
    private const string LitSource =
        "class ClassMapDirective {}\n" +
        "\n" +
        "export type {ClassMapDirective};\n" +
        "\n" +
        "export const directive =\n" +
        "  <C>(class_: C) =>\n" +
        "  () => ({\n" +
        "    directive: class_,\n" +
        "  });\n" +
        "\n" +
        "export const classMap = directive(ClassMapDirective);\n";

    private const string LitDeclaration =
        "declare class ClassMapDirective {\n" +
        "}\n" +
        "export type { ClassMapDirective };\n" +
        "export declare const directive: <C>(class_: C) => () => {\n" +
        "    directive: C;\n" +
        "};\n" +
        "export declare const classMap: () => {\n" +
        "    directive: typeof ClassMapDirective;\n" +
        "};\n";

    private const string ButtonSource =
        "import {classMap} from './lit.js';\n" +
        "export const c = classMap();\n";

    private const string ButtonDeclaration =
        "export declare const c: {\n" +
        "    directive: typeof import(\"./lit.js\").ClassMapDirective;\n" +
        "};\n";

    [Fact]
    public void InfersGenericCallArgumentSubstitutionInSameFile()
    {
        var lit = Parse("lit.ts", LitSource);
        Assert.Equal(LitDeclaration, new DeclarationEmitter().Emit(lit));
    }

    [Fact]
    public void PrintsCrossFileClassReferenceAsInlineImportType()
    {
        var lit = Parse("lit.ts", LitSource);
        var button = Parse("button.ts", ButtonSource);
        SourceFileSyntax[] project = [lit, button];

        Assert.Equal(LitDeclaration, new DeclarationEmitter(projectSyntax: project).Emit(lit));
        Assert.Equal(ButtonDeclaration, new DeclarationEmitter(projectSyntax: project).Emit(button));
    }

    [Fact]
    public void ReusesLocalImportBindingForCrossFileClassReference()
    {
        var lit = Parse("lit.ts", LitSource);
        var button = Parse(
            "button.ts",
            "import {classMap, type ClassMapDirective} from './lit.js';\n" +
            "export const c = classMap();\n");

        Assert.Equal(
            "import { type ClassMapDirective } from './lit.js';\n" +
            "export declare const c: {\n" +
            "    directive: typeof ClassMapDirective;\n" +
            "};\n",
            new DeclarationEmitter(projectSyntax: [lit, button]).Emit(button));
    }

    [Fact]
    public void InfersArrayTypeArgumentSubstitution()
    {
        var syntax = Parse(
            "index.ts",
            "export const wrap = <T>(items: T[]) => () => ({ items });\n" +
            "export const nums = wrap([1, 2]);\n");

        Assert.Equal(
            "export declare const wrap: <T>(items: T[]) => () => {\n" +
            "    items: T[];\n" +
            "};\n" +
            "export declare const nums: () => {\n" +
            "    items: number[];\n" +
            "};\n",
            new DeclarationEmitter().Emit(syntax));
    }

    private static SourceFileSyntax Parse(string fileName, string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, fileName), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return file;
    }
}
