using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DeferredSymbolWaveTests
{
    [Fact]
    public void FixedAndRestTupleInstantiationCachesStayDistinct()
    {
        const string source = """
            interface Box<T> { value: T; }
            declare const fixed: Box<[number[]]>;
            declare const rest: Box<[...number[]]>;
            const a: [number[]] = fixed.value;
            const b: [...number[]] = rest.value;
            type Id<T> = { value: T };
            declare const fixedAlias: Id<[number[]]>;
            declare const restAlias: Id<[...number[]]>;
            const c: [number[]] = fixedAlias.value;
            const d: [...number[]] = restAlias.value;
            """;

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source, strict: true));
    }

    [Fact]
    public void OwnMergedInterfaceMemberWinsOverLaterInheritedMember()
    {
        const string source = """
            interface Base { x: string; }
            interface First { x: "own"; }
            interface First extends Base {}
            const one: "own" = (null as unknown as First).x;
            interface Base2 { x: string; }
            interface Second extends Base2 {}
            interface Second { x: "own"; }
            const two: "own" = (null as unknown as Second).x;
            """;

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source, strict: true));
    }

    [Fact]
    public void NumericEnumNarrowingHandlesQuotedNamesAndHexValues()
    {
        const string source = """
            enum Quoted { "A" = 1, B = A + 1 }
            declare const q: Quoted;
            if (q === 2) {
                const narrowed: Quoted.B = q;
            }
            enum Hex { A = 0x10, B = 0x20 }
            declare const h: Hex;
            if (h === 16) {
                const narrowed: Hex.A = h;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source, strict: true));
    }

    [Fact]
    public void GeneratedKeyOfAndIndexedAccessKeysDecodeEscapedQuotes()
    {
        const string source = """
            interface Weird { 'a"b': number; "c\"d": number; }
            const key1: keyof Weird = "a\"b";
            const value1: Weird["a\"b"] = 1;
            const key2: keyof Weird = "c\"d";
            const value2: Weird["c\"d"] = 1;
            """;

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(source, strict: true));
    }

    [Fact]
    public void PrivateUnionMemberIsHiddenAcrossUnrelatedCrossFileClasses()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-deferred-symbol-wave",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var config = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = new Dictionary<string, object?>
                {
                    ["strict"] = true,
                    ["target"] = "esnext",
                    ["module"] = "esnext",
                    ["moduleResolution"] = "bundler",
                    ["noEmit"] = true,
                },
                ["files"] = new[] { "a.ts", "b.ts", "case.ts" },
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(
                Path.Combine(directory, "a.ts"),
                "export class A {\n    private x = 1;\n}\n");
            File.WriteAllText(
                Path.Combine(directory, "b.ts"),
                "export class B {\n    private x = 2;\n}\n");
            File.WriteAllText(
                Path.Combine(directory, "case.ts"),
                "import { A } from './a';\nimport { B } from './b';\ndeclare const value: A | B;\nvalue.x;\n");

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);

            var diagnostic = Assert.Single(result.Diagnostics);
            Assert.Equal(2339, diagnostic.Code);
            Assert.Equal("Property 'x' does not exist on type 'A | B'.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
