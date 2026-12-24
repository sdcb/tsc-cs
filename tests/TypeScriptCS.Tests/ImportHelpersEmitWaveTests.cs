using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ImportHelpersEmitWaveTests
{
    [Fact]
    public void DefaultFalseKeepsInlineHelpersAndDoesNotImportTslib()
    {
        var source = Lines(
            "import value from \"./value\";",
            "export const result = value;");

        var output = Emit(source, new JavaScriptEmitOptions("commonjs", "es2015"));

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "var __importDefault = (this && this.__importDefault) || function (mod) {",
                "    return (mod && mod.__esModule) ? mod : { \"default\": mod };",
                "};",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.result = void 0;",
                "const value_1 = __importDefault(require(\"./value\"));",
                "exports.result = value_1.default;"),
            output);
        Assert.DoesNotContain("tslib", output);
    }

    [Fact]
    public void ImportHelpersTrueCommonJsUsesTslibRequire()
    {
        var source = Lines(
            "import value from \"./value\";",
            "export const result = value;");

        var output = Emit(
            source,
            new JavaScriptEmitOptions("commonjs", "es2015") { ImportHelpers = true });

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.result = void 0;",
                "const tslib_1 = require(\"tslib\");",
                "const value_1 = tslib_1.__importDefault(require(\"./value\"));",
                "exports.result = value_1.default;"),
            output);
        Assert.DoesNotContain("var __importDefault", output);
    }

    [Fact]
    public void ImportHelpersTrueCommonJsUsesMultipleHelpersWithoutDefinitions()
    {
        var source = Lines(
            "import value from \"./value\";",
            "export * from \"./star\";",
            "export async function load() { return value; }");

        var output = Emit(
            source,
            new JavaScriptEmitOptions("commonjs", "es2015") { ImportHelpers = true });

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.load = load;",
                "const tslib_1 = require(\"tslib\");",
                "const value_1 = tslib_1.__importDefault(require(\"./value\"));",
                "tslib_1.__exportStar(require(\"./star\"), exports);",
                "function load() {",
                "    return tslib_1.__awaiter(this, void 0, void 0, function* () { return value_1.default; });",
                "}"),
            output);
        Assert.DoesNotContain("var __", output);
    }

    [Fact]
    public void ImportHelpersTrueOmitsTslibWhenNoHelpersAreRequested()
    {
        var source = Lines("export const value = 1;");
        var commonJs = Emit(
            source,
            new JavaScriptEmitOptions("commonjs", "es2015") { ImportHelpers = true });
        var esm = Emit(
            source,
            new JavaScriptEmitOptions("esnext", "es2015") { ImportHelpers = true });

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.value = void 0;",
                "exports.value = 1;"),
            commonJs);
        Assert.DoesNotContain("tslib", commonJs);
        Assert.Equal(Lines("export const value = 1;"), esm);
    }

    [Fact]
    public void ImportHelpersTrueCommonJsAvoidsTslibTempNameConflicts()
    {
        var identifierConflict = Emit(
            Lines(
                "import value from \"./value\";",
                "const tslib_1 = 1;",
                "export { value, tslib_1 };"),
            new JavaScriptEmitOptions("commonjs", "es2015") { ImportHelpers = true });
        var literalConflict = Emit(
            Lines(
                "import value from \"./value\";",
                "const marker = \"tslib_1\";",
                "export { value, marker };"),
            new JavaScriptEmitOptions("commonjs", "es2015") { ImportHelpers = true });

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.tslib_1 = exports.value = void 0;",
                "const tslib_2 = require(\"tslib\");",
                "const value_1 = tslib_2.__importDefault(require(\"./value\"));",
                "exports.value = value_1.default;",
                "const tslib_1 = 1;",
                "exports.tslib_1 = tslib_1;"),
            identifierConflict);
        Assert.Contains("const tslib_2 = require(\"tslib\");", literalConflict);
        Assert.Contains("tslib_2.__importDefault", literalConflict);
    }

    [Fact]
    public void ImportHelpersTrueCommonJsAllocatesTslibTempBeforeUserImportTemps()
    {
        var source = Lines(
            "import { __importDefault } from \"tslib\";",
            "import d from \"./value\";",
            "export { d, __importDefault };");

        var output = Emit(
            source,
            new JavaScriptEmitOptions("commonjs", "es2015") { ImportHelpers = true });

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.__importDefault = exports.d = void 0;",
                "const tslib_1 = require(\"tslib\");",
                "const tslib_2 = require(\"tslib\");",
                "Object.defineProperty(exports, \"__importDefault\", { enumerable: true, get: function () { return tslib_2.__importDefault; } });",
                "const value_1 = tslib_1.__importDefault(require(\"./value\"));",
                "exports.d = value_1.default;"),
            output);
    }

    [Fact]
    public void ImportHelpersTrueEsModuleUsesSortedNamedImports()
    {
        var source = Lines(
            "import dep from \"./dep\";",
            "function decorate(...args: any[]): any { return undefined; }",
            "@decorate",
            "export class Service {",
            "    constructor(@decorate count: number) {}",
            "}",
            "export async function load() {",
            "    return dep;",
            "}");

        var output = Emit(
            source,
            new JavaScriptEmitOptions("esnext", "es2015")
            {
                ExperimentalDecorators = true,
                EmitDecoratorMetadata = true,
                ImportHelpers = true,
            });

        Assert.Equal(
            Lines(
                "import { __awaiter, __decorate, __metadata, __param } from \"tslib\";",
                "import dep from \"./dep\";",
                "function decorate(...args) { return undefined; }",
                "let Service = class Service {",
                "    constructor(count) { }",
                "};",
                "Service = __decorate([",
                "    decorate,",
                "    __param(0, decorate),",
                "    __metadata(\"design:paramtypes\", [Number])",
                "], Service);",
                "export { Service };",
                "export function load() {",
                "    return __awaiter(this, void 0, void 0, function* () {",
                "        return dep;",
                "    });",
                "}"),
            output);
        Assert.DoesNotContain("var __", output);
    }

    [Fact]
    public void ImportHelpersTrueEsModuleAliasesConflictingHelperNames()
    {
        var source = Lines(
            "import dep from \"./dep\";",
            "const __metadata = 1;",
            "function __param() {}",
            "function decorate(...args: any[]): any { return undefined; }",
            "@decorate",
            "export class Service {",
            "    constructor(@decorate count: number) {}",
            "}",
            "export { dep, __metadata, __param };");

        var output = Emit(
            source,
            new JavaScriptEmitOptions("esnext", "es2015")
            {
                ExperimentalDecorators = true,
                EmitDecoratorMetadata = true,
                ImportHelpers = true,
            });

        Assert.Equal(
            Lines(
                "import { __decorate, __metadata as __metadata_1, __param as __param_1 } from \"tslib\";",
                "import dep from \"./dep\";",
                "const __metadata = 1;",
                "function __param() { }",
                "function decorate(...args) { return undefined; }",
                "let Service = class Service {",
                "    constructor(count) { }",
                "};",
                "Service = __decorate([",
                "    decorate,",
                "    __param_1(0, decorate),",
                "    __metadata_1(\"design:paramtypes\", [Number])",
                "], Service);",
                "export { Service };",
                "export { dep, __metadata, __param };"),
            output);
    }

    [Fact]
    public void ImportHelpersTrueCommonJsDecoratorHelpersUseTslib()
    {
        var source = Lines(
            "export const marker = 1;",
            "function decorate(...args: any[]): any { return undefined; }",
            "class Service {",
            "    @decorate",
            "    method(@decorate count: number): number { return count; }",
            "}");

        var output = Emit(
            source,
            new JavaScriptEmitOptions("commonjs", "es2015")
            {
                ExperimentalDecorators = true,
                EmitDecoratorMetadata = true,
                ImportHelpers = true,
            });

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.marker = void 0;",
                "const tslib_1 = require(\"tslib\");",
                "exports.marker = 1;",
                "function decorate(...args) { return undefined; }",
                "class Service {",
                "    method(count) { return count; }",
                "}",
                "tslib_1.__decorate([",
                "    decorate,",
                "    tslib_1.__param(0, decorate),",
                "    tslib_1.__metadata(\"design:type\", Function),",
                "    tslib_1.__metadata(\"design:paramtypes\", [Number]),",
                "    tslib_1.__metadata(\"design:returntype\", Number)",
                "], Service.prototype, \"method\", null);"),
            output);
    }

    [Fact]
    public void ImportHelpersTruePreservesCommentsAndSourceMapMappings()
    {
        var source = Lines(
            "/* leading */",
            "import d from \"./dep\";",
            "export { d };");
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "a.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var result = new JavaScriptEmitter(
            new JavaScriptEmitOptions("commonjs", "es2015") { ImportHelpers = true })
            .EmitWithSourceMap(file, "a.js", "../../src/a.ts");

        Assert.Equal(
            string.Join(
                "\n",
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.d = void 0;",
                "const tslib_1 = require(\"tslib\");",
                "/* leading */",
                "const dep_1 = tslib_1.__importDefault(require(\"./dep\"));",
                "exports.d = dep_1.default;",
                "//# sourceMappingURL=a.js.map"),
            result.JavaScript);
        Assert.Equal(
            "{\"version\":3,\"file\":\"a.js\",\"sourceRoot\":\"\",\"sources\":[\"../../src/a.ts\"],\"names\":[],\"mappings\":\";;;;AAAA,aAAa;AACb,wDAAsB;QACb,CAAC,GADH,aAAC\"}",
            result.SourceMap);
    }

    [Fact]
    public void ImportHelpersTrueNoEmitHelpersStillUsesTslibRequire()
    {
        var source = Lines(
            "import value from \"./value\";",
            "export const result = value;");

        var output = Emit(
            source,
            new JavaScriptEmitOptions("commonjs", "es2015")
            {
                ImportHelpers = true,
                NoEmitHelpers = true,
            });

        Assert.Contains("const tslib_1 = require(\"tslib\");", output);
        Assert.Contains("tslib_1.__importDefault(require(\"./value\"))", output);
        Assert.DoesNotContain("var __importDefault", output);
    }

    [Fact]
    public void ImportHelpersTrueScriptKeepsInlineHelpers()
    {
        var output = Emit(
            Lines("async function load() { return 1; }"),
            new JavaScriptEmitOptions("commonjs", "es2015") { ImportHelpers = true });

        Assert.Contains("var __awaiter = (this && this.__awaiter)", output);
        Assert.Contains("return __awaiter(this, void 0, void 0, function* () { return 1; });", output);
        Assert.DoesNotContain("tslib", output);
    }

    [Fact]
    public void ProjectLoaderLayersImportHelpersThroughExtends()
    {
        using var project = TemporaryProject.Create(
            ("base/tsconfig.base.json", """{"compilerOptions":{"importHelpers":true}}"""),
            ("base-off/tsconfig.base.json", """{"compilerOptions":{"importHelpers":false}}"""),
            ("app/src/index.ts", "export const value = 1;\n"),
            ("app/tsconfig.inherit.json", """{"extends":"../base/tsconfig.base.json","include":["src/**/*.ts"]}"""),
            ("app/tsconfig.off.json", """{"extends":"../base/tsconfig.base.json","compilerOptions":{"importHelpers":false},"include":["src/**/*.ts"]}"""),
            ("app/tsconfig.on.json", """{"extends":"../base-off/tsconfig.base.json","compilerOptions":{"importHelpers":true},"include":["src/**/*.ts"]}"""),
            ("app/tsconfig.none.json", """{"include":["src/**/*.ts"]}"""));

        var inherited = ProjectLoader.Load(Path.Combine(project.Directory, "app", "tsconfig.inherit.json"));
        var overriddenOff = ProjectLoader.Load(Path.Combine(project.Directory, "app", "tsconfig.off.json"));
        var overriddenOn = ProjectLoader.Load(Path.Combine(project.Directory, "app", "tsconfig.on.json"));
        var omitted = ProjectLoader.Load(Path.Combine(project.Directory, "app", "tsconfig.none.json"));

        Assert.True(inherited.Options.ImportHelpers);
        Assert.False(overriddenOff.Options.ImportHelpers);
        Assert.True(overriddenOn.Options.ImportHelpers);
        Assert.False(omitted.Options.ImportHelpers);
    }

    [Fact]
    public void CompilationCarriesImportHelpersIntoJavaScriptEmit()
    {
        using var project = TemporaryProject.Create(
            """{"compilerOptions":{"target":"es2015","module":"commonjs","importHelpers":true,"rootDir":"src","outDir":"out","strict":false,"skipLibCheck":true,"types":[]},"include":["src/**/*.ts"]}""",
            ("src/index.ts", "import value from \"./value\";\nexport const result = value;\n"),
            ("src/value.ts", "export default 1;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.True(loaded.Options.ImportHelpers);
        var result = Compiler.CompileProject(loaded);
        Assert.False(result.EmitSkipped);

        Assert.Equal(
            Lines(
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.result = void 0;",
                "const tslib_1 = require(\"tslib\");",
                "const value_1 = tslib_1.__importDefault(require(\"./value\"));",
                "exports.result = value_1.default;"),
            File.ReadAllText(Path.Combine(project.Directory, "out", "index.js")));
    }

    private static string Emit(string text, JavaScriptEmitOptions options)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(options).Emit(file);
    }

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-importhelpers", Guid.NewGuid().ToString("N"));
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

        public static TemporaryProject Create(params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-importhelpers", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
