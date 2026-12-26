namespace TypeScriptCS.Tests;

public sealed class ConditionalInferUnionRegressionTests
{
    [Fact]
    public void InfersUnionFromOptionalPropertyInferPlaceholder()
    {
        const string source = """
            type ExtractRef<P> = P extends { ref?: infer R | undefined } ? R : never;
            type My = { ref?: string | number | null; fill?: string };
            type R = ExtractRef<My>;
            declare const fromAlias: string extends R ? 'yes' : 'no';
            const aliasOk: 'yes' = fromAlias;
            declare const numberOk: number extends R ? 'yes' : 'no';
            const numberValue: 'yes' = numberOk;
            declare const nullOk: null extends R ? 'yes' : 'no';
            const nullValue: 'yes' = nullOk;
            declare const undefinedOk: undefined extends R ? 'yes' : 'no';
            const undefinedValue: 'no' = undefinedOk;

            type Direct = My extends { ref?: infer Q | undefined }
              ? string extends Q ? 'yes' : 'no'
              : 'none';
            declare const direct: Direct;
            const directOk: 'yes' = direct;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void KeepsWrongBranchDistinctForOptionalInferUnion()
    {
        const string source = """
            type ExtractRef<P> = P extends { ref?: infer R | undefined } ? R : never;
            type NumberOnly = ExtractRef<{ ref?: number }>;
            const wrongAlias: string extends NumberOnly ? 'yes' : 'no' = 'yes';
            const rightAlias: number extends NumberOnly ? 'yes' : 'no' = 'yes';

            type Direct = { ref?: number } extends { ref?: infer Q | undefined }
              ? string extends Q ? 'yes' : 'no'
              : 'none';
            const wrongDirect: Direct = 'yes';
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal(2322, diagnostic.Code);
            Assert.Contains("Type '\"yes\"' is not assignable to type '\"no\"'.", diagnostic.Message);
        });
    }

    [Fact]
    public void InfersNestedPlaceholderAcrossUnionOfPromises()
    {
        const string source = """
            type UnwrapPromises<P> = P extends { v: Promise<infer V> | undefined } ? V : never;
            type Resolved = UnwrapPromises<{ v: Promise<string> | Promise<number> | undefined }>;
            const hasString: string extends Resolved ? 'yes' : 'no' = 'yes';
            const hasNumber: number extends Resolved ? 'yes' : 'no' = 'yes';
            const lacksBoolean: boolean extends Resolved ? 'yes' : 'no' = 'no';
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ExcludesExactFixedConstituentFromNestedInferUnion()
    {
        const string source = """
            type ExcludeFixed<P> = P extends { v: string | infer Rest } ? Rest : never;
            type Remaining = ExcludeFixed<{ v: string | number | boolean }>;
            const excludesString: string extends Remaining ? 'yes' : 'no' = 'no';
            const keepsNumber: number extends Remaining ? 'yes' : 'no' = 'yes';
            const keepsBoolean: boolean extends Remaining ? 'yes' : 'no' = 'yes';
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void InfersSharedPlaceholderAcrossDiscriminatedUnionBranches()
    {
        const string source = """
            type BranchValues<P> = P extends
              { v: { kind: 'a'; value: infer V } | { kind: 'b'; value: infer V } }
              ? V
              : never;
            type Values = BranchValues<{ v: { kind: 'a'; value: string } | { kind: 'b'; value: number } }>;
            const hasString: string extends Values ? 'yes' : 'no' = 'yes';
            const hasNumber: number extends Values ? 'yes' : 'no' = 'yes';
            const lacksBoolean: boolean extends Values ? 'yes' : 'no' = 'no';
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void InfersArrayPatternElementUnionFromTupleRestCarrier()
    {
        const string source = """
            type Elem<T> = T extends (infer U)[] ? U : never;
            declare const main: Elem<[string, ...number[]]>;
            const badNumber: number = main;
            const badNumberArray: number[] = main;
            declare const restOnly: Elem<[...number[]]>;
            const badRestString: string = restOnly;
            declare const middle: Elem<[string, ...number[], boolean]>;
            const goodMiddle: string | number | boolean = middle;
            declare const fixed: Elem<[string, number]>;
            const goodFixed: string | number = fixed;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source)
            .Select(static diagnostic => (
                diagnostic.Line,
                diagnostic.Column,
                diagnostic.Code,
                Message: diagnostic.Message.Split('\n')[0].TrimEnd('\r')))
            .ToArray();
        Assert.Equal(
            [
                (3, 7, 2322, "Type 'string | number' is not assignable to type 'number'."),
                (4, 7, 2322, "Type 'string | number' is not assignable to type 'number[]'."),
                (6, 7, 2322, "Type 'number' is not assignable to type 'string'."),
            ],
            diagnostics);
    }

    [Fact]
    public void InfersArrayPatternElementUnionFromNestedAndUnionTupleRestCarriers()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions("""
            type Elem<T> = T extends (infer U)[] ? U : never;
            declare const outside: symbol;
            declare const nested: Elem<[string, ...[number, boolean]]>;
            const badNested: string | number = nested;
            const witnessNested: Elem<[string, ...[number, boolean]]> = outside;
            declare const unioned: Elem<[string, ...(number[] | boolean[])]>;
            const badUnion: string = unioned;
            const witnessUnion: Elem<[string, ...(number[] | boolean[])]> = outside;
            declare const tupleValue: [string, ...[number, boolean]];
            const tupleArray: (string | number | boolean)[] = tupleValue;
            declare const unionValue: [string, ...(number[] | boolean[])];
            const unionArray: (string | number | boolean)[] = unionValue;
            """).Select(static diagnostic => (
                diagnostic.Line,
                diagnostic.Code,
                diagnostic.Message.Split('\n')[0].TrimEnd('\r'))).ToArray();

        Assert.Equal(
            [
                (4, 2322, "Type 'string | number | boolean' is not assignable to type 'string | number'."),
                (5, 2322, "Type 'symbol' is not assignable to type 'string | number | boolean'."),
                (7, 2322, "Type 'string | number | boolean' is not assignable to type 'string'."),
                (8, 2322, "Type 'symbol' is not assignable to type 'string | number | boolean'."),
            ],
            diagnostics);
    }
}
