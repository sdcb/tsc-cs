namespace TypeScriptCS.Tests;

public sealed class IndexedDiscriminantFlowRegressionTests
{
    [Fact]
    public void ElementAccessDiscriminantNarrowsRepeatedElementReadInLogicalAnd()
    {
        const string source = """
            interface Base { type: string }
            interface Program extends Base { type: 'Program'; body: Statement[] }
            interface ExpressionStatement extends Base { type: 'ExpressionStatement'; expression: string }
            interface BlockStatement extends Base { type: 'BlockStatement'; body: Statement[] }
            type Statement = ExpressionStatement | BlockStatement;

            declare const root: Program;
            const expression =
              root.body[0].type === 'ExpressionStatement' && root.body[0].expression;
            void expression;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void ElementAccessDiscriminantStillRejectsWrongMemberProperty()
    {
        const string source = """
            interface Base { type: string }
            interface ExpressionStatement extends Base { type: 'ExpressionStatement'; expression: string }
            interface BlockStatement extends Base { type: 'BlockStatement'; body: Statement[] }
            type Statement = ExpressionStatement | BlockStatement;

            declare const items: Statement[];
            const body = items[0].type === 'ExpressionStatement' && items[0].body;
            void body;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("Property 'body' does not exist", diagnostic.Message, StringComparison.Ordinal);
    }
}
