using System.Text.Json;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SourceMapResidualWaveTests
{
    [Fact]
    public void NativeClassFunctionAndMemberModifiersMatchPinnedOracle()
    {
        const string source = """
            export default async function run(value: number): Promise<void> {
                class Box {
                    value!: number;
                    count = 0;
                    static total = 0;
                    static create() {
                        return new Box();
                    }
                    async run(): Promise<void> {}
                    async #hidden(): Promise<void> {}
                    runHidden() {
                        return this.#hidden();
                    }
                }

                const box = new Box();
                await box.run();
                await box.runHidden();
                await (async () => value)();
                await (async (item: number) => item + 1)(value);
                void Box.create();
                void box.value;
                void box.count;
            }
            """;
        const string expectedMappings = "AAAA,MAAM,CAAC,OAAO,CAAC,KAAK,UAAU,GAAG,CAAC,KAAa;IAC3C,MAAM,GAAG;QACL,KAAK,CAAU;QACf,KAAK,GAAG,CAAC,CAAC;QACV,MAAM,CAAC,KAAK,GAAG,CAAC,CAAC;QACjB,MAAM,CAAC,MAAM;YACT,OAAO,IAAI,GAAG,EAAE,CAAC;QACrB,CAAC;QACD,KAAK,CAAC,GAAG,KAAmB,CAAC;QAC7B,KAAK,CAAC,OAAO,KAAmB,CAAC;QACjC,SAAS;YACL,OAAO,IAAI,CAAC,OAAO,EAAE,CAAC;QAC1B,CAAC;KACJ;IAED,MAAM,GAAG,GAAG,IAAI,GAAG,EAAE,CAAC;IACtB,MAAM,GAAG,CAAC,GAAG,EAAE,CAAC;IAChB,MAAM,GAAG,CAAC,SAAS,EAAE,CAAC;IACtB,MAAM,CAAC,KAAK,IAAI,EAAE,CAAC,KAAK,CAAC,EAAE,CAAC;IAC5B,MAAM,CAAC,KAAK,EAAE,IAAY,EAAE,EAAE,CAAC,IAAI,GAAG,CAAC,CAAC,CAAC,KAAK,CAAC,CAAC;IAChD,KAAK,GAAG,CAAC,MAAM,EAAE,CAAC;IAClB,KAAK,GAAG,CAAC,KAAK,CAAC;IACf,KAAK,GAAG,CAAC,KAAK,CAAC;AACnB,CAAC";

        Assert.Equal(expectedMappings, GetMappings(source));
    }

    [Fact]
    public void OptionalChainDelimiterMappingsMatchPinnedOracle()
    {
        const string source = """
            export function read(values: Array<{ run?: () => number } | undefined>, index: number): number | undefined {
                return values[index]?.run?.() ?? values?.[index]?.["run"]?.();
            }
            """;
        const string expectedMappings = "AAAA,MAAM,UAAU,IAAI,CAAC,MAAiD,EAAE,KAAa;IACjF,OAAO,MAAM,CAAC,KAAK,CAAC,EAAE,GAAG,EAAE,EAAE,IAAI,MAAM,EAAE,CAAC,KAAK,CAAC,EAAE,CAAC,KAAK,CAAC,EAAE,EAAE,CAAC;AAClE,CAAC";

        Assert.Equal(expectedMappings, GetMappings(source));
    }

    [Fact]
    public void ComputedPropertiesAndBindingElisionsMatchPinnedOracle()
    {
        const string source = """
            export function bind(source: Record<string, number>, key: string) {
                const { keep, ...rest } = source;
                const [, second] = [1, 2];
                const object = { [key]: second, [keep]: rest };
                return object;
            }
            """;
        const string expectedMappings = "AAAA,MAAM,UAAU,IAAI,CAAC,MAA8B,EAAE,GAAW;IAC5D,MAAM,EAAE,IAAI,EAAE,GAAG,IAAI,EAAE,GAAG,MAAM,CAAC;IACjC,MAAM,CAAC,EAAE,MAAM,CAAC,GAAG,CAAC,CAAC,EAAE,CAAC,CAAC,CAAC;IAC1B,MAAM,MAAM,GAAG,EAAE,CAAC,GAAG,CAAC,EAAE,MAAM,EAAE,CAAC,IAAI,CAAC,EAAE,IAAI,EAAE,CAAC;IAC/C,OAAO,MAAM,CAAC;AAClB,CAAC";

        Assert.Equal(expectedMappings, GetMappings(source));
    }

    [Fact]
    public void TypedCatchVariableAndEmptyBlocksMatchPinnedOracle()
    {
        const string source = """
            export function handle(value: number): number {
                try {
                    if (value < 0) {
                        return -1;
                    }
                } catch (error: unknown) {
                    return 0;
                }

                try {
                    return value;
                } catch {}

                return 0;
            }
            """;
        const string expectedMappings = "AAAA,MAAM,UAAU,MAAM,CAAC,KAAa;IAChC,IAAI,CAAC;QACD,IAAI,KAAK,GAAG,CAAC,EAAE,CAAC;YACZ,OAAO,CAAC,CAAC,CAAC;QACd,CAAC;IACL,CAAC;IAAC,OAAO,KAAc,EAAE,CAAC;QACtB,OAAO,CAAC,CAAC;IACb,CAAC;IAED,IAAI,CAAC;QACD,OAAO,KAAK,CAAC;IACjB,CAAC;IAAC,MAAM,CAAC,CAAA,CAAC;IAEV,OAAO,CAAC,CAAC;AACb,CAAC";

        Assert.Equal(expectedMappings, GetMappings(source));
    }

    [Fact]
    public void LoweredNullishArrowBodyMappingsMatchPinnedOracle()
    {
        const string source = """
            function make(show: boolean, context: { constraints?: Record<string, unknown> }) {
              const constraintsToString = () =>
                (show ? Object.values : Object.keys)(context.constraints ?? {}).join(`, `);
              return constraintsToString;
            }
            """;
        const string expectedMappings = ";AAAA,SAAS,IAAI,CAAC,IAAa,EAAE,OAAkD;IAC7E,MAAM,mBAAmB,GAAG,GAAG,EAAE,WAC/B,OAAA,CAAC,IAAI,CAAC,CAAC,CAAC,MAAM,CAAC,MAAM,CAAC,CAAC,CAAC,MAAM,CAAC,IAAI,CAAC,OAAC,OAAO,CAAC,WAAW,mCAAI,EAAE,CAAC,CAAC,IAAI,CAAC,IAAI,CAAC,CAAA,CAAA,CAAC,AAAD,CAAC;IAC7E,OAAO,mBAAmB,CAAC;AAC7B,CAAC";

        Assert.Equal(expectedMappings, GetMappings(source, target: "es2018"));
    }

    private static string GetMappings(string source, string target = "esnext")
    {
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "input.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var result = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", target)).EmitWithSourceMap(
            syntax,
            "input.js",
            "input.ts");
        using var document = JsonDocument.Parse(result.SourceMap);
        return document.RootElement.GetProperty("mappings").GetString() ?? string.Empty;
    }
}

