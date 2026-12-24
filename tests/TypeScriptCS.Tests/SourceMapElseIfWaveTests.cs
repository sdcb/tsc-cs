using System.Text.Json;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SourceMapElseIfWaveTests
{
    [Fact]
    public void ElseIfPropertyAccessChainMatchesPinnedOracleMappings()
    {
        const string source = """
            declare const enums_1: { TransformationType: { CLASS_TO_CLASS: number } };

            export function probe(newValue: any, value: any): void {
                if (newValue) {
                    if (newValue instanceof Set) {
                        newValue.add(value);
                    } else {
                        newValue.push(value);
                    }
                } else if (this.transformationType === enums_1.TransformationType.CLASS_TO_CLASS) {
                    newValue.push(value);
                }
            }
            """;
        const string expectedMappings = ";;;AAEA,eAAsB,QAAa,EAAE,KAAU;IAC3C,IAAI,QAAQ,EAAE,CAAC;QACX,IAAI,QAAQ,YAAY,GAAG,EAAE,CAAC;YAC1B,QAAQ,CAAC,GAAG,CAAC,KAAK,CAAC,CAAC;QACxB,CAAC;aAAM,CAAC;YACJ,QAAQ,CAAC,IAAI,CAAC,KAAK,CAAC,CAAC;QACzB,CAAC;IACL,CAAC;SAAM,IAAI,IAAI,CAAC,kBAAkB,KAAK,OAAO,CAAC,kBAAkB,CAAC,cAAc,EAAE,CAAC;QAC/E,QAAQ,CAAC,IAAI,CAAC,KAAK,CAAC,CAAC;IACzB,CAAC;AACL,CAAC";

        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "probe.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var result = new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", "es2018")).EmitWithSourceMap(
            syntax,
            "probe.js",
            "probe.ts");

        Assert.Contains("    else if (this.transformationType === enums_1.TransformationType.CLASS_TO_CLASS) {", result.JavaScript);
        using var document = JsonDocument.Parse(result.SourceMap);
        Assert.Equal(expectedMappings, document.RootElement.GetProperty("mappings").GetString());
    }
}
