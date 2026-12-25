using System.Text.Json;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SourceMapRealProjectRegressionTests
{
    [Fact]
    public void ParameterPropertyWithoutHoistedInitializersMatchesPinnedOracle()
    {
        // Reduced from routing-controllers' ActionParameterHandler / MetadataBuilder constructors.
        const string source = """
            export class ActionParameterHandler<T> {
              constructor(private driver: T) {}
            }
            """;
        const string expectedMappings = ";;;AAAA;IACE,YAAoB,MAAS;sBAAT,MAAM;IAAM,CAAC;CAClC";

        Assert.Equal(expectedMappings, GetMappings(source, "commonjs", "es2018"));
    }

    [Fact]
    public void ParameterPropertyWithHoistedInitializersMatchesPinnedOracle()
    {
        // Reduced from routing-controllers' RoutingControllers class, which has an initialized
        // instance field and therefore hoists parameter-property assignments through class fields.
        const string source = """
            export class RoutingControllers<T> {
              private interceptors: number[] = [];
              constructor(private driver: T) {}
            }
            """;
        const string expectedMappings = ";;;AAAA;IAEE,YAAoB,MAAS;QAAT,WAAM,GAAN,MAAM,CAAG;QADrB,iBAAY,GAAa,EAAE,CAAC;IACJ,CAAC;CAClC";

        Assert.Equal(expectedMappings, GetMappings(source, "commonjs", "es2018"));
    }

    [Fact]
    public void NativeClassFieldsParameterPropertyMatchesPinnedOracle()
    {
        // With ES2022 native class fields, initialized fields stay in the class body and parameter
        // properties do not take the class-fields hoisting source-map shape.
        const string source = """
            export class Native {
              field = 1;
              constructor(private value: number) {}
            }
            """;
        const string expectedMappings = ";;;AAAA;IAEsB,KAAK;IADzB,KAAK,GAAG,CAAC,CAAC;IACV,YAAoB,KAAa;qBAAb,KAAK;IAAW,CAAC;CACtC";

        Assert.Equal(expectedMappings, GetMappings(source, "commonjs", "es2022"));
    }

    [Fact]
    public void MultilineExportedArrowFunctionMatchesPinnedOracle()
    {
        // Reduced from ts-essentials' functions/is-exact/index.ts.
        const string source = """
            import { Exact } from "../../exact";

            export const isExact =
              <Expected>() =>
              <Actual>(actual: Exact<Actual, Expected>): Expected => {
                return actual;
              };
            """;
        const string expectedMappings = ";;;AAEO,MAAM,OAAO,GAClB,GAAa,EAAE,CACf,CAAS,MAA+B,EAAY,EAAE;IACpD,OAAO,MAAM,CAAC;AAChB,CAAC,CAAC;AAJS,QAAA,OAAO,GAAP,OAAO,CAIhB";

        Assert.Equal(expectedMappings, GetMappings(source, "commonjs", "es2017"));
    }

    [Fact]
    public void MultilineExportedVariableDeclarationsMatchPinnedOracle()
    {
        const string source = """
            export const a = () => 1, b = () => {
              return 2;
            };
            """;
        const string expectedMappings = ";;;AAAO,MAAM,CAAC,GAAG,GAAG,EAAE,CAAC,CAEtB,CAAC;AAFW,QAAA,CAAC,GAAD,CAAC,CAEZ;AAFK,MAAmB,CAAC,GAAG,GAAG,EAAE;IACjC,OAAO,CAAC,CAAC;AACX,CAAC,CAAC;AAFwB,QAAA,CAAC,GAAD,CAAC,CAEzB";

        Assert.Equal(expectedMappings, GetMappings(source, "commonjs", "es2018"));
    }

    private static string GetMappings(string source, string moduleKind, string target)
    {
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "input.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var result = new JavaScriptEmitter(new JavaScriptEmitOptions(moduleKind, target)).EmitWithSourceMap(
            syntax,
            "input.js",
            "input.ts");
        using var document = JsonDocument.Parse(result.SourceMap);
        return document.RootElement.GetProperty("mappings").GetString() ?? string.Empty;
    }
}

