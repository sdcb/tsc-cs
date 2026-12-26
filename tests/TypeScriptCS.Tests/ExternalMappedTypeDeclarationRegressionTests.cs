using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ExternalMappedTypeDeclarationRegressionTests
{
    [Fact]
    public void PreservesMappedReadonlyAndOptionalModifiers()
    {
        Assert.Equal(
            "export declare const out: {\n" +
            "    readonly a: number;\n" +
            "    readonly b: number;\n" +
            "};\n",
            EmitIndex("export declare const box: { readonly [K in \"a\" | \"b\"]: number };"));

        Assert.Equal(
            "export declare const out: {\n" +
            "    readonly a: number;\n" +
            "    readonly b: number;\n" +
            "};\n",
            EmitIndex("export declare const box: { +readonly [K in \"a\" | \"b\"]: number };"));

        Assert.Equal(
            "export declare const out: {\n" +
            "    a: number;\n" +
            "    b: number;\n" +
            "};\n",
            EmitIndex("export declare const box: { -readonly [K in \"a\" | \"b\"]: number };"));

        Assert.Equal(
            "export declare const out: {\n" +
            "    a: number;\n" +
            "    b: number;\n" +
            "};\n",
            EmitIndex("export declare const box: { [K in \"a\" | \"b\"]-?: number };"));

        Assert.Equal(
            "export declare const out: {\n" +
            "    a?: number | undefined;\n" +
            "    b?: number | undefined;\n" +
            "};\n",
            EmitIndex("export declare const box: { [K in \"a\" | \"b\"]?: number | undefined };"));

        Assert.Equal(
            "export declare const out: {\n" +
            "    a?: number | undefined;\n" +
            "    b?: number | undefined;\n" +
            "};\n",
            EmitIndex("export declare const box: { [K in \"a\" | \"b\"]?: number };"));
    }

    [Fact]
    public void SubstitutesMappedKeyIntoValueTemplate()
    {
        Assert.Equal(
            "export declare const out: {\n" +
            "    a: \"a\";\n" +
            "    b: \"b\";\n" +
            "};\n",
            EmitIndex("export declare const box: { [K in \"a\" | \"b\"]: K };"));

        Assert.Equal(
            "export declare const out: {\n" +
            "    a: {\n" +
            "        tag: \"a\";\n" +
            "    };\n" +
            "    b: {\n" +
            "        tag: \"b\";\n" +
            "    };\n" +
            "};\n",
            EmitIndex("export declare const box: { [K in \"a\" | \"b\"]: { tag: K } };"));

        Assert.Equal(
            "export declare const out: {\n" +
            "    a: number;\n" +
            "    b: string;\n" +
            "};\n",
            EmitIndex("export declare const box: { [K in \"a\" | \"b\"]: { a: number; b: string }[K] };"));
    }

    [Fact]
    public void CanonicalizesAndOrdersMappedPropertyKeys()
    {
        const string expectedNumeric =
            "export declare const out: {\n" +
            "    1000: number;\n" +
            "    16: number;\n" +
            "};\n";
        Assert.Equal(expectedNumeric, EmitIndex("export declare const box: { [K in 0x10 | 1_000]: number };"));
        Assert.Equal(expectedNumeric, EmitIndex("export declare const box: { [K in 16 | 1000]: number };"));
        Assert.Equal(
            "export declare const out: {\n" +
            "    a: number;\n" +
            "    b: number;\n" +
            "};\n",
            EmitIndex("export declare const box: { [K in \"b\" | \"a\"]: number };"));
    }

    [Fact]
    public void PreservesExternalGenericSignatureTypeParameterScope()
    {
        Assert.Equal(
            "export declare const out: <T>(x: T) => T;\n",
            EmitIndex("export declare const box: <T>(x: T) => T;"));

        Assert.Equal(
            "export declare const out: abstract new <T>(x: T) => T;\n",
            EmitIndex("export declare const box: abstract new <T>(x: T) => T;"));

        Assert.Equal(
            "export declare const out: <T extends import(\"./dep\").A = import(\"./dep\").A>(x: T) => T;\n",
            EmitIndex(
                "export interface A { x?: number }\nexport declare const box: <T extends A = A>(x: T) => T;"));
    }

    private static string EmitIndex(string depSource)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-external-mapped-declarations",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """
                {
                  "compilerOptions": {
                    "strict": true,
                    "target": "esnext",
                    "module": "esnext",
                    "moduleResolution": "bundler",
                    "declaration": true,
                    "emitDeclarationOnly": true,
                    "outDir": "out"
                  },
                  "files": ["dep.ts", "index.ts"]
                }
                """);
            File.WriteAllText(Path.Combine(directory, "dep.ts"), depSource + "\n");
            File.WriteAllText(
                Path.Combine(directory, "index.ts"),
                "import { box } from \"./dep\";\nexport const out = box;\n");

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
