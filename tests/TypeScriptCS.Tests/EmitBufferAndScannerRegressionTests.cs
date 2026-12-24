using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class EmitBufferAndScannerRegressionTests
{
    [Fact]
    public void CodeWriterPreservesContentAcrossGrowthAndRepeatedReads()
    {
        var writer = new CodeWriter();
        writer.Indent();
        writer.Write("const value = '");
        writer.WriteUtf8(Encoding.UTF8.GetBytes("日本語😀"));
        writer.Write("';");

        Assert.Equal("    const value = '日本語😀';", writer.ToString());

        writer.WriteLine();
        writer.WriteRaw("raw line\n");
        writer.WriteUtf8("next"u8);
        var longAscii = new string('a', 600);
        writer.Write(longAscii);
        writer.WriteLine();
        writer.WriteUtf8(Encoding.UTF8.GetBytes(new string('é', 300)));
        writer.AppendBeforeTrailingNewLine(" tail");

        Assert.Equal(
            "    const value = '日本語😀';\nraw line\n    next" + longAscii + "\n    " + new string('é', 300) + " tail",
            writer.ToString());
        Assert.Equal(3, writer.CurrentLine);

        var appended = new CodeWriter();
        appended.Write("header");
        appended.WriteLine();
        appended.AppendBeforeTrailingNewLine(" // note");
        Assert.Equal("header // note\n", appended.ToString());
    }

    [Fact]
    public void CodeWriterUtf8FastPathTracksIndentAndLineBreaks()
    {
        var writer = new CodeWriter();
        writer.Indent();
        writer.WriteUtf8("const café = 1;\n"u8);
        writer.WriteUtf8("next\nrow"u8);

        Assert.Equal("    const café = 1;\n    next\nrow", writer.ToString());
        Assert.Equal(2, writer.CurrentLine);
        Assert.Equal(3, writer.NextWriteColumn);
        Assert.False(writer.IsAtStartOfLine);
    }

    [Fact]
    public void JavaScriptEmitterPreservesDeclarationInputSpacingWithoutComments()
    {
        var source =
            "export const value: number = { name: '日本語😀', count: 1, values: [1, 2, 3] };\n" +
            "export const first: number = 1, second = 2;\n";

        Assert.Equal(
            "export const value = { name: '日本語😀', count: 1, values: [1, 2, 3] };\n" +
            "export const first = 1, second = 2;\n",
            EmitJavaScript(source));
    }

    [Fact]
    public void JavaScriptEmitterRetainsEqualsCommentsAndPureAnnotations()
    {
        var source =
            "export const value: number /* before */ = /* after */ 1;\n" +
            "export const pure = /*#__PURE__*/ makeValue();\n" +
            "export const a = 1, b = /* between */ 2;\n";

        Assert.Equal(
            "export const value /* before */ = /* after */ 1;\n" +
            "export const pure = /*#__PURE__*/ makeValue();\n" +
            "export const a = 1, b = /* between */ 2;\n",
            EmitJavaScript(source));
    }

    [Fact]
    public void JavaScriptEmitterPrefilterDetectsKeywordsAfterTriggerHeavyIdentifiers()
    {
        var source =
            "const count = 1;\n" +
            "export class Box { value = count; }\n" +
            "export async function run(flag?: { v: number }) { return flag?.v ?? count; }\n" +
            "export function assign(target: { x?: number }) { target.x ??= 1; target.x ||= 2; target.x &&= 3; }\n" +
            "export namespace Outer { export const inner = 1; }\n" +
            "export async function resource(items: any[]) { for (await using item of items) { await item; } }\n";

        var output = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2015"))
            .Emit(Parse(source, "input.ts"));

        Assert.Contains("this.value = count;", output);
        Assert.Contains("__awaiter(this", output);
        Assert.Contains("flag === null || flag === void 0 ? void 0 : flag.v", output);
        Assert.Contains("target.x || (target.x = 2)", output);
        Assert.Contains("target.x && (target.x = 3)", output);
        Assert.Contains("Outer.inner = 1", output);
        Assert.Contains("__addDisposableResource(env_1, item_1, true)", output);
    }

    [Fact]
    public void EmitOptionsCopiesRecomputeCachedParsedValues()
    {
        var baseOptions = new JavaScriptEmitOptions("esnext", "es2022") { Jsx = "preserve" };

        var automatic = baseOptions with { Jsx = " React-Jsx " };
        var jsxOutput = new JavaScriptEmitter(automatic).Emit(Parse("export const view = <div />;\n", "view.tsx"));
        Assert.Contains("react/jsx-runtime", jsxOutput);

        var downlevel = baseOptions with { Target = "es2015" };
        var chainOutput = new JavaScriptEmitter(downlevel)
            .Emit(Parse("export const read = (value?: { x: number }) => value?.x;\n", "chain.ts"));
        Assert.Contains("=== null ||", chainOutput);
        Assert.DoesNotContain("?.", chainOutput);

        var commonJs = baseOptions with { ModuleKind = "commonjs" };
        var commonJsOutput = new JavaScriptEmitter(commonJs).Emit(Parse("export const value = 1;\n", "cjs.ts"));
        Assert.Contains("\"use strict\";", commonJsOutput);
        Assert.Contains("exports.value = 1;", commonJsOutput);
    }

    [Fact]
    public void DeclarationEmitterWithoutSourceMapMatchesMappedDeclarationText()
    {
        var file = Parse(
            "export interface Box { value: string; }\n" +
            "export const box: Box = { value: 'x' };\n",
            "input.ts");

        var plain = new DeclarationEmitter().Emit(file);
        var mapped = new DeclarationEmitter().EmitWithSourceMap(file, "input.d.ts", "input.ts");
        var markerIndex = mapped.Declaration.IndexOf("//# sourceMappingURL=", StringComparison.Ordinal);

        Assert.True(markerIndex >= 0);
        Assert.Equal(plain, mapped.Declaration[..markerIndex]);
        Assert.NotEmpty(mapped.SourceMap);
    }

    [Fact]
    public void PooledWriterAndPrefiltersKeepPerFileAllocationBudget()
    {
        var file = Parse(BuildTypicalSource(), "typical.ts");
        var options = new JavaScriptEmitOptions("esnext", "es2022");
        for (var index = 0; index < 8; index++)
        {
            _ = new JavaScriptEmitter(options).Emit(file);
            _ = new DeclarationEmitter().Emit(file);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 32; index++)
        {
            _ = new JavaScriptEmitter(options).Emit(file);
        }

        var javascriptBytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 32;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 32; index++)
        {
            _ = new DeclarationEmitter().Emit(file);
        }

        var declarationBytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 32;
        Assert.True(
            javascriptBytes <= 6_000,
            $"JavaScript emit allocated {javascriptBytes} bytes per file.");
        Assert.True(
            declarationBytes <= 10_000,
            $"Declaration emit allocated {declarationBytes} bytes per file.");
    }

    private static string EmitJavaScript(string source)
    {
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2022")).Emit(Parse(source, "input.ts"));
    }

    private static string BuildTypicalSource()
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

        return builder.ToString();
    }

    private static SourceFileSyntax Parse(string source, string fileName)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, fileName), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return file;
    }
}
