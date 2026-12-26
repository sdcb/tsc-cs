using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SourceMapConformanceTests
{
    [Fact]
    public void ComputedPropertyMapMatchesPinnedOracle()
    {
        const string source = "class C {\n    [\"hello\"]() {\n        debugger;\n\t}\n\tget [\"goodbye\"]() {\n\t\treturn 0;\n\t}\n}";
        const string expectedJavaScript = """
            "use strict";
            class C {
                ["hello"]() {
                    debugger;
                }
                get ["goodbye"]() {
                    return 0;
                }
            }
            //# sourceMappingURL=computedPropertyNamesSourceMap1_ES6.js.map
            """;
        const string expectedMap = """{"version":3,"file":"computedPropertyNamesSourceMap1_ES6.js","sourceRoot":"","sources":["computedPropertyNamesSourceMap1_ES6.ts"],"names":[],"mappings":";AAAA,MAAM,CAAC;IACH,CAAC,OAAO,CAAC;QACL,SAAS;IAChB,CAAC;IACD,IAAI,CAAC,SAAS,CAAC;QACd,OAAO,CAAC,CAAC;IACV,CAAC;CACD"}""";

        AssertJavaScriptMap(
            source,
            "es2015",
            "computedPropertyNamesSourceMap1_ES6",
            expectedJavaScript,
            expectedMap);
    }

    [Fact]
    public void RestParameterBindingPatternMapMatchesPinnedOracle()
    {
        const string source = "function a(...[a, b]) { }\n";
        const string expectedJavaScript = """
            "use strict";
            function a(...[a, b]) { }
            //# sourceMappingURL=restParameterWithBindingPattern2.js.map
            """;
        const string expectedMap = """{"version":3,"file":"restParameterWithBindingPattern2.js","sourceRoot":"","sources":["restParameterWithBindingPattern2.ts"],"names":[],"mappings":";AAAA,SAAS,CAAC,CAAC,GAAG,CAAC,CAAC,EAAE,CAAC,CAAC,IAAI,CAAC"}""";

        AssertJavaScriptMap(
            source,
            "es2015",
            "restParameterWithBindingPattern2",
            expectedJavaScript,
            expectedMap);
    }

    [Fact]
    public void NamespaceAndCommentMapMatchesPinnedOracle()
    {
        const string source = """
            namespace Q {
                function P() {
                    // Test this
                    var a = 1;
                }
            }
            """;
        const string expectedJavaScript = """
            "use strict";
            var Q;
            (function (Q) {
                function P() {
                    // Test this
                    var a = 1;
                }
            })(Q || (Q = {}));
            //# sourceMappingURL=sourceMapForFunctionInInternalModuleWithCommentPrecedingStatement01.js.map
            """;
        const string expectedMap = """{"version":3,"file":"sourceMapForFunctionInInternalModuleWithCommentPrecedingStatement01.js","sourceRoot":"","sources":["sourceMapForFunctionInInternalModuleWithCommentPrecedingStatement01.ts"],"names":[],"mappings":";AAAA,IAAU,CAAC,CAKV;AALD,WAAU,CAAC;IACP,SAAS,CAAC;QACN,YAAY;QACZ,IAAI,CAAC,GAAG,CAAC,CAAC;IACd,CAAC;AACL,CAAC,EALS,CAAC,KAAD,CAAC,QAKV"}""";

        AssertJavaScriptMap(
            source,
            "es2022",
            "sourceMapForFunctionInInternalModuleWithCommentPrecedingStatement01",
            expectedJavaScript,
            expectedMap);
    }

    [Fact]
    public void ConditionalAndArrowTokenMapsMatchPinnedOracle()
    {
        const string source = """
            var x = 1;
            var foo = x ? () => 0 : () => 0;
            """;
        const string expectedJavaScript = """
            "use strict";
            var x = 1;
            var foo = x ? () => 0 : () => 0;
            //# sourceMappingURL=ternaryExpressionSourceMap.js.map
            """;
        const string expectedMap = """{"version":3,"file":"ternaryExpressionSourceMap.js","sourceRoot":"","sources":["ternaryExpressionSourceMap.ts"],"names":[],"mappings":";AAAA,IAAI,CAAC,GAAG,CAAC,CAAC;AACV,IAAI,GAAG,GAAG,CAAC,CAAC,CAAC,CAAC,GAAG,EAAE,CAAC,CAAC,CAAC,CAAC,CAAC,GAAG,EAAE,CAAC,CAAC,CAAC"}""";

        AssertJavaScriptMap(
            source,
            "es2015",
            "ternaryExpressionSourceMap",
            expectedJavaScript,
            expectedMap);
    }

    [Fact]
    public void TransformedClassFieldMapMatchesPinnedOracle()
    {
        const string source = """
            class Greeter {
                public a = 10;
                public nameA = "Ten";
            }
            """;
        const string expectedJavaScript = """
            "use strict";
            class Greeter {
                constructor() {
                    this.a = 10;
                    this.nameA = "Ten";
                }
            }
            //# sourceMappingURL=sourceMapValidationClassWithDefaultConstructor.js.map
            """;
        const string expectedMap = """{"version":3,"file":"sourceMapValidationClassWithDefaultConstructor.js","sourceRoot":"","sources":["sourceMapValidationClassWithDefaultConstructor.ts"],"names":[],"mappings":";AAAA,MAAM,OAAO;IAAb;QACW,MAAC,GAAG,EAAE,CAAC;QACP,UAAK,GAAG,KAAK,CAAC;IACzB,CAAC;CAAA"}""";

        AssertJavaScriptMap(
            source,
            "es2015",
            "sourceMapValidationClassWithDefaultConstructor",
            expectedJavaScript,
            expectedMap);
    }

    [Fact]
    public void SwitchBraceAndClauseMapsMatchPinnedOracle()
    {
        const string source = """
            var x = 10;
            switch (x) {
                case 5:
                    x++;
                    break;
                case 10:
                    {
                        x--;
                        break;
                    }
                default:
                    x = x *10;
            }
            switch (x)
            {
                case 5:
                    x++;
                    break;
                case 10:
                    {
                        x--;
                        break;
                    }
                default:
                    {
                        x = x * 10;
                    }
            }
            """;
        const string expectedJavaScript = """
            "use strict";
            var x = 10;
            switch (x) {
                case 5:
                    x++;
                    break;
                case 10:
                    {
                        x--;
                        break;
                    }
                default:
                    x = x * 10;
            }
            switch (x) {
                case 5:
                    x++;
                    break;
                case 10:
                    {
                        x--;
                        break;
                    }
                default:
                    {
                        x = x * 10;
                    }
            }
            //# sourceMappingURL=sourceMapValidationSwitch.js.map
            """;
        const string expectedMap = """{"version":3,"file":"sourceMapValidationSwitch.js","sourceRoot":"","sources":["sourceMapValidationSwitch.ts"],"names":[],"mappings":";AAAA,IAAI,CAAC,GAAG,EAAE,CAAC;AACX,QAAQ,CAAC,EAAE,CAAC;IACR,KAAK,CAAC;QACF,CAAC,EAAE,CAAC;QACJ,MAAM;IACV,KAAK,EAAE;QACH,CAAC;YACG,CAAC,EAAE,CAAC;YACJ,MAAM;QACV,CAAC;IACL;QACI,CAAC,GAAG,CAAC,GAAE,EAAE,CAAC;AAClB,CAAC;AACD,QAAQ,CAAC,EACT,CAAC;IACG,KAAK,CAAC;QACF,CAAC,EAAE,CAAC;QACJ,MAAM;IACV,KAAK,EAAE;QACH,CAAC;YACG,CAAC,EAAE,CAAC;YACJ,MAAM;QACV,CAAC;IACL;QACI,CAAC;YACG,CAAC,GAAG,CAAC,GAAG,EAAE,CAAC;QACf,CAAC;AACT,CAAC"}""";

        AssertJavaScriptMap(
            source,
            "es2015",
            "sourceMapValidationSwitch",
            expectedJavaScript,
            expectedMap);
    }

    [Fact]
    public void PercentEncodedUrlsAndCompactUnicodeJsonMatchPinnedOracle()
    {
        Assert.Equal(
            "a%20b%5B%EE%80%A5%5D%E2%91%A0.js.map",
            SourceMapBuilder.EncodeUri("a b[\uE025]①.js.map"));

        var map = new SourceMapBuilder();
        var source = map.AddSource("①\\\uE025.ts", "quote \" slash \\ newline\n\uE025");
        map.AddMapping(0, 0, source, 0, 0);

        const string expected = "{\"version\":3,\"file\":\"①.js\",\"sourceRoot\":\"\",\"sources\":[\"①/\uE025.ts\"],\"names\":[],\"mappings\":\"AAAA\",\"sourcesContent\":[\"quote \\\" slash \\\\ newline\\n\uE025\"]}";
        Assert.Equal(expected, map.ToJson("①.js", includeSourcesContent: true));
    }

    [Fact]
    public void TrailingCommentAndInlineSourceMapMatchesPinnedOracle()
    {
        const string source = "var x = 1; // keep\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "input.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var result = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "esnext")).EmitWithSourceMap(
            syntax,
            "input.js",
            "input.ts",
            source,
            includeSourcesContent: true);

        const string expectedJavaScript = """
            "use strict";
            var x = 1; // keep
            //# sourceMappingURL=input.js.map
            """;
        const string expectedMap = """{"version":3,"file":"input.js","sourceRoot":"","sources":["input.ts"],"names":[],"mappings":";AAAA,IAAI,CAAC,GAAG,CAAC,CAAC,CAAC,OAAO","sourcesContent":["var x = 1; // keep\n"]}""";
        Assert.Equal(expectedJavaScript, result.JavaScript);
        Assert.Equal(expectedMap, result.SourceMap);
    }

    [Fact]
    public void DeclarationMapForGenericInterfacesMatchesPinnedOracle()
    {
        const string source = """
            export interface Parent<T> { value: T; }
            export interface Base<T extends string> extends Parent<T> {
                readonly x?: number;
                m<U>(v: U): U;
            }
            """;
        const string expectedDeclaration = """
            export interface Parent<T> {
                value: T;
            }
            export interface Base<T extends string> extends Parent<T> {
                readonly x?: number;
                m<U>(v: U): U;
            }
            //# sourceMappingURL=input.d.ts.map
            """;
        const string expectedMap = """{"version":3,"file":"input.d.ts","sourceRoot":"","sources":["input.ts"],"names":[],"mappings":"AAAA,MAAM,WAAW,MAAM,CAAC,CAAC;IAAI,KAAK,EAAE,CAAC,CAAC;CAAE;AACxC,MAAM,WAAW,IAAI,CAAC,CAAC,SAAS,MAAM,CAAE,SAAQ,MAAM,CAAC,CAAC,CAAC;IACrD,QAAQ,CAAC,CAAC,CAAC,EAAE,MAAM,CAAC;IACpB,CAAC,CAAC,CAAC,EAAE,CAAC,EAAE,CAAC,GAAG,CAAC,CAAC;CACjB"}""";

        AssertDeclarationMap(source, "input", expectedDeclaration, expectedMap);
    }

    [Fact]
    public void DeclarationMapForMappedAndOptionalMembersMatchesPinnedOracle()
    {
        const string source = """
            export type M1<T> = { readonly [K in keyof T]?: T[K] };
            export type Obj = {
                readonly a?: string;
                b: number;
                m?(x: string): void;
                readonly [k: string]: unknown;
            };
            """;
        const string expectedDeclaration = """
            export type M1<T> = {
                readonly [K in keyof T]?: T[K];
            };
            export type Obj = {
                readonly a?: string;
                b: number;
                m?(x: string): void;
                readonly [k: string]: unknown;
            };
            //# sourceMappingURL=input.d.ts.map
            """;
        const string expectedMap = """{"version":3,"file":"input.d.ts","sourceRoot":"","sources":["input.ts"],"names":[],"mappings":"AAAA,MAAM,MAAM,EAAE,CAAC,CAAC,IAAI;IAAE,QAAQ,EAAE,CAAC,IAAI,MAAM,CAAC,CAAC,CAAC,EAAE,CAAC,CAAC,CAAC,CAAC;CAAE,CAAC;AACvD,MAAM,MAAM,GAAG,GAAG;IACd,QAAQ,CAAC,CAAC,CAAC,EAAE,MAAM,CAAC;IACpB,CAAC,EAAE,MAAM,CAAC;IACV,CAAC,CAAC,CAAC,CAAC,EAAE,MAAM,GAAG,IAAI,CAAC;IACpB,QAAQ,EAAE,CAAC,EAAE,MAAM,GAAG,OAAO,CAAC;CACjC,CAAC"}""";

        AssertDeclarationMap(source, "input", expectedDeclaration, expectedMap);
    }

    [Fact]
    public void DeclarationMapForImportsAndReexportsMatchesPinnedOracle()
    {
        const string input = """
            import type { A } from "./dep";
            import Def from "./dep";
            import * as NS from "./dep";
            export const u: A = Def;
            export declare const n: typeof NS;
            """;
        const string dependency = """
            export interface A { x: number; }
            declare const a: A;
            export default a;
            """;
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "declaration": true,
                "declarationMap": true,
                "module": "esnext",
                "skipLibCheck": true,
                "target": "esnext"
              },
              "files": ["input.ts", "dep.ts"]
            }
            """,
            ("input.ts", input),
            ("dep.ts", dependency));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors);
        const string expectedDeclaration = """
            import type { A } from "./dep";
            import * as NS from "./dep";
            export declare const u: A;
            export declare const n: typeof NS;
            //# sourceMappingURL=input.d.ts.map
            """;
        // The previous fixture omitted `declare`, which pinned tsgo rejects with TS1155.
        // This map was captured from tsgo 7.1.0-dev for the valid ambient declaration.
        const string expectedMap = """{"version":3,"file":"input.d.ts","sourceRoot":"","sources":["input.ts"],"names":[],"mappings":"AAAA,OAAO,KAAK,EAAE,CAAC,EAAE,MAAM,OAAO,CAAC;AAE/B,OAAO,KAAK,EAAE,MAAM,OAAO,CAAC;AAC5B,eAAO,MAAM,CAAC,EAAE,CAAO,CAAC;AACxB,MAAM,CAAC,OAAO,CAAC,MAAM,CAAC,EAAE,OAAO,EAAE,CAAC"}""";
        Assert.Equal(expectedDeclaration, File.ReadAllText(Path.Combine(project.Directory, "input.d.ts")));
        Assert.Equal(expectedMap, File.ReadAllText(Path.Combine(project.Directory, "input.d.ts.map")));
    }

    [Fact]
    public void DeclarationMapForDefaultExportModifiersMatchesPinnedOracle()
    {
        const string source = "export default abstract class DefA { abstract m(): void; }\n";
        const string expectedDeclaration = """
            export default abstract class DefA {
                abstract m(): void;
            }
            //# sourceMappingURL=input.d.ts.map
            """;
        const string expectedMap = """{"version":3,"file":"input.d.ts","sourceRoot":"","sources":["input.ts"],"names":[],"mappings":"AAAA,MAAM,CAAC,OAAO,CAAC,QAAQ,OAAO,IAAI;IAAG,QAAQ,CAAC,CAAC,IAAI,IAAI,CAAC;CAAE"}""";

        AssertDeclarationMap(source, "input", expectedDeclaration, expectedMap);
    }

    private static void AssertJavaScriptMap(
        string source,
        string target,
        string baseName,
        string expectedJavaScript,
        string expectedMap)
    {
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, baseName + ".ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var result = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", target)).EmitWithSourceMap(
            syntax,
            baseName + ".js",
            baseName + ".ts");

        Assert.Equal(expectedJavaScript, result.JavaScript);
        Assert.Equal(expectedMap, result.SourceMap);
    }

    private static void AssertDeclarationMap(
        string source,
        string baseName,
        string expectedDeclaration,
        string expectedMap)
    {
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, baseName + ".ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var result = new DeclarationEmitter().EmitWithSourceMap(
            syntax,
            baseName + ".d.ts",
            baseName + ".ts");

        Assert.Equal(expectedDeclaration, result.Declaration);
        Assert.Equal(expectedMap, result.SourceMap);
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
