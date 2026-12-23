using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class DeclarationWave6Tests
{
    private const string DeclarationMapsBasicSource = "namespace m2 {\n" +
        "    export interface connectModule {\n" +
        "        (res, req, next): void;\n" +
        "    }\n" +
        "    export interface connectExport {\n" +
        "        use: (mod: connectModule) => connectExport;\n" +
        "        listen: (port: number) => void;\n" +
        "    }\n" +
        "\n" +
        "}\n" +
        "\n" +
        "var m2: {\n" +
        "    (): m2.connectExport;\n" +
        "    test1: m2.connectModule;\n" +
        "    test2(): m2.connectModule;\n" +
        "};\n" +
        "\n" +
        "export = m2;";

    private const string DeclarationMapsBasicExpectedDeclaration = "declare namespace m2 {\n" +
        "    interface connectModule {\n" +
        "        (res: any, req: any, next: any): void;\n" +
        "    }\n" +
        "    interface connectExport {\n" +
        "        use: (mod: connectModule) => connectExport;\n" +
        "        listen: (port: number) => void;\n" +
        "    }\n" +
        "}\n" +
        "declare var m2: {\n" +
        "    (): m2.connectExport;\n" +
        "    test1: m2.connectModule;\n" +
        "    test2(): m2.connectModule;\n" +
        "};\n" +
        "export = m2;\n" +
        "//# sourceMappingURL=declarationMaps.d.ts.map";

    private const string DeclarationMapsBasicExpectedMap = "{\"version\":3,\"file\":\"declarationMaps.d.ts\",\"sourceRoot\":\"\",\"sources\":[\"declarationMaps.ts\"],\"names\":[],\"mappings\":\"AAAA,kBAAU,EAAE,CAAC;IACT,UAAiB,aAAa;QAC1B,CAAC,GAAG,KAAA,EAAE,GAAG,KAAA,EAAE,IAAI,KAAA,GAAG,IAAI,CAAC;KAC1B;IACD,UAAiB,aAAa;QAC1B,GAAG,EAAE,CAAC,GAAG,EAAE,aAAa,KAAK,aAAa,CAAC;QAC3C,MAAM,EAAE,CAAC,IAAI,EAAE,MAAM,KAAK,IAAI,CAAC;KAClC;CAEJ;AAED,QAAA,IAAI,EAAE,EAAE;IACJ,IAAI,EAAE,CAAC,aAAa,CAAC;IACrB,KAAK,EAAE,EAAE,CAAC,aAAa,CAAC;IACxB,KAAK,IAAI,EAAE,CAAC,aAAa,CAAC;CAC7B,CAAC;SAEO,EAAE\"}";

    [Fact]
    public void DeclarationMapBasicMatchesPinnedOracle()
    {
        var syntax = Parse("declarationMaps.ts", DeclarationMapsBasicSource);
        var result = new DeclarationEmitter(strictNullChecks: false).EmitWithSourceMap(
            syntax,
            "declarationMaps.d.ts",
            "declarationMaps.ts");

        Assert.Equal(DeclarationMapsBasicExpectedDeclaration, result.Declaration);
        Assert.Equal(DeclarationMapsBasicExpectedMap, result.SourceMap);
        Assert.DoesNotContain("export {};", result.Declaration);
    }

    [Fact]
    public void DeclarationMapMultifileMatchesPinnedOracle()
    {
        const string aSource = "export class Foo {\n" +
            "    doThing(x: {a: number}) {\n" +
            "        return {b: x.a};\n" +
            "    }\n" +
            "    static make() {\n" +
            "        return new Foo();\n" +
            "    }\n" +
            "}";
        const string indexSource = "import {Foo} from \"./a\";\n" +
            "\n" +
            "const c = new Foo();\n" +
            "c.doThing({a: 42});\n" +
            "\n" +
            "export let x = c.doThing({a: 12});\n" +
            "export { c, Foo };\n";

        var aFile = Parse("a.ts", aSource);
        var indexFile = Parse("index.ts", indexSource);
        SourceFileSyntax[] project = [aFile, indexFile];

        var aResult = new DeclarationEmitter(strictNullChecks: false, projectSyntax: project)
            .EmitWithSourceMap(aFile, "a.d.ts", "a.ts");
        Assert.Equal(
            "export declare class Foo {\n" +
            "    doThing(x: {\n" +
            "        a: number;\n" +
            "    }): {\n" +
            "        b: number;\n" +
            "    };\n" +
            "    static make(): Foo;\n" +
            "}\n" +
            "//# sourceMappingURL=a.d.ts.map",
            aResult.Declaration);
        Assert.Equal(
            "{\"version\":3,\"file\":\"a.d.ts\",\"sourceRoot\":\"\",\"sources\":[\"a.ts\"],\"names\":[],\"mappings\":\"AAAA,qBAAa,GAAG;IACZ,OAAO,CAAC,CAAC,EAAE;QAAC,CAAC,EAAE,MAAM,CAAA;KAAC;QACV,CAAC;MACZ;IACD,MAAM,CAAC,IAAI,QAEV;CACJ\"}",
            aResult.SourceMap);

        var indexResult = new DeclarationEmitter(strictNullChecks: false, projectSyntax: project)
            .EmitWithSourceMap(indexFile, "index.d.ts", "index.ts");
        Assert.Equal(
            "import { Foo } from \"./a\";\n" +
            "declare const c: Foo;\n" +
            "export declare let x: {\n" +
            "    b: number;\n" +
            "};\n" +
            "export { c, Foo };\n" +
            "//# sourceMappingURL=index.d.ts.map",
            indexResult.Declaration);
        Assert.Equal(
            "{\"version\":3,\"file\":\"index.d.ts\",\"sourceRoot\":\"\",\"sources\":[\"index.ts\"],\"names\":[],\"mappings\":\"AAAA,OAAO,EAAC,GAAG,EAAC,MAAM,KAAK,CAAC;AAExB,QAAA,MAAM,CAAC,KAAY,CAAC;AAGpB,eAAO,IAAI,CAAC;;CAAqB,CAAC;AAClC,OAAO,EAAE,CAAC,EAAE,GAAG,EAAE,CAAC\"}",
            indexResult.SourceMap);
    }

    [Fact]
    public void DeclarationMapTargetsPrivateIdentifiersAndAccessorMatchPinnedOracle()
    {
        const string source = "declare var dec: any;\n" +
            "\n" +
            "@dec\n" +
            "@dec\n" +
            "class C {\n" +
            "    @dec\n" +
            "    @dec\n" +
            "    method() {}\n" +
            "\n" +
            "    @dec\n" +
            "    @dec\n" +
            "    get x() { return 1; }\n" +
            "\n" +
            "    @dec\n" +
            "    @dec\n" +
            "    set x(value: number) { }\n" +
            "\n" +
            "    @dec\n" +
            "    @dec\n" +
            "    y = 1;\n" +
            "\n" +
            "    @dec\n" +
            "    @dec\n" +
            "    accessor z = 1;\n" +
            "\n" +
            "    @dec\n" +
            "    @dec\n" +
            "    static #method() {}\n" +
            "\n" +
            "    @dec\n" +
            "    @dec\n" +
            "    static get #x() { return 1; }\n" +
            "\n" +
            "    @dec\n" +
            "    @dec\n" +
            "    static set #x(value: number) { }\n" +
            "\n" +
            "    @dec\n" +
            "    @dec\n" +
            "    static #y = 1;\n" +
            "\n" +
            "    @dec\n" +
            "    @dec\n" +
            "    static accessor #z = 1;\n" +
            "}\n";

        var syntax = Parse("esDecorators-classDeclaration-sourceMap.ts", source);
        var result = new DeclarationEmitter(strictNullChecks: false).EmitWithSourceMap(
            syntax,
            "esDecorators-classDeclaration-sourceMap.d.ts",
            "esDecorators-classDeclaration-sourceMap.ts");

        Assert.Equal(
            "declare var dec: any;\n" +
            "declare class C {\n" +
            "    #private;\n" +
            "    method(): void;\n" +
            "    get x(): number;\n" +
            "    set x(value: number);\n" +
            "    y: number;\n" +
            "    accessor z: number;\n" +
            "}\n" +
            "//# sourceMappingURL=esDecorators-classDeclaration-sourceMap.d.ts.map",
            result.Declaration);
        Assert.Equal(
            "{\"version\":3,\"file\":\"esDecorators-classDeclaration-sourceMap.d.ts\",\"sourceRoot\":\"\",\"sources\":[\"esDecorators-classDeclaration-sourceMap.ts\"],\"names\":[],\"mappings\":\"AAAA,OAAO,CAAC,IAAI,GAAG,EAAE,GAAG,CAAC;AAErB,cAEM,CAAC;;IAGH,MAAM,SAAK;IAEX,IAEI,CAAC,IAIQ,MAAM,CAJE;IAErB,IAEI,CAAC,CAAC,KAAK,EAAE,MAAM,EAAK;IAIxB,CAAC,SAAK;IAIN,QAAQ,CAAC,CAAC,SAAK;CAqBlB\"}",
            result.SourceMap);
    }

    [Fact]
    public void ModuleAugmentationGlobalDoesNotEmitScopeMarker()
    {
        var f1 = Parse("f1.ts", "export class A {x: number;}\n");
        var f2 = Parse(
            "f2.ts",
            "import {A} from \"./f1\";\n" +
            "\n" +
            "// change the shape of Array<T>\n" +
            "declare global {\n" +
            "    interface Array<T> {\n" +
            "        getA(): A;\n" +
            "    }\n" +
            "}\n" +
            "\n" +
            "let x = [1];\n" +
            "let y = x.getA().x;\n");

        var emitter = new DeclarationEmitter(strictNullChecks: false, projectSyntax: [f1, f2]);
        Assert.Equal(
            "import { A } from \"./f1\";\n" +
            "declare global {\n" +
            "    interface Array<T> {\n" +
            "        getA(): A;\n" +
            "    }\n" +
            "}\n",
            emitter.Emit(f2));
    }

    [Fact]
    public void PreservesExplicitDeclareOnInterfacesAndTypeAliases()
    {
        var syntax = Parse(
            "index.ts",
            "export declare interface I { field: string; }\n" +
            "export declare type T = string;\n");

        Assert.Equal(
            "export declare interface I {\n" +
            "    field: string;\n" +
            "}\n" +
            "export declare type T = string;\n",
            new DeclarationEmitter().Emit(syntax));
    }

    [Fact]
    public void OmitsUnreferencedAmbientDeclarationsInExternalModules()
    {
        var syntax = Parse(
            "index.ts",
            "export {};\n" +
            "declare const unused: number;\n");

        Assert.Equal("export {};\n", new DeclarationEmitter().Emit(syntax));
    }

    [Fact]
    public void ReexportSuppressesScopeMarkerForPrivateDependencies()
    {
        var q = Parse("q.ts", "export interface X { x: number }\n");
        var p = Parse(
            "p.ts",
            "type T = { x: number };\n" +
            "export interface I { f: T }\n" +
            "export { X } from \"./q\";\n");

        var result = new DeclarationEmitter(projectSyntax: [q, p]).Emit(p);
        Assert.Contains("export { X } from \"./q\";", result);
        Assert.DoesNotContain("export {};", result);
    }

    [Fact]
    public void InfersObjectTypePropertyAccessInReturnType()
    {
        var syntax = Parse(
            "index.ts",
            "export class C {\n" +
            "    m(x: { a: number }) {\n" +
            "        return { b: x.a };\n" +
            "    }\n" +
            "}\n");

        Assert.Equal(
            "export declare class C {\n" +
            "    m(x: {\n" +
            "        a: number;\n" +
            "    }): {\n" +
            "        b: number;\n" +
            "    };\n" +
            "}\n",
            new DeclarationEmitter().Emit(syntax));
    }

    [Fact]
    public void InfersClosureArrowReturnFromOuterParameter()
    {
        var syntax = Parse(
            "index.ts",
            "export const directive =\n" +
            "  <C>(class_: C) =>\n" +
            "  () => ({\n" +
            "    directive: class_,\n" +
            "  });\n");

        Assert.Equal(
            "export declare const directive: <C>(class_: C) => () => {\n" +
            "    directive: C;\n" +
            "};\n",
            new DeclarationEmitter().Emit(syntax));
    }

    [Fact]
    public void PreservesPreservedLibReferenceDirectivesInDeclarations()
    {
        var file1 = Parse(
            "file1.ts",
            "/// <reference lib=\"dom\" preserve=\"true\" />\n" +
            "export declare const elem: HTMLElement;\n");
        Assert.Equal(
            "/// <reference lib=\"dom\" preserve=\"true\" />\n" +
            "export declare const elem: HTMLElement;\n",
            new DeclarationEmitter().Emit(file1));

        var file2 = Parse(
            "file2.ts",
            "/// <reference lib=\"dom\" preserve=\"true\" />\n" +
            "export {}\n" +
            "declare const elem: HTMLElement;\n");
        Assert.Equal(
            "/// <reference lib=\"dom\" preserve=\"true\" />\n" +
            "export {};\n",
            new DeclarationEmitter().Emit(file2));

        var withoutPreserve = Parse(
            "plain.ts",
            "/// <reference lib=\"dom\" />\n" +
            "export interface I { field: string; }\n");
        Assert.Equal(
            "export interface I {\n" +
            "    field: string;\n" +
            "}\n",
            new DeclarationEmitter().Emit(withoutPreserve));
    }

    [Fact]
    public void InfersJsonModuleDefaultAndNamespaceTypes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", "json-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "package.json"),
                """
                {
                    "name": "pkg",
                    "version": "0.0.1",
                    "type": "module",
                    "default": "misedirection"
                }
                """);

            const string source = """
                import pkg from "./package.json";
                export const name = pkg.name;
                import * as ns from "./package.json";
                export const thing = ns;
                export const name2 = ns.default.name;
                """ + "\n";
            var indexTs = Parse(Path.Combine(directory, "index.ts"), source);
            var indexCts = Parse(Path.Combine(directory, "index.cts"), source);
            var indexMts = Parse(Path.Combine(directory, "index.mts"), source);
            SourceFileSyntax[] project = [indexTs, indexCts, indexMts];

            const string expectedEsm = """
                export declare const name: string;
                export declare const thing: {
                    default: {
                        name: string;
                        version: string;
                        type: string;
                        default: string;
                    };
                };
                export declare const name2: string;
                """ + "\n";
            const string expectedCommonJs = """
                export declare const name: string;
                export declare const thing: {
                    name: string;
                    version: string;
                    type: string;
                    default: {
                        name: string;
                        version: string;
                        type: string;
                        default: string;
                    };
                };
                export declare const name2: string;
                """ + "\n";

            var esmEmitter = new DeclarationEmitter(
                strictNullChecks: false,
                projectSyntax: project,
                moduleKind: "node16",
                resolveJsonModule: true);
            Assert.Equal(expectedEsm, esmEmitter.Emit(indexTs));

            var mtsEmitter = new DeclarationEmitter(
                strictNullChecks: false,
                projectSyntax: project,
                moduleKind: "node16",
                resolveJsonModule: true);
            Assert.Equal(expectedEsm, mtsEmitter.Emit(indexMts));

            var cjsEmitter = new DeclarationEmitter(
                strictNullChecks: false,
                projectSyntax: project,
                moduleKind: "node16",
                resolveJsonModule: true);
            Assert.Equal(expectedCommonJs, cjsEmitter.Emit(indexCts));

            var nonNodeEmitter = new DeclarationEmitter(
                strictNullChecks: false,
                projectSyntax: project,
                moduleKind: "esnext",
                resolveJsonModule: true);
            Assert.Equal(expectedCommonJs, nonNodeEmitter.Emit(indexTs));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static SourceFileSyntax Parse(string fileName, string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, fileName), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return file;
    }
}
