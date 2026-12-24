using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class EmitPathOptimizationTests
{
    [Fact]
    public void JavaScriptEmitterSkipsCommentAndEnumPlannerWorkForPlainExports()
    {
        var source =
            "export const value = { name: '日本語😀', count: 1, values: [1, 2, 3] };\n";

        var output = EmitJavaScript(source);

        Assert.Equal(source, output);
    }

    [Fact]
    public void JavaScriptEmitterPreservesCommentsWhenWholeFilePrefilterTriggers()
    {
        var source =
            "export const value = { a: /* after colon */ 1, b: 2 }; // trailing\n";

        var output = EmitJavaScript(source);

        Assert.Equal(
            "export const value = { a: /* after colon */ 1, b: 2 }; // trailing\n",
            output);
    }

    [Fact]
    public void JavaScriptEmitterPlansEnumWithoutTopLevelEnumDeclaration()
    {
        var source =
            "export namespace Outer {\n" +
            "    export enum Choice { First = 2, Second }\n" +
            "}\n";

        var output = EmitJavaScript(source);

        Assert.Equal(
            "export var Outer;\n" +
            "(function (Outer) {\n" +
            "    let Choice;\n" +
            "    (function (Choice) {\n" +
            "        Choice[Choice[\"First\"] = 2] = \"First\";\n" +
            "        Choice[Choice[\"Second\"] = 3] = \"Second\";\n" +
            "    })(Choice = Outer.Choice || (Outer.Choice = {}));\n" +
            "})(Outer || (Outer = {}));\n",
            output);
    }

    [Fact]
    public void DeclarationEmitterDirectPathPreservesExportsAndSideEffectImports()
    {
        var source =
            "import \"./setup\";\n" +
            "export interface Box { value: string }\n" +
            "export const box: Box = { value: \"x\" };\n" +
            "export type Id = string;\n";

        var output = EmitDeclaration(source);

        Assert.Equal(
            "import \"./setup\";\n" +
            "export interface Box {\n" +
            "    value: string;\n" +
            "}\n" +
            "export declare const box: Box;\n" +
            "export type Id = string;\n",
            output);
    }

    [Fact]
    public void DeclarationEmitterLazyLiteralTrackingStillResolvesLiteralConsts()
    {
        var source =
            "export const first = 1;\n" +
            "export const second = first;\n";

        var output = EmitDeclaration(source);

        Assert.Equal(
            "export declare const first = 1;\n" +
            "export declare const second = 1;\n",
            output);
    }

    [Fact]
    public void TypicalExportedModuleAllocationBudgetIncludesDirectPaths()
    {
        var builder = new StringBuilder();
        for (var index = 0; index < 24; index++)
        {
            builder.Append("export interface Item")
                .Append(index)
                .Append(" { name: string; count: number; values: readonly number[] }\n");
            builder.Append("export const value")
                .Append(index)
                .Append(": Item")
                .Append(index)
                .Append(" = { name: '日本語😀', count: ")
                .Append(index)
                .Append(", values: [1, 2, 3] };\n");
        }

        var file = Parse(builder.ToString(), "optimized.ts");
        var options = new JavaScriptEmitOptions("esnext", "es2022");
        for (var index = 0; index < 4; index++)
        {
            _ = new JavaScriptEmitter(options).Emit(file);
            _ = new DeclarationEmitter().Emit(file);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 32; index++)
        {
            _ = new JavaScriptEmitter(options).Emit(file);
        }

        var javascriptBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 32; index++)
        {
            _ = new DeclarationEmitter().Emit(file);
        }

        var declarationBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(
            javascriptBytes <= 32L * 16_000,
            $"JavaScript emit allocated {javascriptBytes / 32} bytes per file.");
        Assert.True(
            declarationBytes <= 32L * 20_000,
            $"Declaration emit allocated {declarationBytes / 32} bytes per file.");
    }

    private static string EmitJavaScript(string source)
    {
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2022")).Emit(Parse(source, "input.ts"));
    }

    private static string EmitDeclaration(string source)
    {
        return new DeclarationEmitter().Emit(Parse(source, "input.ts"));
    }

    private static SourceFileSyntax Parse(string source, string fileName)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, fileName), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return file;
    }
}
