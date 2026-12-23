using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class NamespaceEmitterWave6Tests
{
    private const string TsxEmit3Source =
        "declare namespace JSX {\n" +
        "\tinterface Element { }\n" +
        "\tinterface IntrinsicElements { }\n" +
        "}\n" +
        "\n" +
        "namespace M {\n" +
        "\texport class Foo { constructor() { } }\n" +
        "\texport namespace S {\n" +
        "\t\texport class Bar { }\n" +
        "\n" +
        "\t\t// Emit Foo\n" +
        "\t\t// Foo, <Foo />;\n" +
        "\t}\n" +
        "}\n" +
        "\n" +
        "namespace M {\n" +
        "\t// Emit M.Foo\n" +
        "\tFoo, <Foo />;\n" +
        "\n" +
        "\texport namespace S {\n" +
        "\t\t// Emit M.Foo\n" +
        "\t\tFoo, <Foo />;\n" +
        "\n" +
        "\t\t// Emit S.Bar\n" +
        "\t\tBar, <Bar />;\n" +
        "\t}\n" +
        "\n" +
        "}\n" +
        "\n" +
        "namespace M {\n" +
        "\t// Emit M.S.Bar\n" +
        "\tS.Bar, <S.Bar />;\n" +
        "}\n" +
        "\n" +
        "namespace M {\n" +
        "\tvar M = 100;\n" +
        "\t// Emit M_1.Foo\n" +
        "\tFoo, <Foo />;\n" +
        "}\n";

    private const string TsxEmit3OracleJavaScript = """
        "use strict";
        var M;
        (function (M) {
            class Foo {
                constructor() { }
            }
            M.Foo = Foo;
            let S;
            (function (S) {
                class Bar {
                }
                S.Bar = Bar;
                // Emit Foo
                // Foo, <Foo />;
            })(S = M.S || (M.S = {}));
        })(M || (M = {}));
        (function (M) {
            // Emit M.Foo
            M.Foo, <M.Foo />;
            let S;
            (function (S) {
                // Emit M.Foo
                M.Foo, <M.Foo />;
                // Emit S.Bar
                S.Bar, <S.Bar />;
            })(S = M.S || (M.S = {}));
        })(M || (M = {}));
        (function (M) {
            // Emit M.S.Bar
            M.S.Bar, <M.S.Bar />;
        })(M || (M = {}));
        (function (M_1) {
            var M = 100;
            // Emit M_1.Foo
            M_1.Foo, <M_1.Foo />;
        })(M || (M = {}));
        //# sourceMappingURL=file.jsx.map
        """;

    private const string TsxEmit3OracleMap = """{"version":3,"file":"file.jsx","sourceRoot":"","sources":["file.tsx"],"names":[],"mappings":";AAKA,IAAU,CAAC,CAQV;AARD,WAAU,CAAC;IACV,MAAa,GAAG;QAAG,gBAAgB,CAAC;KAAE;IAAzB,EAAA,GAAG,MAAsB,CAAA;IACtC,IAAiB,CAAC,CAKjB;IALD,WAAiB,CAAC;QACjB,MAAa,GAAG;SAAI;QAAP,EAAA,GAAG,MAAI,CAAA;QAEpB,WAAW;QACX,gBAAgB;IACjB,CAAC,EALgB,CAAC,GAAD,EAAA,CAAC,KAAD,EAAA,CAAC,QAKjB;AACF,CAAC,EARS,CAAC,KAAD,CAAC,QAQV;AAED,WAAU,CAAC;IACV,aAAa;IACb,KAAG,EAAE,CAAC,KAAG,CAAC,AAAD,EAAG,CAAC;IAEb,IAAiB,CAAC,CAMjB;IAND,WAAiB,CAAC;QACjB,aAAa;QACb,KAAG,EAAE,CAAC,KAAG,CAAC,AAAD,EAAG,CAAC;QAEb,aAAa;QACb,KAAG,EAAE,CAAC,KAAG,CAAC,AAAD,EAAG,CAAC;IACd,CAAC,EANgB,CAAC,GAAD,EAAA,CAAC,KAAD,EAAA,CAAC,QAMjB;AAEF,CAAC,EAZS,CAAC,KAAD,CAAC,QAYV;AAED,WAAU,CAAC;IACV,eAAe;IACf,GAAC,CAAC,GAAG,EAAE,CAAC,GAAC,CAAC,GAAG,CAAC,AAAD,EAAG,CAAC;AAClB,CAAC,EAHS,CAAC,KAAD,CAAC,QAGV;AAED,WAAU,GAAC;IACV,IAAI,CAAC,GAAG,GAAG,CAAC;IACZ,eAAe;IACf,OAAG,EAAE,CAAC,OAAG,CAAC,AAAD,EAAG,CAAC;AACd,CAAC,EAJS,CAAC,KAAD,CAAC,QAIV"}""";

    [Fact]
    public void TsxPreserveNamespaceSourceMapMatchesPinnedOracleByteForByte()
    {
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(TsxEmit3Source, "file.tsx"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var result = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2015"))
            .EmitWithSourceMap(syntax, "file.jsx", "file.tsx");

        Assert.Equal(TsxEmit3OracleJavaScript, result.JavaScript);
        Assert.Equal(TsxEmit3OracleMap, result.SourceMap);
    }

    [Fact]
    public void MergedNamespacesShareVarDeclarationAndEmitPerBlockLet()
    {
        const string source =
            "namespace M {\n" +
            "    export const x = 1;\n" +
            "}\n" +
            "namespace M {\n" +
            "    export namespace S { export const y = 2; }\n" +
            "}\n";

        const string expected = """
            "use strict";
            var M;
            (function (M) {
                M.x = 1;
            })(M || (M = {}));
            (function (M) {
                let S;
                (function (S) {
                    S.y = 2;
                })(S = M.S || (M.S = {}));
            })(M || (M = {}));
            """;

        Assert.Equal(expected + "\n", Emit(source));
    }

    [Fact]
    public void CommonJsExportedNamespaceKeepsExportsAssignmentShape()
    {
        const string source =
            "export namespace M {\n" +
            "    export const x = 1;\n" +
            "}\n";

        const string expected = """
            "use strict";
            Object.defineProperty(exports, "__esModule", { value: true });
            exports.M = void 0;
            var M;
            (function (M) {
                M.x = 1;
            })(M || (exports.M = M = {}));
            """;

        Assert.Equal(expected + "\n", Emit(source, new JavaScriptEmitOptions("commonjs", "es2015")));
    }

    [Fact]
    public void ExportedNamespaceReferencesQualifyAcrossMergedBlocksAndVariables()
    {
        const string source =
            "namespace N {\n" +
            "    export class C {}\n" +
            "    export const v = 1;\n" +
            "    C; v;\n" +
            "}\n" +
            "namespace N {\n" +
            "    C; v;\n" +
            "}\n";

        const string expected = """
            "use strict";
            var N;
            (function (N) {
                class C {
                }
                N.C = C;
                N.v = 1;
                C;
                N.v;
            })(N || (N = {}));
            (function (N) {
                N.C;
                N.v;
            })(N || (N = {}));
            """;

        Assert.Equal(expected + "\n", Emit(source));
    }

    [Fact]
    public void NamespaceContainerRenamesWhenLocalVariableCollides()
    {
        const string source =
            "namespace M {\n" +
            "    export class Foo {}\n" +
            "}\n" +
            "namespace M {\n" +
            "    var M = 100;\n" +
            "    Foo;\n" +
            "}\n";

        const string expected = """
            "use strict";
            var M;
            (function (M) {
                class Foo {
                }
                M.Foo = Foo;
            })(M || (M = {}));
            (function (M_1) {
                var M = 100;
                M_1.Foo;
            })(M || (M = {}));
            """;

        Assert.Equal(expected + "\n", Emit(source));
    }

    [Fact]
    public void PreservedJsxTagsUseQualifiedNamespaceReferences()
    {
        const string source =
            "namespace M {\n" +
            "    export class Foo {}\n" +
            "}\n" +
            "namespace M {\n" +
            "    const el = <Foo />;\n" +
            "}\n";

        const string expected = """
            "use strict";
            var M;
            (function (M) {
                class Foo {
                }
                M.Foo = Foo;
            })(M || (M = {}));
            (function (M) {
                const el = <M.Foo />;
            })(M || (M = {}));
            """;

        Assert.Equal(expected + "\n", Emit(source));
    }

    [Fact]
    public void EmitsDottedNamespacePrefixAndExplicitNamespaceAsMergedBlocks()
    {
        const string source =
            "namespace M6.A {\n" +
            "    export enum Color { Red, Green, Blue }\n" +
            "}\n" +
            "namespace M6 {\n" +
            "    export namespace A { export enum Color { Yellow = 1 } }\n" +
            "    var t = A.Color.Yellow;\n" +
            "    t = A.Color.Red;\n" +
            "}\n";

        const string expected = """
            "use strict";
            var M6;
            (function (M6) {
                var A;
                (function (A) {
                    let Color;
                    (function (Color) {
                        Color[Color["Red"] = 0] = "Red";
                        Color[Color["Green"] = 1] = "Green";
                        Color[Color["Blue"] = 2] = "Blue";
                    })(Color = A.Color || (A.Color = {}));
                })(A = M6.A || (M6.A = {}));
            })(M6 || (M6 = {}));
            (function (M6) {
                let A;
                (function (A) {
                    let Color;
                    (function (Color) {
                        Color[Color["Yellow"] = 1] = "Yellow";
                    })(Color = A.Color || (A.Color = {}));
                })(A = M6.A || (M6.A = {}));
                var t = A.Color.Yellow;
                t = A.Color.Red;
            })(M6 || (M6 = {}));
            """;

        Assert.Equal(expected + "\n", Emit(source));
    }

    [Fact]
    public void QualifiesReferencesToExportedNamespaceVariables()
    {
        const string source = """
            namespace N {
              export const a = 1;
              export const b = a + 1;
              export const c = (() => b)();
            }
            """;

        var output = Emit(source);

        Assert.Contains("N.a = 1;", output);
        Assert.Contains("N.b = N.a + 1;", output);
        Assert.Contains("N.c = (() => N.b)();", output);
        Assert.DoesNotContain("const a = 1", output);
    }

    [Fact]
    public void EmitsModuleMarkerWhenExportedNamespaceIsTypeOnly()
    {
        const string source = "export namespace Types { export type Value = number; }\n";

        Assert.Equal("export {};\n", Emit(source));
    }

    private static string Emit(string source, JavaScriptEmitOptions? options = null)
    {
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "input.tsx"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return options is null
            ? new JavaScriptEmitter().Emit(syntax)
            : new JavaScriptEmitter(options).Emit(syntax);
    }
}
