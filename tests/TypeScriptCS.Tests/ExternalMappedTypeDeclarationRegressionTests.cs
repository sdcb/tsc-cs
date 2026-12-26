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

        Assert.Equal(
            "export declare const out: {\n" +
            "    a?: void | undefined;\n" +
            "};\n",
            EmitIndex("export declare const box: { [K in \"a\"]?: void };"));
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
        Assert.Equal(
            "export declare const out: {\n" +
            "    16: number;\n" +
            "};\n",
            EmitIndex("export declare const box: { [K in 16 | \"16\" | 0x10]: number };"));
        Assert.Equal(
            expectedNumeric,
            EmitIndex("export declare const box: { [K in \"16\" | 16 | 0x10 | 1000 | 1_000]: number };"));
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

    [Fact]
    public void QualifiesNestedExternalTypesAndMappedSubstitutions()
    {
        Assert.Equal(
            "export declare const out: <T extends {\n" +
            "    value: import(\"./dep\").A;\n" +
            "}>(x: T) => T;\n",
            EmitIndex(
                "export interface A { a: number }\nexport declare const box: <T extends { value: A }>(x: T) => T;"));

        Assert.Equal(
            "export declare const out: <T = {\n" +
            "    value: import(\"./dep\").A;\n" +
            "}>(x: T) => T;\n",
            EmitIndex(
                "export interface A { a: number }\nexport declare const box: <T = { value: A }>(x: T) => T;"));

        Assert.Equal(
            "export declare const out: <T extends import(\"./dep\").A>(cb: <T_1>(x: T_1) => T_1) => T;\n",
            EmitIndex(
                "export interface A { a: number }\nexport declare const box: <T extends A>(cb: <T>(x: T) => T) => T;"));

        Assert.Equal(
            "export declare const out: <T extends <A extends import(\"./dep\").B>(x: A) => A>(cb: T) => T;\n",
            EmitIndex(
                "export interface A { a: number }\n" +
                "export interface B { b: string }\n" +
                "export declare const box: <T extends <A extends B>(x: A) => A>(cb: T) => T;"));

        Assert.Equal(
            "export declare const out: {\n" +
            "    a: {\n" +
            "        a: number;\n" +
            "    };\n" +
            "    b: {\n" +
            "        b: number;\n" +
            "    };\n" +
            "};\n",
            EmitIndex("export declare const box: { [K in \"a\" | \"b\"]: { [P in K]: number } };"));

        Assert.Equal(
            "export declare const out: {\n" +
            "    a: <T extends \"a\">(x: T) => T;\n" +
            "    b: <T extends \"b\">(x: T) => T;\n" +
            "};\n",
            EmitIndex("export declare const box: { [K in \"a\" | \"b\"]: <T extends K>(x: T) => T };"));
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
