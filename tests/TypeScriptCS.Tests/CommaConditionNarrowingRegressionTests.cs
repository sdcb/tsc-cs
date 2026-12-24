namespace TypeScriptCS.Tests;

public sealed class CommaConditionNarrowingRegressionTests
{
    [Fact]
    public void NarrowsAssignmentEvaluatedAsRightOperandOfCommaCondition()
    {
        const string source = """
            declare function unwrap(value: unknown): string | undefined;
            function collect(values: unknown[], limit: number) {
              let staticValue: string | undefined;
              let dynamicValue: unknown;
              let i = 0;
              while (
                i < limit &&
                ((dynamicValue = values[i]),
                (staticValue = unwrap(dynamicValue))) !== undefined
              ) {
                const text: string = staticValue;
                void text;
                i++;
              }
            }
            void collect;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }
}
