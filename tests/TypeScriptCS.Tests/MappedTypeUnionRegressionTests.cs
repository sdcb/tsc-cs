using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MappedTypeUnionRegressionTests
{
    [Fact]
    public void PreservesHomomorphicPrimitiveUnionThroughPrettifyAndIdent()
    {
        const string source = """
            type Prettify<T> = { [K in keyof T]: T[K] } & {};
            type Ident<T> = { [K in keyof T]: T[K] };
            type Side = 'top' | 'right' | 'bottom' | 'left';
            type Alignment = 'start' | 'end';
            type AlignedPlacement = `${Side}-${Alignment}`;
            type Union = Side | AlignedPlacement;
            type Placement = Prettify<Union>;
            type IdentPlacement = Ident<Union>;

            declare const placement: Placement;
            declare const ident: IdentPlacement;
            declare const side: Side;
            declare const aligned: AlignedPlacement;

            const split: string[] = placement.split('-');
            const firstChar: string | undefined = placement[0];
            const asString: string = placement;
            const identAsString: string = ident;
            const identSplit: string[] = ident.split('-');
            const sideBack: Placement = side;
            const alignedBack: Placement = aligned;
            const maybeSide: Prettify<Union | undefined> = side;
            const maybeUndefined: Prettify<Union | undefined> = undefined;
            const template: Placement = `${side}-start`;
            const existing: Placement[] = [side];
            const concat: Placement[] = existing.concat(side, `${side}-start`, `${side}-end`);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void DistinguishesNonGenericKeyofMappingsFromHomomorphicMappings()
    {
        const string source = """
            type Side = 'top' | 'right' | 'bottom' | 'left';
            type Aligned = `${Side}-${'start' | 'end'}`;
            type Union = Side | Aligned;
            type NonGenericMapped = { [K in keyof Union]: Union[K] };
            type ObjUnion = { a: number; common: boolean } | { b: string; common: boolean };
            type MappedObj<T> = { [K in keyof T]: T[K] };
            type MappedObjUnion = MappedObj<ObjUnion>;
            type NonGenericObj = { [K in keyof ObjUnion]: ObjUnion[K] };

            declare const nonGeneric: NonGenericMapped;
            declare const mappedObj: MappedObjUnion;
            declare const nonGenericObj: NonGenericObj;
            declare function needA(value: { a: number; common: boolean }): void;

            const nonGenericAsString: string = nonGeneric;
            mappedObj.a;
            mappedObj.b;
            mappedObj.common;
            nonGenericObj.a;
            nonGenericObj.common;
            needA(mappedObj);
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal(
            [(15, 2322), (16, 2339), (17, 2339), (19, 2339), (21, 2345)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Type 'NonGenericMapped' is not assignable to type 'string'.",
            diagnostics[0].Message);
    }

    [Fact]
    public void AppliesKeyofUnionAndTemplateLiteralUnionRules()
    {
        const string source = """
            type Prettify<T> = { [K in keyof T]: T[K] } & {};
            type Side = 'top' | 'right' | 'bottom' | 'left';
            type Alignment = 'start' | 'end';
            type Aligned = `${Side}-${Alignment}`;
            type Union = Side | Aligned;
            type UnionKeys = keyof Union;
            type StringKeys = keyof string;
            type ObjUnion = { a: number; common: boolean } | { b: string; common: boolean };
            type ObjKeys = keyof ObjUnion;

            declare const unionKeys: UnionKeys;
            declare const stringKeys: StringKeys;
            declare const objKeys: ObjKeys;
            declare const placement: Prettify<Union>;

            const unionToKeys: StringKeys = unionKeys;
            const keysToUnion: UnionKeys = stringKeys;
            const lengthKey: UnionKeys = 'length';
            const numberKey: UnionKeys = 0;
            const badKey: UnionKeys = 'not-a-key';
            const commonKey: ObjKeys = 'common';
            const badObjKey: ObjKeys = 'a';
            const invalidPlacement: Prettify<Union> = 'middle';
            const tooNarrow: 'top' = placement;
            """;

        Assert.Equal(
            [(20, 2322), (22, 2322), (23, 2322), (24, 2322)],
            CompileCheck(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
    }

    [Fact]
    public void WidensFreshLiteralsButPreservesDeclaredLiteralUnion()
    {
        const string source = """
            type Prettify<T> = { [K in keyof T]: T[K] } & {};
            type Side = 'top' | 'right' | 'bottom' | 'left';
            type Aligned = `${Side}-${'start' | 'end'}`;
            type Placement = Prettify<Side | Aligned>;

            declare const placement: Placement;
            let preservedPlacement = placement;
            const preserved: Placement = preservedPlacement;
            declare function getPlacements(): Placement[];
            let list = getPlacements();
            list = list.map((side) => `${side}-start` as Placement);
            const listBack: Placement[] = list;

            declare const declaredLiteral: 'top';
            let preservedLiteral = declaredLiteral;
            const literalBack: 'top' = preservedLiteral;
            let freshLiteral = 'top';
            const freshBack: 'top' = freshLiteral;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal((18, 2322), (diagnostic.Line, diagnostic.Code));
        Assert.Equal("Type 'string' is not assignable to type '\"top\"'.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
                ["noErrorTruncation"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });

        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-mapped-union-regression", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}


