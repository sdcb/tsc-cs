namespace TypeScriptCS.Tests;

public sealed class DestructuredIntersectionFlowRegressionTests
{
    [Fact]
    public void DestructuredIntersectionPropertyRemainsNarrowableByTruthiness()
    {
        const string source = """
            type Base = {
              enabled?: boolean;
              encType?: string;
            };
            type Props = Omit<Base, 'enabled'> & Partial<{
              encType: 'a' | 'b' | 'c' | 'd';
            }>;
            declare function isMultipart(value: string): boolean;
            function Form(props: Props) {
              const {encType} = props;
              if (encType) {
                const direct: string = encType;
              }
              return () => {
                const contentType = encType && !isMultipart(encType) ? encType : undefined;
                const hasContentType = (type: RegExp) =>
                  contentType ? type.test(contentType) : encType && type.test(encType);
                return hasContentType;
              };
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, strict: true));
    }

    [Fact]
    public void DestructuredIntersectionPropertyStillReportsRealMismatch()
    {
        const string source = """
            type Base = { enabled?: boolean; value?: string; };
            type Props = Omit<Base, 'enabled'> & Partial<{ value: 'a' | 'b'; }>;
            function read(props: Props): string {
              const {value} = props;
              return value;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, strict: true));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("undefined", diagnostic.Message, StringComparison.Ordinal);
    }
}
