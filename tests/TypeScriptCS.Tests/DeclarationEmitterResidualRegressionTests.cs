using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class DeclarationEmitterResidualRegressionTests
{
    [Fact]
    public void OmitsEmptyImportClausesButKeepsSideEffectImports()
    {
        const string dep = "declare global { interface Array<T> { fromEmptyImport: T } }\nexport {};\n";

        Assert.Equal(
            "export declare const x = 1;\n",
            EmitIndex(dep, "import {} from \"./dep\";\nexport const x = 1;\n", "dep.ts", "index.ts"));
        Assert.Equal(
            "export declare const x = 1;\n",
            EmitIndex(dep, "import type {} from \"./dep\";\nexport const x = 1;\n", "dep.ts", "index.ts"));
        Assert.Equal(
            "import \"./dep\";\nexport declare const x = 1;\n",
            EmitIndex(dep, "import \"./dep\";\nexport const x = 1;\n", "dep.ts", "index.ts"));
    }

    [Fact]
    public void AvoidsNestedIdentifiersWhenAllocatingDefaultExportName()
    {
        Assert.Equal(
            "export declare function f(): number;\n" +
            "declare const _default_1 = 2;\n" +
            "export default _default_1;\n",
            EmitIndex(
                null,
                "export function f() { const _default = 1; return _default; }\nexport default 2;\n",
                "index.ts"));
        Assert.Equal(
            "declare const _default_1 = 2;\n" +
            "export default _default_1;\n",
            EmitIndex(
                null,
                "{ const _default = 1; }\nexport default 2;\n",
                "index.ts"));
        Assert.Equal(
            "declare const _default = 2;\n" +
            "export default _default;\n",
            EmitIndex(
                null,
                "export default 2;\n",
                "index.ts"));
    }

    [Fact]
    public void NormalizesBindingPatternDeclarationsAndRestOnlyArrayTypes()
    {
        static string EmitDeclaration(string source)
        {
            var diagnostics = new DiagnosticBag();
            var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
            return new DeclarationEmitter().Emit(syntax);
        }

        Assert.Equal(
            "export declare const [...a,]: number[];\n",
            EmitDeclaration("export const [...a,] = [1, 2];\n"));
        Assert.Equal(
            "export declare const a: number[][];\n",
            EmitDeclaration("export const [...a = []] = [[1]];\n"));
        Assert.Equal(
            "export declare const y: {};\n",
            EmitDeclaration("export const { ...x: y = 1 } = {};\n"));
        Assert.Equal(
            "export declare const { x: [a, ...rest] }: {\n" +
            "    x: [number, number, number];\n" +
            "};\n",
            EmitDeclaration("export const { x: [a, ...rest] } = { x: [1, 2, 3] };\n"));
        Assert.Equal(
            "export declare const { x: [...rest] }: {\n" +
            "    x: number[];\n" +
            "};\n",
            EmitDeclaration("export const { x: [...rest] } = { x: [1, 2, 3] };\n"));

        Assert.Equal(
            "export declare const [...a]: number[];\n",
            EmitDeclaration("export const [...a] = [1, 2];\n"));
        Assert.Equal(
            "export declare const [b, ...rest]: [number, number, number];\n",
            EmitDeclaration("export const [b, ...rest] = [1, 2, 3];\n"));
    }

    private static string EmitIndex(string? depSource, string indexSource, params string[] files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-declaration-emitter-residual",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var filesJson = string.Join(", ", files.Select(static file => "\"" + file + "\""));
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                "{\"compilerOptions\":{\"strict\":true,\"target\":\"esnext\",\"module\":\"esnext\"," +
                "\"moduleResolution\":\"bundler\",\"declaration\":true,\"emitDeclarationOnly\":true,\"outDir\":\"out\"}," +
                "\"files\":[" + filesJson + "]}");
            if (depSource is not null)
            {
                File.WriteAllText(Path.Combine(directory, "dep.ts"), depSource);
            }

            File.WriteAllText(Path.Combine(directory, "index.ts"), indexSource);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            Assert.False(
                result.HasErrors,
                string.Join("\n", result.Diagnostics.Select(static diagnostic => $"TS{diagnostic.Code}: {diagnostic.Message}")));
            return File.ReadAllText(Path.Combine(directory, "out", "index.d.ts"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
