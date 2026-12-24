using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NonNullableInferenceWave7Tests
{
    [Fact]
    public void InfersNullableArgumentBeforeApplyingNonNullableReturnMetadata()
    {
        const string source = """
            interface Box<T> { v: T }
            declare function fromNullable<A>(a: A): Box<NonNullable<A>>;
            declare const value: string | null | undefined;
            const text: Box<string> = fromNullable(value);
            const nullable: Box<string> = fromNullable(null as string | null);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void RejectsWrongInferredNonNullableResult()
    {
        const string source = """
            interface Box<T> { v: T }
            declare function fromNullable<A>(a: A): Box<NonNullable<A>>;
            declare const value: number | null;
            const wrong: Box<string> = fromNullable(value);
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Box<number>", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2015");
}
