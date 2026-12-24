using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class DeclarationEmitterVariableAllocationWaveTests
{
    [Fact]
    public void EmitsSingleIdentifier()
    {
        Assert.Equal(
            "declare const single = 1;\n",
            Emit("const single = 1;\n"));
    }

    [Fact]
    public void EmitsMultipleIdentifiersInSourceOrder()
    {
        Assert.Equal(
            "declare let first: string, second: number, third: boolean;\n",
            Emit("let first: string, second = 2, third: boolean;\n"));
    }

    [Fact]
    public void FiltersDestructuringDeclaratorsWithoutBindingNames()
    {
        const string source =
            "var {}: Empty = source;\n" +
            "var []: Empty = source;\n" +
            "var [,]: Empty = source;\n" +
            "var { nested: {}, list: [] }: Empty = source;\n" +
            "var { nested: [, kept] }: Payload = source;\n";

        Assert.Equal(
            "declare var { nested: [, kept] }: Payload;\n",
            Emit(source));
    }

    [Fact]
    public void EmitsMixedDeclaratorsAndPreservesDeclarationMap()
    {
        const string source =
            "let {} = source, first = 1, [] = source, [, skipped, kept]: Payload = input, last: string, { empty: {} } = source;\n";

        var syntax = Parse(source, "input.ts");
        var result = new DeclarationEmitter().EmitWithSourceMap(syntax, "input.d.ts", "input.ts");

        Assert.Equal(
            "declare let first: number, [, skipped, kept]: Payload, last: string;\n" +
            "//# sourceMappingURL=input.d.ts.map",
            result.Declaration);
        Assert.Equal(
            "{\"version\":3,\"file\":\"input.d.ts\",\"sourceRoot\":\"\",\"sources\":[\"input.ts\"],\"names\":[],\"mappings\":\"AAAA,QAAA,IAAiB,KAAK,QAAI,EAAe,mBAAmB,OAAe,EAAE,IAAI,EAAE,MAA8B,CAAC\"}",
            result.SourceMap);
    }

    private static string Emit(string source)
    {
        return new DeclarationEmitter().Emit(Parse(source, "index.ts"));
    }

    private static SourceFileSyntax Parse(string source, string fileName)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, fileName), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return file;
    }
}
