using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class LitEmitResidualWaveTests
{
    [Fact]
    public void ResidualCommentsAndClassFormattingMatchOracleWithMappings()
    {
        const string source = """
            /** Type-only documentation. */
            export namespace Types {
              export type Value = number;
            }

            /** Module documentation. */
            export {};

            declare function take(value: unknown): void;
            take(129 /* keep trailing */
            );

            const choose = (flag: boolean) =>
              flag
                ? // keep true comment
                  1
                : // keep false comment
                  2;

            class Base {}
            class Derived
              // keep heritage comment
              extends Base {}
            """;

        var result = EmitWithSourceMap(source, "residual-comments");

        Assert.Equal(
            "take(129 /* keep trailing */);\n" +
            "const choose = (flag) => flag\n" +
            "    ? // keep true comment\n" +
            "        1\n" +
            "    : // keep false comment\n" +
            "        2;\n" +
            "class Base {\n" +
            "}\n" +
            "class Derived\n" +
            "// keep heritage comment\n" +
            " extends Base {\n" +
            "}\n" +
            "export {};\n" +
            "//# sourceMappingURL=residual-comments.js.map",
            result.JavaScript);
        Assert.Equal(
            "{\"version\":3,\"file\":\"residual-comments.js\",\"sourceRoot\":\"\",\"sources\":[\"residual-comments.ts\"],\"names\":[],\"mappings\":\"AASA,IAAI,CAAC,GAAG,CAAC,mBAAmB,CAC3B,CAAC;AAEF,MAAM,MAAM,GAAG,CAAC,IAAa,EAAE,EAAE,CAC/B,IAAI;IACF,CAAC,CAAC,oBAAoB;QACpB,CAAC;IACH,CAAC,CAAC,qBAAqB;QACrB,CAAC,CAAC;AAER,MAAM,IAAI;CAAG;AACb,MAAM,OAAO;AACX,wBAAwB;AACxB,SAAQ,IAAI;CAAG\"}",
            result.SourceMap);
    }

    [Fact]
    public void ComputedDecoratorAccessorUsesPropKeyAndInlineWeakMapMappings()
    {
        const string source = """
            declare var dec: any;
            declare const token: unique symbol;

            class C {
              @dec accessor [token] = 1;
            }
            """;

        var result = EmitWithSourceMap(source, "computed-accessor");

        Assert.Contains("var __propKey = (this && this.__propKey) || function (x) {", result.JavaScript);
        Assert.Contains(
            "let C = (() => {\n" +
            "    var _a, _C__a_accessor_storage;\n" +
            "    var _b;\n" +
            "    let _member_decorators;\n" +
            "    let _member_initializers = [];\n" +
            "    let _member_extraInitializers = [];\n" +
            "    return _a = class C {\n" +
            "            get [(_C__a_accessor_storage = new WeakMap(), _member_decorators = [dec], _b = __propKey(token))]() { return __classPrivateFieldGet(this, _C__a_accessor_storage, \"f\"); }\n" +
            "            set [_b](value) { __classPrivateFieldSet(this, _C__a_accessor_storage, value, \"f\"); }\n" +
            "            constructor() {\n" +
            "                _C__a_accessor_storage.set(this, __runInitializers(this, _member_initializers, 1));\n" +
            "                __runInitializers(this, _member_extraInitializers);\n" +
            "            }\n" +
            "        },\n" +
            "        (() => {\n" +
            "            const _metadata = typeof Symbol === \"function\" && Symbol.metadata ? Object.create(null) : void 0;\n" +
            "            __esDecorate(_a, null, _member_decorators, { kind: \"accessor\", name: _b, static: false, private: false, access: { has: obj => _b in obj, get: obj => obj[_b], set: (obj, value) => { obj[_b] = value; } }, metadata: _metadata }, _member_initializers, _member_extraInitializers);\n" +
            "            if (_metadata) Object.defineProperty(_a, Symbol.metadata, { enumerable: true, configurable: true, writable: true, value: _metadata });\n" +
            "        })(),\n" +
            "        _a;\n" +
            "})();",
            result.JavaScript);
        Assert.DoesNotContain("[defaultSymbol]", result.JavaScript);
        Assert.Equal(
            "{\"version\":3,\"file\":\"computed-accessor.js\",\"sourceRoot\":\"\",\"sources\":[\"computed-accessor.ts\"],\"names\":[],\"mappings\":\";;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;IAGM,CAAC;;;;;;sBAAD,CAAC;YACA,IAAS,gEAAb,GAAG,kBAAW,KAAK,GAAC,wEAAK;YAArB,IAAS,IAAO,6EAAK;;gBAAZ,+EAAU,CAAC,GAAC;;;;;;YAArB,mRAAqB\"}",
            result.SourceMap);
    }

    [Fact]
    public void SourceMapBoundariesMatchOracleForBindingsTemplatesAndAwait()
    {
        const string source = """
            declare const input: any;
            declare const iterable: AsyncIterable<number>;

            const { ['_$key']: bound, nested = 1 } = input;
            const rendered = `before ${bound} after`;
            const parts = input as string[];

            async function visit() {
              for await (const item of iterable) {
                void item;
              }
            }

            switch (input) {
              case Object:
              default:
                break;
            }

            class StaticFields {
              instance = 1;
              // keep static field comment
              static ['flag'] = true;
            }
            """;

        var result = EmitWithSourceMap(source, "map-boundaries");

        Assert.Equal(
            "\"use strict\";\n" +
            "const { ['_$key']: bound, nested = 1 } = input;\n" +
            "const rendered = `before ${bound} after`;\n" +
            "const parts = input;\n" +
            "async function visit() {\n" +
            "    for await (const item of iterable) {\n" +
            "        void item;\n" +
            "    }\n" +
            "}\n" +
            "switch (input) {\n" +
            "    case Object:\n" +
            "    default:\n" +
            "        break;\n" +
            "}\n" +
            "class StaticFields {\n" +
            "    constructor() {\n" +
            "        this.instance = 1;\n" +
            "    }\n" +
            "}\n" +
            "// keep static field comment\n" +
            "StaticFields['flag'] = true;\n" +
            "//# sourceMappingURL=map-boundaries.js.map",
            result.JavaScript);
        Assert.Equal(
            "{\"version\":3,\"file\":\"map-boundaries.js\",\"sourceRoot\":\"\",\"sources\":[\"map-boundaries.ts\"],\"names\":[],\"mappings\":\";AAGA,MAAM,EAAE,CAAC,OAAO,CAAC,EAAE,KAAK,EAAE,MAAM,GAAG,CAAC,EAAE,GAAG,KAAK,CAAC;AAC/C,MAAM,QAAQ,GAAG,UAAU,KAAK,QAAQ,CAAC;AACzC,MAAM,KAAK,GAAG,KAAiB,CAAC;AAEhC,KAAK,UAAU,KAAK;IAClB,IAAI,KAAK,EAAE,MAAM,IAAI,IAAI,QAAQ,EAAE,CAAC;QAClC,KAAK,IAAI,CAAC;IACZ,CAAC;AACH,CAAC;AAED,QAAQ,KAAK,EAAE,CAAC;IACd,KAAK,MAAM,CAAC;IACZ;QACE,MAAM;AACV,CAAC;AAED,MAAM,YAAY;IAAlB;QACE,aAAQ,GAAG,CAAC,CAAC;IAGf,CAAC;CAAA;AAFC,4BAA4B;AACrB,aAAC,MAAM,CAAC,GAAG,IAAI,AAAP,CAAQ\"}",
            result.SourceMap);
    }

    private static JavaScriptEmitResult EmitWithSourceMap(string source, string baseName)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, baseName + ".ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2021"))
            .EmitWithSourceMap(file, baseName + ".js", baseName + ".ts");
    }
}
