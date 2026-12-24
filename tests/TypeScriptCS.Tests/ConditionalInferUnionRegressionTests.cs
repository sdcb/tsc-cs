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
}
