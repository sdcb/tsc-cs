namespace TypeScriptCS.Tests;

public sealed class InOperatorObjectNarrowingTests
{
    [Fact]
    public void InOperatorAddsUnknownPropertyToNarrowedObject()
    {
        const string source = """
            const isObject = (value: unknown): value is object => value !== null && typeof value === 'object';
            function getMessage(value: unknown): string {
                if (isObject(value) && 'message' in value && typeof value.message === 'string') {
                    return value.message;
                }
                return '';
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }
}
