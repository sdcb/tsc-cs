namespace TypeScriptCS.Tests;

public sealed class UnknownNegatedPredicateRegressionTests
{
    [Fact]
    public void NegatedAllPrimitivePredicateNarrowsUnknownToObject()
    {
        const string source = """
            declare function isPrimitive(
              value: unknown,
            ): value is string | number | boolean | bigint | symbol | null | undefined;
            declare function isDateObject(value: unknown): value is Date;
            function read(value: unknown) {
              if (isPrimitive(value)) {
                return;
              }
              const objectValue: object = value;
              const keys = Object.keys(value);
              if (isDateObject(value)) {
                return;
              }
              Object.keys(value);
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, strict: true));
    }

    [Fact]
    public void PartialAndObjectPredicatesDoNotOverNarrowUnknownNegation()
    {
        const string source = """
            declare function isString(value: unknown): value is string;
            declare function isObject(value: unknown): value is object;
            function partial(value: unknown) {
              if (isString(value)) {
                return;
              }
              const notObject: object = value;
            }
            function objectPredicate(value: unknown) {
              if (isObject(value)) {
                return;
              }
              const notPrimitive: object = value;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source, strict: true);
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, static diagnostic =>
        {
            Assert.Equal(2322, diagnostic.Code);
            Assert.Contains("Type 'unknown' is not assignable to type 'object'.", diagnostic.Message);
        });
    }
}
