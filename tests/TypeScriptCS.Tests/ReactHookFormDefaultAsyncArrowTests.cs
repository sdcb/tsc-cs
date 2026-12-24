namespace TypeScriptCS.Tests;

public sealed class ReactHookFormDefaultAsyncArrowTests
{
    [Fact]
    public void DefaultExportedAsyncGenericArrowParsesWithoutAsyncModifierDiagnostic()
    {
        const string source = """
            type FieldValues = Record<string, unknown>;
            export default async <T extends FieldValues>(value: T): Promise<T> => value;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2020", module: "esnext"));
        Assert.Empty(TestCompiler.CompileDiagnostics(
            "export default async () => 1;",
            target: "es2020",
            module: "esnext"));
    }

    [Fact]
    public void DefaultExportedAsyncFunctionStillParsesAsDeclaration()
    {
        const string source = """
            export default async function run(): Promise<number> {
              return 1;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2020", module: "esnext"));
    }
}
