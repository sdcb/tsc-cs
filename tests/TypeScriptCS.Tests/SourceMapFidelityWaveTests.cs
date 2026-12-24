using System.Text.Json;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SourceMapFidelityWaveTests
{
    [Fact]
    public void DeferredOnlyMappingsEncode()
    {
        var direct = new SourceMapBuilder();
        var directSource = direct.AddSource("input.ts");
        direct.AddMapping(2, 4, directSource, 1, 2);

        var deferred = new SourceMapBuilder();
        var deferredSource = deferred.AddSource("input.ts");
        deferred.AddDeferredMapping(2, 4, deferredSource, 1, 2);

        Assert.Equal(";;IACE", deferred.EncodeMappings());
        Assert.Equal(direct.EncodeMappings(), deferred.EncodeMappings());
    }

    [Fact]
    public void CommonJsImportsMatchPinnedOracleMappings()
    {
        const string source = """
            import d, { foo as f, bar } from './dep';
            import * as ns from './dep';
            import { fn } from './dep';
            const o1 = { foo: f, shorthand: bar, ns };
            const o2 = { ...o1 };
            const v1 = o1 as { foo: number };
            const v2 = <{ foo: number }>o1;
            const v3 = (o1 as any)!;
            fn();
            ns.fn();
            console.log(d, o1, o2, v1, v2, v3);
            """;
        const string expectedMappings = """;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;AAAA,6CAAyC;AACzC,MAAY,EAAE,kCAAc;AAC5B,+BAA2B;AAC3B,MAAM,EAAE,GAAG,EAAE,GAAG,EAAE,SAAC,EAAE,SAAS,EAAE,SAAG,EAAE,EAAE,EAAE,CAAC;AAC1C,MAAM,EAAE,GAAG,EAAE,GAAG,EAAE,EAAE,CAAC;AACrB,MAAM,EAAE,GAAG,EAAqB,CAAC;AACjC,MAAM,EAAE,GAAoB,EAAE,CAAC;AAC/B,MAAM,EAAE,GAAI,EAAW,CAAC;AACxB,IAAA,QAAE,GAAE,CAAC;AACL,EAAE,CAAC,EAAE,EAAE,CAAC;AACR,OAAO,CAAC,GAAG,CAAC,aAAC,EAAE,EAAE,EAAE,EAAE,EAAE,EAAE,EAAE,EAAE,EAAE,EAAE,CAAC,CAAC""";

        Assert.Equal(expectedMappings, GetMappings(source));
    }

    [Fact]
    public void CommonJsExportsMatchPinnedOracleMappings()
    {
        const string source = """
            export const x = 1;
            export const y = { a: 2 };
            export let z: number;
            export const arrow = (v: number) => v + 1;
            export function fn() { return 1; }
            export class C {}
            export default x;
            """;
        const string expectedMappings = """;;;;AAAa,QAAA,CAAC,GAAG,CAAC,CAAC;AACN,QAAA,CAAC,GAAG,EAAE,CAAC,EAAE,CAAC,EAAE,CAAC;AAEnB,MAAM,KAAK,GAAG,CAAC,CAAS,EAAE,EAAE,CAAC,CAAC,GAAG,CAAC,CAAC;AAA7B,QAAA,KAAK,GAAL,KAAK,CAAwB;AAC1C,gBAAuB,OAAO,CAAC,CAAC,CAAC,CAAC;AAClC;CAAiB;;kBACF,QAAA,CAAC""";

        Assert.Equal(expectedMappings, GetMappings(source));
    }

    [Fact]
    public void CommonJsReexportsMatchPinnedOracleMappings()
    {
        const string source = """
            export { foo, bar as baz } from './dep';
            export * from './dep';
            export * as all from './dep';
            """;
        const string expectedMappings = """;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;AAAA,6BAAwC;AAA/B,0FAAA,GAAG,OAAA;AAAE,0FAAA,GAAG,OAAO;AACxB,wCAAsB;AACtB,QAAY,GAAG,kCAAc""";

        Assert.Equal(expectedMappings, GetMappings(source));
    }

    [Fact]
    public void CommonJsImportAliasReexportsMatchPinnedOracleMappings()
    {
        const string source = """
            import d, { foo as f } from './dep';
            export { d as dd, f as ff };
            """;
        const string expectedMappings = """;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;;AAAA,6CAAoC;QACtB,EAAE,GADT,aAAC;mFAAW,SAAC""";

        Assert.Equal(expectedMappings, GetMappings(source));
    }

    [Fact]
    public void EnumMappingsMatchPinnedOracle()
    {
        const string source = """
            export enum E {
              A,
              B = 3,
              C = B + 1,
              D = "str",
              E2 = 1 << 2
            }
            """;
        const string expectedMappings = """;;;AAAA,IAAY,CAMX;AAND,WAAY,CAAC;IACX,mBAAC,CAAA;IACD,mBAAK,CAAA;IACL,mBAAS,CAAA;IACT,cAAS,CAAA;IACT,qBAAW,CAAA;AACb,CAAC,EANW,CAAC,aAAD,CAAC,GAAD,CAAC,QAMZ""";

        Assert.Equal(expectedMappings, GetMappings(source));
    }

    [Fact]
    public void ExportReferencesAndImportEqualsMatchPinnedOracleMappings()
    {
        const string refsSource = """
            export const direct = 1;
            export function getDirect() { return direct; }
            const local = 2;
            export { local as alias };
            export function getLocal() { return local; }
            console.log(direct, local);
            """;
        const string refsMappings = """;;;;;AAAa,QAAA,MAAM,GAAG,CAAC,CAAC;AACxB,uBAA8B,OAAO,QAAA,MAAM,CAAC,CAAC,CAAC;AAC9C,MAAM,KAAK,GAAG,CAAC,CAAC;QACE,KAAK;AACvB,sBAA6B,OAAO,KAAK,CAAC,CAAC,CAAC;AAC5C,OAAO,CAAC,GAAG,CAAC,QAAA,MAAM,EAAE,KAAK,CAAC,CAAC""";
        const string importEqualsSource = """
            import dep = require('./dep');
            console.log(dep.foo);
            """;
        const string importEqualsMappings = """;;AAAA,MAAO,GAAG,oBAAoB;AAC9B,OAAO,CAAC,GAAG,CAAC,GAAG,CAAC,GAAG,CAAC,CAAC""";

        Assert.Equal(refsMappings, GetMappings(refsSource));
        Assert.Equal(importEqualsMappings, GetMappings(importEqualsSource));
    }

    [Fact]
    public void UnionArrayParametersAssertionsAndSpreadsMatchPinnedOracleMappings()
    {
        const string source = """
            import { defaultOptions } from './dep';

            export function apply<T extends Record<string, any>>(object: T | T[], options?: { strict?: boolean }): void {
              const merged = { ...defaultOptions, ...options };
              const result = { propertyName: object as unknown };
              console.log(merged, result);
            }
            """;
        const string expectedMappings = """;;;AAAA,+BAAuC;AAEvC,eAAqD,MAAe,EAAE,OAA8B;IAClG,MAAM,MAAM,GAAG,EAAE,GAAG,oBAAc,EAAE,GAAG,OAAO,EAAE,CAAC;IACjD,MAAM,MAAM,GAAG,EAAE,YAAY,EAAE,MAAiB,EAAE,CAAC;IACnD,OAAO,CAAC,GAAG,CAAC,MAAM,EAAE,MAAM,CAAC,CAAC;AAC9B,CAAC""";

        Assert.Equal(expectedMappings, GetMappings(source));
    }

    private static string GetMappings(string source)
    {
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "input.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var result = new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", "es2018")).EmitWithSourceMap(
            syntax,
            "input.js",
            "input.ts");
        using var document = JsonDocument.Parse(result.SourceMap);
        return document.RootElement.GetProperty("mappings").GetString() ?? string.Empty;
    }
}
