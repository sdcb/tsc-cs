using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class LegacyCommonJsAsyncImportTests
{
    [Fact]
    public void LowersAwaitingDynamicImportInAsyncArrowWithCommonJsHelpers()
    {
        const string source = "export const a = async () => (await import(\"inner\")).x();\n";

        var output = Emit(source);

        Assert.Contains(
            "const a = () => __awaiter(void 0, void 0, void 0, function* () { return (yield Promise.resolve().then(() => __importStar(require(\"inner\")))).x(); });",
            output);
        var createBinding = output.IndexOf("var __createBinding =", StringComparison.Ordinal);
        var setModuleDefault = output.IndexOf("var __setModuleDefault =", StringComparison.Ordinal);
        var importStar = output.IndexOf("var __importStar =", StringComparison.Ordinal);
        var awaiter = output.IndexOf("var __awaiter =", StringComparison.Ordinal);
        Assert.True(createBinding >= 0);
        Assert.True(setModuleDefault > createBinding);
        Assert.True(importStar > setModuleDefault);
        Assert.True(awaiter > importStar);
    }

    [Fact]
    public void LowersStringTemplateAndComputedDynamicImportsForCommonJs()
    {
        const string source = """
            export const literal = import("inner");
            export const single = import('./single');
            export const staticTemplate = import(`./template`);
            export const computed = (p: string) => import(p);
            """;

        var output = Emit(source, target: "es2020");

        Assert.Contains("Promise.resolve().then(() => __importStar(require(\"inner\")))", output);
        Assert.Contains("Promise.resolve().then(() => __importStar(require('./single')))", output);
        Assert.Contains("Promise.resolve().then(() => __importStar(require(`./template`)))", output);
        Assert.Contains("const computed = (p) => Promise.resolve(`${p}`).then(s => __importStar(require(s)));", output);
        Assert.DoesNotContain("var __awaiter =", output);
    }

    [Fact]
    public void KeepsDynamicImportWhenModuleKindIsEsNext()
    {
        const string source = "const load = (p: string) => import(p);\n";

        var output = Emit(source, target: "es2020", moduleKind: "esnext");

        Assert.Equal("\"use strict\";\nconst load = (p) => import(p);\n", output);
    }

    [Fact]
    public void PreservesAsyncArrowsAtEs2017ButStillLowersCommonJsImport()
    {
        const string source = """
            const keep = async () => 1;
            const load = () => import("inner");
            """;

        var output = Emit(source, target: "es2017");

        Assert.Contains("const keep = async () => 1;", output);
        Assert.DoesNotContain("var __awaiter =", output);
        Assert.Contains("const load = () => Promise.resolve().then(() => __importStar(require(\"inner\")));", output);
        Assert.Contains("var __importStar =", output);
    }

    [Fact]
    public void CapturesArgumentsInDownleveledAsyncArrowWrapper()
    {
        const string source = """
            function outer() {
                const arrow = async () => arguments;
                return arrow;
            }
            """;

        var output = Emit(source, moduleKind: "esnext");

        Assert.Contains(
            "function outer() {\n" +
            "    const arrow = () => {\n" +
            "        var arguments_1 = arguments;\n" +
            "        return __awaiter(void 0, void 0, void 0, function* () { return arguments_1; });\n" +
            "    };\n" +
            "    return arrow;\n" +
            "}",
            output);
    }

    [Fact]
    public void DownlevelsSingleLineAsyncFunctionAndMethodBodiesCompactly()
    {
        const string source = """
            async function d(x: number) { return await Promise.resolve(x); }
            class C {
                async m(x: number) { return await Promise.resolve(x); }
            }
            """;

        var output = Emit(source, moduleKind: "esnext");

        Assert.Contains(
            "function d(x) {\n" +
            "    return __awaiter(this, void 0, void 0, function* () { return yield Promise.resolve(x); });\n" +
            "}",
            output);
        Assert.Contains(
            "    m(x) {\n" +
            "        return __awaiter(this, void 0, void 0, function* () { return yield Promise.resolve(x); });\n" +
            "    }",
            output);
        Assert.DoesNotContain("async function", output);
        Assert.DoesNotContain("async m", output);
    }

    [Fact]
    public void RespectsNoEmitHelpersForLegacyAsyncAndImportTransforms()
    {
        const string source = "export const a = async () => (await import(\"inner\")).x();\n";

        var output = Emit(source, noEmitHelpers: true);

        Assert.DoesNotContain("var __awaiter =", output);
        Assert.DoesNotContain("var __importStar =", output);
        Assert.Contains("return (yield Promise.resolve().then(() => __importStar(require(\"inner\")))).x();", output);
    }

    private static string Emit(
        string source,
        string target = "es2015",
        string moduleKind = "commonjs",
        bool noEmitHelpers = false)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        var options = new JavaScriptEmitOptions(moduleKind, target) { NoEmitHelpers = noEmitHelpers };
        return new JavaScriptEmitter(options).Emit(file);
    }
}
