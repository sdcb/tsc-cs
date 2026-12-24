namespace TypeScriptCS.Tests;

public sealed class NamespaceMemberTypeScopeRegressionTests
{
    [Fact]
    public void NamespaceValueTypeResolvesSiblingNamespaceTypes()
    {
        const string source = """
            declare namespace R {
              interface ExoticComponent<P = {}> {
                (props: P): unknown;
              }
              export interface FragmentProps {
                children?: unknown;
              }
              const Fragment: ExoticComponent<FragmentProps>;
            }
            declare function make(type: unknown, props: unknown, ...children: unknown[]): unknown;
            const result = make(R.Fragment, null, 'hello');
            const direct: R.ExoticComponent<R.FragmentProps> = R.Fragment;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, strict: true));
    }
}
