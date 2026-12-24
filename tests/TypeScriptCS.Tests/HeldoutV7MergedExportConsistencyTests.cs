namespace TypeScriptCS.Tests;

public sealed class HeldoutV7MergedExportConsistencyTests
{
    [Fact]
    public void ReportsExportedFunctionMergedWithLocalNamespaceInAmbientModule()
    {
        const string source = """
            declare module 'replace-in-file' {
              export function replaceInFile(config: unknown): Promise<unknown[]>;
              export default replaceInFile;

              namespace replaceInFile {
                export function sync(config: unknown): unknown[];
              }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            module: "commonjs",
            sortByFile: false);

        Assert.Equal(
            [
                (2, 19, 2395, "Individual declarations in merged declaration 'replaceInFile' must be all exported or all local."),
                (5, 13, 2395, "Individual declarations in merged declaration 'replaceInFile' must be all exported or all local."),
            ],
            diagnostics);
    }

    [Fact]
    public void AllowsConsistentlyExportedOrLocalMergedDeclarations()
    {
        const string source = """
            declare module 'consistent-exports' {
              export function allExported(config: unknown): unknown;
              export namespace allExported {
                export const marker: number;
              }
              function allLocal(config: unknown): unknown;
              namespace allLocal {
                const marker: number;
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015", module: "commonjs"));
    }
}
