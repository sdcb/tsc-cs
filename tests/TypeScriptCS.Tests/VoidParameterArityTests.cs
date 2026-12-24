using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class VoidParameterArityTests
{
    [Fact]
    public void TrailingVoidUnionParameterIsOptionalForAssignability()
    {
        const string source = """
            interface PromiseLike<T> {}
            declare let resolve: (value: void | PromiseLike<void>) => void;
            const callback: () => void = resolve;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void RequiredNonVoidParameterStillFailsArityCompatibility()
    {
        const string source = """
            declare let required: (value: number) => void;
            const callback: () => void = required;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
    }
}
