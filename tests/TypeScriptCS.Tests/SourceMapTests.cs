using System.Text;
using System.Text.Json;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SourceMapTests
{
    [Theory]
    [InlineData(0, "A")]
    [InlineData(1, "C")]
    [InlineData(-1, "D")]
    [InlineData(15, "e")]
    [InlineData(16, "gB")]
    [InlineData(-16, "hB")]
    [InlineData(123, "2H")]
    public void EncodesAndDecodesBase64Vlq(int value, string expected)
    {
        var builder = new StringBuilder();
        Base64Vlq.Append(builder, value);

        Assert.Equal(expected, builder.ToString());
        Assert.Equal([value], Base64Vlq.Decode(builder.ToString()));
    }

    [Fact]
    public void EncodesStatefulV3MappingsAndSourceMapJson()
    {
        var map = new SourceMapBuilder();
        var source = map.AddSource("src\\index.ts", "export const value = 1;");
        map.AddMapping(0, 0, source, 0, 0);
        map.AddMapping(1, 4, source, 0, 13, "value");
        map.AddMapping(1, 12, source, 0, 20);

        Assert.Equal("AAAA;IAAaA,QAAO", map.EncodeMappings());
        using var document = JsonDocument.Parse(map.ToJson("index.js", includeSourcesContent: true));
        Assert.Equal(3, document.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("index.js", document.RootElement.GetProperty("file").GetString());
        Assert.Equal("src/index.ts", document.RootElement.GetProperty("sources")[0].GetString());
        Assert.Equal("value", document.RootElement.GetProperty("names")[0].GetString());
        Assert.Equal("export const value = 1;", document.RootElement.GetProperty("sourcesContent")[0].GetString());
    }

    [Fact]
    public void KeepsEmptyGeneratedLinesAndIsIdempotent()
    {
        var map = new SourceMapBuilder();
        var source = map.AddSource("a.ts");
        map.AddMapping(0, 2, source, 0, 1);
        map.AddMapping(2, 0, source, 1, 0);

        Assert.Equal("EAAC;;AACD", map.EncodeMappings());
        Assert.Equal(map.ToJson("a.js"), map.ToJson("a.js"));
    }

    [Fact]
    public void EmitsValidV3MapForGeneratedJavaScript()
    {
        const string text = "export const answer: number = 42;\nexport function twice(x: number): number {\n    return x * 2;\n}\n";
        var diagnostics = new DiagnosticBag();
        var source = SourceText.FromString(text, "src/index.ts");
        var syntax = Parser.ParseSourceFile(source, diagnostics);

        var result = new JavaScriptEmitter().EmitWithSourceMap(
            syntax,
            "out/index.js",
            "../src/index.ts",
            text,
            includeSourcesContent: true);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.EndsWith("//# sourceMappingURL=index.js.map", result.JavaScript);
        Assert.DoesNotContain("//# sourceMappingURL=index.js.map\n", result.JavaScript);
        Assert.Equal("index.js.map", result.SourceMapFileName);
        using var document = JsonDocument.Parse(result.SourceMap);
        var root = document.RootElement;
        Assert.Equal("out/index.js", root.GetProperty("file").GetString());
        Assert.Equal("../src/index.ts", root.GetProperty("sources")[0].GetString());
        Assert.Equal(text, root.GetProperty("sourcesContent")[0].GetString());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("mappings").GetString()));
    }
}
